using System.Text;
using Rag.Core;

namespace Rag.Confluence.Tests;

public static class Program
{
    private static int _checks;
    private static string _work = "";

    private sealed record PackResult(string Sha256, string SealSha256);
    private sealed record PreviewResult(string PreviewSha256, string? BasePublicationId, string TargetPublicationId,
        List<SnapshotFixtureChange> Changes);
    private sealed record ImportResult(string ProposalId, DocumentSnapshotValidation Validation, string LibraryId,
        DocumentLibraryStatus Library, int ImportedItems, List<string> DeniedExternalIds, List<string> TombstonedExternalIds,
        bool PreviousPublicationPreservedUntilCommit, List<string> Limits);

    internal static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        _work = Path.Combine(args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetTempPath(),
            "rag-confluence-tests-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
        Directory.CreateDirectory(_work);
        (string Name, Action Run)[] cases =
        [
            ("Conversión storage → Markdown: títulos, listas, tabla, código, paneles, enlaces, entidades", StorageConversion),
            ("Lectura del espacio: paginación, restricciones propias y heredadas, ACL y huellas", SpaceRead),
            ("Flujo completo: spec → pack/validate/preview/import → búsqueda y cita; segunda captura con cambio y retiros", EndToEnd),
            ("Rechazos: sitio, credencial, redirección, enlaces ajenos, duplicados, 401/429 y límite del formato", Rejections),
            ("CLI: documents confluence snapshot con credencial por variables de entorno", CliSnapshot)
        ];
        var passed = 0;
        foreach (var (name, run) in cases)
        {
            var before = _checks;
            try { run(); passed++; Console.WriteLine($"OK {name} ({_checks - before} comprobaciones)"); }
            catch (Exception ex) { Console.WriteLine($"FALLO {name}: {ex.Message}"); }
        }
        Console.WriteLine($"Casos: {passed}/{cases.Length}; comprobaciones: {_checks}; trabajo: {_work}");
        return passed == cases.Length ? 0 : 1;
    }

    private const string GuideStorage = """
        <h2>Formato de las citas</h2>
        <p>El endpoint <code>/ask</code> acepta el par&aacute;metro <strong>citations</strong>&nbsp;con dos modos.</p>
        <table><tbody>
          <tr><th>Modo</th><th>Campo de respuesta</th></tr>
          <tr><td>llm_footnotes</td><td>footnote_to_context</td></tr>
          <tr><td>default</td><td>citations</td></tr>
        </tbody></table>
        <ac:structured-macro ac:name="code" ac:schema-version="1"><ac:parameter ac:name="language">json</ac:parameter>
        <ac:plain-text-body><![CDATA[{"query":"Who is Hedy Lamarr?","citations":"llm_footnotes"}]]></ac:plain-text-body></ac:structured-macro>
        <ac:structured-macro ac:name="info"><ac:parameter ac:name="title">Beta</ac:parameter>
        <ac:rich-text-body><p>Las notas al pie del LLM usan bloques <em>block-AA</em>.</p></ac:rich-text-body></ac:structured-macro>
        <ac:structured-macro ac:name="toc"/>
        """;

    private const string DeployStorage = """
        <h1>Despliegue</h1>
        <ol><li>Compilar el paquete.</li><li>Verificar la huella<ul><li>SHA-256 del manifiesto</li></ul></li><li>Activar.</li></ol>
        <ac:task-list><ac:task><ac:task-id>1</ac:task-id><ac:task-status>complete</ac:task-status><ac:task-body>Respaldo previo</ac:task-body></ac:task>
        <ac:task><ac:task-id>2</ac:task-id><ac:task-status>incomplete</ac:task-status><ac:task-body>Revisión posterior</ac:task-body></ac:task></ac:task-list>
        """;

    private const string GlossaryStorage = """
        <p>Ver <ac:link><ri:page ri:content-title="Guía de citas"/></ac:link> y el
        <a href="https://example.test/doc">manual externo</a>.</p>
        <p><ac:image ac:alt="diagrama.png"><ri:attachment ri:filename="diagrama.png"/></ac:image></p>
        <blockquote><p>Glosario ficticio de ingeniería.</p></blockquote>
        """;

    private static FakeConfluence Space()
    {
        var fake = new FakeConfluence();
        fake.Pages.AddRange(
        [
            new("1001", "Guía de citas", null, 1, GuideStorage),
            new("1002", "Procedimiento de despliegue", "1001", 1, DeployStorage),
            new("1003", "Nómina confidencial", null, 1, "<p>SALARIOS-CONFIDENCIALES ficticios.</p>", Restricted: true),
            new("1004", "Detalle de nómina", "1003", 1, "<p>DETALLE-HEREDADO confidencial ficticio.</p>"),
            new("1005", "Glosario", null, 1, GlossaryStorage)
        ]);
        return fake;
    }

    private static ConfluenceCloudSpaceSpec SpaceSpec(int pageSize = 2) =>
        new("https://" + FakeConfluence.Host, FakeConfluence.SpaceKey, "fixture-confluence-ing", "fixture-dataset-confluence-ing",
            "config-confluence-1", pageSize);

    private static ConfluenceCloudCredential Credential() => new(FakeConfluence.Email, FakeConfluence.Token);

    private static ConfluenceSpaceSnapshot Read(FakeConfluence fake, ConfluenceCloudSpaceSpec? spec = null) =>
        ConfluenceCloudSnapshotConnector.ReadSpaceAsync(spec ?? SpaceSpec(), Credential(), fake).GetAwaiter().GetResult();

    private static void StorageConversion()
    {
        var guide = ConfluenceStorageFormat.ToMarkdown(GuideStorage);
        var md = guide.Markdown;
        Check(!guide.Simplified, "La guía no debió simplificarse.");
        Check(md.Contains("## Formato de las citas", StringComparison.Ordinal), "Falta el título de nivel 2.");
        Check(md.Contains("parámetro **citations** con dos modos", StringComparison.Ordinal), "Entidades o negritas mal convertidas: " + md);
        Check(md.Contains("`/ask`", StringComparison.Ordinal), "Falta el código en línea.");
        Check(md.Contains("| Modo | Campo de respuesta |", StringComparison.Ordinal) && md.Contains("| --- | --- |", StringComparison.Ordinal)
            && md.Contains("| llm_footnotes | footnote_to_context |", StringComparison.Ordinal), "Tabla mal convertida: " + md);
        Check(md.Contains("```json\n{\"query\":\"Who is Hedy Lamarr?\",\"citations\":\"llm_footnotes\"}\n```", StringComparison.Ordinal),
            "Macro de código mal convertida: " + md);
        Check(md.Contains("> **Información: Beta**", StringComparison.Ordinal) && md.Contains("> Las notas al pie del LLM usan bloques *block-AA*.", StringComparison.Ordinal),
            "Panel informativo mal convertido: " + md);
        Check(!md.Contains('<') && !md.Contains("toc", StringComparison.OrdinalIgnoreCase), "Quedaron etiquetas o macros silenciosas.");

        var deploy = ConfluenceStorageFormat.ToMarkdown(DeployStorage).Markdown;
        Check(deploy.Contains("# Despliegue") && deploy.Contains("1. Compilar el paquete.") && deploy.Contains("2. Verificar la huella")
            && deploy.Contains("  - SHA-256 del manifiesto") && deploy.Contains("3. Activar."), "Listas anidadas mal convertidas: " + deploy);
        Check(deploy.Contains("- [x] Respaldo previo") && deploy.Contains("- [ ] Revisión posterior"), "Tareas mal convertidas: " + deploy);

        var glossary = ConfluenceStorageFormat.ToMarkdown(GlossaryStorage).Markdown;
        Check(glossary.Contains("Ver Guía de citas y el [manual externo](https://example.test/doc).", StringComparison.Ordinal),
            "Enlaces mal convertidos: " + glossary);
        Check(glossary.Contains("[imagen: diagrama.png]") && glossary.Contains("> Glosario ficticio de ingeniería."), "Imagen o cita mal convertida: " + glossary);

        var unknownEntity = ConfluenceStorageFormat.ToMarkdown("<p>A &noexiste; B &lt;C&gt;</p>").Markdown;
        Check(unknownEntity.Trim() == "A &noexiste; B <C>", "Entidad desconocida o escapada mal tratada: " + unknownEntity);
        var malformed = ConfluenceStorageFormat.ToMarkdown("<p>Sin cerrar <strong>texto</p>");
        Check(malformed.Simplified && malformed.Markdown.Contains("Sin cerrar texto"), "El cuerpo mal formado no se simplificó a texto visible.");
        var dtd = ConfluenceStorageFormat.ToMarkdown("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><p>&e;</p>");
        Check(dtd.Simplified && !dtd.Markdown.Contains("fonts", StringComparison.OrdinalIgnoreCase), "Se procesó una DTD o entidad externa.");
    }

    private static void SpaceRead()
    {
        var fake = Space();
        var snapshot = Read(fake);
        Check(fake.Requests.Count == 1 + 3 + 5 && snapshot.ApiRequests == fake.Requests.Count,
            $"Solicitudes inesperadas: {fake.Requests.Count} ({string.Join(", ", fake.Requests)}).");
        Check(fake.Requests[0] == "/wiki/api/v2/spaces?keys=ING&limit=2", "La búsqueda del espacio cambió: " + fake.Requests[0]);
        Check(snapshot.SpaceId == FakeConfluence.SpaceId && snapshot.SpaceName == "Ingeniería ficticia", "Espacio mal identificado.");
        var byId = snapshot.Pages.ToDictionary(p => p.PageId);
        Check(byId.Count == 5 && byId["1001"].Access == "Espacio" && byId["1002"].Access == "Espacio" && byId["1005"].Access == "Espacio",
            "Las páginas sin restricción no quedaron con acceso de espacio.");
        Check(byId["1003"].Access == "Excluida" && byId["1003"].Reason!.Contains("propia", StringComparison.Ordinal),
            "La restricción propia no excluyó la página.");
        Check(byId["1004"].Access == "Excluida" && byId["1004"].Reason!.Contains("hereda", StringComparison.Ordinal)
            && byId["1004"].Reason!.Contains("1003", StringComparison.Ordinal), "La restricción heredada no excluyó la página hija.");

        var spec = snapshot.Spec;
        Check(spec.Pages.Count == 3 && spec.Pages[0].RequestCursor is null && spec.Pages[0].NextCursor == spec.Pages[1].RequestCursor
            && spec.Pages[1].NextCursor == spec.Pages[2].RequestCursor && spec.Pages[2].IsFinal && spec.Pages[2].NextCursor is null,
            "La cadena de cursores no refleja la paginación de Confluence.");
        var items = spec.Pages.SelectMany(p => p.Items).ToList();
        Check(items.Count == 3 && items.All(i => i.ContentType == "text/markdown" && i.Acl.State == SnapshotAclState.Present
            && i.Acl.Grants.Single().PrincipalReference == "confluence-space:fixture-sitio.atlassian.net/ING"
            && i.Acl.Grants.Single().Permissions.SequenceEqual(["read"])), "ACL de espacio mal emitida.");
        var guide = items.Single(i => i.ExternalId == "confluence:fixture-sitio.atlassian.net:ING:page:1001");
        var text = Encoding.UTF8.GetString(guide.Payload);
        Check(guide.DisplayName == "Guía de citas" && guide.ContentVersion == "v1" && text.StartsWith("# Guía de citas\n\n## Formato de las citas")
            && guide.CanonicalResourceKey == "https://fixture-sitio.atlassian.net/wiki/spaces/ING/pages/1001/Gu%C3%ADa%2Bde%2Bcitas",
            "Identidad, versión, contenido o enlace canónico mal emitidos: " + guide.CanonicalResourceKey);
        Check(spec.Source.Kind == SnapshotConnectorKind.TypedThirdParty && spec.Source.Credential is null
            && spec.Source.ConnectorVersion == ConfluenceCloudSnapshotConnector.ConnectorVersion
            && spec.Source.Parameters!.Select(p => p.Name + "=" + p.Value).SequenceEqual(["sitio=fixture-sitio.atlassian.net", "espacio=ING"]),
            "La fuente sellada no describe el conector tipado sin credenciales.");
        var json = Wire.Encode(spec);
        Check(!json.Contains(FakeConfluence.Token, StringComparison.Ordinal) && !json.Contains(FakeConfluence.Email, StringComparison.Ordinal)
            && !json.Contains("SALARIOS-CONFIDENCIALES", StringComparison.Ordinal) && !json.Contains("DETALLE-HEREDADO", StringComparison.Ordinal),
            "El spec contiene la credencial o contenido restringido.");
        Check(Credential().ToString() == "ConfluenceCloudCredential(***)", "La credencial se imprime en texto.");

        var again = Read(Space());
        Check(again.Spec.Pages[0].Watermark == spec.Pages[0].Watermark && Wire.Encode(again.Spec) == json, "La captura no es determinista.");
        var changed = Space();
        changed.Pages[0] = changed.Pages[0] with { Version = 2 };
        Check(Read(changed).Spec.Pages[0].Watermark != spec.Pages[0].Watermark, "La marca de agua no refleja un cambio de versión.");

        var malformed = Space();
        malformed.Mode = FakeConfluence.Fault.MalformedRestriction;
        malformed.MalformedFor = "1005";
        var cautious = Read(malformed);
        Check(cautious.Pages.Single(p => p.PageId == "1005").Access == "Excluida"
            && cautious.Spec.Pages.SelectMany(p => p.Items).All(i => !i.ExternalId.EndsWith(":1005", StringComparison.Ordinal)),
            "Una restricción ilegible no excluyó la página.");
    }

    private static T Cli<T>(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = Rag.Cli.Program.Run(args, output, error);
        Check(code == 0, "La CLI falló: " + error);
        return Wire.Decode<T>(output.ToString());
    }

    private static void EndToEnd()
    {
        var root = Path.Combine(_work, "flujo");
        Directory.CreateDirectory(root);
        var state = Path.Combine(root, "estado");
        var registration = Path.Combine(root, "registro.json");
        const string library = "fixture-confluence-ing";
        var fake = Space();
        var first = Read(fake);
        File.WriteAllText(registration, Wire.Encode(new SealedSnapshotFixtureRegistration(first.Spec.Source,
            new("politica-confluence-ficticia", first.Spec.FixtureDatasetId, true, [first.ReadPrincipal]))));

        (ImportResult Import, PreviewResult Preview) Publish(ConfluenceSpaceSnapshot snapshot, string tag)
        {
            var spec = Path.Combine(root, tag + "-spec.json");
            var package = Path.Combine(root, tag + "-paquete.json");
            File.WriteAllText(spec, Wire.Encode(snapshot.Spec));
            var pack = Cli<PackResult>("documents", "export", "pack", "--spec", spec, "--output", package);
            Cli<System.Text.Json.Nodes.JsonObject>("documents", "export", "validate", "--package", package, "--sha256", pack.Sha256,
                "--registration", registration);
            string[] scope = ["--package", package, "--sha256", pack.Sha256, "--registration", registration, "--library", library, "--state", state];
            var preview = Cli<PreviewResult>(["documents", "export", "preview", .. scope]);
            var imported = Cli<ImportResult>(["documents", "export", "import", .. scope, "--confirm", preview.PreviewSha256]);
            return (imported, preview);
        }

        var (g1, p1) = Publish(first, "g1");
        Check(p1.BasePublicationId is null && p1.Changes.Count == 3 && p1.Changes.All(c => c.Action == "Alta" && c.Access == "Permitido"),
            "La primera vista previa no propuso tres altas permitidas: " + Wire.Encode(p1.Changes));
        Check(g1.ImportedItems == 3 && g1.Library.PublishedDocuments == 3 && g1.DeniedExternalIds.Count == 0,
            "La primera importación no publicó las tres páginas legibles.");

        using var embeddings = new OllamaDocumentEmbeddings(
            new DocumentEmbeddingProfile("http://127.0.0.1:11434/", FakeEmbeddings.Model, FakeEmbeddings.Digest, 3), new FakeEmbeddings());
        List<DocumentContextCitation> Find(string query) => new Workspace(state).SearchDocumentLibraryAsync(library,
            new DocumentHybridContextSpec(new DocumentHybridSearchSpec(query, DocumentHybridMode.Lexical, TopK: 3, MinCosine: 0.55), NeighborRadius: 0),
            embeddings).GetAwaiter().GetResult().Context?.Citations ?? [];

        var footnotes = Find("footnote_to_context");
        Check(footnotes.Count >= 1 && footnotes.Any(c => c.Fragment.Segment.Text.Contains("footnote_to_context", StringComparison.Ordinal)),
            "La búsqueda no encontró el contenido de la página de Confluence.");
        var citation = footnotes.First(c => c.Fragment.Segment.Text.Contains("footnote_to_context", StringComparison.Ordinal));
        var original = new Workspace(state).ResolveDocumentLibraryCitation(library, citation.Evidence.Id);
        var guidePayload = first.Spec.Pages.SelectMany(p => p.Items).Single(i => i.ExternalId.EndsWith(":1001", StringComparison.Ordinal)).Payload;
        Check(original.TextBytes is { } bytes && Encoding.UTF8.GetString(guidePayload).Contains(Encoding.UTF8.GetString(bytes), StringComparison.Ordinal),
            "La cita no resuelve a bytes de la página publicada.");
        Check(Find("SALARIOS-CONFIDENCIALES").Count == 0 && Find("DETALLE-HEREDADO").Count == 0,
            "El contenido restringido quedó recuperable.");
        Check(Directory.EnumerateFiles(Path.GetDirectoryName(state)!, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .All(f => !File.ReadAllText(f).Contains("SALARIOS-CONFIDENCIALES", StringComparison.Ordinal)
                && !File.ReadAllText(f).Contains(FakeConfluence.Token, StringComparison.Ordinal)),
            "Un archivo del estado o del paquete contiene contenido restringido o la credencial.");

        // Second capture: the guide changes, the glossary is deleted and the deploy page becomes restricted.
        fake.Pages[0] = fake.Pages[0] with { Version = 2, Storage = "<p>Formato revisado: usar <code>citations=default</code> con huellas SHA-256.</p>" };
        fake.Pages.RemoveAll(p => p.Id == "1005");
        fake.Pages[1] = fake.Pages[1] with { Restricted = true };
        var second = Read(fake);
        var (g2, p2) = Publish(second, "g2");
        Check(p2.BasePublicationId == g1.Library.PublishedId && p2.Changes.Count == 3, "La segunda vista previa no comparó contra G1: " + Wire.Encode(p2.Changes));
        Check(p2.Changes.Count(c => c.Action == "Cambio") == 1 && p2.Changes.Count(c => c.Action == "Retirada") == 2,
            "La segunda vista previa no mostró un cambio y dos retiros: " + Wire.Encode(p2.Changes));
        Check(g2.ImportedItems == 1 && g2.Library.PublishedDocuments == 1, "La segunda importación no dejó solo la guía revisada.");
        Check(Find("citations=default").Any(c => c.Fragment.Segment.Text.Contains("huellas SHA-256", StringComparison.Ordinal))
            && Find("footnote_to_context").Count == 0 && Find("Respaldo previo").Count == 0 && Find("Glosario").Count == 0,
            "La publicación G2 conserva texto retirado o no contiene la revisión.");
    }

    private static (int Code, string Output, string Error) RunCli(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = Rag.Cli.Program.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static void CliSnapshot()
    {
        var root = Path.Combine(_work, "cli");
        Directory.CreateDirectory(root);
        const string emailVar = "RAG_CONFLUENCE_FIXTURE_EMAIL", tokenVar = "RAG_CONFLUENCE_FIXTURE_TOKEN";
        Environment.SetEnvironmentVariable(emailVar, FakeConfluence.Email);
        Environment.SetEnvironmentVariable(tokenVar, FakeConfluence.Token);
        var fake = Space();
        Rag.Cli.ConfluenceCliTransport.FixtureOverride = () => fake;
        try
        {
            var spec = Path.Combine(root, "spec.json");
            string[] Args(string output, string tokenName = tokenVar, string site = "https://" + FakeConfluence.Host) =>
            [
                "documents", "confluence", "snapshot", "--site", site, "--space", FakeConfluence.SpaceKey,
                "--source", "fixture-confluence-ing", "--dataset", "fixture-dataset-confluence-ing", "--config-revision", "config-confluence-1",
                "--email-env", emailVar, "--token-env", tokenName, "--output", output, "--page-size", "2"
            ];
            var ok = RunCli(Args(spec));
            Check(ok.Code == 0, "El comando falló: " + ok.Error);
            Check(!ok.Output.Contains(FakeConfluence.Token, StringComparison.Ordinal) && !ok.Output.Contains(FakeConfluence.Email, StringComparison.Ordinal)
                && !ok.Error.Contains(FakeConfluence.Token, StringComparison.Ordinal), "La salida de la CLI expone la credencial.");
            using var report = System.Text.Json.JsonDocument.Parse(ok.Output);
            var r = report.RootElement;
            var bytes = File.ReadAllBytes(spec);
            Check(r.GetProperty("specSha256").GetString() == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))
                && r.GetProperty("readPrincipal").GetString() == "confluence-space:fixture-sitio.atlassian.net/ING"
                && r.GetProperty("apiRequests").GetInt32() == 9 && r.GetProperty("pages").GetArrayLength() == 5,
                "El informe de la CLI no coincide con el spec escrito.");
            var direct = Read(Space());
            Check(Encoding.UTF8.GetString(bytes) == Wire.Encode(direct.Spec), "El spec de la CLI difiere del conector.");
            var text = Encoding.UTF8.GetString(bytes);
            Check(!text.Contains(FakeConfluence.Token, StringComparison.Ordinal) && !text.Contains("SALARIOS-CONFIDENCIALES", StringComparison.Ordinal),
                "El spec de la CLI contiene la credencial o contenido restringido.");

            var package = Path.Combine(root, "paquete.json");
            Check(RunCli("documents", "export", "pack", "--spec", spec, "--output", package).Code == 0, "El spec de la CLI no se pudo empaquetar.");

            var exists = RunCli(Args(spec));
            Check(exists.Code != 0 && exists.Error.Contains("ya existe", StringComparison.Ordinal), "Se sobrescribió un spec existente.");
            var missing = RunCli(Args(Path.Combine(root, "otro.json"), tokenName: "RAG_CONFLUENCE_NO_DEFINIDA"));
            Check(missing.Code != 0 && missing.Error.Contains("RAG_CONFLUENCE_NO_DEFINIDA", StringComparison.Ordinal)
                && !File.Exists(Path.Combine(root, "otro.json")), "Una variable de entorno ausente no se rechazó.");
            var invalid = RunCli(Args(Path.Combine(root, "otro.json"), tokenName: "token;rm"));
            Check(invalid.Code != 0 && invalid.Error.Contains("variable de entorno", StringComparison.Ordinal), "Se aceptó un nombre de variable inválido.");
            Environment.SetEnvironmentVariable(tokenVar, "otro-token");
            var wrong = RunCli(Args(Path.Combine(root, "otro.json")));
            Check(wrong.Code != 0 && wrong.Error.Contains("HTTP 401", StringComparison.Ordinal) && !wrong.Error.Contains("otro-token", StringComparison.Ordinal)
                && !File.Exists(Path.Combine(root, "otro.json")), "Un token incorrecto no se rechazó o quedó en el error.");
            var extra = RunCli([.. Args(Path.Combine(root, "otro.json")), "--state", root]);
            Check(extra.Code != 0 && extra.Error.Contains("--state", StringComparison.Ordinal), "Se aceptó una opción no admitida.");
        }
        finally
        {
            Rag.Cli.ConfluenceCliTransport.FixtureOverride = null;
            Environment.SetEnvironmentVariable(emailVar, null);
            Environment.SetEnvironmentVariable(tokenVar, null);
        }
    }

    private static void Rejections()
    {
        void Rejects(Func<ConfluenceSpaceSnapshot> run, string fragment, string label)
        {
            try { run(); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
            {
                Check(ex.Message.Contains(fragment, StringComparison.Ordinal), $"{label}: mensaje inesperado «{ex.Message}».");
                return;
            }
            Check(false, label + ": no se rechazó.");
        }

        foreach (var site in new[] { "http://fixture-sitio.atlassian.net", "https://otro.example", "https://fixture-sitio.atlassian.net:8443",
                     "https://usuario@fixture-sitio.atlassian.net", "https://fixture-sitio.atlassian.net/wiki/otra", "https://.atlassian.net" })
        {
            var fake = Space();
            Rejects(() => Read(fake, SpaceSpec() with { SiteUrl = site }), "atlassian.net", "Sitio " + site);
            Check(fake.Requests.Count == 0, "Se contactó un sitio rechazado: " + site);
        }
        var noToken = Space();
        Rejects(() => ConfluenceCloudSnapshotConnector.ReadSpaceAsync(SpaceSpec(), new(FakeConfluence.Email, " "), noToken).GetAwaiter().GetResult(),
            "credencial", "Token vacío");
        Check(noToken.Requests.Count == 0, "Se contactó Confluence sin credencial.");
        var wrongToken = Space();
        Rejects(() => ConfluenceCloudSnapshotConnector.ReadSpaceAsync(SpaceSpec(), new(FakeConfluence.Email, "otro"), wrongToken).GetAwaiter().GetResult(),
            "HTTP 401", "Token incorrecto");
        Rejects(() => Read(Space(), SpaceSpec() with { SpaceKey = "ING;DROP" }), "clave de espacio", "Clave inválida");
        Rejects(() => Read(Space(), SpaceSpec() with { SpaceKey = "OTRO" }), "no existe", "Espacio inexistente");

        foreach (var (fault, fragment) in new[]
                 {
                     (FakeConfluence.Fault.Redirect, "HTTP 302"), (FakeConfluence.Fault.Unauthorized, "HTTP 401"),
                     (FakeConfluence.Fault.RateLimited, "HTTP 429"), (FakeConfluence.Fault.ForeignNext, "enlace siguiente"),
                     (FakeConfluence.Fault.OtherSpaceNext, "enlace siguiente"), (FakeConfluence.Fault.DuplicatePage, "repitió una página")
                 })
        {
            var fake = Space();
            fake.Mode = fault;
            Rejects(() => Read(fake), fragment, "Falla " + fault);
            Check(fake.Requests.All(r => !r.Contains("otro.example", StringComparison.Ordinal)), "Se siguió un destino ajeno.");
        }

        var large = Space();
        for (var i = 0; i < 6; i++) large.Pages.Add(new((2001 + i).ToString(), "Extra " + i, null, 1, "<p>Página extra ficticia.</p>"));
        Rejects(() => Read(large), "ocho recursos", "Más de ocho páginas legibles");
        Rejects(() => Read(Space(), SpaceSpec() with { SourceId = "confluence-real" }), "fixture", "Fuente sin prefijo fixture-");
        Rejects(() => Read(Space(), SpaceSpec(pageSize: 0)), "tamaño de página", "Tamaño de página inválido");
    }
}
