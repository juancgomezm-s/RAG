using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Rag.Core;

namespace Rag.Web;

// F7: superficie de producto. Una consulta para personas sin parámetros técnicos (H1), alta de documentos revisada una vez (H2),
// configuración en pantalla (H3) e información para conectar clientes MCP (H4). Todo pasa por los mismos permisos que el resto.
internal sealed record ProductAskInput(string? Question, bool? Web = null);
internal sealed record WebSearchTestInput(string? Question);
internal sealed record ProductVisibilityInput(bool? Visible);
internal sealed record ProductPublishControlInput(Guid Job);

internal sealed class ProductContext
{
    public required LocalWorkbench Workbench { get; init; }
    public required ProductSettings Settings { get; init; }
    public required string Authority { get; init; }
    public required int Port { get; init; }
    public required SemaphoreSlim Gate { get; init; }
    public required Func<HttpContext, bool> IsAdmin { get; init; }
    public required Func<HttpContext, bool> CanContribute { get; init; }
    public required bool IdentityEnabled { get; init; }
    public required string Ui { get; init; }
    public required bool McpEnabled { get; init; }
    public required string? NetworkAuthority { get; init; }
    public required bool BusinessExample { get; init; }
    public required bool ActivityJournal { get; init; }
    /// <summary>Memoria del equipo; null en los anfitriones que no la ofrecen.</summary>
    public TeamMemoryService? Memory { get; init; }
    /// <summary>Banco de preguntas y revisión de documentos; null en los anfitriones sin biblioteca.</summary>
    public QualityService? Quality { get; init; }
    public string LocalMcpUrl => $"http://{Authority}/mcp";
    public string? NetworkMcpUrl => NetworkAuthority is null ? null : $"https://{NetworkAuthority}/mcp";
}

/// <summary>Respuesta para personas y clientes MCP: estado claro, texto y citas numeradas, sin trazas internas.</summary>
internal static class ProductAnswer
{
    public const string NoAnswerStatus = "NoAnswer";

    public static object From(SearchResult result, bool generation)
    {
        var citations = result.Citations.Select((c, i) => new
        {
            n = i + 1, document = c.UnitPath, page = c.Page,
            preview = PassagePreviews.Create(c.Text, string.Join(' ', result.RetrievalTrace?.Hybrid?.Terms ?? result.RetrievalTrace?.Lexical?.Terms ?? []), c.UnitPath),
            quote = c.Text.Length > 600 ? c.Text[..600] + "…" : c.Text,
            resultId = c.ResultId, citationId = c.Id, queryWordMatch = c.QueryWordMatch
        }).ToList();
        var hasAnswer = !string.IsNullOrWhiteSpace(result.Answer);
        var state = hasAnswer ? result.Status == "Partial" ? "partial" : "answer" : citations.Count > 0 ? "passages" : "none";
        var web = result.Web;
        if (state == "none" && web is { Status: "results" }) state = "web";
        var title = state switch
        {
            _ when result.Status is "ProposedRelation" or "ObservedRelation" => result.Message,
            "none" when result.Status == "Clarification" => result.Message,
            "none" when result.Status is "NoVerifiedMatch" or "EvidenceOnly" => result.Message,
            "web" => "No encontré esto en tus documentos. Esto es lo que encontré en la web:",
            "passages" when result.Status == "UnverifiedMatches" => result.Message,
            "answer" => "Respuesta",
            "partial" => "Respuesta parcial: los documentos solo cubren parte de la pregunta.",
            "passages" when result.Status is "PartialMatches" or "EvidenceOnly" => result.Message,
            "passages" when result.Status == NoAnswerStatus => result.Message,
            "passages" when generation => "Estos son los pasajes más relevantes.",
            "passages" => "Pasajes encontrados en los documentos.",
            _ => "No encontré información sobre esto en los documentos que puedes consultar."
        };
        return new { state, title, answer = hasAnswer ? result.Answer : null, citations, web = web is null ? null : WebView(web) };
    }

    /// <summary>F8-W: resultados web aparte de las citas documentales, numerados W1, W2…</summary>
    public static object WebView(WebSearchOutcome web) => new
    {
        provider = web.Provider, providerLabel = web.ProviderLabel, status = web.Status, message = web.Message,
        retrievedUtc = web.RetrievedUtc, trigger = web.Trigger,
        results = web.Results.Select(r => new { n = r.N, title = r.Title, url = r.Url, host = r.Host, snippet = r.Snippet, published = r.Published }).ToList()
    };

    public static string Text(SearchResult result, bool generation)
    {
        var view = JsonSerializer.SerializeToElement(From(result, generation), Wire.Json);
        var lines = new List<string> { view.GetProperty("title").GetString()! };
        if (view.GetProperty("answer").ValueKind == JsonValueKind.String) lines.Add(view.GetProperty("answer").GetString()!);
        var citations = view.GetProperty("citations");
        if (citations.GetArrayLength() > 0)
        {
            lines.Add(result.Status == "UnverifiedMatches" ? "Coincidencias no confirmadas (no son una respuesta):" : "Fuentes:");
            foreach (var c in citations.EnumerateArray())
            {
                var page = c.GetProperty("page").ValueKind == JsonValueKind.Number ? $", página {c.GetProperty("page").GetInt32()}" : "";
                lines.Add($"[{c.GetProperty("n").GetInt32()}] {c.GetProperty("document").GetString()}{page} (cita {c.GetProperty("resultId").GetString()}/{c.GetProperty("citationId").GetString()}): «{c.GetProperty("quote").GetString()}»");
            }
        }
        if (result.Web is { } web) lines.AddRange(WebSearchClient.TextLines(web));
        return string.Join("\n\n", lines);
    }
}

internal static class ProductEndpoints
{
    internal sealed record LibraryMigrationInput(string Library,string? PreviewId=null,bool Confirm=false);
    internal sealed record LibraryRetentionInput(string Library, int KeepHistoricalVersions = 1);
    internal sealed record LibraryCompactionInput(string Library);
    internal sealed record LibraryGenerationInput(string Library, string? PlanId = null, bool Confirm = false, string? Operation = null);
    internal sealed record LibraryGenerationReviewInput(string Library, string? ReviewId = null);
    internal sealed record LibraryRetentionActionInput(string Library, int KeepHistoricalVersions = 1,
        string? PlanId = null, bool Confirm = false, string? Operation = null);
    public static void Map(WebApplication app, ProductContext ctx)
    {
        var workbench = ctx.Workbench;
        bool SameOrigin(HttpContext http) => http.Request.Headers.Origin.ToString() == "http://" + ctx.Authority;
        static IResult Forbidden(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status403Forbidden);

        async Task<(T? Input, IResult? Problem)> Read<T>(HttpContext http) where T : class
        {
            if (!SameOrigin(http)) return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
            if (!http.Request.HasJsonContentType()) return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));
            try
            {
                var input = await http.Request.ReadFromJsonAsync<T>(Wire.Json, http.RequestAborted);
                return input is null ? (null, Results.BadRequest(new { error = "Falta la solicitud." })) : (input, null);
            }
            catch (JsonException) { return (null, Results.BadRequest(new { error = "La solicitud tiene campos desconocidos o inválidos." })); }
        }

        async Task<IResult> Exclusive(HttpContext http, Func<CancellationToken, Task<IResult>> action)
        {
            if (!await ctx.Gate.WaitAsync(0, http.RequestAborted))
                return Results.Json(new { error = "Hay otra operación en curso. Intenta de nuevo en unos segundos.", code = "busy" }, statusCode: 429);
            try { return await action(http.RequestAborted); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
            { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
            finally { ctx.Gate.Release(); }
        }

        foreach (var reviewAction in new[] { "review", "references", "batch-plan" })
        {
        var referenceReview = reviewAction == "references";
        var batchReview = reviewAction == "batch-plan";
        app.MapPost("/api/library-compaction/generation/" + reviewAction, async (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Sólo administración revisa generaciones.");
            var (input, problem) = await Read<LibraryGenerationReviewInput>(http); if (problem is not null) return problem;
            return await Exclusive(http, token =>
            {
                try { return Task.FromResult(ctx.IsAdmin(http) ? Results.Ok(batchReview ? workbench.LibraryGenerationBatchPlan(input!.Library,input.ReviewId,token) : referenceReview ? workbench.LibraryGenerationReferences(input!.Library, input.ReviewId, token) : workbench.LibraryGenerationReview(input!.Library, input.ReviewId, token)) : Forbidden("Acceso no disponible.")); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException)
                { return Task.FromResult<IResult>(Results.Conflict(new { error = "No se verificó esta revisión. Actualiza el inventario; no se movió ningún archivo." })); }
            });
        });
        }
        foreach (var generationAction in new[] { "plan", "apply", "rollback" })
        {
            var action = generationAction;
            app.MapPost("/api/library-compaction/generation/" + action, async (HttpContext http) =>
            {
                if (!ctx.IsAdmin(http)) return Forbidden("Sólo administración cambia la generación.");
                var (input, problem) = await Read<LibraryGenerationInput>(http); if (problem is not null) return problem;
                if (action != "plan" && (!input!.Confirm || input.PlanId is null || action == "rollback" && input.Operation is null))
                    return Results.BadRequest(new { error = "Confirma el plan de generación y compatibilidad por separado." });
                return await Exclusive(http, token =>
                {
                    try
                    {
                        var value = action == "plan" ? workbench.LibraryGenerationPlan(input!.Library, token)
                            : action == "apply" ? workbench.LibraryGenerationApply(input!.Library, input.PlanId!, input.Confirm, token)
                            : workbench.LibraryGenerationRollback(input!.Library, input.Operation!, input.PlanId!, input.Confirm, token);
                        return Task.FromResult(ctx.IsAdmin(http) ? Results.Ok(value) : Forbidden("Acceso no disponible."));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException or Microsoft.Data.Sqlite.SqliteException)
                    { return Task.FromResult<IResult>(Results.Conflict(new { error = "No se confirmó esta generación. Revisa el estado y el recibo antes de reintentar; no se sustituye ningún archivo abierto." })); }
                });
            });
        }
        app.MapPost("/api/library-compaction/preview", async (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Sólo administración revisa el almacenamiento.");
            var (input, problem) = await Read<LibraryCompactionInput>(http); if (problem is not null) return problem;
            return await Exclusive(http, token =>
            {
                try { return Task.FromResult(ctx.IsAdmin(http) ? Results.Ok(workbench.LibraryCompactionPreview(input!.Library, token)) : Forbidden("Acceso no disponible.")); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException or Microsoft.Data.Sqlite.SqliteException)
                { return Task.FromResult<IResult>(Results.Conflict(new { error = "No se pudo medir el índice. No se modificó ni compactó la biblioteca." })); }
            });
        });
        // ---- H1: capacidades y consulta.
        foreach (var retentionAction in new[] { "plan", "apply", "rollback" })
        {
            var action = retentionAction;
            app.MapPost("/api/library-retention/" + action, async (HttpContext http) =>
            {
                if (!ctx.IsAdmin(http)) return Forbidden("Sólo administración opera la retención.");
                var (input, problem) = await Read<LibraryRetentionActionInput>(http); if (problem is not null) return problem;
                if (action != "plan" && (!input!.Confirm || input.PlanId is null || action == "rollback" && input.Operation is null))
                    return Results.BadRequest(new { error = "Confirma por separado el plan y la operación revisados." });
                return await Exclusive(http, token =>
                {
                    try
                    {
                        var value = action == "plan" ? workbench.LibraryRetentionPlan(input!.Library, input.KeepHistoricalVersions, token)
                            : action == "apply" ? workbench.LibraryRetentionApply(input!.Library, input.PlanId!, input.KeepHistoricalVersions, input.Confirm, token)
                            : workbench.LibraryRetentionRollback(input!.Library, input.Operation!, input.PlanId!, input.Confirm, token);
                        return Task.FromResult(ctx.IsAdmin(http) ? Results.Ok(value) : Forbidden("Acceso no disponible."));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                        or KeyNotFoundException or Microsoft.Data.Sqlite.SqliteException)
                    { return Task.FromResult<IResult>(Results.Conflict(new { error = "No se pudo confirmar este corte. Revisa de nuevo el estado y el respaldo; no se confirma éxito sin comprobante." })); }
                });
            });
        }
        app.MapPost("/api/library-retention/preview", async (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Sólo administración revisa la retención de bibliotecas.");
            var (input, problem) = await Read<LibraryRetentionInput>(http);
            if (problem is not null) return problem;
            return await Exclusive(http, token =>
            {
                try
                {
                    var preview = workbench.LibraryRetentionPreview(input!.Library, input.KeepHistoricalVersions, token);
                    return Task.FromResult(ctx.IsAdmin(http) ? Results.Ok(preview) : Forbidden("Acceso no disponible."));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException)
                {
                    return Task.FromResult<IResult>(Results.Conflict(new { error = "No se pudo revisar esta biblioteca. Puede estar ocupada o no estar habilitada para mantenimiento. No se retiró nada." }));
                }
            });
        });
        app.MapGet("/api/library-migration",(HttpContext http)=>ctx.IsAdmin(http)?Results.Ok(workbench.LibraryMigrationStatus()):Forbidden("Sólo administración verifica migraciones."));
        foreach(var (catalog,reverse) in new[]{(false,false),(false,true),(true,false),(true,true)})
        {
            var rollback=reverse;var rows=catalog;var suffix=(rows?"/catalog":"")+(rollback?"/rollback":"");
            app.MapPost("/api/library-migration"+suffix+"/preview",async(HttpContext http)=>
            {
                if(!ctx.IsAdmin(http))return Forbidden("Sólo administración migra bibliotecas.");
                var(input,problem)=await Read<LibraryMigrationInput>(http);if(problem is not null)return problem;
                return await MigrationOperation(http,()=>rows?workbench.LibraryCatalogPreview(input!.Library,rollback,http.RequestAborted):workbench.LibraryMigrationPreview(input!.Library,rollback,http.RequestAborted));
            });
            app.MapPost("/api/library-migration"+suffix+"/apply",async(HttpContext http)=>
            {
                if(!ctx.IsAdmin(http))return Forbidden("Sólo administración migra bibliotecas.");
                var(input,problem)=await Read<LibraryMigrationInput>(http);if(problem is not null)return problem;
                if(!input!.Confirm||input.PreviewId is null)return Results.BadRequest(new{error="Confirma la vista previa de esta biblioteca."});
                return await MigrationOperation(http,()=>rows?workbench.LibraryCatalogApply(input.Library,input.PreviewId,true,rollback,http.RequestAborted):workbench.LibraryMigrationApply(input.Library,input.PreviewId,true,rollback,http.RequestAborted));
            });
        }
        async Task<IResult> MigrationOperation(HttpContext http,Func<object> operation)
        {
            return await Exclusive(http,_=>{
                try{return Task.FromResult<IResult>(Results.Ok(operation()));}
                catch(DocumentPublishBusyException){return Task.FromResult<IResult>(Results.Conflict(new{error="Hay una publicación activa en otro proceso. Espera a que termine.",code="busy"}));}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException or KeyNotFoundException)
                {return Task.FromResult<IResult>(Results.Conflict(new{error="No se pudo aplicar o verificar la operación. Actualiza el estado y revisa una nueva vista previa; la biblioteca puede haber cambiado o el respaldo no estar disponible.",code="migration-conflict"}));}
            });
        }
        app.MapGet("/api/product", (HttpContext http) =>
        {
            var admin = ctx.IsAdmin(http);
            var contribute = ctx.CanContribute(http);
            var mode = workbench.AutoMode();
            var current = ctx.Settings.CurrentSha256();
            return Results.Ok(new
            {
                ui = ctx.Ui,
                user = new
                {
                    name = ctx.IdentityEnabled ? RequestIdentity.Author(http) : null,
                    role = admin ? "administrator" : contribute ? "contributor" : "reader",
                    identity = ctx.IdentityEnabled
                },
                answers = new
                {
                    generation = workbench.HasGeneration, mode,
                    description = mode switch
                    {
                        "synthesis" => "Respuestas redactadas a partir de tus documentos, con citas.",
                        "hybrid" => "Pasajes de tus documentos ordenados por relevancia. Esta instalación no redacta respuestas.",
                        _ => "Pasajes de tus documentos que contienen las palabras de la pregunta. Esta instalación no redacta respuestas."
                    }
                },
                library = workbench.ProductLibrary(),
                web = workbench.WebSearch is { } webSearch
                    ? new { enabled = workbench.WebSearchAllowed, provider = webSearch.Provider, label = webSearch.Label, external = webSearch.External, description = admin ? webSearch.Describe() : null }
                    : (object)new { enabled = false },
                can = new { remember = contribute && ctx.Memory is not null, ask = workbench.HasLibrary, documents = contribute && workbench.ManagesLibrary, configure = admin, connect = admin && ctx.McpEnabled, maintain = admin && workbench.HasLibrary, quality = admin && ctx.Quality is not null, advanced = admin, memory = ctx.Memory is not null },
                waiting = new { proposals = contribute ? ctx.Memory?.WaitingProposals() ?? 0 : 0, quality = admin ? ctx.Quality?.Waiting() ?? 0 : 0 },
                settings = new { pendingRestart = ctx.Settings.Applies && current != ctx.Settings.LoadedSha256, issues = admin ? ctx.Settings.StartupIssues : [] }
            });
        });

        app.MapPost("/api/ask", async (HttpContext http) =>
        {
            var (input, problem) = await Read<ProductAskInput>(http);
            if (problem is not null) return problem;
            var question = input!.Question?.Trim();
            if (question is not { Length: >= 1 and <= 2048 }) return Results.BadRequest(new { error = "Escribe una pregunta de entre 1 y 2048 caracteres." });
            return await Exclusive(http, async token =>
                Results.Ok(ProductAnswer.From(await workbench.ProductSearchAsync(question, token, input.Web == true), workbench.HasGeneration)));
        });

        // ---- H2: documentos.
        DocumentUploadEndpoints.Map(app, ctx);
        if (ctx.Memory is { } memory) TeamMemoryEndpoints.Map(app, ctx, memory);
        UpkeepEndpoints.Map(app, ctx);
        QualityEndpoints.Map(app, ctx);
        app.MapGet("/api/documents", (HttpContext http, CancellationToken token, int? offset, int? limit, string? filter, bool? list, bool? unreadable) =>
            ctx.CanContribute(http) ? Results.Ok(workbench.ProductDocuments(token, offset ?? 0, limit ?? 200, filter?.Length > 240 ? filter[..240] : filter, list == true, unreadable == true))
                : Forbidden("Solo quien aporta documentos ve esta pantalla."));
        app.MapGet("/api/documents/publish/status", (HttpContext http) =>
            ctx.CanContribute(http) ? Results.Ok(new { publishing = workbench.PublishJobView() }) : Forbidden("Solo quien aporta documentos ve esta pantalla."));
        app.MapPost("/api/documents/plan", async (HttpContext http) =>
        {
            if (!SameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ctx.CanContribute(http)) return Forbidden("Solo quien aporta documentos puede publicar.");
            return await Exclusive(http, token => Task.FromResult(Results.Ok(workbench.ProductPlanView(token))));
        });
        app.MapPost("/api/documents/publish", async (HttpContext http) =>
        {
            var (input, problem) = await Read<ProductDocumentsPlanInput>(http);
            if (problem is not null) return problem;
            if (!ctx.CanContribute(http)) return Forbidden("Solo quien aporta documentos puede publicar.");
            if (input!.Visible == true && !ctx.IsAdmin(http)) return Forbidden("Solo un administrador puede hacer visibles los documentos nuevos al publicar.");
            return await Exclusive(http, async token => Results.Ok(await workbench.ProductPublishAsync(input, token)));
        });
        app.MapPost("/api/documents/publish/resume", async (HttpContext http) =>
        {
            var (input,problem)=await Read<ProductPublishControlInput>(http);
            if(problem is not null)return problem;
            if(!ctx.CanContribute(http))return Forbidden("Solo quien aporta documentos puede reanudar.");
            return await Exclusive(http,token=>{
                if(workbench.ProductPublishRequiresAdmin(input!.Job)&&!ctx.IsAdmin(http))return Task.FromResult(Forbidden("Este trabajo requiere un administrador; conserva su opción original de visibilidad."));
                return Task.FromResult<IResult>(Results.Ok(workbench.ResumeProductPublish(input!.Job,token)));
            });
        });
        app.MapPost("/api/documents/publish/cancel", async (HttpContext http) =>
        {
            var (input,problem)=await Read<ProductPublishControlInput>(http);
            if(problem is not null)return problem;
            if(!ctx.CanContribute(http))return Forbidden("Solo quien aporta documentos puede cancelar.");
            return await Exclusive(http,_=>{
                if(workbench.ProductPublishRequiresAdmin(input!.Job)&&!ctx.IsAdmin(http))return Task.FromResult(Forbidden("Este trabajo requiere un administrador."));
                return Task.FromResult<IResult>(Results.Ok(workbench.CancelProductPublish(input!.Job)));
            });
        });
        app.MapPost("/api/documents/{resourceId}/visibility", async (string resourceId, HttpContext http) =>
        {
            var (input, problem) = await Read<ProductVisibilityInput>(http);
            if (problem is not null) return problem;
            if (input!.Visible is null) return Results.BadRequest(new { error = "Indica si el documento es visible." });
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador cambia la visibilidad.");
            try { return await Exclusive(http, _ => Task.FromResult(Results.Ok(workbench.ProductVisibility(resourceId, input.Visible.Value)))); }
            catch (KeyNotFoundException) { return Results.NotFound(new { error = "Documento inexistente." }); }
        });
        app.MapGet("/api/documents/wikipedia", (HttpContext http) => ctx.IsAdmin(http) ? Results.Ok(workbench.WikipediaImportList()) : Forbidden("Solo administración admite paquetes de fuentes."));
        app.MapGet("/api/documents/wikipedia/{id}", (string id,HttpContext http,CancellationToken token) => ctx.IsAdmin(http) ? Results.Ok(workbench.WikipediaImportPlan(id,token)) : Forbidden("Solo administración ve preparaciones."));
        app.MapPost("/api/documents/wikipedia/confirm",async(HttpContext http)=>{
            if(!ctx.IsAdmin(http))return Forbidden("Solo administración confirma paquetes.");
            var(input,problem)=await Read<WikipediaImportInput>(http);if(problem is not null)return problem;
            return await Exclusive(http,async token=>Results.Ok(await workbench.ConfirmWikipediaImport(input!,token)));
        });
        app.MapPost("/api/documents/wikipedia/discard",async(HttpContext http)=>{
            if(!ctx.IsAdmin(http))return Forbidden("Solo administración retira preparaciones.");
            var(input,problem)=await Read<WikipediaImportInput>(http);if(problem is not null)return problem;
            return await Exclusive(http,token=>Task.FromResult(Results.Ok(workbench.DiscardWikipediaImport(input!.Id??"",token))));
        });
        app.MapPost("/api/documents/wikipedia/preview",async(HttpContext http)=>{
            if(!SameOrigin(http)||!ctx.IsAdmin(http))return Forbidden("Solo administración prepara paquetes desde este origen.");
            if(http.Request.ContentType?.StartsWith("multipart/form-data;",StringComparison.OrdinalIgnoreCase)!=true)return Results.StatusCode(415);
            const long maximum=LocalWorkbench.WikipediaUploadMaximumBytes+131072;
            if(http.Request.ContentLength>maximum)return Results.StatusCode(413);
            var feature=http.Features.Get<IHttpMaxRequestBodySizeFeature>();if(feature is {IsReadOnly:false})feature.MaxRequestBodySize=maximum;
            return await Exclusive(http,async token=>{
                try {
                    var form=await http.Request.ReadFormAsync(new FormOptions{MultipartBodyLengthLimit=maximum,ValueLengthLimit=1024},token);
                    Wire.Require(form.Count==0&&form.Files.Count is >0 and <=64&&form.Files.All(f=>f.Name=="files")
                        &&form.Files.Sum(f=>f.Length)<=LocalWorkbench.WikipediaUploadMaximumBytes,"Paquete fuera del límite de archivos o tamaño.");
                    var files=new List<WikipediaUploadFile>();
                    foreach(var file in form.Files){Wire.Require(file.Length is >0 and <=8*1024*1024,"Archivo demasiado grande o vacío.");using var data=new MemoryStream();await file.CopyToAsync(data,token);files.Add(new(file.FileName,data.ToArray()));}
                    return Results.Ok(workbench.PreviewWikipediaImport(files,token));
                } catch(Exception e)when(e is JsonException or KeyNotFoundException or FormatException){return Results.BadRequest(new{error="El paquete no tiene el contrato offline admitido o contiene JSON inválido."});}
            });
        });
        app.MapPost("/api/documents/upload", async (HttpContext http) =>
        {
            if (!SameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ctx.CanContribute(http)) return Forbidden("Solo quien aporta documentos puede subir archivos.");
            if (http.Request.ContentType?.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase) != true)
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            var maxFile = Workspace.LibraryFileByteLimit;
            long maxBatch = (long)Workspace.LibraryDocumentLimit * maxFile + 65536;
            if (http.Request.ContentLength > maxBatch) return Results.Json(new { error = "Los archivos superan el tamaño que admite la biblioteca." }, statusCode: 413);
            var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = maxBatch;
            return await Exclusive(http, async token =>
            {
                IFormCollection form;
                try { form = await http.Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = maxBatch, ValueLengthLimit = 128 }, token); }
                catch (InvalidDataException) { return Results.BadRequest(new { error = "No se pudieron leer los archivos o superan los límites." }); }
                var tooBig = form.Files.Where(f => f.Length > maxFile).Select(f => f.FileName).ToList();
                if (tooBig.Count > 0) return Results.BadRequest(new { error = $"Superan el máximo de {maxFile / 1048576.0:0.#} MiB por archivo: {string.Join(", ", tooBig)}." });
                if (form.Files.Count is < 1 || form.Files.Any(f => f.Name != "files" || f.Length == 0))
                    return Results.BadRequest(new { error = "Elige al menos un archivo con contenido." });
                if (form.Files.Count > Workspace.LibraryDocumentLimit)
                    return Results.BadRequest(new { error = "El lote de transferencia supera el tamaño admitido." });
                var batch = Guid.NewGuid();
                if (form.TryGetValue("batchId", out var batchValue)
                    && (batchValue.Count != 1 || !Guid.TryParseExact(batchValue[0], "D", out batch) || batch == Guid.Empty))
                    return Results.BadRequest(new { error = "Identificador de lote inválido." });
                var language = form["language"].ToString() is { Length: >= 2 } l ? l : "es";
                workbench.EnsureProductSourceRegistered(token);
                var files = new List<LibraryUploadFile>();
                foreach (var file in form.Files)
                {
                    using var data = new MemoryStream((int)file.Length);
                    await file.CopyToAsync(data, token);
                    files.Add(new(Path.GetFileName(file.FileName), language, data.ToArray()));
                }
                var receipts = workbench.Upload(batch, files, token);
                return Results.Ok(new { uploaded = receipts.Select(r => r.Path).ToList() });
            });
        });

        // ---- H3: configuración.
        // ---- F8-W: mantenimiento de la búsqueda web. Estado efectivo, si las variables de la clave existen (nunca su valor) y prueba real.
        app.MapGet("/api/web-search", (HttpContext http, string? variable) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador ve la búsqueda web.");
            var probe = variable?.Trim();
            if (!string.IsNullOrEmpty(probe) && !WebSearchConfiguration.IsVariableName(probe))
                return Results.BadRequest(new { error = "Escribe solo el NOMBRE de la variable (letras, dígitos y _), nunca la clave." });
            static object? Variable(string? name) => string.IsNullOrEmpty(name) ? null
                : new { name, defined = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)) };
            var web = workbench.WebSearch;
            return Results.Ok(new
            {
                enabled = web is not null, libraryAllowed = workbench.WebSearchAllowed, provider = web?.Provider, label = web?.Label, external = web?.External ?? false,
                host = web?.Endpoint.Host, description = web?.Describe(), key = Variable(web?.KeyEnv), engine = Variable(web?.EngineEnv),
                probe = Variable(probe)
            });
        });
        app.MapPost("/api/web-search/test", async (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador prueba la búsqueda web.");
            var (input, problem) = await Read<WebSearchTestInput>(http);
            if (problem is not null) return problem;
            if (workbench.WebSearch is null)
                return Results.Conflict(new { error = "La búsqueda web está desactivada. Actívala en Configuración › Búsqueda web y reinicia el RAG." });
            if (!workbench.WebSearchAllowed)
                return Results.Conflict(new { error = "La búsqueda web no está permitida para esta biblioteca. Revisa las bibliotecas autorizadas en Configuración." });
            var question = input!.Question?.Trim();
            if (question is not { Length: >= 1 and <= WebSearchClient.MaxQuestionChars })
                return Results.BadRequest(new { error = $"Escribe una búsqueda de prueba de entre 1 y {WebSearchClient.MaxQuestionChars} caracteres." });
            return Results.Ok(ProductAnswer.WebView(await workbench.TestWebSearchAsync(question, http.RequestAborted)));
        });

        app.MapGet("/api/settings", (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador ve la configuración.");
            var document = ctx.Settings.ReadFile(out var error);
            var current = ctx.Settings.CurrentSha256();
            return Results.Ok(new
            {
                file = ctx.Settings.FilePath, exists = current is not null, error,
                applies = ctx.Settings.Applies,
                pendingRestart = ctx.Settings.Applies && current != ctx.Settings.LoadedSha256,
                settings = document ?? new ProductSettingsDocument(ProductSettings.Version, null, null, null, null, null, null),
                groups = ProductSettings.Groups.Select(g => new { id = g.Id, label = g.Label, origin = ctx.Settings.Origins.GetValueOrDefault(g.Id, "defecto") }),
                effective = new
                {
                    ui = ctx.Ui, identity = ctx.IdentityEnabled ? "windows" : "local", network = ctx.NetworkAuthority,
                    activity = ctx.ActivityJournal, business = ctx.BusinessExample, mcp = ctx.McpEnabled, web = workbench.WebSearch?.Describe(),
                    vectorMemoryMiB = LibraryVectorMemory.LimitMebibytes
                },
                issues = ctx.Settings.StartupIssues,
                windows = OperatingSystem.IsWindows()
            });
        });
        IResult PreviewSettings(HttpContext http, ProductSettingsDocument? proposed, out ProductSettingsDocument? normalized, out string? previewId)
        {
            normalized = null; previewId = null;
            if (proposed is null) return Results.BadRequest(new { error = "Falta la configuración propuesta." });
            normalized = ProductSettings.Normalize(proposed);
            var identityFromCli = ctx.Settings.Origins.GetValueOrDefault("identity") == "arranque" ? (ctx.IdentityEnabled ? "windows" : null) : null;
            var issues = ctx.Settings.Validate(normalized, identityFromCli, checkLockout: true, RequestIdentity.Principal(http));
            var locked = ProductSettings.Groups.Where(g => ctx.Settings.Origins.GetValueOrDefault(g.Id) == "arranque").Select(g => g.Label).ToList();
            previewId = issues.Count == 0 ? ctx.Settings.PreviewId(normalized) : null;
            return Results.Ok(new
            {
                valid = issues.Count == 0, previewId, issues,
                changes = ProductSettings.Describe(ctx.Settings.ReadFile(out _), normalized),
                lockedByStartup = locked,
                notice = locked.Count == 0 ? "Los cambios se aplican al reiniciar RAG." : $"Los cambios se aplican al reiniciar RAG. {string.Join(", ", locked)} los fija el arranque y el archivo no los cambia."
            });
        }
        app.MapPost("/api/settings/preview", async (HttpContext http) =>
        {
            var (input, problem) = await Read<ProductSettingsChangeInput>(http);
            if (problem is not null) return problem;
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador cambia la configuración.");
            return PreviewSettings(http, input!.Settings, out _, out _);
        });
        app.MapPost("/api/settings/apply", async (HttpContext http) =>
        {
            var (input, problem) = await Read<ProductSettingsChangeInput>(http);
            if (problem is not null) return problem;
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador cambia la configuración.");
            var preview = PreviewSettings(http, input!.Settings, out var normalized, out var previewId);
            if (previewId is null) return preview;
            if (previewId != input.PreviewId) return Results.Json(new { error = "La configuración cambió desde la vista previa. Revísala de nuevo." }, statusCode: 409);
            ctx.Settings.Save(normalized!);
            return Results.Ok(new { saved = true, pendingRestart = true, file = ctx.Settings.FilePath, message = "Configuración guardada. Reinicia RAG para aplicarla." });
        });

        // ---- H4: conectar clientes MCP.
        app.MapGet("/api/connect", (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Forbidden("Solo un administrador prepara conexiones MCP.");
            return Results.Ok(new
            {
                mcp = ctx.McpEnabled, localUrl = ctx.LocalMcpUrl, networkUrl = ctx.NetworkMcpUrl,
                identity = ctx.IdentityEnabled, credentials = ctx.IdentityEnabled,
                tools = McpHttpEndpoint.ToolsFor(ctx, contributor: true), memory = ctx.Memory is not null, library = workbench.ProductLibrary(),
                notice = ctx.NetworkMcpUrl is not null
                    ? "Otros equipos se conectan por HTTPS con una credencial de servicio."
                    : ctx.IdentityEnabled
                        ? "El acceso desde la red está desactivado: solo se conectan clientes de este equipo. Actívalo en Configuración."
                        : "Sin identidad Windows, RAG solo atiende a este equipo. Para conectar otro equipo activa la identidad y el acceso desde la red en Configuración."
            });
        });
    }
}
