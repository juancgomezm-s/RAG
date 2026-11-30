using Rag.Core;

namespace Rag.Web;

internal sealed record ConnectorStateInput(bool? Enabled, long? ExpectedRevision);
internal sealed record ConnectorSyncInput(bool? Full);
internal sealed record ConnectorDocumentInput(string? ExternalId, bool? Allowed, bool? Retired);
internal sealed record ConnectorSearchInput(string? Query);

/// <summary>
/// Administration API for external connectors (Mantenimientos → Conectores). It never accepts or returns secret
/// values: configurations carry environment variable names and views only report whether they are defined.
/// With --connector-fixture true the service runs against fictional in-memory origins and refuses real hosts.
/// </summary>
internal static class ConnectorEndpoints
{
    internal static void Map(WebApplication app, string state, LocalWorkbench workbench, string[] args)
    {
        var fixture = FixtureRequested(args);
        var origin = fixture ? new ExternalConnectorFixtureOrigin() : null;
        var host = new ExternalConnectorHost(fixture,
            name => fixture
                ? name == ExternalConnectorFixtureOrigin.EmailVariable ? ExternalConnectorFixtureOrigin.FixtureEmail
                    : name == ExternalConnectorFixtureOrigin.TokenVariable ? ExternalConnectorFixtureOrigin.FixtureToken : null
                : Environment.GetEnvironmentVariable(name),
            origin is null ? null : _ => origin,
            workbench.ConnectorEmbeddingsAvailable ? workbench.CreateConnectorEmbeddings : null,
            origin is null ? null : (_, _) => Task.CompletedTask);
        var service = new ExternalConnectorService(state, host);

        app.MapGet("/api/connectors", () => Results.Ok(new
        {
            fixtureMode = service.FixtureMode,
            publicationAvailable = service.PublicationAvailable,
            libraryDocumentLimit = ExternalConnectorService.LibraryDocumentLimit,
            fixture = origin is null ? null : new
            {
                step = origin.Step, emailVariable = ExternalConnectorFixtureOrigin.EmailVariable,
                tokenVariable = ExternalConnectorFixtureOrigin.TokenVariable,
                confluenceSite = "https://" + ExternalConnectorFixtureOrigin.ConfluenceHost,
                sitemapUrl = "https://" + ExternalConnectorFixtureOrigin.WebHost + "/sitemap.xml"
            },
            sources = service.List()
        }));
        app.MapPost("/api/connectors", (ExternalConnectorInput input) => Guard(() => service.Create(input))).AddEndpointFilter(RequireSameOrigin);
        app.MapGet("/api/connectors/{id}", (string id) => Guard(() => service.Get(id)));
        app.MapPut("/api/connectors/{id}", (string id, ExternalConnectorInput input) => Guard(() => service.Update(id, input))).AddEndpointFilter(RequireSameOrigin);
        app.MapPost("/api/connectors/{id}/state", (string id, ConnectorStateInput input) => Guard(() =>
        {
            Wire.Require(input.Enabled is not null && input.ExpectedRevision is not null, "Indica el estado y la revisión.");
            return service.SetEnabled(id, input.Enabled!.Value, input.ExpectedRevision!.Value);
        })).AddEndpointFilter(RequireSameOrigin);
        app.MapPost("/api/connectors/{id}/test", (string id) => Guard(() => service.StartTest(id))).AddEndpointFilter(RequireSameOrigin);
        app.MapPost("/api/connectors/{id}/discover", (string id) => Guard(() => service.StartDiscover(id))).AddEndpointFilter(RequireSameOrigin);
        app.MapPost("/api/connectors/{id}/sync", (string id, ConnectorSyncInput input) => Guard(() => service.StartSync(id, input.Full == true))).AddEndpointFilter(RequireSameOrigin);
        app.MapGet("/api/connectors/{id}/runs", (string id) => Guard(() => service.Runs(id)));
        app.MapGet("/api/connector-runs/{runId}", (string runId) => Guard(() => service.GetRun(runId)));
        app.MapPost("/api/connector-runs/{runId}/cancel", (string runId) =>
            service.Cancel(runId) ? Results.Ok(new { cancelling = true }) : Results.Conflict(new { error = "La ejecución ya terminó o no está activa en este proceso." })).AddEndpointFilter(RequireSameOrigin);
        app.MapGet("/api/connectors/{id}/documents", (string id) => Guard(() => service.Documents(id)));
        app.MapPost("/api/connectors/{id}/documents/access", (string id, ConnectorDocumentInput input) => Guard(() =>
        {
            Wire.Require(input.ExternalId is { Length: > 0 } && input.Allowed is not null, "Indica el documento y el acceso.");
            return service.SetDocumentAccess(id, input.ExternalId!, input.Allowed!.Value);
        })).AddEndpointFilter(RequireSameOrigin);
        app.MapPost("/api/connectors/{id}/documents/retire", (string id, ConnectorDocumentInput input) => Guard(() =>
        {
            Wire.Require(input.ExternalId is { Length: > 0 } && input.Retired is not null, "Indica el documento y la acción.");
            return service.SetRetired(id, input.ExternalId!, input.Retired!.Value);
        })).AddEndpointFilter(RequireSameOrigin);
        app.MapPost("/api/connectors/{id}/search", async (string id, ConnectorSearchInput input, CancellationToken cancellation) =>
        {
            try
            {
                var result = await service.SearchAsync(id, input.Query ?? "", cancellation);
                var context = result.Context;
                var documents = service.Documents(id).ToDictionary(d => d.Item.FileName, StringComparer.Ordinal);
                return Results.Ok(new
                {
                    citations = (context?.Citations ?? []).Select(c =>
                    {
                        var file = Path.GetFileName(c.Evidence.UnitPath);
                        documents.TryGetValue(file, out var document);
                        return new { evidenceId = c.Evidence.Id, text = c.Fragment.Segment.Text, unitPath = c.Evidence.UnitPath,
                            title = document?.Item.Title, originUrl = document?.Item.OriginUrl };
                    }).ToList()
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or IOException)
            {
                return Problem(ex);
            }
        }).AddEndpointFilter(RequireSameOrigin);
        if (origin is not null)
            app.MapPost("/api/connectors/fixture/advance", () => Results.Ok(new { message = origin.Advance(), step = origin.Step })).AddEndpointFilter(RequireSameOrigin);
    }

    /// <summary>Same rule as the other mutating endpoints: the browser must send this exact local Origin.</summary>
    private static async ValueTask<object?> RequireSameOrigin(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        return request.Headers.Origin.ToString() == "http://" + request.Host.Value ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    private static bool FixtureRequested(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i += 2)
            if (args[i] == "--connector-fixture")
            {
                Wire.Require(args[i + 1] is "true" or "false", "--connector-fixture admite true o false.");
                return args[i + 1] == "true";
            }
        return false;
    }

    private static IResult Guard<T>(Func<T> action)
    {
        try { return Results.Ok(action()); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or ArgumentException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Problem(ex);
        }
    }

    private static IResult Problem(Exception ex) => ex switch
    {
        KeyNotFoundException => Results.NotFound(new { error = ex.Message }),
        InvalidOperationException when ex.Message.Contains("en curso", StringComparison.Ordinal)
            || ex.Message.Contains("cambió desde", StringComparison.Ordinal) => Results.Conflict(new { error = ex.Message }),
        _ => Results.BadRequest(new { error = ex.Message })
    };
}
