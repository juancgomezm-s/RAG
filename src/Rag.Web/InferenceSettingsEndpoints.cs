using System.Text.Json;
using System.Text.Json.Nodes;
using Rag.Core;

namespace Rag.Web;

internal sealed record InferenceProfileInput(string? Kind, JsonElement Profile, long? ExpectedRevision);
internal sealed record InferenceResetInput(string? Kind, long? ExpectedRevision);

internal sealed record InferenceSettingsChange(long Revision, DateTimeOffset AtUtc, string Kind, string Action, string Provider,
    string Model, string Summary);
internal sealed record InferenceStoredProfile(string Profile, DateTimeOffset AppliedUtc);
internal sealed record InferenceSettingsState(long Revision, InferenceStoredProfile? Embeddings, InferenceStoredProfile? Generation,
    List<InferenceSettingsChange> History);

/// <summary>
/// Mantenimientos → Inferencia. Lets an administrator inspect, test and apply the embeddings and generation
/// providers from the UI. Settings persist in &lt;state&gt;/inference-settings/settings.json (revisions + history) and
/// are re-applied at start-up; the --provider/--generator files stay as the start-up default. Profiles never contain
/// secrets (only environment variable names) and the remote-inference switch stays outside the UI.
/// </summary>
internal static class InferenceSettingsEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private const int MaxProfileBytes = 8192;

    internal static void Map(WebApplication app, string state, LocalWorkbench workbench, DocumentInferenceProviders providers, string[] args)
    {
        var directory = Path.Combine(Paths.Full(state), "inference-settings");
        var file = Path.Combine(directory, "settings.json");
        var gate = new SemaphoreSlim(1, 1);
        var startupEmbeddings = StartupProfile(args, "--provider");
        var startupGeneration = StartupProfile(args, "--generator");
        var warnings = new List<string>();

        InferenceSettingsState Load() => File.Exists(file)
            ? JsonSerializer.Deserialize<InferenceSettingsState>(File.ReadAllBytes(file), Json) ?? new(0, null, null, [])
            : new(0, null, null, []);
        void Save(InferenceSettingsState value)
        {
            Directory.CreateDirectory(directory);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value with { History = value.History.TakeLast(100).ToList() }, Json));
            File.Move(temp, file, overwrite: true);
        }

        // Re-apply stored settings. Embeddings only when they match the published vector space (they were applied
        // with a successful re-index); otherwise the start-up profile stays and the UI shows why.
        var stored = Load();
        if (stored.Generation is { } generation)
        {
            try { workbench.UseGeneration(providers.ReadGeneration(generation.Profile)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException)
            { warnings.Add("No se aplicó la generación guardada: " + ex.Message + " Se usa el perfil de arranque."); }
        }
        if (stored.Embeddings is { } embeddings)
        {
            try { workbench.UseEmbeddingsMatchingPublication(providers.ReadEmbeddings(embeddings.Profile)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException)
            { warnings.Add("No se aplicaron los embeddings guardados: " + ex.Message + " Se usa el perfil de arranque."); }
        }

        app.MapGet("/api/inference", () =>
        {
            var current = Load();
            return Results.Ok(new
            {
                revision = current.Revision,
                remoteAllowed = string.Equals(Environment.GetEnvironmentVariable(DocumentInferenceProviders.AllowRemoteVariable), "true", StringComparison.OrdinalIgnoreCase),
                remoteVariable = DocumentInferenceProviders.AllowRemoteVariable,
                canReindex = workbench.CanReindexLibrary,
                libraryId = workbench.LibraryId,
                publishedSpace = workbench.PublishedSpace,
                warnings,
                embeddings = new
                {
                    status = workbench.EmbeddingsConfiguration?.Status,
                    space = workbench.EmbeddingsConfiguration?.Space,
                    source = current.Embeddings is not null ? "interfaz" : startupEmbeddings is not null ? "arranque" : "sin configurar",
                    profile = Parse(current.Embeddings?.Profile ?? startupEmbeddings),
                    startupProfile = Parse(startupEmbeddings),
                    appliedUtc = current.Embeddings?.AppliedUtc
                },
                generation = new
                {
                    status = workbench.GenerationConfiguration?.Status,
                    source = current.Generation is not null ? "interfaz" : startupGeneration is not null ? "arranque" : "sin configurar",
                    profile = Parse(current.Generation?.Profile ?? startupGeneration),
                    startupProfile = Parse(startupGeneration),
                    appliedUtc = current.Generation?.AppliedUtc
                },
                history = current.History.AsEnumerable().Reverse().Take(30)
            });
        });

        app.MapPost("/api/inference/test", async (InferenceProfileInput input, CancellationToken cancellation) =>
        {
            try
            {
                var (kind, profile) = Validate(input);
                var result = kind == "embeddings"
                    ? await providers.ProbeEmbeddingsAsync(profile, cancellation)
                    : await providers.ProbeGenerationAsync(profile, cancellation);
                var published = workbench.PublishedSpace;
                var reindex = kind == "embeddings" && result.Space is not null && published is not null && result.Space != published;
                return Results.Ok(new { result, requiresReindex = reindex });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException)
            { return Results.BadRequest(new { error = ex.Message }); }
        }).AddEndpointFilter(RequireSameOrigin);

        app.MapPost("/api/inference/apply", async (InferenceProfileInput input, CancellationToken cancellation) =>
        {
            await gate.WaitAsync(cancellation);
            try
            {
                var (kind, profile) = Validate(input);
                var current = Load();
                Wire.Require(input.ExpectedRevision == current.Revision, "La configuración cambió desde que la abriste. Actualiza e inténtalo de nuevo.");
                return Results.Ok(await ApplyAsync(kind, profile, "Aplicado desde la interfaz", current, cancellation));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException or IOException)
            {
                return ex.Message.Contains("cambió desde", StringComparison.Ordinal)
                    ? Results.Conflict(new { error = ex.Message }) : Results.BadRequest(new { error = ex.Message });
            }
            finally { gate.Release(); }
        }).AddEndpointFilter(RequireSameOrigin);

        app.MapPost("/api/inference/reset", async (InferenceResetInput input, CancellationToken cancellation) =>
        {
            await gate.WaitAsync(cancellation);
            try
            {
                Wire.Require(input.Kind is "embeddings" or "generation", "Indica embeddings o generation.");
                var current = Load();
                Wire.Require(input.ExpectedRevision == current.Revision, "La configuración cambió desde que la abriste. Actualiza e inténtalo de nuevo.");
                var startup = input.Kind == "embeddings" ? startupEmbeddings : startupGeneration;
                Wire.Require(startup is not null, "La Web se inició sin perfil para este tipo; no hay perfil de arranque al que volver.");
                return Results.Ok(await ApplyAsync(input.Kind!, startup!, "Vuelta al perfil de arranque", current, cancellation, clear: true));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException or IOException)
            {
                return ex.Message.Contains("cambió desde", StringComparison.Ordinal)
                    ? Results.Conflict(new { error = ex.Message }) : Results.BadRequest(new { error = ex.Message });
            }
            finally { gate.Release(); }
        }).AddEndpointFilter(RequireSameOrigin);

        async Task<object> ApplyAsync(string kind, string profile, string action, InferenceSettingsState current,
            CancellationToken cancellation, bool clear = false)
        {
            DocumentInferenceStatus status;
            object? reindex = null;
            if (kind == "generation")
            {
                var configuration = providers.ReadGeneration(profile);
                var probe = await providers.ProbeGenerationAsync(profile, cancellation);
                Wire.Require(probe.Ok, "La prueba del perfil falló; no se aplicó: " + probe.Summary);
                workbench.UseGeneration(configuration);
                status = configuration.Status;
            }
            else
            {
                var configuration = providers.ReadEmbeddings(profile);
                var probe = await providers.ProbeEmbeddingsAsync(profile, cancellation);
                Wire.Require(probe.Ok, "La prueba del perfil falló; no se aplicó: " + probe.Summary);
                var report = await workbench.ReindexWithAsync(configuration, cancellation);
                reindex = report is null ? null : new { outcome = report.Outcome, report.Library.PublishedId, report.Library.PublishedDocuments };
                status = configuration.Status;
            }
            var now = DateTimeOffset.UtcNow;
            var storedProfile = clear ? null : new InferenceStoredProfile(profile, now);
            var next = current with
            {
                Revision = current.Revision + 1,
                Embeddings = kind == "embeddings" ? storedProfile : current.Embeddings,
                Generation = kind == "generation" ? storedProfile : current.Generation,
                History = [.. current.History, new(current.Revision + 1, now, kind, action, status.Provider, status.Model,
                    (status.Backend is null ? "" : status.Backend + (status.Device is null ? "" : " · " + status.Device) + ". ")
                    + (kind == "embeddings" ? reindex is null ? "Sin biblioteca publicada que reindexar." : "Biblioteca reindexada." : "Generación cambiada en caliente."))]
            };
            Save(next);
            return new { revision = next.Revision, kind, status, reindex };
        }
    }

    private static (string Kind, string Profile) Validate(InferenceProfileInput input)
    {
        Wire.Require(input.Kind is "embeddings" or "generation", "Indica embeddings o generation.");
        Wire.Require(input.Profile.ValueKind == JsonValueKind.Object, "El perfil debe ser un objeto JSON.");
        var profile = input.Profile.GetRawText();
        Wire.Require(System.Text.Encoding.UTF8.GetByteCount(profile) <= MaxProfileBytes, "El perfil supera 8 KiB.");
        Wire.Require(!LooksLikeSecret(input.Profile), "El perfil parece contener una clave o contraseña. Usa apiKeyVariable con el NOMBRE de una variable de entorno.");
        return (input.Kind!, profile);
    }

    private static bool LooksLikeSecret(JsonElement profile)
    {
        foreach (var property in profile.EnumerateObject())
        {
            var name = property.Name.ToLowerInvariant();
            if (name is "apikey" or "api_key" or "token" or "password" or "secret" or "authorization" or "key") return true;
            if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { } text
                && System.Text.RegularExpressions.Regex.IsMatch(text, @"^(sk-|sk_|ghp_|xox[bp]-|Bearer\s)|^eyJ[A-Za-z0-9_-]{10,}\."))
                return true;
        }
        return false;
    }

    private static string? StartupProfile(string[] args, string option)
    {
        for (var i = 0; i + 1 < args.Length; i += 2)
            if (args[i] == option)
            {
                var info = new FileInfo(args[i + 1]);
                return info.Exists && info.Length <= MaxProfileBytes ? File.ReadAllText(info.FullName) : null;
            }
        return null;
    }

    private static JsonNode? Parse(string? json)
    {
        if (json is null) return null;
        try { return JsonNode.Parse(json); }
        catch (JsonException) { return null; }
    }

    private static async ValueTask<object?> RequireSameOrigin(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        return request.Headers.Origin.ToString() == "http://" + request.Host.Value ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }
}
