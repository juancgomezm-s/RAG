using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.Core;

namespace Rag.Web;

internal static class EditorialPublicationEndpoints
{
    private static readonly string[] Audiences = ["audience-a", "audience-b"];
    private static readonly JsonSerializerOptions HttpJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private const string Unknown = "No declarado";
    private const int MaxPublications = 64;
    private const int MaxAssessmentBodyBytes = 8 * 1024;
    private const int MaxAssessmentEventsPerPublication = 32;
    private static readonly string[] AssessmentFindingCodes =
    [
        "ResultNotCurrent", "ModelHashMismatch", "SelectionIncomplete", "ContextLimited",
        "ConceptDiscrepancy", "CitationPinsMismatch", "OriginalMismatch", "OriginalUnverifiable"
    ];

    /// <summary>Ensayo editorial con rol fijo por proceso (fixture).</summary>
    internal static void Map(WebApplication app, Workspace workspace, string stateDirectory, string mode, LocalWorkbench workbench) =>
        Map(app, workspace, stateDirectory, workbench, new EditorialHosting(mode == "editor", mode != "editor", Audiences,
            _ => new HashSet<string>(StringComparer.Ordinal) { mode }, _ => mode,
            id => id == "audience-a" ? "Audiencia A" : id == "audience-b" ? "Audiencia B" : id));

    /// <summary>
    /// FUN-017: publicación por audiencia. Con identidad, las audiencias válidas son las de la política y el lector ve solo lo
    /// publicado para las suyas; el rol de cada ruta lo impone el servidor (borradores: contribuidor; revisar/publicar: administrador).
    /// </summary>
    internal static void Map(WebApplication app, Workspace workspace, string stateDirectory, LocalWorkbench workbench, EditorialHosting hosting)
    {
        var store = new EditorialStore(stateDirectory);
        var group = app.MapGroup("/api/editorial");
        group.MapGet("/session", (HttpContext http) =>
        {
            var mode = hosting.SessionMode(http);
            return Results.Ok(new
            {
                mode,
                audience = mode == "editor" ? null : string.Join(",", hosting.ReaderAudiences(http).Order(StringComparer.Ordinal)),
                audiences = mode == "editor" ? hosting.DeclaredAudiences.Select(id => new { id, label = hosting.Label(id) }).ToArray() : []
            });
        });

        if (hosting.Editor)
        {
            group.MapGet("/candidates", () => Results.Ok(Candidates(workspace)));
            group.MapGet("/publications", (CancellationToken ct) =>
            {
                var state = store.Read();
                var items = state.Publications.Select(item =>
                {
                    ct.ThrowIfCancellationRequested();
                    var observed = item.Status != "Published" ? item : item with
                    {
                        EvidenceStatus = VerifiedCitations(workspace, workbench, item, ct) is null ? "Unavailable" : "VerifiedAtRead"
                    };
                    return ProjectPublication(observed);
                }).ToArray();
                return Results.Ok(new { revision = state.Revision, items });
            });
            Func<HttpContext, Task<IResult>> draft = http => Apply<DraftInput>(http, input => Draft(store, workspace, input, hosting.DeclaredAudiences));
            group.MapPost("/publications", draft);
            foreach (var action in new[] { "review", "publish", "withdraw" })
                group.MapPost($"/publications/{{id}}/{action}", (string id, HttpContext http) =>
                    Apply<ActionInput>(http, input => Transition(store, workspace, workbench, id, action, input, http.RequestAborted)));
            group.MapPost("/publications/{id}/assess", (string id, HttpContext http) =>
                ApplyAssessment(http, store, workspace, workbench, id, hold: false));
            group.MapPost("/publications/{id}/hold", (string id, HttpContext http) =>
                ApplyAssessment(http, store, workspace, workbench, id, hold: true));
        }
        if (!hosting.Reader) return;

        group.MapGet("/knowledge", (string? q, HttpContext http, CancellationToken ct) =>
        {
            var readerAudiences = hosting.ReaderAudiences(http);
            if (q is { Length: > 512 }) return Results.BadRequest(new { error = "La consulta excede 512 caracteres." });
            var query = q?.Trim();
            var hits = new List<ReaderHit>();
            foreach (var item in store.Read().Publications.Where(x => CanRead(x, readerAudiences)).OrderByDescending(x => x.UpdatedUtc))
            {
                ct.ThrowIfCancellationRequested();
                var text = item.Reviewed.Text;
                if (!string.IsNullOrEmpty(query) && !text.Values.Any(value =>
                    CultureInfo.InvariantCulture.CompareInfo.IndexOf(value, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
                    continue;
                var verified = VerifiedCitations(workspace, workbench, item, ct);
                if (verified is null) continue;
                hits.Add(new(item.Id, item.Revision, item.ConceptKey, text, item.Reviewed.ValidFromUtc, item.Reviewed.ValidToUtc,
                    verified.Select(citation => ReaderCitation.From(citation, CitationHref(item, citation.Id))).ToArray()));
                if (hits.Count == 20) break;
            }

            // Read the committed state again after the physical checks so a withdrawal during this request is effective.
            var latest = store.Read().Publications.Where(x => CanRead(x, readerAudiences)).ToDictionary(x => x.Id, StringComparer.Ordinal);
            return Results.Ok(new { hits = hits.Where(hit => latest.TryGetValue(hit.Id, out var item)
                && item.Revision == hit.Revision && StillCurrent(workspace, item)).ToArray() });
        });

        group.MapGet("/knowledge/{id}/{revision:long}/citations/{citationId}", (string id, long revision, string citationId, HttpContext http, CancellationToken ct) =>
        {
            var readerAudiences = hosting.ReaderAudiences(http);
            var item = store.Read().Publications.SingleOrDefault(x => x.Id == id && x.Revision == revision && CanRead(x, readerAudiences));
            if (item is null || !item.Citations.Any(x => x.CitationId == citationId)) return Results.NotFound();
            var citation = VerifiedCitations(workspace, workbench, item, ct)?.SingleOrDefault(x => x.Id == citationId);
            if (citation is null || !StillCurrent(workspace, item) || !store.Read().Publications.Any(x =>
                    x.Id == id && x.Revision == revision && CanRead(x, readerAudiences))) return Results.NotFound();
            return Results.Ok(ReaderCitation.From(citation));
        });
    }

    /// <summary>Política publicada, en solo lectura, para el modelo canónico (F3-H8). No expone borradores sin su estado.</summary>
    internal static List<EditorialPolicyRecord> PolicyRecords(string stateDirectory)
    {
        if (!File.Exists(Path.Combine(Paths.Full(stateDirectory), "editorial-publications.json"))) return [];
        return new EditorialStore(stateDirectory).Read().Publications.Select(p => new EditorialPolicyRecord(p.Id, p.Revision, p.Status,
            p.ReviewHold == true, p.Approval.Complete, p.ResultId, p.ModelSha256, p.ConceptKey,
            p.Reviewed.Text.Fields().ToDictionary(f => f.Kind, f => f.Value, StringComparer.Ordinal), p.Reviewed.Audiences,
            p.Reviewed.ValidFromUtc, p.Reviewed.ValidToUtc, p.Responsible)).ToList();
    }

    internal static IEnumerable<OperationAuditItem> ReadAudit(string stateDirectory, bool linkToEditor)
    {
        var store = new EditorialStore(stateDirectory);
        foreach (var publication in store.Read().Publications)
        {
        foreach (var entry in publication.Audit)
        {
            var (action, outcome) = entry.Status switch
            {
                "Draft" => ("prepare", "draft"),
                "Reviewed" => ("review", "reviewed"),
                "Published" => ("publish", "published"),
                "Withdrawn" => ("withdraw", "retired"),
                _ => throw new IOException("El historial editorial contiene una transición desconocida.")
            };
            var revision = entry.Revision.ToString(CultureInfo.InvariantCulture);
            var href = linkToEditor ? "/editorial.html?publicationAudit=" + publication.Id + "&revision=" + revision : null;
            yield return new("editorial:" + publication.Id + ":" + revision, "editorial", action, outcome, entry.AtUtc,
                publication.Id, entry.Revision, "declared", OperationsAuditEndpoints.DisplayDeclaredName(entry.Responsible), Href: href);
        }
        foreach (var entry in publication.AssessmentHistory ?? [])
        {
            var isHold = entry.Action == "Hold";
            var href = linkToEditor
                ? "/editorial.html?publicationImpact=" + Uri.EscapeDataString(publication.Id)
                    + "&assessment=" + Uri.EscapeDataString(entry.Id)
                : null;
            yield return new("editorial:" + publication.Id + ":evidence:" + entry.Id, "editorial",
                isHold ? "evidence-hold" : "evidence-assess", isHold ? "held" : entry.Outcome, entry.ObservedAtUtc,
                publication.Id, entry.PublicationRevision, "declared",
                OperationsAuditEndpoints.DisplayDeclaredName(entry.Responsible),
                isHold ? entry.Outcome : entry.Findings.FirstOrDefault()?.Code, Href: href);
        }
        }
    }

    private static object[] Candidates(Workspace workspace) =>
        workspace.DocumentProposalResults().Where(row => row.Current).SelectMany(row => row.Result.Report.Concepts.Select(concept =>
        {
            var result = row.Result;
            var hash = Wire.Hash(Wire.Encode(result.Report));
            return (object)new
            {
                resultId = result.Id,
                modelSha256 = hash,
                contextResultId = result.Report.ContextResultId,
                conceptKey = concept.Key,
                concept = concept.Concept,
                aliases = concept.Aliases,
                fields = concept.Fields.Select(field => new
                {
                    kind = field.Kind,
                    proposal = field.Proposal,
                    quotes = field.Quotes.Select(quote => new
                    {
                        quote.CitationId, quote.EvidenceId, quote.CorpusResultId, quote.Text, quote.StartUtf16,
                        lengthUtf16 = quote.Text.Length,
                        quote.Sha256
                    }).ToArray()
                }).ToArray(),
                result.Report.ScopeStatement,
                result.Report.LimitedContext,
                result.Report.UnknownFields,
                result.Report.UncitedFields
            };
        })).ToArray();

    private static IResult Draft(EditorialStore store, Workspace workspace, DraftInput input, IReadOnlyList<string> allowedAudiences)
    {
        if (!Id(input.ResultId, 64) || !Text(input.ConceptKey, 80)
            || !Text(input.Responsible, 160) || !Text(input.Rationale, 1500)
            || !Utc(input.ValidFromUtc, out var start) || !Utc(input.ValidToUtc, out var end)
            || start >= end || end <= DateTimeOffset.UtcNow || !ValidAudiences(input.Audiences, allowedAudiences))
            return Invalid("Indica expediente, responsable declarado, motivo, audiencia y vigencia UTC válidos.");

        var selection = CurrentSelection(workspace, input.ResultId, input.ConceptKey);
        if (selection is null) return Conflict("El expediente o el concepto ya no está vigente.");
        var text = new PublishedText(input.Definition?.Trim() ?? "", input.Conditions?.Trim() ?? "", input.Effects?.Trim() ?? "",
            input.Exceptions?.Trim() ?? "", input.Scope?.Trim() ?? "",
            input.Validity?.Trim() ?? selection.Page.Items.FirstOrDefault(citation => citation.FieldKind == "Validity")?.Quote.Text ?? Unknown);
        if (!ValidText(text)) return Invalid("Completa los seis campos que se someterán a revisión.");
        var pins = Pins(selection, text);
        if (pins is null) return Invalid("Selecciona una cita literal del campo correspondiente. Usa «No declarado» solo para campos opcionales sin propuesta ni cita.");
        var now = DateTimeOffset.UtcNow;
        var item = new Publication(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), 1, "Draft",
            input.ResultId, selection.Page.Header.ModelSha256, input.ConceptKey, new(text, start, end, input.Audiences),
            input.Responsible.Trim(), input.Rationale.Trim(), new(false, false, false, false, false, false, false), pins, now, now,
            [new(1, "Draft", input.Responsible.Trim(), input.Rationale.Trim(), now)]);
        return store.Update(input.ExpectedRevision, state =>
        {
            if (state.Publications.Count >= MaxPublications) return null;
            state.Publications.Add(item);
            return item;
        });
    }

    private static IResult Transition(EditorialStore store, Workspace workspace, LocalWorkbench workbench,
        string id, string action, ActionInput input, CancellationToken ct)
    {
        if (!Id(id, 32)) return Results.NotFound();
        if (!Text(input.Responsible, 160) || !Text(input.Rationale, 1500))
            return Invalid("Indica responsable declarado y motivo.");
        var state = store.Read();
        if (state.Revision != input.ExpectedRevision) return Conflict("La revisión esperada ya cambió.");
        var item = state.Publications.SingleOrDefault(x => x.Id == id);
        if (item is null) return Results.NotFound();
        var next = (action, item.Status) switch
        {
            ("review", "Draft") => "Reviewed",
            ("publish", "Reviewed") => "Published",
            ("withdraw", "Published" or "Reviewed") => "Withdrawn",
            _ => null
        };
        if (next is null) return Conflict("Transición de estado no permitida.");
        if (action == "publish" && item.ReviewHold == true) return Conflict("El expediente está retenido para revisión.");
        if (action == "review" && input.Approval?.Complete != true)
            return Invalid("Confirma que revisaste cada campo y la audiencia.");
        if (action != "withdraw" && (item.Reviewed.ValidToUtc <= DateTimeOffset.UtcNow
            || VerifiedCitations(workspace, workbench, item, ct) is null || !StillCurrent(workspace, item)))
            return Conflict("La vigencia, el expediente o el original de una cita cambió. Revisa el borrador.");
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var audit = new AuditEvent(item.Revision + 1, next, input.Responsible.Trim(), input.Rationale.Trim(), now);
        var changed = item with
        {
            Revision = audit.Revision, Status = next, Responsible = audit.Responsible, Rationale = audit.Rationale,
            Approval = action == "review" ? input.Approval! : item.Approval, UpdatedUtc = now, Audit = [.. item.Audit, audit]
        };
        return store.Update(input.ExpectedRevision, current =>
        {
            current.Publications[current.Publications.FindIndex(x => x.Id == id)] = changed;
            return changed;
        });
    }

    private static async Task<IResult> ApplyAssessment(HttpContext http, EditorialStore store, Workspace workspace,
        LocalWorkbench workbench, string id, bool hold)
    {
        try { return await ApplyAssessmentCore(http, store, workspace, workbench, id, hold); }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or InvalidOperationException or KeyNotFoundException or NotSupportedException or CryptographicException)
        { return Results.Json(new { error = "No se pudo registrar la evaluación editorial. Conserva el estado y revisa el almacenamiento local." }, statusCode: 503); }
    }

    private static async Task<IResult> ApplyAssessmentCore(HttpContext http, EditorialStore store, Workspace workspace,
        LocalWorkbench workbench, string id, bool hold)
    {
        if (!Id(id, 32)) return Results.NotFound();
        if (!http.Request.HasJsonContentType()) return Results.StatusCode(415);
        var (input, tooLarge) = await ReadAssessmentBody(http.Request, http.RequestAborted);
        if (tooLarge) return Results.StatusCode(413);
        if (input is null || input.ExpectedRevision < 0 || !Text(input.Responsible, 160) || !Text(input.Rationale, 1500))
            return Invalid("El cuerpo debe incluir revisión esperada, responsable declarado y motivo válidos.");

        var before = store.Read();
        if (before.Revision != input.ExpectedRevision) return Conflict("La revisión esperada ya cambió.");
        var item = before.Publications.SingleOrDefault(x => x.Id == id);
        if (item is null) return Results.NotFound();
        if (item.Status == "Withdrawn" || hold && (item.Status != "Published" || item.ReviewHold == true))
            return Conflict("La evaluación o retención no está permitida para este expediente.");
        if ((item.AssessmentHistory?.Count ?? 0) >= MaxAssessmentEventsPerPublication)
            return Results.Json(new { error = "El expediente alcanzó el límite de eventos de evaluación." }, statusCode: 422);

        var evaluation = EvaluateAssessment(workspace, workbench, item, http.RequestAborted);
        http.RequestAborted.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var entry = new AssessmentEvent(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), hold ? "Hold" : "Assess",
            now, item.Revision, item.ResultId, item.ModelSha256, evaluation.Outcome, evaluation.Findings,
            input.Responsible.Trim(), input.Rationale.Trim());
        return store.Update(input.ExpectedRevision, current =>
        {
            var index = current.Publications.FindIndex(x => x.Id == id);
            if (index < 0) return null;
            var existing = current.Publications[index];
            if (existing.Revision != item.Revision || existing.Status == "Withdrawn"
                || hold && (existing.Status != "Published" || existing.ReviewHold == true)
                || (existing.AssessmentHistory?.Count ?? 0) >= MaxAssessmentEventsPerPublication) return null;
            var changed = existing with
            {
                ReviewHold = hold ? true : existing.ReviewHold ?? false,
                AssessmentHistory = [.. (existing.AssessmentHistory ?? []), entry]
            };
            current.Publications[index] = changed;
            return changed;
        }, http.RequestAborted);
    }

    private static async Task<(AssessmentInput? Input, bool TooLarge)> ReadAssessmentBody(HttpRequest request, CancellationToken cancellation)
    {
        if (request.ContentLength is > MaxAssessmentBodyBytes) return (null, true);
        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        while (true)
        {
            var read = await request.Body.ReadAsync(chunk.AsMemory(), cancellation);
            if (read == 0) break;
            if (buffer.Length + read > MaxAssessmentBodyBytes) return (null, true);
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) return (null, false);
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return (null, false);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Name is not ("expectedRevision" or "responsible" or "rationale") || !seen.Add(property.Name))
                    return (null, false);
            if (!seen.SetEquals(new[] { "expectedRevision", "responsible", "rationale" })) return (null, false);
            var input = document.RootElement.Deserialize<AssessmentInput>(HttpJson);
            return (input, false);
        }
        catch (JsonException) { return (null, false); }
    }

    private static AssessmentEvaluation EvaluateAssessment(Workspace workspace, LocalWorkbench workbench, Publication item,
        CancellationToken cancellation)
    {
        var findings = new List<AssessmentFinding>();
        void Add(string code, string? citationId = null)
        {
            if (!findings.Any(finding => finding.Code == code && finding.CitationId == citationId))
                findings.Add(new(code, citationId));
        }

        try
        {
            cancellation.ThrowIfCancellationRequested();
            var proposal = workspace.ShowDocumentProposals(item.ResultId, historical: true);
            var actualModelHash = Wire.Hash(Wire.Encode(proposal.Result.Report));
            if (!proposal.Current) Add("ResultNotCurrent");
            if (actualModelHash != item.ModelSha256) Add("ModelHashMismatch");

            var page = workspace.DocumentKnowledgeCitations(item.ResultId, item.ConceptKey, limit: 200, historical: true);
            if (page.HasMore) Add("SelectionIncomplete");
            if (page.Header.LimitedContext) Add("ContextLimited");
            var card = workspace.DescribeDocumentKnowledge(item.ResultId, item.ConceptKey, historical: true);
            if (card.Discrepancies.Count > 0) Add("ConceptDiscrepancy");
            if (!page.Header.Current || !card.Header.Current) Add("ResultNotCurrent");
            if (page.Header.ResultId != item.ResultId || card.Header.ResultId != item.ResultId
                || page.Header.ModelSha256 != actualModelHash || card.Header.ModelSha256 != actualModelHash)
                Add("SelectionIncomplete");

            var selection = new Selection(page, card.Concept);
            if (!page.HasMore)
            {
                var expected = Pins(selection, item.Reviewed.Text);
                if (expected is null || !expected.SequenceEqual(item.Citations)) Add("CitationPinsMismatch");
            }

            foreach (var citation in item.Citations)
            {
                cancellation.ThrowIfCancellationRequested();
                var selected = page.Items.SingleOrDefault(candidate => candidate.Id == citation.CitationId);
                if (selected is null)
                {
                    Add(page.HasMore ? "SelectionIncomplete" : "CitationPinsMismatch", page.HasMore ? null : citation.CitationId);
                    continue;
                }
                try
                {
                    var (view, bytes) = workbench.Evidence(selected.Quote.CorpusResultId, citation.EvidenceId, cancellation, includeOriginal: true);
                    if (view.Page.HasValue || bytes is null) Add("OriginalUnverifiable", citation.CitationId);
                    else if (!Matches(selected.Quote, view, bytes)) Add("OriginalMismatch", citation.CitationId);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException)
                { Add("OriginalUnverifiable", citation.CitationId); }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException
            or ArgumentException or JsonException)
        { Add("SelectionIncomplete"); }

        var outcome = findings.Any(f => f.Code is "ResultNotCurrent" or "ModelHashMismatch" or "CitationPinsMismatch" or "OriginalMismatch")
            ? "Affected" : findings.Count > 0 ? "Indeterminate" : "Current";
        var boundedFindings = findings.OrderBy(f => f.Code is "ResultNotCurrent" or "ModelHashMismatch" or "CitationPinsMismatch" or "OriginalMismatch" ? 0 : 1)
            .ThenBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.CitationId, StringComparer.Ordinal).Take(6).ToArray();
        return new(outcome, boundedFindings);
    }

    private static async Task<IResult> Apply<T>(HttpContext http, Func<T, IResult> action)
    {
        if (!http.Request.HasJsonContentType()) return Results.StatusCode(415);
        T? input;
        try { input = await http.Request.ReadFromJsonAsync<T>(HttpJson, http.RequestAborted); }
        catch (JsonException) { return Invalid("El cuerpo contiene campos desconocidos o inválidos."); }
        return input is null ? Invalid("Faltan los datos de la operación.") : action(input);
    }

    private static bool CanRead(Publication item, IReadOnlySet<string> audiences)
    {
        var now = DateTimeOffset.UtcNow;
        return item.Status == "Published" && item.ReviewHold != true && item.Approval.Complete && item.Reviewed.Audiences.Any(audiences.Contains)
            && item.Reviewed.ValidFromUtc <= now && now < item.Reviewed.ValidToUtc;
    }

    private static PublicationView ProjectPublication(Publication item)
    {
        var history = item.AssessmentHistory ?? [];
        return new(item.Id, item.Revision, item.Status, item.ResultId, item.ModelSha256, item.ConceptKey, item.Reviewed,
            item.Responsible, item.Rationale, item.Approval, item.Citations, item.CreatedUtc, item.UpdatedUtc, item.Audit,
            item.EvidenceStatus, item.ReviewHold == true, history.LastOrDefault(entry => entry.Action == "Assess"), history);
    }

    private static bool StillCurrent(Workspace workspace, Publication item)
    {
        var selection = CurrentSelection(workspace, item.ResultId, item.ConceptKey);
        return selection is not null && selection.Page.Header.ModelSha256 == item.ModelSha256;
    }

    private static Selection? CurrentSelection(Workspace workspace, string resultId, string key)
    {
        try
        {
            var page = workspace.DocumentKnowledgeCitations(resultId, key, limit: 200);
            if (page.HasMore || page.Header.LimitedContext) return null;
            var card = workspace.DescribeDocumentKnowledge(resultId, key);
            return card.Header.ModelSha256 == page.Header.ModelSha256 && card.Discrepancies.Count == 0
                ? new(page, card.Concept) : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    private static CitationRef[]? Pins(Selection selection, PublishedText text)
    {
        var pins = new List<CitationRef>();
        foreach (var (kind, value) in text.Fields())
        {
            var quotes = selection.Page.Items.Where(x => x.FieldKind == kind).ToArray();
            if (kind != "Definition" && value == Unknown && quotes.Length == 0
                && selection.Concept.Fields.Single(field => field.Kind == kind).State == "Unknown") continue;
            var exact = quotes.FirstOrDefault(x => x.Quote.Text == value);
            if (exact is null) return null;
            var quote = exact.Quote;
            pins.Add(new(exact.Id, quote.EvidenceId, quote.Sha256, quote.StartUtf16, quote.Text.Length));
        }
        return pins.ToArray();
    }

    private static DocumentKnowledgeCitation[]? VerifiedCitations(Workspace workspace, LocalWorkbench workbench,
        Publication item, CancellationToken ct)
    {
        var selection = CurrentSelection(workspace, item.ResultId, item.ConceptKey);
        if (selection is null || selection.Page.Header.ModelSha256 != item.ModelSha256
            || Pins(selection, item.Reviewed.Text) is not { } expected || !expected.SequenceEqual(item.Citations)) return null;
        var citations = expected.Select(pin => selection.Page.Items.Single(citation => citation.Id == pin.CitationId)).ToArray();
        try
        {
            foreach (var group in citations.GroupBy(citation => (citation.Quote.CorpusResultId, citation.Quote.EvidenceId)))
            {
                ct.ThrowIfCancellationRequested();
                var (view, bytes) = workbench.Evidence(group.Key.CorpusResultId, group.Key.EvidenceId, ct, includeOriginal: true);
                if (view.Page.HasValue || bytes is null || group.Any(citation => !Matches(citation.Quote, view, bytes))) return null;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return null; }
        return citations;
    }

    private static bool Matches(DocumentQuote quote, CitationView view, byte[] bytes)
    {
        var range = quote.Location;
        return range.ByteOffset >= view.ByteOffset && range.ByteLength > 0
            && range.ByteOffset <= bytes.LongLength - range.ByteLength
            && range.ByteOffset + range.ByteLength <= view.ByteOffset + view.ByteLength
            && quote.StartUtf16 >= 0 && quote.StartUtf16 <= view.Text.Length - quote.Text.Length
            && view.Text.AsSpan(quote.StartUtf16, quote.Text.Length).SequenceEqual(quote.Text)
            && Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan((int)range.ByteOffset, (int)range.ByteLength))) == quote.Sha256;
    }

    private static string CitationHref(Publication item, string citationId) =>
        FormattableString.Invariant($"/api/editorial/knowledge/{item.Id}/{item.Revision}/citations/{citationId}");
    private static bool Id(string? value, int length) => value is not null && value.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Text(string? value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Length <= limit;
    private static bool ValidText(PublishedText text) => text.Values.All(value => Text(value, 1200)) && text.Definition != Unknown;
    private static bool ValidAudiences(string[]? values, IReadOnlyList<string> allowed) => ValidStoredAudiences(values) && values!.All(allowed.Contains);
    // Lo persistido solo exige forma válida: una audiencia retirada de la política deja de dar lectura, no invalida el almacén.
    private static bool ValidStoredAudiences(string[]? values) => values is { Length: >= 1 and <= 16 }
        && values.Distinct(StringComparer.Ordinal).Count() == values.Length && values.All(DocumentReaderScope.ValidAudience);
    private static bool Utc(string? value, out DateTimeOffset parsed)
    {
        parsed = default;
        return value is { Length: >= 20 and <= 35 } && (value.EndsWith('Z') || value.EndsWith("+00:00", StringComparison.Ordinal))
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) && parsed.Offset == TimeSpan.Zero;
    }
    private static IResult Conflict(string error) => Results.Conflict(new { error });
    private static IResult Invalid(string error) => Results.BadRequest(new { error });

    private sealed record Selection(DocumentKnowledgeCitationPage Page, DocumentConcept Concept);
    private sealed record State(int FormatVersion, long Revision, List<Publication> Publications);

    private sealed record DraftInput(long ExpectedRevision, string ResultId, string ConceptKey, string Definition,
        string Conditions, string Effects, string Exceptions, string Scope, string? Validity, string ValidFromUtc, string ValidToUtc,
        string[] Audiences, string Responsible, string Rationale);
    private sealed record ActionInput(long ExpectedRevision, string Responsible, string Rationale, Approval? Approval);
    private sealed record AssessmentInput(long ExpectedRevision, string Responsible, string Rationale);
    private sealed record AssessmentFinding(string Code, string? CitationId);
    private sealed record AssessmentEvaluation(string Outcome, AssessmentFinding[] Findings);
    private sealed record AssessmentEvent(string Id, string Action, DateTimeOffset ObservedAtUtc, long PublicationRevision,
        string ResultId, string ModelSha256, string Outcome, AssessmentFinding[] Findings, string Responsible, string Rationale);
    private sealed record PublicationView(string Id, long Revision, string Status, string ResultId, string ModelSha256, string ConceptKey,
        EditorialText Reviewed, string Responsible, string Rationale, Approval Approval, CitationRef[] Citations,
        DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, AuditEvent[] Audit,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvidenceStatus,
        bool ReviewHold, AssessmentEvent? LastAssessment, List<AssessmentEvent> AssessmentHistory);
    private sealed record CitationRef(string CitationId, string EvidenceId, string QuoteSha256, int StartUtf16, int LengthUtf16);
    private sealed record PublishedText(string Definition, string Conditions, string Effects, string Exceptions, string Scope, string Validity)
    {
        [JsonIgnore] public IEnumerable<string> Values => Fields().Select(x => x.Value);
        public (string Kind, string Value)[] Fields() =>
        [
            ("Definition", Definition), ("Condition", Conditions), ("Effect", Effects), ("Exception", Exceptions), ("Scope", Scope), ("Validity", Validity)
        ];
    }
    private sealed record EditorialText(PublishedText Text, DateTimeOffset ValidFromUtc, DateTimeOffset ValidToUtc, string[] Audiences)
    {
        public string Definition => Text.Definition;
        public string Conditions => Text.Conditions;
        public string Effects => Text.Effects;
        public string Exceptions => Text.Exceptions;
        public string Scope => Text.Scope;
        public string Validity => Text.Validity;
    }
    private sealed record Approval(bool Definition, bool Conditions, bool Effects, bool Exceptions, bool Scope, bool Validity, bool Audiences)
    {
        [JsonIgnore] public bool Complete => Definition && Conditions && Effects && Exceptions && Scope && Validity && Audiences;
    }
    private sealed record AuditEvent(long Revision, string Status, string Responsible, string Rationale, DateTimeOffset AtUtc);
    private sealed record Publication(string Id, long Revision, string Status, string ResultId, string ModelSha256, string ConceptKey,
        EditorialText Reviewed, string Responsible, string Rationale, Approval Approval, CitationRef[] Citations,
        DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, AuditEvent[] Audit)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? EvidenceStatus { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? ReviewHold { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AssessmentEvent>? AssessmentHistory { get; init; }
    }
    private sealed record ReaderHit(string Id, long Revision, string ConceptKey, PublishedText Text, DateTimeOffset ValidFromUtc,
        DateTimeOffset ValidToUtc, ReaderCitation[] Citations);
    private sealed record Anchor(int StartUtf16, int LengthUtf16, long ByteOffset, long ByteLength);
    private sealed record ReaderCitation(string CitationId, string Field, string Excerpt, string Sha256, Anchor Anchors, string? Href)
    {
        internal static ReaderCitation From(DocumentKnowledgeCitation citation, string? href = null) =>
            new(citation.Id, citation.FieldKind, citation.Quote.Text, citation.Quote.Sha256,
                new(citation.Quote.StartUtf16, citation.Quote.Text.Length, citation.Quote.Location.ByteOffset, citation.Quote.Location.ByteLength), href);
    }

    private sealed class EditorialStore(string directory)
    {
        private const long MaxBytes = 2 * 1024 * 1024;
        private readonly string _file = Path.Combine(Paths.Full(directory), "editorial-publications.json");

        internal State Read()
        {
            Paths.NoLinks(Path.GetDirectoryName(_file)!);
            if (!File.Exists(_file) && !Directory.Exists(_file)) return new(1, 0, []);
            EnsureRegular(_file);
            using var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxBytes) throw new IOException("Estado editorial fuera de límite.");
            State? state;
            byte[] payload;
            try
            {
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                payload = memory.ToArray();
                state = JsonSerializer.Deserialize<State>(payload, HttpJson);
            }
            catch (JsonException ex) { throw new IOException("Estado editorial inválido.", ex); }
            catch (IOException) { throw; }
            if (state is not { FormatVersion: 1 or 2, Publications.Count: <= MaxPublications, Revision: >= 0 }
                || !ValidExtensionFields(payload, state.FormatVersion)
                || state.Publications.Any(x => !ValidStored(x))
                || state.Publications.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != state.Publications.Count
                || state.FormatVersion == 1 && (state.Publications.Any(x => x.ReviewHold is not null || x.AssessmentHistory is not null)
                    || state.Revision != state.Publications.Sum(x => x.Revision))
                || state.FormatVersion == 2 && (!state.Publications.All(ValidV2Publication)
                    || state.Publications.SelectMany(x => x.AssessmentHistory!).Select(entry => entry.Id)
                        .Distinct(StringComparer.Ordinal).Count() != state.Publications.Sum(x => x.AssessmentHistory!.Count)
                    || state.Revision != state.Publications.Sum(x => x.Revision) + state.Publications.Sum(x => (long)x.AssessmentHistory!.Count)))
                throw new IOException("Estado editorial inválido.");
            return state;
        }

        internal IResult Update(long revision, Func<State, Publication?> update, CancellationToken cancellation = default)
        {
            Paths.NoLinks(Path.GetDirectoryName(_file)!);
            var lockFile = _file + ".lock";
            if (File.Exists(lockFile) || Directory.Exists(lockFile)) EnsureRegular(lockFile);
            FileStream held;
            try { held = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            { return Conflict("Hay una operación editorial en curso."); }
            using (held)
            {
                var current = Read();
                if (current.Revision != revision) return Conflict("La revisión esperada ya cambió.");
                var changed = update(current);
                if (changed is null) return Results.Json(new { error = "Se alcanzó el límite de expedientes del ensayo." }, statusCode: 422);
                cancellation.ThrowIfCancellationRequested();
                var publications = current.Publications.Select(item => item with
                {
                    ReviewHold = item.ReviewHold ?? false,
                    AssessmentHistory = item.AssessmentHistory ?? []
                }).ToList();
                var changedId = changed.Id;
                changed = publications.Single(item => item.Id == changedId);
                var next = current with { FormatVersion = 2, Revision = current.Revision + 1, Publications = publications };
                if (next.Publications.Any(x => !ValidStored(x) || !ValidV2Publication(x))
                    || next.Revision != next.Publications.Sum(x => x.Revision) + next.Publications.Sum(x => (long)x.AssessmentHistory!.Count))
                    throw new IOException("La actualización editorial produciría un estado inválido.");
                Save(next, cancellation);
                return Results.Ok(new { expectedRevision = next.Revision, publication = ProjectPublication(changed) });
            }
        }

        private static bool ValidExtensionFields(byte[] payload, int version)
        {
            try
            {
                using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 64 });
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("publications", out var publications)
                    || publications.ValueKind != JsonValueKind.Array) return false;
                foreach (var publication in publications.EnumerateArray())
                {
                    if (publication.ValueKind != JsonValueKind.Object) return false;
                    var holdCount = 0;
                    var historyCount = 0;
                    var holdExact = true;
                    var historyExact = true;
                    foreach (var property in publication.EnumerateObject())
                    {
                        if (string.Equals(property.Name, "reviewHold", StringComparison.OrdinalIgnoreCase))
                        { holdCount++; holdExact &= property.Name == "reviewHold"; }
                        if (string.Equals(property.Name, "assessmentHistory", StringComparison.OrdinalIgnoreCase))
                        { historyCount++; historyExact &= property.Name == "assessmentHistory"; }
                    }
                    if (version == 1 && (holdCount != 0 || historyCount != 0)) return false;
                    if (version == 2 && (holdCount != 1 || historyCount != 1 || !holdExact || !historyExact)) return false;
                }
                return true;
            }
            catch (JsonException) { return false; }
        }

        private static bool ValidV2Publication(Publication item)
        {
            var history = item.AssessmentHistory;
            if (item.ReviewHold is null || history is null || history.Count > MaxAssessmentEventsPerPublication
                || history.Any(entry => entry is null || !Id(entry.Id, 32) || entry.Action is not ("Assess" or "Hold")
                    || entry.ObservedAtUtc == default || entry.ObservedAtUtc.Offset != TimeSpan.Zero
                    || entry.PublicationRevision is < 1 || entry.PublicationRevision > item.Revision
                    || entry.ResultId != item.ResultId || entry.ModelSha256 != item.ModelSha256
                    || entry.Outcome is not ("Current" or "Affected" or "Indeterminate")
                    || entry.Findings is null || entry.Findings.Length > 6
                    || entry.Findings.Any(finding => finding is null || !AssessmentFindingCodes.Contains(finding.Code, StringComparer.Ordinal)
                        || finding.CitationId is not null && !item.Citations.Any(pin => pin.CitationId == finding.CitationId))
                    || !Text(entry.Responsible, 160) || !Text(entry.Rationale, 1500))) return false;
            if (history.Select(entry => entry.Id).Distinct(StringComparer.Ordinal).Count() != history.Count) return false;
            var holds = history.Count(entry => entry.Action == "Hold");
            return holds <= 1 && (holds == 1) == (item.ReviewHold == true)
                && (holds == 0 || item.Status is "Published" or "Withdrawn");
        }

        private void Save(State state, CancellationToken cancellation)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(state, HttpJson);
            if (payload.LongLength > MaxBytes) throw new IOException("Estado editorial fuera de límite.");
            var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    file.Write(payload);
                    file.Flush(flushToDisk: true);
                }
                cancellation.ThrowIfCancellationRequested();
                File.Move(temp, _file, overwrite: true);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                if (File.Exists(temp)) File.Delete(temp);
                throw;
            }
        }

        private static void EnsureRegular(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("El estado editorial debe ser un archivo regular.");
        }

        private static bool ValidStored(Publication? item) => item is not null && Id(item.Id, 32) && Id(item.ResultId, 64)
            && Id(item.ModelSha256, 64) && Text(item.ConceptKey, 80) && item.Revision is >= 1 and <= 4
            && item.Status is "Draft" or "Reviewed" or "Published" or "Withdrawn"
            && item.Approval is not null && (item.Status == "Draft" || item.Approval.Complete)
            && item.Reviewed is { Text: not null } && ValidText(item.Reviewed.Text) && ValidStoredAudiences(item.Reviewed.Audiences)
            && item.Reviewed.ValidFromUtc.Offset == TimeSpan.Zero && item.Reviewed.ValidToUtc.Offset == TimeSpan.Zero
            && item.Reviewed.ValidFromUtc < item.Reviewed.ValidToUtc
            && item.Citations is { Length: >= 1 and <= 6 } && item.Citations.All(x => x is not null && Id(x.CitationId, 64)
                && Id(x.EvidenceId, 64) && Id(x.QuoteSha256, 64) && x.StartUtf16 >= 0 && x.LengthUtf16 > 0)
            && item.Audit is not null && item.Audit.Length == item.Revision
            && item.Audit.Select((x, i) => x is not null && x.Revision == i + 1 && x.AtUtc != default
                && Text(x.Responsible, 160) && Text(x.Rationale, 1500)).All(x => x)
            && item.Audit[0].Status == "Draft" && item.Audit[^1].Status == item.Status
            && item.Audit[^1].Responsible == item.Responsible && item.Audit[^1].Rationale == item.Rationale;
    }
}

internal sealed record EditorialPolicyRecord(string PublicationId, long Revision, string Status, bool ReviewHold, bool ApprovalComplete,
    string ResultId, string ModelSha256, string ConceptKey, Dictionary<string, string> Fields, string[] Audiences,
    DateTimeOffset ValidFromUtc, DateTimeOffset ValidToUtc, string Responsible);

internal sealed record EditorialHosting(bool Editor, bool Reader, IReadOnlyList<string> DeclaredAudiences,
    Func<HttpContext, IReadOnlySet<string>> ReaderAudiences, Func<HttpContext, string> SessionMode, Func<string, string> Label);
