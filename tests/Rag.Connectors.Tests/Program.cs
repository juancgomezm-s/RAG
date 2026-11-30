using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rag.Core;

namespace Rag.Connectors.Tests;

public static class Program
{
    private static int _checks;
    private static string _work = "";
    private static string _root = "";

    internal static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        _root = Path.GetFullPath(args.ElementAtOrDefault(0) ?? throw new ArgumentException("Indica la raíz del proyecto RAG."));
        _work = Path.Combine(Path.GetFullPath(args.ElementAtOrDefault(1) ?? Path.GetTempPath()), "rag-connectors-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
        Directory.CreateDirectory(_work);
        var only = args.ElementAtOrDefault(2);
        (string Name, Action Run)[] cases =
        [
            ("Núcleo: ciclo Confluence + sitio web, idempotencia, cambios, eliminaciones y administración", CoreLifecycle),
            ("Núcleo: reintentos, cancelación, presupuesto, publicación pendiente, pausa, solapes y reinicio", CoreFailures),
            ("Seguridad: secretos, separación ensayo/real, hosts y nombres de archivo", CoreSecurity),
            ("Web: API de Mantenimientos → Conectores, interfaz servida y consulta federada", WebEndToEnd)
        ];
        var passed = 0;
        var report = new List<object>();
        foreach (var (name, run) in cases)
        {
            if (only is not null && !name.StartsWith(only, StringComparison.OrdinalIgnoreCase)) continue;
            var before = _checks;
            var watch = Stopwatch.StartNew();
            try { run(); passed++; Console.WriteLine($"OK {name} ({_checks - before} comprobaciones, {watch.ElapsedMilliseconds} ms)"); report.Add(new { name, ok = true, checks = _checks - before }); }
            catch (Exception ex) { Console.WriteLine($"FALLO {name}: {ex.Message}"); report.Add(new { name, ok = false, checks = _checks - before, error = ex.ToString() }); }
        }
        var total = only is null ? cases.Length : cases.Count(c => c.Name.StartsWith(only, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Casos: {passed}/{total}; comprobaciones: {_checks}; trabajo: {_work}");
        File.WriteAllText(Path.Combine(_work, "resultado.json"), JsonSerializer.Serialize(new { passed, total, checks = _checks, cases = report }, new JsonSerializerOptions { WriteIndented = true }));
        return passed == total ? 0 : 1;
    }

    // ---------- core helpers ----------

    private static string FixtureVariable(string name) => name switch
    {
        ExternalConnectorFixtureOrigin.EmailVariable => ExternalConnectorFixtureOrigin.FixtureEmail,
        ExternalConnectorFixtureOrigin.TokenVariable => ExternalConnectorFixtureOrigin.FixtureToken,
        _ => null!
    };

    private static ExternalConnectorService Service(string state, ExternalConnectorFixtureOrigin origin, bool embeddings = true,
        Func<TimeSpan, CancellationToken, Task>? delay = null, FakeEmbeddings? fake = null)
    {
        Directory.CreateDirectory(state);
        if (!File.Exists(Path.Combine(state, "workspace.json"))) new Workspace(state).Initialize();
        var profile = new DocumentEmbeddingProfile("http://127.0.0.1:11434/", FakeEmbeddings.Model, FakeEmbeddings.Digest, FakeEmbeddings.Dimensions);
        return new ExternalConnectorService(state, new ExternalConnectorHost(true, FixtureVariable, _ => origin,
            embeddings ? () => new OllamaDocumentEmbeddings(profile, fake ?? new FakeEmbeddings()) : null,
            delay ?? ((_, _) => Task.CompletedTask)));
    }

    private static ExternalConnectorInput Confluence(string id = "confluence-ing", int max = 8) => new(id, "Ingeniería (Confluence)",
        ExternalConnectorKind.ConfluenceCloud, new("https://" + ExternalConnectorFixtureOrigin.ConfluenceHost, "ING", MaxDocuments: max, PageSize: 2),
        new(ExternalConnectorFixtureOrigin.EmailVariable, ExternalConnectorFixtureOrigin.TokenVariable));

    private static ExternalConnectorInput Website(string id = "docs-web", List<string>? prefixes = null, int delay = 0) => new(id, "Documentación web",
        ExternalConnectorKind.Sitemap, new(SitemapUrl: "https://" + ExternalConnectorFixtureOrigin.WebHost + "/sitemap.xml", PathPrefixes: prefixes,
            MinDelayMilliseconds: delay));

    private static ExternalConnectorRun Run(ExternalConnectorService service, ExternalConnectorRun started)
    {
        Check(service.WaitAsync(started.Id).Wait(TimeSpan.FromSeconds(60)), "La ejecución no terminó a tiempo.");
        return service.GetRun(started.Id);
    }

    private static ExternalConnectorRun Sync(ExternalConnectorService service, string id, bool full = false) => Run(service, service.StartSync(id, full));

    private static Dictionary<string, ExternalConnectorDocumentView> Docs(ExternalConnectorService service, string id) =>
        service.Documents(id).ToDictionary(d => d.Item.ExternalId.Split(':').Last().Split('/').Last(), StringComparer.Ordinal);

    private static List<string> Search(ExternalConnectorService service, string id, string query) =>
        service.SearchAsync(id, query, default).GetAwaiter().GetResult().Context?.Citations.Select(c => c.Fragment.Segment.Text).ToList() ?? [];

    // ---------- cases ----------

    private static void CoreLifecycle()
    {
        var state = Path.Combine(_work, "nucleo", "estado");
        var origin = new ExternalConnectorFixtureOrigin();
        var service = Service(state, origin);
        var confluence = service.Create(Confluence());
        var web = service.Create(Website());
        Check(confluence.Source.LibraryId == "conector-confluence-ing" && confluence.CredentialsAvailable && confluence.Source.Revision == 1
            && confluence.Source.DeletionPolicy == ExternalConnectorDeletionPolicy.Keep, "Alta de Confluence inesperada.");
        Check(web.Source.Settings.SiteUrl is null && web.Source.Credentials.TokenVariable is null, "El sitio web conservó campos ajenos.");

        foreach (var id in new[] { "confluence-ing", "docs-web" })
        {
            var test = Run(service, service.StartTest(id));
            Check(test.Status == ExternalRunStatus.Succeeded && test.Checks!.Count >= 4 && test.Checks.All(c => c.Passed),
                $"La prueba de {id} falló: {Wire.Encode(test.Checks)}");
        }
        var spaces = Run(service, service.StartDiscover("confluence-ing"));
        Check(spaces.Containers!.Select(c => c.Id).SequenceEqual(["ING", "SOP"]), "El descubrimiento de espacios no listó ING y SOP.");
        var sections = Run(service, service.StartDiscover("docs-web"));
        Check(sections.Containers!.Any(c => c.Id == "/docs/") && sections.Containers!.Any(c => c.Id == "/blog/"), "El descubrimiento web no agrupó secciones.");

        var c1 = Sync(service, "confluence-ing");
        Check(c1.Status == ExternalRunStatus.Succeeded && c1.Counters is { Added: 3, Excluded: 2, Errors: 0 } && c1.PublicationAfter is not null,
            "Primera sincronización de Confluence: " + Wire.Encode(c1.Counters) + " " + c1.Error);
        var docs = Docs(service, "confluence-ing");
        Check(docs["1001"].Item.State == ExternalItemState.Active && docs["1001"].Published == true && docs["1001"].Allowed == true
            && docs["1001"].Item.OriginUrl!.StartsWith("https://fixture-sitio.atlassian.net/wiki/spaces/ING/pages/1001", StringComparison.Ordinal),
            "La página 1001 no quedó publicada con su vínculo al origen.");
        Check(docs["1003"].Item.State == ExternalItemState.Excluded && docs["1004"].Item.State == ExternalItemState.Excluded
            && docs["1004"].Item.Reason!.Contains("1003", StringComparison.Ordinal) && docs["1003"].Published == false,
            "Las páginas restringidas (propia y heredada) no quedaron excluidas.");
        var mirror = service.MirrorRoot("confluence-ing");
        Check(Directory.GetFiles(mirror, "*.md").Length == 3 && Directory.GetFiles(mirror).All(f => !File.ReadAllText(f).Contains("SALARIOS", StringComparison.Ordinal)
            && !File.ReadAllText(f).Contains("DETALLE-HEREDADO", StringComparison.Ordinal)), "La copia contiene contenido restringido o le faltan páginas.");
        Check(Search(service, "confluence-ing", "footnote_to_context modos citas").Any(t => t.Contains("footnote_to_context", StringComparison.Ordinal)),
            "La búsqueda no encontró la página publicada de Confluence.");
        Check(File.ReadAllText(Path.Combine(mirror, "confluence-ing-1001.md")).Contains("> Origen: [Confluence · ING · Guía de citas](https://fixture-sitio.atlassian.net/wiki/spaces/ING/pages/1001", StringComparison.Ordinal),
            "La copia no conserva el vínculo al origen.");

        var w1 = Sync(service, "docs-web");
        Check(w1.Status == ExternalRunStatus.Succeeded && w1.Counters is { Added: 4, Excluded: 2, Errors: 0 }, "Primera sincronización web: " + Wire.Encode(w1.Counters) + " " + w1.Error);
        var webDocs = Docs(service, "docs-web");
        Check(webDocs["interno"].Item.Reason!.Contains("robots.txt", StringComparison.Ordinal) && webDocs["borrador"].Item.Reason!.Contains("noindex", StringComparison.Ordinal),
            "robots.txt o noindex no excluyeron sus páginas.");
        Check(origin.Requests.All(r => !r.Contains("otro-sitio", StringComparison.Ordinal)), "Se pidió una URL de otro host listada en el sitemap.");
        var install = File.ReadAllText(Path.Combine(service.MirrorRoot("docs-web"), webDocs["guia-instalacion"].Item.FileName));
        Check(install.StartsWith("# Guía de instalación · Docs ficticias", StringComparison.Ordinal) && install.Contains("- Requiere .NET 10.", StringComparison.Ordinal)
            && !install.Contains("Cabecera del sitio", StringComparison.Ordinal) && !install.Contains("var x", StringComparison.Ordinal)
            && !install.Contains("Pie del sitio", StringComparison.Ordinal), "La conversión HTML no limpió navegación, scripts o pies: " + install);

        // Idempotency: nothing changed at the origin.
        var pagesBefore = origin.Requests.Count(r => (r.Contains("/docs/", StringComparison.Ordinal) || r.Contains("/blog/", StringComparison.Ordinal)) && !r.EndsWith("/borrador", StringComparison.Ordinal));
        var stamps = Directory.GetFiles(mirror).ToDictionary(f => f, File.GetLastWriteTimeUtc);
        var c2 = Sync(service, "confluence-ing");
        var w2 = Sync(service, "docs-web");
        Check(c2.Status == ExternalRunStatus.Succeeded && c2.Counters is { Added: 0, Updated: 0, Unchanged: 3 } && c2.PublicationAfter == c1.PublicationAfter,
            "La segunda sincronización de Confluence no fue idempotente: " + Wire.Encode(c2.Counters));
        Check(w2.Counters is { Added: 0, Updated: 0, Unchanged: 4 } && w2.PublicationAfter == w1.PublicationAfter, "La segunda sincronización web no fue idempotente.");
        Check(origin.Requests.Count(r => (r.Contains("/docs/", StringComparison.Ordinal) || r.Contains("/blog/", StringComparison.Ordinal)) && !r.EndsWith("/borrador", StringComparison.Ordinal)) == pagesBefore,
            "La sincronización incremental volvió a descargar páginas con lastmod sin cambios: " + string.Join(" | ", origin.Requests.Skip(Math.Max(0, origin.Requests.Count - 14))));
        Check(stamps.All(s => File.GetLastWriteTimeUtc(s.Key) == s.Value), "Una sincronización sin cambios reescribió la copia.");
        Check(!origin.Requests.Skip(origin.Requests.Count - 12).Any(r => r.Contains("/wiki/api/v2/pages/", StringComparison.Ordinal)),
            "La sincronización incremental de Confluence descargó cuerpos sin cambio de versión.");
        var full = Sync(service, "confluence-ing", full: true);
        Check(full.Counters is { Unchanged: 3, Updated: 0 } && full.PublicationAfter == c1.PublicationAfter, "La sincronización completa cambió una copia idéntica.");

        // Origin step 1: content edits.
        origin.Advance();
        var c3 = Sync(service, "confluence-ing");
        var w3 = Sync(service, "docs-web");
        Check(c3.Counters is { Updated: 1, Unchanged: 2 } && c3.PublicationAfter != c1.PublicationAfter, "La edición en Confluence no se reflejó: " + Wire.Encode(c3.Counters));
        Check(w3.Counters is { Updated: 1, Unchanged: 3 }, "La edición web no se reflejó: " + Wire.Encode(w3.Counters));
        Check(Docs(service, "confluence-ing")["1001"].Item.Version == "v2", "La versión de 1001 no avanzó.");
        Check(Search(service, "confluence-ing", "huellas SHA-256 citations default").Any(t => t.Contains("huellas SHA-256", StringComparison.Ordinal))
            && !Search(service, "confluence-ing", "footnote_to_context").Any(t => t.Contains("footnote_to_context", StringComparison.Ordinal)),
            "La publicación conserva el texto anterior de 1001 o no contiene el nuevo.");
        Check(Search(service, "docs-web", "puntuación relevancia retrieval").Any(t => t.Contains("puntuación de relevancia", StringComparison.Ordinal)),
            "La publicación web no contiene la edición.");

        // Origin step 2: deletions and permission changes.
        origin.Advance();
        var c4 = Sync(service, "confluence-ing");
        docs = Docs(service, "confluence-ing");
        Check(c4.Status == ExternalRunStatus.Succeeded && docs["1005"].Item.State == ExternalItemState.DeletedAtOrigin && docs["1005"].Published == true,
            "Con la política Conservar, la página eliminada debía seguir publicada y marcada.");
        Check(docs["1002"].Item.State == ExternalItemState.Excluded && docs["1002"].Published == false
            && !File.Exists(Path.Combine(mirror, "confluence-ing-1002.md")), "La página que pasó a restringida no se retiró de la publicación.");
        var w4 = Sync(service, "docs-web");
        webDocs = Docs(service, "docs-web");
        Check(w4.Counters.DeletedAtOrigin == 1 && webDocs["preguntas-frecuentes"].Item.State == ExternalItemState.DeletedAtOrigin
            && webDocs["preguntas-frecuentes"].Published == true, "La página quitada del sitemap no se conservó marcada.");
        var edited = service.Update("docs-web", new(DeletionPolicy: ExternalConnectorDeletionPolicy.Retire, ExpectedRevision: 1));
        Check(edited.Source.Revision == 2 && edited.Source.History.Last().Summary.Contains("política", StringComparison.Ordinal), "La edición no quedó en el historial.");
        Throws(() => service.Update("docs-web", new(Title: "Otro", ExpectedRevision: 1)), "cambió desde", "Edición con revisión obsoleta");
        var w5 = Sync(service, "docs-web");
        webDocs = Docs(service, "docs-web");
        Check(w5.Counters.Retired == 1 && webDocs["preguntas-frecuentes"].Item.State == ExternalItemState.Retired && webDocs["preguntas-frecuentes"].Published == false,
            "La política Retirar no retiró la copia: " + Wire.Encode(w5.Counters));

        // Administration: manual retire / reincorporate and access control.
        var r1 = Run(service, service.SetRetired("confluence-ing", "confluence:fixture-sitio.atlassian.net:ING:page:1005", true));
        docs = Docs(service, "confluence-ing");
        Check(r1.Status == ExternalRunStatus.Succeeded && docs["1005"].Item.State == ExternalItemState.Retired && docs["1005"].Published == false,
            "El retiro manual no sacó la copia de la publicación.");
        Run(service, service.SetRetired("confluence-ing", "confluence:fixture-sitio.atlassian.net:ING:page:1001", true));
        Check(Docs(service, "confluence-ing")["1001"].Published == false, "El retiro manual de 1001 no se aplicó.");
        var back = Run(service, service.SetRetired("confluence-ing", "confluence:fixture-sitio.atlassian.net:ING:page:1001", false));
        Check(back.Status == ExternalRunStatus.Succeeded && Docs(service, "confluence-ing")["1001"].Item.State == ExternalItemState.Active
            && Docs(service, "confluence-ing")["1001"].Published == true, "La reincorporación no volvió a publicar 1001.");
        var hidden = service.SetDocumentAccess("confluence-ing", "confluence:fixture-sitio.atlassian.net:ING:page:1001", false);
        Check(hidden.Allowed == false && !Search(service, "confluence-ing", "huellas SHA-256").Any(t => t.Contains("huellas", StringComparison.Ordinal)),
            "Ocultar el documento no lo retiró de las búsquedas.");
        var shown = service.SetDocumentAccess("confluence-ing", "confluence:fixture-sitio.atlassian.net:ING:page:1001", true);
        Check(shown.Allowed == true && Search(service, "confluence-ing", "huellas SHA-256").Any(t => t.Contains("huellas", StringComparison.Ordinal)),
            "Mostrar el documento no lo devolvió a las búsquedas.");
        Check(service.Runs("confluence-ing").Count >= 8 && service.Runs("confluence-ing").All(r => r.FinishedUtc is not null), "El historial de ejecuciones está incompleto.");
    }

    private static void CoreFailures()
    {
        var root = Path.Combine(_work, "fallos");
        var origin = new ExternalConnectorFixtureOrigin();
        var state = Path.Combine(root, "estado");
        var service = Service(state, origin);
        service.Create(Confluence());
        service.Create(Website());

        origin.FailNextWith429(2);
        var retried = Sync(service, "confluence-ing");
        Check(retried.Status == ExternalRunStatus.Succeeded && retried.Counters.Added == 3, "Los reintentos ante 429 no permitieron completar: " + retried.Error);
        origin.FailNextWith429(2);
        Check(Sync(service, "docs-web").Status == ExternalRunStatus.Succeeded, "El conector web no reintentó ante 429.");
        origin.FailNextWith429(50);
        var limited = Run(service, service.StartTest("confluence-ing"));
        Check(limited.Status == ExternalRunStatus.Failed && limited.Checks!.Any(c => !c.Passed && c.Detail.Contains("429", StringComparison.Ordinal)),
            "Un 429 persistente no se informó: " + Wire.Encode(limited.Checks));
        origin.FailNextWith429(0);

        // Budget: more readable items than allowed → fail before touching the mirror.
        service.Create(Confluence("confluence-corta", max: 2));
        var budget = Sync(service, "confluence-corta");
        Check(budget.Status == ExternalRunStatus.Failed && budget.Error!.Contains("admite 2", StringComparison.Ordinal)
            && !Directory.EnumerateFiles(service.MirrorRoot("confluence-corta")).Any() && service.Get("confluence-corta").Library is null,
            "El exceso de documentos no detuvo la sincronización sin cambios: " + budget.Error);

        // Pause and overlap.
        var paused = service.SetEnabled("confluence-corta", false, 1);
        Throws(() => service.StartSync("confluence-corta", false), "pausada", "Sincronizar una fuente pausada");
        Check(Run(service, service.StartTest("confluence-corta")).Status == ExternalRunStatus.Succeeded, "La prueba de una fuente pausada debía seguir disponible.");
        service.SetEnabled("confluence-corta", true, paused.Source.Revision);

        // Cancellation while reading (blocked on the polite delay).
        var gate = new TaskCompletionSource();
        var slowOrigin = new ExternalConnectorFixtureOrigin();
        var slowState = Path.Combine(root, "lento");
        var slow = Service(slowState, slowOrigin, delay: async (_, token) => { gate.TrySetResult(); await Task.Delay(Timeout.Infinite, token); });
        slow.Create(Website("web-lenta", delay: 1000));
        var running = slow.StartSync("web-lenta", false);
        Check(gate.Task.Wait(TimeSpan.FromSeconds(20)), "La ejecución lenta no llegó a la espera.");
        Throws(() => slow.StartSync("web-lenta", false), "en curso", "Dos sincronizaciones solapadas");
        Throws(() => slow.Update("web-lenta", new(Title: "X", ExpectedRevision: 1)), "en curso", "Editar durante una ejecución");
        // A second service on the same state simulates a restart: runs left Running are closed explicitly.
        var restarted = Service(slowState, slowOrigin);
        var interrupted = restarted.GetRun(running.Id);
        Check(interrupted.Status == ExternalRunStatus.Failed && interrupted.Error!.Contains("reiniciar", StringComparison.Ordinal), "El reinicio no cerró la ejecución huérfana.");
        Check(slow.Cancel(running.Id), "No se pudo cancelar la ejecución activa.");
        var cancelled = Run(slow, running);
        Check(cancelled.Status == ExternalRunStatus.Cancelled && !Directory.EnumerateFiles(slow.MirrorRoot("web-lenta")).Any()
            && slow.Documents("web-lenta").Count == 0, "La cancelación modificó la copia o el libro: " + cancelled.Status + " " + cancelled.Error);

        // Partial failure: no embeddings provider → copy updated, publication pending; then published later.
        var pendingState = Path.Combine(root, "pendiente");
        var pendingOrigin = new ExternalConnectorFixtureOrigin();
        var noProvider = Service(pendingState, pendingOrigin, embeddings: false);
        noProvider.Create(Confluence());
        var partial = Sync(noProvider, "confluence-ing");
        var view = noProvider.Get("confluence-ing");
        Check(partial.Status == ExternalRunStatus.Partial && view.PendingPublication && view.Library is null
            && Directory.GetFiles(noProvider.MirrorRoot("confluence-ing"), "*.md").Length == 3, "Sin proveedor la ejecución debía quedar parcial con la copia lista.");
        var fake = new FakeEmbeddings();
        var withProvider = Service(pendingState, pendingOrigin, fake: fake);
        var published = Sync(withProvider, "confluence-ing");
        view = withProvider.Get("confluence-ing");
        Check(published.Status == ExternalRunStatus.Succeeded && published.Counters.Unchanged == 3 && !view.PendingPublication
            && view.Library?.PublishedDocuments == 3 && fake.EmbedCalls > 0, "La publicación pendiente no se completó en la siguiente ejecución.");
    }

    private static void CoreSecurity()
    {
        var root = Path.Combine(_work, "seguridad");
        var origin = new ExternalConnectorFixtureOrigin();
        var state = Path.Combine(root, "estado");
        var service = Service(state, origin);
        Throws(() => service.Create(Confluence() with { Credentials = new("lector@ejemplo.test", "token-abc") }), "NOMBRES", "Valor de credencial en lugar de nombre");
        Throws(() => service.Create(Confluence() with { Settings = new("https://empresa.atlassian.net", "ING") }), "modo de ensayo", "Sitio real en modo de ensayo");
        Throws(() => service.Create(Website() with { Settings = new(SitemapUrl: "https://docs.example.com/sitemap.xml") }), "fixture.test", "Sitemap real en modo de ensayo");
        Throws(() => service.Create(Confluence() with { Settings = new("https://" + ExternalConnectorFixtureOrigin.ConfluenceHost, "ING", MaxDocuments: 9) }), "entre 1 y 8", "Más de 8 documentos");
        Throws(() => service.Create(Website() with { Credentials = new(TokenVariable: "ALGO") }), "no usa credenciales", "Credenciales en el sitio web");
        Throws(() => service.Create(Confluence() with { Id = "../escape" }), "identificador", "Identificador con ruta");
        Throws(() => service.Create(Website() with { Settings = new(SitemapUrl: "https://" + ExternalConnectorFixtureOrigin.WebHost + "/sitemap.xml", PathPrefixes: ["docs"]) }),
            "empezar por /", "Prefijo sin barra");

        var real = new ExternalConnectorService(Path.Combine(root, "real"), new ExternalConnectorHost(false, _ => null));
        Throws(() => real.Create(Confluence()), "solo se admiten en el modo de ensayo", "Sitio de ensayo en modo real");
        Throws(() => real.Create(Website()), "solo se admiten en el modo de ensayo", "Sitemap de ensayo en modo real");
        Throws(() => real.Create(Website() with { Settings = new(SitemapUrl: "https://127.0.0.1/sitemap.xml") }), "dominio público", "IP local");
        Throws(() => real.Create(Website() with { Settings = new(SitemapUrl: "https://intranet.local/sitemap.xml") }), "dominio público", "Host .local");
        Throws(() => real.Create(Website() with { Settings = new(SitemapUrl: "http://docs.example.com/sitemap.xml") }), "https", "Sitemap http");
        Throws(() => real.Create(Website() with { Settings = new(SitemapUrl: "https://docs.example.com/sitemap.xml", MinDelayMilliseconds: 50) }), "200 ms", "Pausa insuficiente en un sitio real");
        var pending = real.Create(new("confluence-real", "Confluence real", ExternalConnectorKind.ConfluenceCloud,
            new("https://empresa.atlassian.net", "ING"), new("RAG_TEST_CONFLUENCE_EMAIL_UNDEFINED", "RAG_TEST_CONFLUENCE_TOKEN_UNDEFINED")));
        Check(!pending.CredentialsAvailable && pending.MissingVariables.SequenceEqual(["RAG_TEST_CONFLUENCE_EMAIL_UNDEFINED", "RAG_TEST_CONFLUENCE_TOKEN_UNDEFINED"]),
            "La vista no informó las variables ausentes.");
        var failed = Run(real, real.StartTest("confluence-real"));
        Check(failed.Status == ExternalRunStatus.Failed && failed.Error!.Contains("no está definida", StringComparison.Ordinal) && failed.Requests == 0,
            "Sin credencial la prueba debía fallar antes de contactar el servicio: " + failed.Error);

        service.Create(Confluence());
        Sync(service, "confluence-ing");
        var stored = File.ReadAllText(Path.Combine(state, "external-connectors", "connectors.json"));
        Check(!stored.Contains(ExternalConnectorFixtureOrigin.FixtureToken, StringComparison.Ordinal) && !stored.Contains(ExternalConnectorFixtureOrigin.FixtureEmail, StringComparison.Ordinal)
            && stored.Contains(ExternalConnectorFixtureOrigin.TokenVariable, StringComparison.Ordinal), "La configuración persistida contiene el secreto.");
        var mirrorText = string.Concat(Directory.GetFiles(service.MirrorRoot("confluence-ing")).Select(File.ReadAllText));
        Check(!mirrorText.Contains(ExternalConnectorFixtureOrigin.FixtureToken, StringComparison.Ordinal), "La copia contiene el secreto.");
        Check(ExternalConnectorService.FileNameFor("confluence:fixture-sitio.atlassian.net:ING:page:1001") == "confluence-ing-1001.md"
            && ExternalConnectorService.FileNameFor("web:https://docs.fixture.test/../../x") is { } safe && safe.StartsWith("web-", StringComparison.Ordinal)
            && safe.Length == "web-".Length + 16 + 3, "Los nombres de archivo de la copia no son estables o seguros.");
        Check(!Paths(service.MirrorRoot("confluence-ing")).StartsWith(Path.GetFullPath(state) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "La carpeta espejo quedó dentro del estado.");

        // Redirect policy: same host over http is followed over https (covered in the lifecycle); another host is refused.
        var redirectState = Path.Combine(root, "redireccion");
        var redirectOrigin = new ExternalConnectorFixtureOrigin { RedirectOffsite = true };
        var redirects = Service(redirectState, redirectOrigin);
        redirects.Create(Website("web-redireccion", ["/docs/referencia-api", "/docs/guia-instalacion"]));
        var redirected = Sync(redirects, "web-redireccion");
        var redirectDocs = Docs(redirects, "web-redireccion");
        Check(redirected.Status == ExternalRunStatus.Partial && redirected.Counters is { Added: 1, Errors: 1 }
            && redirected.Events.Any(e => e.Message.Contains("https://otro-sitio.example", StringComparison.Ordinal))
            && !redirectOrigin.Requests.Any(r => r.StartsWith("otro-sitio", StringComparison.Ordinal))
            && redirectDocs.ContainsKey("guia-instalacion") && !redirectDocs.ContainsKey("referencia-api"),
            "La política de redirección no siguió https→http del mismo host o no rechazó otro host: " + Wire.Encode(redirected.Counters));

        var html = HtmlToMarkdown.Convert("<html><head><title>T</title><script>alert(1)</script></head><body><nav>menú</nav><main><h2>Sub<a href=\"#sub\">&#8203;</a></h2><p>Hola&nbsp;<b>mundo</b> <a href=\"/x\">enlace</a></p><table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2|3</td></tr></table><pre>  código\n  línea</pre><ol><li>uno</li><li>dos</li></ol></main><footer>pie</footer></body></html>",
            new Uri("https://docs.fixture.test/a/"));
        Check(html.Title == "T" && html.Markdown.Contains("## Sub\n") && !html.Markdown.Contains("#sub") && html.Markdown.Contains("Hola **mundo** [enlace](https://docs.fixture.test/x)")
            && html.Markdown.Contains("| A | B |") && html.Markdown.Contains("| 1 | 2\\|3 |") && html.Markdown.Contains("```\n  código\n  línea\n```")
            && html.Markdown.Contains("1. uno") && html.Markdown.Contains("2. dos") && !html.Markdown.Contains("alert") && !html.Markdown.Contains("menú")
            && !html.Markdown.Contains("pie"), "Conversión HTML inesperada:\n" + html.Markdown);
    }

    private static string Paths(string path) => Path.GetFullPath(path);

    private static void Throws(Action action, string fragment, string label)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            Check(ex.Message.Contains(fragment, StringComparison.Ordinal), $"{label}: mensaje inesperado «{ex.Message}».");
            return;
        }
        Check(false, label + ": no se rechazó.");
    }

    // ---------- Web end-to-end ----------

    private static void WebEndToEnd()
    {
        var root = Path.Combine(_work, "web");
        var state = Path.Combine(root, "estado");
        var source = Path.Combine(root, "biblioteca-principal");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "principal.md"), "# Biblioteca principal\n\nDocumento ficticio de la biblioteca principal.\n");
        using var embeddings = new FakeEmbeddingServer();
        var profile = Path.Combine(root, "embeddings.json");
        File.WriteAllText(profile, JsonSerializer.Serialize(new { endpoint = $"http://127.0.0.1:{embeddings.Port}/", model = FakeEmbeddings.Model,
            digest = FakeEmbeddings.Digest, dimensions = FakeEmbeddings.Dimensions, batchSize = 16, timeoutSeconds = 60 }));
        var dll = Path.Combine(_root, "artifacts", "bin", "Rag.Web", "Release", "net10.0", "Rag.Web.dll");
        Check(File.Exists(dll), "Falta compilar Rag.Web en Release: " + dll);
        var port = FreePort(5180, 5199);
        using (var web = StartWeb(dll, root, ["--state", state, "--library", "principal", "--provider", profile, "--manage-library", "true",
            "--source", source, "--connector-fixture", "true", "--port", port.ToString()], port))
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
            using (var anonymous = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") })
                Check(anonymous.PostAsJsonAsync("/api/connectors", new { title = "X" }).GetAwaiter().GetResult().StatusCode == HttpStatusCode.Forbidden,
                    "Una escritura sin Origin local no se rechazó.");
            http.DefaultRequestHeaders.Add("Origin", $"http://127.0.0.1:{port}");
            var shell = http.GetStringAsync("/").GetAwaiter().GetResult();
            Check(shell.Contains("data-maintenance-nav=\"conectores\"", StringComparison.Ordinal) && shell.Contains("/connectors-maintenance.js", StringComparison.Ordinal)
                && shell.Contains("id=\"connectors-maintenance\"", StringComparison.Ordinal) && shell.Contains("data-nav=\"fuentes\"", StringComparison.Ordinal),
                "La interfaz no incluye la pestaña Conectores separada de Fuentes.");
            Check(http.GetAsync("/connectors-maintenance.js").GetAwaiter().GetResult().StatusCode == HttpStatusCode.OK
                && http.GetAsync("/connectors.css").GetAwaiter().GetResult().StatusCode == HttpStatusCode.OK, "Faltan los recursos de la interfaz.");
            var overview = Json(http.GetAsync("/api/connectors"));
            Check(overview["fixtureMode"]!.GetValue<bool>() && overview["publicationAvailable"]!.GetValue<bool>() && overview["sources"]!.AsArray().Count == 0,
                "Resumen inicial inesperado.");
            Check(!overview.ToJsonString().Contains(ExternalConnectorFixtureOrigin.FixtureToken, StringComparison.Ordinal), "La API expone el token de ensayo.");

            var bad = Post(http, "/api/connectors", new { title = "X", kind = "ConfluenceCloud", settings = new { siteUrl = "https://empresa.atlassian.net", spaceKey = "ING" },
                credentials = new { emailVariable = "A", tokenVariable = "B" } });
            Check(bad.StatusCode == HttpStatusCode.BadRequest, "La API aceptó un sitio real en modo de ensayo.");
            var created = Json(Post(http, "/api/connectors", new
            {
                id = "confluence-ing", title = "Ingeniería (Confluence)", kind = "ConfluenceCloud",
                settings = new { siteUrl = "https://" + ExternalConnectorFixtureOrigin.ConfluenceHost, spaceKey = "ING", maxDocuments = 8, pageSize = 2 },
                credentials = new { emailVariable = ExternalConnectorFixtureOrigin.EmailVariable, tokenVariable = ExternalConnectorFixtureOrigin.TokenVariable }
            }));
            Check(created["source"]!["revision"]!.GetValue<long>() == 1 && created["credentialsAvailable"]!.GetValue<bool>(), "Alta por API inesperada.");
            Json(Post(http, "/api/connectors", new { id = "docs-web", title = "Documentación web", kind = "Sitemap",
                settings = new { sitemapUrl = "https://" + ExternalConnectorFixtureOrigin.WebHost + "/sitemap.xml", pathPrefixes = new[] { "/docs/" }, minDelayMilliseconds = 0 } }));
            Check(Post(http, "/api/connectors", new { id = "docs-web", title = "Duplicada", kind = "Sitemap",
                settings = new { sitemapUrl = "https://" + ExternalConnectorFixtureOrigin.WebHost + "/sitemap.xml" } }).StatusCode == HttpStatusCode.BadRequest,
                "Se aceptó un identificador duplicado.");

            var test = WaitRun(http, Json(Post(http, "/api/connectors/confluence-ing/test", new { })));
            Check(test["status"]!.GetValue<string>() == "Succeeded" && test["checks"]!.AsArray().All(c => c!["passed"]!.GetValue<bool>()), "Prueba por API fallida: " + test.ToJsonString());
            var sync = WaitRun(http, Json(Post(http, "/api/connectors/confluence-ing/sync", new { full = false })));
            Check(sync["status"]!.GetValue<string>() == "Succeeded" && sync["counters"]!["added"]!.GetValue<int>() == 3 && sync["counters"]!["excluded"]!.GetValue<int>() == 2,
                "Sincronización por API: " + sync.ToJsonString());
            Check(Post(http, "/api/connectors/confluence-ing/sync", new { }).StatusCode == HttpStatusCode.OK, "No se pudo iniciar otra sincronización.");
            var overlap = Post(http, "/api/connectors/confluence-ing/sync", new { });
            Check(overlap.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.OK, "Respuesta inesperada ante un solape.");
            Thread.Sleep(1500);
            var web1 = WaitRun(http, Json(Post(http, "/api/connectors/docs-web/sync", new { full = false })));
            Check(web1["status"]!.GetValue<string>() == "Succeeded" && web1["counters"]!["added"]!.GetValue<int>() == 3, "Sincronización web por API: " + web1.ToJsonString());

            var documents = Json(http.GetAsync("/api/connectors/confluence-ing/documents")).AsArray();
            var guide = documents.Single(d => d!["item"]!["externalId"]!.GetValue<string>().EndsWith(":1001", StringComparison.Ordinal))!;
            Check(guide["published"]!.GetValue<bool>() && guide["allowed"]!.GetValue<bool>()
                && guide["item"]!["originUrl"]!.GetValue<string>().StartsWith("https://fixture-sitio.atlassian.net/wiki/spaces/ING/pages/1001", StringComparison.Ordinal),
                "Documentos por API sin publicación o sin vínculo al origen.");
            var search = Json(Post(http, "/api/connectors/confluence-ing/search", new { query = "footnote_to_context modos citas" }));
            Check(search["citations"]!.AsArray().Any(c => c!["text"]!.GetValue<string>().Contains("footnote_to_context", StringComparison.Ordinal)
                && c["originUrl"]!.GetValue<string>().Contains("/pages/1001", StringComparison.Ordinal)), "La búsqueda por API no devolvió la cita con su origen.");
            var hide = Post(http, "/api/connectors/confluence-ing/documents/access", new { externalId = guide["item"]!["externalId"]!.GetValue<string>(), allowed = false });
            Check(hide.StatusCode == HttpStatusCode.OK && !Json(Post(http, "/api/connectors/confluence-ing/search", new { query = "footnote_to_context" }))["citations"]!.AsArray()
                .Any(c => c!["text"]!.GetValue<string>().Contains("footnote_to_context", StringComparison.Ordinal)), "Ocultar por API no retiró el documento de la búsqueda.");
            Post(http, "/api/connectors/confluence-ing/documents/access", new { externalId = guide["item"]!["externalId"]!.GetValue<string>(), allowed = true });

            var advance = Json(Post(http, "/api/connectors/fixture/advance", new { }));
            Check(advance["step"]!.GetValue<int>() == 1, "No avanzó el origen de ensayo.");
            var sync2 = WaitRun(http, Json(Post(http, "/api/connectors/confluence-ing/sync", new { full = false })));
            Check(sync2["counters"]!["updated"]!.GetValue<int>() == 1, "La edición no se reflejó por API: " + sync2.ToJsonString());
            var runs = Json(http.GetAsync("/api/connectors/confluence-ing/runs")).AsArray();
            Check(runs.Count >= 4 && runs.All(r => r!["status"]!.GetValue<string>() != "Running"), "Historial por API incompleto.");
            var state1 = Json(Post(http, "/api/connectors/docs-web/state", new { enabled = false, expectedRevision = 1 }));
            Check(!state1["source"]!["enabled"]!.GetValue<bool>() && Post(http, "/api/connectors/docs-web/sync", new { }).StatusCode == HttpStatusCode.BadRequest,
                "Pausar por API no impidió sincronizar.");
            Check(http.GetAsync("/api/connectors/no-existe").GetAwaiter().GetResult().StatusCode == HttpStatusCode.NotFound, "Fuente inexistente sin 404.");
            var overviewJson = http.GetStringAsync("/api/connectors").GetAwaiter().GetResult();
            Check(!overviewJson.Contains(ExternalConnectorFixtureOrigin.FixtureToken, StringComparison.Ordinal) && !overviewJson.Contains(ExternalConnectorFixtureOrigin.FixtureEmail, StringComparison.Ordinal),
                "La API expone credenciales.");
        }

        // The connector libraries are part of the RAG: a federated, read-only Web can query them together.
        var federatedPort = FreePort(5180, 5199);
        using (var federated = StartWeb(dll, root, ["--state", state, "--query-libraries", "conector-confluence-ing,conector-docs-web", "--provider", profile,
            "--port", federatedPort.ToString()], federatedPort))
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{federatedPort}/") };
            http.DefaultRequestHeaders.Add("Origin", $"http://127.0.0.1:{federatedPort}");
            var result = Json(Post(http, "/api/library/query", new { libraryIds = new[] { "conector-confluence-ing", "conector-docs-web" },
                query = "instalación servicio dotnet", mode = "hybrid" }));
            var text = result.ToJsonString();
            Check(text.Contains("conector-docs-web", StringComparison.Ordinal) && text.Contains("dotnet Rag.Web.dll", StringComparison.Ordinal),
                "La consulta federada no recuperó el contenido incorporado: " + text[..Math.Min(600, text.Length)]);
        }
    }

    private static int FreePort(int from, int to)
    {
        for (var port = from; port <= to; port++)
        {
            try { using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port); listener.Start(); listener.Stop(); return port; }
            catch (System.Net.Sockets.SocketException) { }
        }
        throw new InvalidOperationException("No hay puertos libres para la Web de prueba.");
    }

    private sealed class WebProcess(Process process, string log) : IDisposable
    {
        public void Dispose()
        {
            try { if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(10000); } } catch (InvalidOperationException) { }
            process.Dispose();
            _ = log;
        }
    }

    private static WebProcess StartWeb(string dll, string root, string[] args, int port)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        info.ArgumentList.Add(dll);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new InvalidOperationException("No se pudo iniciar la Web.");
        var log = Path.Combine(root, $"web-{port}.log");
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(2) };
        for (var i = 0; i < 80; i++)
        {
            if (process.HasExited) { lock (output) File.WriteAllText(log, output.ToString()); throw new InvalidOperationException("La Web terminó al iniciar: " + output); }
            try { if (http.GetAsync("/api/workspace").GetAwaiter().GetResult().IsSuccessStatusCode) return new WebProcess(process, log); }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            Thread.Sleep(250);
        }
        process.Kill(entireProcessTree: true);
        throw new InvalidOperationException("La Web no respondió: " + output);
    }

    private static HttpResponseMessage Post(HttpClient http, string path, object body) => http.PostAsJsonAsync(path, body).GetAwaiter().GetResult();

    private static JsonNode Json(HttpResponseMessage response)
    {
        var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Check(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static JsonNode Json(Task<HttpResponseMessage> response) => Json(response.GetAwaiter().GetResult());

    private static JsonNode WaitRun(HttpClient http, JsonNode run)
    {
        var id = run["id"]!.GetValue<string>();
        for (var i = 0; i < 240; i++)
        {
            var current = Json(http.GetAsync("/api/connector-runs/" + id));
            if (current["status"]!.GetValue<string>() != "Running") return current;
            Thread.Sleep(250);
        }
        throw new InvalidOperationException("La ejecución no terminó: " + id);
    }
}
