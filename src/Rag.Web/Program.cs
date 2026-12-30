using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Features;
using Rag.Core;
using Rag.Inference.OmniIk;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
using Rag.Web;

if(args.Length>0&&args[0] is "--points-demo" or "--points-demo-prepare")
{
    if(args.Length!=2)throw new ArgumentException("Use --points-demo JSON o --points-demo-prepare JSON, sin otras opciones.");
    if(args[0]=="--points-demo-prepare"){PointsDemoHost.Prepare(args[1]);return 0;}
    await PointsDemoHost.Run(args[1]);return 0;
}

if (args.Contains("--help", StringComparer.Ordinal))
{
    Console.WriteLine("Rag.Web --state DIR [--index JSON | --library ID] [--provider JSON --generator JSON --port 5078]");
    Console.WriteLine("Paquete versionado: --business-package JSON [--business-package-root DIR separado al combinar con Documentos]");
    Console.WriteLine("Identidad Windows en servidor: --identity windows --access-policy JSON (access-policy/1: roles reader|contributor|administrator por espacio *, library:ID o code:ID)");
    Console.WriteLine("Seguridad de la instancia: --security-config JSON (modo abierto, local o windows, requiere reinicio)");
    Console.WriteLine("Propuestas ABL opt-in: --code-generator JSON (perfil Generation local; sin inicio automatico)");
    Console.WriteLine("Consulta federada de solo lectura: --state DIR --query-libraries ID1,ID2 [--provider JSON] [--port 5078]");
    Console.WriteLine("Operación de biblioteca: --manage-library true [--source DIR] [--python EXE --worker PY]");
    Console.WriteLine("Fuentes → Código: --code-root DIR (autoriza una carpeta local concreta)");
    Console.WriteLine("Observaciones runtime sintéticas de solo lectura: --code-runtime-observations JSON (sin ejecutar ABL desde Web)");
    Console.WriteLine("Consulta runtime opt-in: --query-code-runtime JSON junto al paquete /3 anterior (contextos congelados por el host)");
    Console.WriteLine("QryInfo local separado de RUN: --code-query-observations JSON (solo lectura, sin ejecutar ABL)");
    Console.WriteLine("Mantenimiento de código: --managed-code-root DIR (autoriza altas de subcarpetas directas)");
    Console.WriteLine("Espacio de código: --code-workspace-root DIR (carpetas, cargas y repositorios separados)");
    Console.WriteLine("Revisión de estado copiado (solo lectura): --managed-code-root DIR --code-analysis-source ID --code-analysis-state-copy DIR");
    Console.WriteLine("Varias fuentes de análisis en solo lectura: --managed-code-root DIR --code-analysis-mounts JSON (sin federar expedientes runtime)");
    Console.WriteLine("Páginas PDF derivadas e imágenes corroboradas: --library ID --document-page-evidence JSON (solo lectura, sin servir el PDF completo)");
    Console.WriteLine("Ensayo de snapshots: --snapshot-fixture bd|tercero --state DIR --port PUERTO (estado ficticio separado)");
    Console.WriteLine("Repositorios de código: --repository-catalog JSON [--enable-repository-sync true]");
    Console.WriteLine("Ensayo de repositorios: --repository-fixture g1|g2|connection|citations-g1|citations-g2|citations-cancel|gitlab|bitbucket-server --state DIR --port PUERTO");
    Console.WriteLine("Ensayo de lectura de bases: --remote-database-fixture schema|data|both --state DIR --port PUERTO (estado ficticio separado)");
    Console.WriteLine("Registro local de proveedores: --remote-database-fixture providers --state DIR --port PUERTO (SQLite + memoria controlada)");
    Console.WriteLine("Servicios HTTP de lectura: --http-api-host JSON (orígenes del host; importar y aprobar OpenAPI desde Administración → Conectores)");
    Console.WriteLine("Puntos por periodo ficticios en Preguntar: --loyalty-http-demo JSON (requiere HTTP aprobado e identidad Windows con concesiones explícitas)");
    Console.WriteLine("OpenEdge real: --openedge-odbc-host JSON (catalogo SELECT del host, ODBC x86 instalado, TLS validado y credenciales por referencia)");
    Console.WriteLine("Puntos ficticios con apoyo visual opt-in: --library ID --provider JSON --points-example-visual-links JSON (solo vínculos explícitos; sin datos reales)");
    Console.WriteLine("Ensayo editorial F3: --editorial-fixture editor|audience-a|audience-b --state DIR --port PUERTO");
    return 0;
}

// The ordinary host pins configured immutable models once. Federated search has an isolated,
// optional provider and must not activate or pin OmniIk unless a query actually needs it.
var federatedModeRequested = args.Contains("--query-libraries", StringComparer.Ordinal);
if (!federatedModeRequested) OmniIkModelPins.EnableForProcessLifetime();

LocalWorkbench workbench;
FederatedLibraryWorkbench? federatedWorkbench = null;
string[] federatedLibraryIds = [];
bool federatedMode = false;
CodeWorkbench code;
ManagedCodeSources managedCode;
CodeUploadStore codeUploads;
Workspace knowledgeWorkspace;
bool knowledgeEnabled;
SnapshotFixtureOperations? snapshotFixtures = null;
RepositoryCodeOperations? repositoryCode = null;
bool delayFixtureCitationDiff = false;
int port;
bool codeJobsEnabled = false;
string? runtimeObservationsFile = null;
QueryRuntimeRelations? queryRuntimeRelations = null;
string? queryObservationsFile = null;
bool pointsExampleEnabled = false;
PointsVisualEvidence? pointsVisualEvidence = null;
string? profileStateDirectory = null;
string? editorialMode = null;
BusinessPackageReceipt? importedPackage=null;
BusinessPackageRuntime? businessPackages=null;
AccessPolicy? accessPolicy = null;
string? identityLibrarySpace = null;
BusinessOperationsRunner? businessOperations = null;
BusinessScopePolicy? businessScopes = null;
NetworkExposure? exposure = null;
ActivityJournal? activityJournal = null;
IRemoteDatabaseExecutionService? remoteDatabaseExecution = null;
HttpApiReadService? httpApiReadService = null;
LoyaltyPeriodQuery? loyaltyPeriodQuery = null;
RemoteDatabaseFixture.RemoteDatabaseCancellationFixture? remoteDatabaseCancellationFixture = null;
var omniIkLifetime = new OmniIkRuntimeLifetime();
ProductSettings? productSettings = null;
string productUi = "workbench";
WebSearchConfiguration? webSearch = null;
bool mcpEnabled = true;
try
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 0; i < args.Length; i += 2)
    {
        Wire.Require(i + 1 < args.Length && args[i] is "--state" or "--index" or "--library" or "--provider" or "--generator" or "--code-generator" or "--port" or "--query-libraries"
                or "--manage-library" or "--source" or "--python" or "--worker" or "--code-root" or "--managed-code-root" or "--code-workspace-root" or "--library-storage"
                or "--snapshot-fixture" or "--snapshot-fixture-provider-port"
                or "--repository-catalog" or "--enable-repository-sync" or "--repository-fixture"
                or "--code-analysis-source" or "--code-analysis-state-copy" or "--remote-database-fixture" or "--openedge-odbc-host" or "--http-api-host" or "--loyalty-http-demo" or "--editorial-fixture"
                or "--connector-fixture" or "--enable-code-jobs" or "--points-example-visual-links" or "--code-runtime-observations" or "--query-code-runtime" or "--code-query-observations" or "--code-analysis-mounts" or "--document-page-evidence" or "--identity" or "--access-policy" or "--business-operations-fixture" or "--business-scope" or "--business-source-age-minutes" or "--bind" or "--bind-port" or "--public-name" or "--allowed-clients" or "--https-certificate" or "--https-certificate-password-env" or "--activity-journal" or "--activity-retention-days" or "--business-package" or "--business-package-root" or "--ui" or "--mcp"
                or "--security-config" or "--web-search" or "--web-search-endpoint" or "--web-search-key-env" or "--web-search-engine-env" or "--web-search-allowed-domains" or "--web-search-excluded-domains" or "--web-search-freshness" or "--web-search-max-results" or "--web-search-libraries" or ProductSettings.VectorMemoryOption
            && !args[i + 1].StartsWith("--", StringComparison.Ordinal) && options.TryAdd(args[i], args[i + 1]),
            "Argumentos inválidos. Consulte --help.");
    }
    Wire.Require(options.TryGetValue("--state", out var state), "Indique un almacenamiento existente con --state.");
    // F7-H3: la configuración guardada en pantalla completa las opciones que no se dieron al arrancar.
    productSettings = new ProductSettings { StateDirectory = Paths.Full(state!), LibrarySpace = options.TryGetValue("--library", out var settingsLibrary) ? "library:" + settingsLibrary : null };
    InstanceSecurityConfiguration.Apply(options);
    productSettings.Overlay(options);
    productUi = options.GetValueOrDefault("--ui") ?? (File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "release-info.json")) ? "product" : "workbench");
    Wire.Require(productUi is "product" or "workbench", "--ui admite product o workbench.");
    Wire.Require(options.GetValueOrDefault("--mcp", "true") is "true" or "false", "--mcp admite true o false.");
    mcpEnabled = options.GetValueOrDefault("--mcp", "true") == "true";
    if (options.TryGetValue(ProductSettings.VectorMemoryOption, out var vectorMemory))
    {
        Wire.Require(int.TryParse(vectorMemory, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mebibytes)
            && mebibytes <= LibraryVectorMemory.MaximumMebibytes, $"{ProductSettings.VectorMemoryOption} admite de 0 a {LibraryVectorMemory.MaximumMebibytes}.");
        LibraryVectorMemory.LimitMebibytes = mebibytes;
    }
    // F8-W: búsqueda web de respaldo (desactivada por defecto). Un valor inválido o una clave ausente impide arrancar con ella.
    webSearch = WebSearchConfiguration.FromOptions(options);
    if (options.TryGetValue("--identity", out var identityMode))
    {
        var policyFile = options.GetValueOrDefault("--access-policy");
        Wire.Require(identityMode == "windows" && policyFile is not null && !options.ContainsKey("--editorial-fixture"),
            "--identity windows requiere --access-policy y no admite el ensayo editorial.");
        Wire.Require(OperatingSystem.IsWindows(), "La identidad Windows solo está disponible en Windows.");
        if (OperatingSystem.IsWindows()) accessPolicy = AccessPolicy.Load(policyFile!);
        if (options.TryGetValue("--library", out var identityLibrary)) identityLibrarySpace = "library:" + identityLibrary;
    }
    else Wire.Require(!options.ContainsKey("--access-policy"), "--access-policy solo se usa con --identity windows.");
    if (options.TryGetValue("--business-operations-fixture", out var businessFixture))
    {
        var scopeFile = options.GetValueOrDefault("--business-scope");
        Wire.Require(businessFixture == "true" && scopeFile is not null,
            "--business-operations-fixture true requiere --business-scope con la política business-scope/1.");
        var age = int.TryParse(options.GetValueOrDefault("--business-source-age-minutes", "5"), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && minutes is >= 0 and <= 10080 ? minutes : throw new ArgumentException("--business-source-age-minutes debe ser 0-10080.");
        businessScopes = BusinessScopePolicy.Load(scopeFile!, principal => OperatingSystem.IsWindows() ? AccessPolicy.ResolvePrincipalSid(principal)
            : throw new ArgumentException("Los principales de Windows solo se resuelven en Windows; usa «local»."));
        businessOperations = new BusinessOperationsRunner(new BusinessOperationsFixture(DateTimeOffset.UtcNow.AddMinutes(-age)), TimeProvider.System);
    }
    else Wire.Require(!options.ContainsKey("--business-scope") && !options.ContainsKey("--business-source-age-minutes"),
        "--business-scope y --business-source-age-minutes requieren --business-operations-fixture true.");
    Wire.Require(!options.ContainsKey("--points-example-visual-links")||options.ContainsKey("--library")&&!options.ContainsKey("--query-libraries"),"Puntos visual requiere una biblioteca explícita, no consulta federada.");
    if(options.TryGetValue("--business-package",out var packageFile)){
        Wire.Require(!options.ContainsKey("--query-libraries")&&!options.ContainsKey("--managed-code-root")&&!options.ContainsKey("--code-workspace-root")&&!options.ContainsKey("--code-analysis-mounts")&&!options.ContainsKey("--code-root")&&!options.ContainsKey("--code-analysis-source")&&!options.ContainsKey("--code-analysis-state-copy"),"El paquete no sustituye montajes de codigo existentes ni admite federacion.");
        Wire.Require(options.TryGetValue("--port",out var pp)&&int.TryParse(pp,out var pv)&&pv is >=1024 and <=65535,"Indique un puerto valido para el paquete.");
        var combined=options.TryGetValue("--business-package-root",out var packageRoot);
        Wire.Require(combined||options.Keys.All(k=>k is "--state" or "--port" or "--business-package" or "--identity" or "--access-policy"),"Combine con Documentos mediante --business-package-root separado.");
        importedPackage=BusinessPackageImport.Import(packageFile,combined?packageRoot!:state!,combined?state:null);state=importedPackage.State;
        options["--managed-code-root"]=importedPackage.Scope;options["--code-analysis-mounts"]=importedPackage.Mounts;
    }else Wire.Require(!options.ContainsKey("--business-package-root"),"Falta --business-package.");
    profileStateDirectory = state;
    runtimeObservationsFile = options.GetValueOrDefault("--code-runtime-observations");
    queryRuntimeRelations = QueryRuntimeRelations.Load(options.GetValueOrDefault("--query-code-runtime"),runtimeObservationsFile);
    queryObservationsFile = options.GetValueOrDefault("--code-query-observations");
    if(options.TryGetValue("--enable-code-jobs",out var jobsOption)){Wire.Require(jobsOption=="true","--enable-code-jobs requiere true.");codeJobsEnabled=true;}
    Wire.Require(int.TryParse(options.GetValueOrDefault("--port", "5078"), NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1024 and <= 65535, "El puerto debe estar entre 1024 y 65535.");
    if (options.ContainsKey("--bind")) exposure = NetworkExposure.Load(options, port);
    else Wire.Require(!new[] { "--bind-port", "--public-name", "--allowed-clients", "--https-certificate", "--https-certificate-password-env" }.Any(options.ContainsKey),
        "Las opciones de exposición en red requieren --bind.");
    if (options.TryGetValue("--activity-journal", out var journalOption))
    {
        Wire.Require(journalOption == "true", "--activity-journal requiere true.");
        Wire.Require(int.TryParse(options.GetValueOrDefault("--activity-retention-days", "30"), NumberStyles.None, CultureInfo.InvariantCulture, out var retention),
            "--activity-retention-days debe ser un entero.");
        activityJournal = new ActivityJournal(state, retention);
    }
    else Wire.Require(!options.ContainsKey("--activity-retention-days"), "--activity-retention-days requiere --activity-journal true.");
    federatedMode = options.TryGetValue("--query-libraries", out var federatedList);
    Wire.Require(!options.ContainsKey("--library-storage") || !federatedMode
        && options.GetValueOrDefault("--library-storage") == "external-v1" && options.GetValueOrDefault("--manage-library") == "true"
        && options.ContainsKey("--source") && options.ContainsKey("--library"),
        "--library-storage external-v1 requiere un estado nuevo, --library, --source y --manage-library true, sin federación.");
    Wire.Require(!options.ContainsKey("--document-page-evidence")||!federatedMode&&options.ContainsKey("--library"),"El expediente de páginas requiere una biblioteca explícita, sin federación.");
    if (federatedMode)
    {
        federatedLibraryIds = federatedList!.Split(',', StringSplitOptions.None);
        Wire.Require(federatedLibraryIds.Length is >= 1 and <= 4
            && federatedLibraryIds.All(id => id.Length is >= 1 and <= 64
                && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            && federatedLibraryIds.Distinct(StringComparer.Ordinal).Count() == federatedLibraryIds.Length,
            "--query-libraries requiere entre 1 y 4 IDs únicos y válidos.");
        Wire.Require(options.Keys.All(key => key is "--state" or "--query-libraries" or "--provider" or "--port" or "--identity" or "--access-policy"),
            "--query-libraries es de solo lectura y no admite otros modos ni perfiles globales.");
    }
    if (options.TryGetValue("--editorial-fixture", out editorialMode))
    {
        Wire.Require(options.Count == 3 && options.ContainsKey("--port") && port is >= 5100 and <= 5199
            && editorialMode is "editor" or "audience-a" or "audience-b",
            "El ensayo editorial requiere un rol del host, un estado ficticio y un puerto dedicado.");
        EditorialFixtureHosting.VerifyState(state);
    }
    if (options.TryGetValue("--openedge-odbc-host", out var odbcConfiguration))
    {
        Wire.Require(!options.ContainsKey("--remote-database-fixture") && !federatedMode,
            "OpenEdge real no se combina con fixtures de bases ni modo federado.");
        remoteDatabaseExecution = OpenEdgeOdbcHosting.Open(odbcConfiguration, profileStateDirectory!);
    }
    if (options.TryGetValue("--http-api-host", out var httpApiConfiguration))
    {
        Wire.Require(!federatedMode && !options.ContainsKey("--remote-database-fixture"), "HTTP de lectura no se combina con modo federado o fixtures de bases.");
        httpApiReadService = HttpApiReadService.Open(httpApiConfiguration, profileStateDirectory!);
    }
    if (options.TryGetValue("--loyalty-http-demo", out var loyaltyConfiguration))
    {
        Wire.Require(httpApiReadService is not null && accessPolicy is not null, "La demostración de periodo requiere --http-api-host e identidad Windows; no hay identidad ni permiso de lectura por defecto.");
        loyaltyPeriodQuery = LoyaltyPeriodQuery.Open(httpApiReadService, loyaltyConfiguration);
    }
    if (options.TryGetValue("--remote-database-fixture", out var databaseFixture))
    {
        Wire.Require(options.Count == 3 && options.ContainsKey("--port") && port is >= 5100 and <= 5199,
            "El ensayo de bases requiere estado y puerto dedicados, sin otras fuentes.");
        pointsExampleEnabled = databaseFixture == "points";
        remoteDatabaseExecution = databaseFixture switch
        {
            "schema" => RemoteDatabaseFixture.Create(new HashSet<RemoteOperation> { RemoteOperation.SchemaRead }, profileStateDirectory),
            "points" => null,
            "data" => RemoteDatabaseFixture.Create(new HashSet<RemoteOperation> { RemoteOperation.DataRead }, profileStateDirectory),
            "both" => RemoteDatabaseFixture.Create(new HashSet<RemoteOperation> { RemoteOperation.SchemaRead, RemoteOperation.DataRead }, profileStateDirectory),
            "providers" => RemoteDatabaseFixture.CreateProviders(profileStateDirectory),
            "cancel" => (remoteDatabaseCancellationFixture = RemoteDatabaseFixture.CreateCancellationFixture(profileStateDirectory)).Execution,
            _ => throw new ArgumentException("--remote-database-fixture admite schema, data, both, providers, cancel o points (solo ejemplo ficticio).")
        };
    }
    Wire.Require(bool.TryParse(options.GetValueOrDefault("--manage-library", "false"), out var manageLibrary),
        "--manage-library admite true o false.");
    Wire.Require(!options.ContainsKey("--code-workspace-root") || !options.ContainsKey("--managed-code-root"),
        "Elige un espacio de código o un ámbito manual de carpetas.");
    Wire.Require(options.ContainsKey("--code-analysis-source") == options.ContainsKey("--code-analysis-state-copy")
        && (!options.ContainsKey("--code-analysis-source") || options.ContainsKey("--managed-code-root")),
        "El montaje de estado copiado requiere --managed-code-root, --code-analysis-source y --code-analysis-state-copy.");
    if (federatedMode)
    {
        DocumentEmbeddingConfiguration? embeddings = null;
        if (options.TryGetValue("--provider", out var providerPath))
        {
            var fullProviderPath = Paths.Full(providerPath);
            Paths.NoLinks(Path.GetDirectoryName(fullProviderPath)!);
            var providerFile = new FileInfo(fullProviderPath);
            Wire.Require(providerFile.Exists && providerFile.Length <= 8192
                && (providerFile.Attributes & FileAttributes.ReparsePoint) == 0,
                "El perfil de embeddings local no existe, es un enlace o supera 8 KiB.");
            embeddings = new DocumentInferenceProviders(omniIkLifetime).ReadEmbeddings(File.ReadAllText(providerFile.FullName));
        }
        federatedWorkbench = new FederatedLibraryWorkbench(state, federatedLibraryIds, embeddings);
        workbench = null!;
        code = null!;
        managedCode = null!;
        codeUploads = null!;
        knowledgeWorkspace = null!;
        knowledgeEnabled = false;
    }
    else
    {
    var layout = CodeWorkspaceLayout.Open(options.GetValueOrDefault("--code-workspace-root"), state,
        options.GetValueOrDefault("--source"), options.GetValueOrDefault("--code-root"));
    if (options.TryGetValue("--snapshot-fixture", out var fixture))
    {
        Wire.Require(options.Keys.All(key => key is "--state" or "--port" or "--snapshot-fixture" or "--snapshot-fixture-provider-port")
            && options.ContainsKey("--port") && port is >= 5100 and <= 5199,
            "El ensayo ficticio requiere un puerto dedicado de 5100 a 5199 y opciones de arranque separadas.");
        int? simulatedProviderPort = null;
        if (options.TryGetValue("--snapshot-fixture-provider-port", out var mockPort))
        {
            Wire.Require(int.TryParse(mockPort, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                && parsed is >= 5100 and <= 5199 && parsed != port, "Puerto de transporte simulado inválido.");
            simulatedProviderPort = parsed;
        }
        snapshotFixtures = SnapshotFixtureOperations.Open(state, fixture, simulatedProviderPort);
    }
    else Wire.Require(!options.ContainsKey("--snapshot-fixture-provider-port"), "El transporte simulado requiere un ensayo ficticio.");
    if (options.TryGetValue("--repository-fixture", out var repositoryFixture))
    {
        Wire.Require(options.Keys.All(key => key is "--state" or "--port" or "--repository-fixture" or "--code-workspace-root")
            && options.ContainsKey("--port") && port is >= 5100 and <= 5199,
            "El ensayo de repositorios requiere estado y puerto dedicados, sin otras fuentes.");
        repositoryCode = RepositoryFixtureMode.Open(state, repositoryFixture, layout?.Repositories);
        delayFixtureCitationDiff = repositoryFixture == "citations-cancel";
    }
    else if (options.TryGetValue("--repository-catalog", out var repositoryCatalog))
    {
        Wire.Require(bool.TryParse(options.GetValueOrDefault("--enable-repository-sync", "false"), out var enableRepositorySync),
            "--enable-repository-sync admite true o false.");
        repositoryCode = RepositoryCodeOperations.FromFile(state, repositoryCatalog, enableRepositorySync, layout?.Repositories);
    }
    else Wire.Require(!options.ContainsKey("--enable-repository-sync"), "La sincronización requiere un catálogo de repositorios.");
    if (layout is not null) repositoryCode ??= new RepositoryCodeOperations(state, [], repositoryRoot: layout.Repositories);
    var inferenceProviders = new DocumentInferenceProviders(omniIkLifetime);
    AblCodeSynthesisConfiguration? ablCodeSynthesis = null;
    if (options.TryGetValue("--code-generator", out var codeGeneratorPath))
    {
        var authorizedManagedRoot = layout?.Folders ?? options.GetValueOrDefault("--managed-code-root");
        Wire.Require(authorizedManagedRoot is not null && !options.ContainsKey("--code-analysis-source"),
            "--code-generator requiere un ámbito gestionado editable; no se habilita en copias de solo lectura.");
        var fullCodeGeneratorPath = Paths.Full(codeGeneratorPath);
        Wire.Require(Path.IsPathFullyQualified(codeGeneratorPath) && !fullCodeGeneratorPath.StartsWith(@"\\", StringComparison.Ordinal),
            "Configure --code-generator con un archivo local absoluto.");
        Paths.NoLinks(Path.GetDirectoryName(fullCodeGeneratorPath)!);
        var codeGeneratorFile = new FileInfo(fullCodeGeneratorPath);
        Wire.Require(codeGeneratorFile.Exists && codeGeneratorFile.Length is > 0 and <= 32768
            && (codeGeneratorFile.Attributes & FileAttributes.ReparsePoint) == 0,
            "El perfil local de síntesis no existe, es un enlace o supera 32 KiB.");
        ablCodeSynthesis = inferenceProviders.ReadAblCodeSynthesis(File.ReadAllText(codeGeneratorFile.FullName));
    }
    code = new CodeWorkbench(state, options.GetValueOrDefault("--code-root"));
    managedCode = new(state, layout?.Folders ?? options.GetValueOrDefault("--managed-code-root"),
        options.GetValueOrDefault("--code-root"), options.GetValueOrDefault("--source"),
        options.GetValueOrDefault("--code-analysis-source"), options.GetValueOrDefault("--code-analysis-state-copy"), ablCodeSynthesis,
        CodeAnalysisMounts.Load(options.GetValueOrDefault("--code-analysis-mounts")));
    if(importedPackage is not null)businessPackages=new(importedPackage,managedCode);
    codeUploads = new(state, layout?.Uploads);
    workbench = new LocalWorkbench(state, options.GetValueOrDefault("--index"), options.GetValueOrDefault("--provider"),
        options.GetValueOrDefault("--generator"), options.GetValueOrDefault("--library"), manageLibrary,
        options.GetValueOrDefault("--source"), options.GetValueOrDefault("--python"), options.GetValueOrDefault("--worker"), snapshotFixtures,
        providers: inferenceProviders);
    if (options.TryGetValue("--library-storage", out var libraryStorage))
    {
        Wire.Require(libraryStorage == "external-v1", "El modo de almacenamiento admite external-v1 para bibliotecas nuevas.");
        workbench.UseExternalIndexStorage();
    }
    if(options.TryGetValue("--document-page-evidence",out var sourcePageEvidence))workbench.ConfigureSourcePages(sourcePageEvidence);
    if (webSearch is not null) workbench.UseWebSearch(new WebSearchClient(webSearch));
    knowledgeWorkspace = new Workspace(state);
    if(options.TryGetValue("--points-example-visual-links",out var pointsLinks))
    {
        Wire.Require(options.ContainsKey("--library")&&!federatedMode,"El apoyo visual de Puntos requiere una biblioteca explícita; usa solo la fuente ficticia de Puntos.");
        pointsVisualEvidence=PointsVisualEvidence.Load(pointsLinks,workbench);
        pointsExampleEnabled=true;
    }
    knowledgeEnabled = !manageLibrary && snapshotFixtures is null && !options.ContainsKey("--library")
        && !options.ContainsKey("--index");
    }
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

await using var remoteDatabaseLifetime = remoteDatabaseExecution as IAsyncDisposable;
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    Args = [],
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});
builder.Configuration.Sources.Clear();
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Listen(IPAddress.Loopback, port);
    if (exposure is not null) kestrel.Listen(exposure.Address, exposure.Port, listen => { if (!exposure.OpenHttp) listen.UseHttps(exposure.Certificate!); });
    kestrel.Limits.MaxRequestBodySize = 8192;
    kestrel.AddServerHeader = false;
});
builder.Services.Configure<JsonOptions>(options => options.SerializerOptions.Converters.Add(
    new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddSingleton(omniIkLifetime);
builder.Services.AddHttpContextAccessor();
if (editorialMode is null && !federatedMode) builder.Services.AddHostedService<OmniIkRuntimeMaintenance>();

CodeBuildJobs? codeJobs = codeJobsEnabled ? new CodeBuildJobs(profileStateDirectory!, managedCode) : null;
if(codeJobs is not null) builder.Services.AddSingleton<IHostedService>(codeJobs);
var app = builder.Build();
var authority = FormattableString.Invariant($"127.0.0.1:{port}");
using var queryGate = new SemaphoreSlim(1);
app.Use(async (context, next) =>
{
    // F5-H1: una petición por el listener de red se valida completa y se canoniza antes de las comprobaciones locales.
    var networkRequest = exposure is not null && exposure.IsNetworkRequest(context);
    if (networkRequest && exposure!.Admit(context, authority) is not null)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    var origin = context.Request.Headers.Origin.ToString();
    var fetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
    if (!(networkRequest && exposure!.OpenHttp) && !LocalRequestBoundary.Admit(context, authority, networkRequest))
    {
        // Boolean-only diagnosis for the opt-in synthetic runtime pilot; never log raw Host/Origin.
        if(runtimeObservationsFile is not null)
            app.Logger.LogInformation("Local access denied: hostMatches={HostMatches}; remoteLoopback={RemoteLoopback}; originMatches={OriginMatches}; fetchSiteAllowed={FetchSiteAllowed}; rootRequest={RootRequest}",
                string.Equals(context.Request.Host.Value,authority,StringComparison.Ordinal),
                context.Connection.RemoteIpAddress is {} diagnosticRemote&&IPAddress.IsLoopback(diagnosticRemote),
                origin.Length==0||string.Equals(origin,"http://"+authority,StringComparison.Ordinal),
                fetchSite is not ("cross-site" or "same-site"),context.Request.Path=="/");
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    origin = context.Request.Headers.Origin.ToString();
    if (context.Request.Path.StartsWithSegments("/api/editorial")
        && HttpMethods.IsPost(context.Request.Method) && origin != "http://" + authority)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    try { await next(); }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    catch (DocumentSynthesisOutputLimitException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message, diagnostic = ex.Diagnostic }, context.RequestAborted);
    }
    catch (DocumentSynthesisTimeoutException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message, diagnostic = ex.Diagnostic }, context.RequestAborted);
    }
    catch (InvalidOperationException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message }, context.RequestAborted);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !context.Response.HasStarted)
    {
        app.Logger.LogWarning(ex, "No se pudo leer un recurso del espacio local");
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new { error = "El espacio o el archivo original no está disponible para lectura." }, context.RequestAborted);
    }
});

if (accessPolicy is not null && OperatingSystem.IsWindows())
{
    WindowsIdentityAccess.UseWindowsIdentity(app, accessPolicy, identityLibrarySpace, activityJournal);
    Console.WriteLine($"Identidad Windows activa; política {AccessPolicy.Version} SHA256 {accessPolicy.Sha256}.");
}

if (activityJournal is not null && accessPolicy is null)
{
    var journalSpace = workbench.HasLibrary ? "library:" + workbench.LibraryIdForJournal : null;
    app.Use((context, next) => activityJournal.Observe(context, next, journalSpace));
}

if (editorialMode is "audience-a" or "audience-b")
{
    EditorialFixtureHosting.MapReaderPage(app);
    EditorialPublicationEndpoints.Map(app, knowledgeWorkspace, profileStateDirectory!, editorialMode, workbench);
    Console.WriteLine($"Lectura editorial de ensayo: http://{authority}/");
    app.Run();
    return 0;
}

if (federatedMode)
{
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        var allowed = path == "/api/workspace" || path == "/api/query-libraries"
            || path == "/api/library/query" || path.StartsWithSegments("/api/library-evidence");
        if (path.StartsWithSegments("/api") && !allowed)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new { error = "Ruta no disponible en modo federado." }, context.RequestAborted);
            return;
        }
        await next();
    });
}
// F7-H1: en la interfaz de producto la raíz abre Preguntar; el banco de pruebas sigue en /index.html.
if (productUi == "product" && !federatedMode)
    app.Use((context, next) =>
    {
        if (context.Request.Path == "/") context.Request.Path = "/ask.html";
        return next(context);
    });
app.UseDefaultFiles();
app.UseStaticFiles();

bool CanReadPackageSource(HttpContext http,string source) => accessPolicy is null || OperatingSystem.IsWindows() && RequestIdentity.Principal(http) is {} p && accessPolicy.RoleFor(p,"code:"+source) is >=AccessRole.Reader;
app.MapGet("/api/managed-code/{source}/business-packages",(string source,string snapshot,HttpContext http,CancellationToken token)=>
    businessPackages is null?Results.Ok(new{cases=Array.Empty<object>()}):Results.Ok(businessPackages.Catalog(source,snapshot,token,s=>CanReadPackageSource(http,s))));
app.MapGet("/api/managed-code/{source}/business-packages/{id}/screen",(string source,string id,string package,HttpContext http,CancellationToken token)=>{
    http.Response.Headers.CacheControl="no-store";
    if(businessPackages is null)return Results.NotFound(new{error="Evidencia no disponible."});
    try{return Results.Ok(businessPackages.Screen(id,package,token,s=>CanReadPackageSource(http,s),source));}
    catch(Exception e) when(e is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException){return Results.NotFound(new{error="Evidencia no disponible."});}
});

if (federatedMode)
{
    var federated = federatedWorkbench!;
    app.MapGet("/api/workspace", () => Results.Ok(new
    {
        mode = "federated",
        capabilities = new { federatedLibrarySearch = true }
    }));
    app.MapGet("/api/query-libraries", (CancellationToken cancellation) =>
    {
        try { return Results.Ok(federated.Catalog()); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch (Exception) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
    });
    app.MapPost("/api/library/query", (Func<HttpContext, Task<IResult>>)(http =>
    {
        if (http.Request.QueryString.HasValue || http.Request.Query.Count != 0)
            return Task.FromResult<IResult>(Results.BadRequest(new { error = "La consulta federada no admite parámetros en la URL." }));
        return OperateLibrary<FederatedLibraryQueryInput>(http, async (input, cancellation) =>
        {
            if (input.LibraryIds is not { Count: >= 1 and <= 4 }
                || input.LibraryIds.Any(id => string.IsNullOrEmpty(id) || id.Length > 64
                    || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                || input.LibraryIds.Distinct(StringComparer.Ordinal).Count() != input.LibraryIds.Count)
                return Results.BadRequest(new { error = "La selección federada debe incluir entre 1 y 4 IDs únicos." });
            if (input.LibraryIds.Any(id => !federatedLibraryIds.Contains(id, StringComparer.Ordinal)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try { return Results.Ok(await federated.QueryAsync(input, cancellation)); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = "La consulta federada contiene campos o límites inválidos." }); }
            catch (Exception)
            { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        });
    }));
    app.MapGet("/api/library-evidence/{libraryId}/{publicationId}/{evidenceId}",
        (string libraryId, string publicationId, string evidenceId, CancellationToken cancellation) =>
        {
            if (!federatedLibraryIds.Contains(libraryId, StringComparer.Ordinal))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try { return Results.Ok(federated.Citation(libraryId, publicationId, evidenceId, cancellation).View); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception) { return Results.NotFound(new { error = "La cita federada no está disponible." }); }
        });
    app.MapGet("/api/library-evidence/{libraryId}/{publicationId}/{evidenceId}/original",
        (string libraryId, string publicationId, string evidenceId, CancellationToken cancellation) =>
        {
            if (!federatedLibraryIds.Contains(libraryId, StringComparer.Ordinal))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try
            {
                var citation = federated.Citation(libraryId, publicationId, evidenceId, cancellation, includeOriginal: true);
                return citation.Original is null ? Results.NotFound(new { error = "El original federado no está disponible." })
                    : citation.Original.File(citation.View.ContentType, citation.View.FileDownloadName);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception) { return Results.NotFound(new { error = "El original federado no está disponible." }); }
        });
    app.Run();
    return 0;
}
if (editorialMode == "editor")
    EditorialPublicationEndpoints.Map(app, knowledgeWorkspace, profileStateDirectory!, editorialMode, workbench);
app.MapRemoteDatabaseAdministration(profileStateDirectory!, remoteDatabaseExecution);
HttpApiReadEndpoints.Map(app, httpApiReadService);
LoyaltyPeriodEndpoints.Map(app, loyaltyPeriodQuery, http => OperatingSystem.IsWindows() && accessPolicy is not null
    && RequestIdentity.Principal(http) is { ServiceGrants: null } person && accessPolicy.RoleFor(person, identityLibrarySpace ?? "*") >= AccessRole.Reader ? person.Sid : null);
if (httpApiReadService is not null) app.Lifetime.ApplicationStopped.Register(httpApiReadService.Dispose);
var pointsReadiness = PointsExampleEndpoints.MapWithVisual(app, pointsExampleEnabled, pointsVisualEvidence);
ConnectorEndpoints.Map(app, profileStateDirectory!, workbench, args);
InferenceSettingsEndpoints.Map(app, profileStateDirectory!, workbench, new DocumentInferenceProviders(omniIkLifetime), args);
if (remoteDatabaseCancellationFixture is { } cancellationFixture)
    app.MapGet("/api/remote-database/fixture/cancellation", () =>
        Results.Ok(new { entries = cancellationFixture.Probe.Read() }));
OperationalStatusEndpoints.Map(app, profileStateDirectory!, workbench.OperationalLibraryId);
WorkspaceBackupEndpoints.Map(app);
OperationsAuditEndpoints.Map(app, profileStateDirectory!, editorialMode == "editor", remoteDatabaseExecution);
app.MapGet("/api/workspace", () => workbench.Overview());
if (accessPolicy is not null && OperatingSystem.IsWindows())
{
    WindowsIdentityAccess.MapIdentity(app, accessPolicy, identityLibrarySpace);
    WindowsIdentityAccess.MapServiceCredentials(app, new ServiceCredentialStore(profileStateDirectory!));
    AdminConsoleEndpoints.Map(app, accessPolicy, identityLibrarySpace, managedCode, workbench);
    WindowsIdentityAccess.MapEditorial(app, knowledgeWorkspace, profileStateDirectory!, workbench, accessPolicy, identityLibrarySpace);
}
else app.MapGet("/api/identity", () => Results.Ok(new { enabled = false, mode = exposure is { OpenHttp: true } ? "abierto-sin-identidad" : "local-sin-identidad" }));
if (activityJournal is not null) ActivityJournal.Map(app, activityJournal);
if (businessOperations is not null && businessScopes is not null)
    BusinessOperationsEndpoints.Map(app, businessOperations, businessScopes,
        http => accessPolicy is null || OperatingSystem.IsWindows() && WindowsIdentityAccess.IsAdministrator(http, accessPolicy, identityLibrarySpace));
app.MapGet("/api/snapshot-fixtures", () => snapshotFixtures is null ? Results.Ok(new { enabled = false }) : Results.Ok(snapshotFixtures.Overview()));
if (snapshotFixtures is { } fixtures)
{
    app.MapGet("/api/snapshot-fixtures/{id}", (string id) => fixtures.GetOperation(id));
    Func<HttpContext, Task<IResult>> previewSnapshot = http => OperateLibrary<SnapshotPreviewRequest>(http,
        (input, _) => Task.FromResult(Results.Ok(fixtures.Preview(input.Revision, input.RequestId))), serialize: false);
    app.MapPost("/api/snapshot-fixtures/preview", previewSnapshot);
    app.MapPost("/api/snapshot-fixtures/{id}/advance", (string id, HttpContext http) => OperateLibrary<SnapshotEmptyRequest>(http,
        (_, _) => Task.FromResult(Results.Ok(fixtures.Advance(id))), serialize: false));
    app.MapPost("/api/snapshot-fixtures/{id}/confirm", (string id, HttpContext http) => OperateLibrary<SnapshotConfirmRequest>(http,
        (input, _) => Task.FromResult(Results.Ok(fixtures.Confirm(id, input.PreviewSha256))), serialize: false));
    app.MapPost("/api/snapshot-fixtures/{id}/cancel", (string id, HttpContext http) => OperateLibrary<SnapshotEmptyRequest>(http,
        (_, _) => Task.FromResult(Results.Ok(fixtures.Cancel(id))), serialize: false));
    app.MapPost("/api/snapshot-fixtures/{id}/resume", (string id, HttpContext http) => OperateLibrary<SnapshotEmptyRequest>(http,
        (_, _) => Task.FromResult(Results.Ok(fixtures.Resume(id))), serialize: false));
}
MapCodeRoutes(app.MapGroup("/api/code"));
var managedCodeRoutes = app.MapGroup("/api/managed-code/{source}");
MapCodeRoutes(managedCodeRoutes);
MapManagedExplorationRoutes(managedCodeRoutes);
managedCodeRoutes.MapGet("/build-jobs",(string source)=>codeJobs is null ? Results.Ok(new {enabled=false}) : Results.Ok(codeJobs.List(source)));
managedCodeRoutes.MapPost("/build-jobs",(string source,HttpContext http)=>OperateLibrary<CodeBuildJobInput>(http,(input,_)=>{Wire.Require(codeJobs is not null,"Cola no habilitada en este host.");return Task.FromResult(Results.Ok(codeJobs.Enqueue(source,input)));}));
managedCodeRoutes.MapPost("/build-jobs/{id}/resume",(string source,string id,HttpContext http)=>OperateLibrary<CodeBuildJobAction>(http,(input,_)=>{Wire.Require(codeJobs is not null,"Cola no habilitada.");return Task.FromResult(Results.Ok(codeJobs.Change(source,id,input,true)));}));
managedCodeRoutes.MapPost("/build-jobs/{id}/cancel",(string source,string id,HttpContext http)=>OperateLibrary<CodeBuildJobAction>(http,(input,_)=>{Wire.Require(codeJobs is not null,"Cola no habilitada.");return Task.FromResult(Results.Ok(codeJobs.Change(source,id,input,false)));}));

app.MapGet("/api/managed-code", () => managedCode.List());
app.MapGet("/api/managed-code/follow-ups/queue", (string? source, string? targetType, int? offset) =>
    managedCode.ReviewFollowUps(source, targetType, offset ?? 0));
app.MapGet("/api/managed-code/review/queue", (string? view, string? source, string? targetType, string? cursor,
    CancellationToken token) => managedCode.ReviewQueue(view ?? "unreviewed", source, targetType, cursor, token));
app.MapGet("/api/managed-code/{source}/history", (string source) => managedCode.History(source));
Func<HttpContext, Task<IResult>> changeCodeSource = http => OperateLibrary<CodeSourceChange>(http,
    (input, token) => Task.FromResult(Results.Ok(managedCode.Change(input, token))));
app.MapPost("/api/managed-code/change", changeCodeSource);
app.MapGet("/api/code-uploads", () => codeUploads.List());
app.MapGet("/api/code-uploads/{source}/history", (string source) => codeUploads.History(source));
app.MapGet("/api/code-uploads/{source}/compare", (string source, string? before, string? after, CancellationToken token) =>
    codeUploads.Compare(source, before ?? "", after ?? "", token));
app.MapPost("/api/code-uploads/{source}/maintenance/preview", (string source, HttpContext http) =>
    OperateLibrary<CodeUploadMaintenancePreviewInput>(http, (input, _) =>
        Task.FromResult(Results.Ok(codeUploads.PreviewMaintenance(source, input.Change, input.Profile)))));
app.MapPost("/api/code-uploads/{source}/maintenance/apply", (string source, HttpContext http) =>
    OperateLibrary<CodeUploadMaintenanceApplyInput>(http, (input, token) =>
        Task.FromResult(Results.Ok(codeUploads.ApplyMaintenance(source, input.Change, input.PreviewId, input.Profile, token)))));
Func<HttpContext, Task<IResult>> previewCodeUpload = http => ReceiveCodeUpload(http, confirm: false);
Func<HttpContext, Task<IResult>> confirmCodeUpload = http => ReceiveCodeUpload(http, confirm: true);
app.MapPost("/api/code-uploads/preview", previewCodeUpload);
app.MapPost("/api/code-uploads/confirm", confirmCodeUpload);
MapCodeRoutes(app.MapGroup("/api/code-uploads/{source}/revisions/{uploadRevision}/code"), inventoryWritable: true);
app.MapGet("/api/repository-code", () => repositoryCode?.List() ?? new
{
    configured = false, synchronizationEnabled = false, fixtureMode = false, sources = Array.Empty<object>()
});
if (repositoryCode is { } repositories)
{
    Func<HttpContext, Task<IResult>> previewRepositoryRegistration = http =>
        OperateLibrary<RepositoryRegistrationInput>(http, (input, _) => Task.FromResult(Results.Ok(repositories.PreviewRegistration(input))));
    Func<HttpContext, Task<IResult>> confirmRepositoryRegistration = http =>
        OperateLibrary<RepositoryRegistrationInput>(http, (input, token) => Task.FromResult(Results.Ok(repositories.ConfirmRegistration(input, token))));
    app.MapPost("/api/repository-code/registration/preview", previewRepositoryRegistration);
    app.MapPost("/api/repository-code/registration/confirm", confirmRepositoryRegistration);
    app.MapPost("/api/repository-code/{source}/maintenance/preview", (string source, HttpContext http) =>
        OperateLibrary<RepositoryMaintenancePreviewInput>(http, (input, _) =>
            Task.FromResult(Results.Ok(repositories.PreviewMaintenance(source, input.Change)))));
    app.MapPost("/api/repository-code/{source}/maintenance/apply", (string source, HttpContext http) =>
        OperateLibrary<RepositoryMaintenanceApplyInput>(http, (input, token) =>
            Task.FromResult(Results.Ok(repositories.ApplyMaintenance(source, input.Change, input.PreviewId, token)))));
    app.MapPost("/api/repository-code/{source}/maintenance/profile/preview", (string source, HttpContext http) =>
        OperateLibrary<RepositoryProfilePreviewInput>(http, (input, _) =>
            Task.FromResult(Results.Ok(repositories.PreviewProfile(source, input.Change, input.Profile)))));
    app.MapPost("/api/repository-code/{source}/maintenance/profile/apply", (string source, HttpContext http) =>
        OperateLibrary<RepositoryProfileApplyInput>(http, (input, token) =>
            Task.FromResult(Results.Ok(repositories.ApplyProfile(source, input.Change, input.Profile, input.PreviewId, token)))));
    app.MapGet("/api/repository-code/{source}/history", (string source) => repositories.History(source));
    app.MapGet("/api/repository-code/{source}/citation-diff", async (string source, string? before, string? after, int? limit, HttpContext http, CancellationToken token) =>
    {
        var revisions = RepositoryRevisions(http);
        if (delayFixtureCitationDiff && before is not null && after is not null)
            await RepositoryFixtureMode.WaitForCitationDiffAsync(token);
        return repositories.CitationDiff(source, before ?? "", after ?? "", limit, token, revisions.Source, revisions.Profile);
    });
    app.MapPost("/api/repository-code/{source}/preview", (string source, HttpContext http) =>
        OperateLibrary<RepositoryCodePreviewInput>(http, async (input, token) =>
            Results.Ok(await repositories.PreviewAsync(source, input, token)), serialize: false));
    app.MapPost("/api/repository-code/{source}/confirm", (string source, HttpContext http) =>
        OperateLibrary<RepositoryCodeConfirmInput>(http, (input, token) =>
            Task.Run(() => Results.Ok(repositories.Confirm(source, input, token)), token), serialize: false));
    var repositoryRoutes=app.MapGroup("/api/repository-code/{source}/snapshots/{repositorySnapshot}/code");
    MapCodeRoutes(repositoryRoutes, inventoryWritable: true);
    MapReadOnlyLineageRoutes(repositoryRoutes);
}
app.MapGet("/api/reviews", () => workbench.Reviews());
DocumentKnowledgeEndpoints.Map(app, knowledgeWorkspace, knowledgeEnabled);
KnowledgeCanonicalEndpoints.Map(app, knowledgeWorkspace, profileStateDirectory!, knowledgeEnabled);
DocumentEvaluationReadEndpoints.Map(app, knowledgeWorkspace, knowledgeEnabled);
app.MapGet("/api/reviews/{id:guid}", (Guid id) => workbench.Review(id));
app.MapGet("/api/reviews/{id:guid}/verified-export", (Guid id, CancellationToken cancellation) =>
    Results.Ok(workbench.ExportVerifiedReview(id, cancellation)));
app.MapGet("/api/citation-search", (HttpContext http, CancellationToken cancellation) =>
{
    var parameters = http.Request.Query;
    if (parameters.Keys.Any(key => key is not ("publication" or "q" or "evidence"))
        || !parameters.TryGetValue("publication", out var publication) || publication.Count != 1
        || !parameters.TryGetValue("q", out var query) || query.Count != 1
        || !parameters.TryGetValue("evidence", out var evidence) || evidence.Count is < 1 or > 8)
        return Results.BadRequest(new { error = "Indica una publicación, una consulta y entre una y ocho citas." });
    return Results.Ok(workbench.SearchCitations(publication[0] ?? "", query[0] ?? "",
        evidence.Select(id => id ?? "").ToList(), cancellation));
});
app.MapGet("/api/reviews/{left:guid}/compare/{right:guid}", (Guid left, Guid right) => workbench.CompareReviews(left, right));
app.MapPost("/api/reviews/{id:guid}/claims/{claimIndex:int}/judgments", (Guid id, int claimIndex, HttpContext http) =>
    OperateLibrary<ClaimJudgmentInput>(http, (input, token) => Task.FromResult(Results.Ok(workbench.SaveJudgment(id, claimIndex, input, token)))));
app.MapGet("/api/reviews/{id:guid}/evaluations", (Guid id) => workbench.ReviewEvaluations(id));
app.MapPost("/api/reviews/{id:guid}/evaluations", (Guid id, HttpContext http) =>
    OperateLibrary<ReviewEvaluationInput>(http, (input, token) => Task.FromResult(Results.Ok(workbench.EvaluateReview(id, input, token)))));
app.MapGet("/api/reviews/{id:guid}/evaluations/{evaluation}", (Guid id, string evaluation) => workbench.ReviewEvaluation(id, evaluation));
app.MapGet("/api/reviews/{left:guid}/compare/{right:guid}/evaluations",
    (Guid left, Guid right, string leftEvaluation, string rightEvaluation) =>
        workbench.CompareReviewEvaluations(left, right, leftEvaluation, rightEvaluation));
app.MapGet("/api/review-campaigns", (bool? historical) => workbench.ReviewCampaigns(historical == true));
Func<HttpContext, Task<IResult>> saveCampaign = http =>
    OperateLibrary<CampaignInput>(http, (input, token) => Task.FromResult(Results.Ok(workbench.SaveReviewCampaign(input, token))));
app.MapPost("/api/review-campaigns", saveCampaign);
app.MapGet("/api/review-campaigns/{id}", (string id, string? publicationId) => workbench.ReviewCampaign(id, publicationId));
app.MapGet("/api/review-campaigns/{id}/cases/{key}/review", (string id, string key, string? publicationId) =>
    workbench.ReviewCampaignCase(id, key, publicationId));
app.MapGet("/api/review-campaigns/{id}/judgment-updates", (string id) => workbench.CampaignJudgmentUpdates(id));
app.MapPost("/api/review-campaigns/{id}/judgment-cut/preview", (string id, HttpContext http) =>
    OperateLibrary<CampaignJudgmentCutInput>(http, (input, token) => Task.FromResult(Results.Ok(workbench.PreviewCampaignJudgments(id, input, token)))));
app.MapPost("/api/review-campaigns/{id}/judgment-cut", (string id, HttpContext http) =>
    OperateLibrary<CampaignJudgmentCutInput>(http, (input, token) => Task.FromResult(Results.Ok(workbench.SaveCampaignJudgments(id, input, token)))));
app.MapGet("/api/review-campaigns/{left}/compare/{right}", (string left, string right) => workbench.CompareReviewCampaigns(left, right));
VisualEvidenceEndpoints.MapQuery(app,workbench,authority,queryGate);
// F5 UX-H3: conversaciones de consulta por propietario; el administrador puede inspeccionar las de todos.
Func<HttpContext, bool> studioAdmin = http => accessPolicy is null || OperatingSystem.IsWindows() && WindowsIdentityAccess.IsAdministrator(http, accessPolicy, identityLibrarySpace);
workbench.UseCodeRelations(new CodeRelationQueries(managedCode,source=>
{
    if(accessPolicy is null)return true; // Existing loopback-only operator mode.
    var http=app.Services.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return OperatingSystem.IsWindows()&&http is not null&&RequestIdentity.Principal(http) is {} principal&&accessPolicy.RoleFor(principal,"code:"+source)>=AccessRole.Reader;
},queryRuntimeRelations));
PointsSourceReadinessEndpoints.Map(app, pointsReadiness, authority, studioAdmin);
if (profileStateDirectory is not null)
{
    var querySessions = new QuerySessionStore(profileStateDirectory) { Visibility = workbench.CitationVisibility };
    QuerySessionEndpoints.Map(app, workbench, querySessions, authority, queryGate, studioAdmin);
    // F5 UX-H5..H8: agentes, experiencias, flujos, alta guiada de espacio e invitaciones.
    var agents = new AgentCatalog(profileStateDirectory, workbench);
    var experiences = new ExperienceCatalog(profileStateDirectory, agents);
    AgentEndpoints.Map(app, agents, querySessions, authority, queryGate, studioAdmin);
    ExperienceEndpoints.Map(app, experiences, agents, querySessions, authority, queryGate, studioAdmin);
    FlowEndpoints.Map(app, new FlowCatalog(profileStateDirectory, workbench, queryGate), authority, studioAdmin);
    var spaceSetup = new SpaceSetup(profileStateDirectory, workbench, () => knowledgeWorkspace.DocumentLibraries().Select(l => l.Id));
    if (accessPolicy is not null && OperatingSystem.IsWindows()) StudioIdentity.Map(app, spaceSetup, profileStateDirectory, accessPolicy, authority);
    SpaceSetupEndpoints.Map(app, spaceSetup, authority, studioAdmin);
    // F6: piloto interno (salud, objetivos medidos, puerta de promoción, retención y exportación de registros).
    PilotEndpoints.Map(app, new PilotService(profileStateDirectory, workbench, activityJournal, OperatingSystem.IsWindows() ? accessPolicy?.SourcePath : null),
        activityJournal, authority, studioAdmin);
}
// F7: consulta de producto, alta en un paso, configuración en pantalla y MCP por HTTP.
if (profileStateDirectory is not null && productSettings is not null)
{
    Func<HttpContext, bool> productContributor = http => accessPolicy is null || OperatingSystem.IsWindows()
        && RequestIdentity.Principal(http) is { } principal && accessPolicy.RoleFor(principal, identityLibrarySpace ?? "*") >= AccessRole.Contributor;
    var teamMemory = new TeamMemoryStore(profileStateDirectory);
    var product = new ProductContext
    {
        Workbench = workbench, Settings = productSettings, Authority = authority, Port = port, Gate = queryGate,
        IsAdmin = studioAdmin, CanContribute = productContributor, IdentityEnabled = accessPolicy is not null, Ui = productUi,
        McpEnabled = mcpEnabled, NetworkAuthority = exposure is { OpenHttp: false } ? exposure.PublicAuthority : null, BusinessExample = businessOperations is not null,
        ActivityJournal = activityJournal is not null,
        Quality = workbench.HasLibrary ? new(new QualityStore(profileStateDirectory), workbench, queryGate, teamMemory) : null,
        Memory = new(teamMemory, workbench, accessPolicy is not null,
            // Cada fuente de código tiene su propio permiso: sin él, la evidencia se ve como «sin comprobar».
            new(code?.Root, managedCode, repositoryCode, (http, source) => accessPolicy is null || OperatingSystem.IsWindows()
                && RequestIdentity.Principal(http) is { } reader && accessPolicy.RoleFor(reader, "code:" + source) is not null))
    };
    ProductEndpoints.Map(app, product);
    if (mcpEnabled) McpHttpEndpoint.Map(app, product);
}
if (workbench.ManagesLibrary || snapshotFixtures is not null)
{
    Func<HttpContext, Task<IResult>> access = http =>
        OperateLibrary<LibraryAccessInput>(http, (input, _) => Task.FromResult(Results.Ok(workbench.ChangeAccess(input))));
    app.MapPost("/api/library/access", access);
}
if (workbench.HasLibrary && snapshotFixtures is null)
{
    // DAT-022: los campos de seguridad solo se devuelven a administradores (modo local sin identidad: el usuario del equipo).
    app.MapGet("/api/library/resources/{resourceId}/catalog", (string resourceId, HttpContext http) => Results.Ok(workbench.ResourceCatalog(resourceId,
        accessPolicy is null || OperatingSystem.IsWindows() && WindowsIdentityAccess.IsAdministrator(http, accessPolicy, identityLibrarySpace))));
    app.MapGet("/api/library/coherence", () => Results.Ok(workbench.LibraryCoherence()));
    app.MapGet("/api/library/extraction-strategies", () => Results.Ok(Workspace.ExtractionStrategies()));
    app.MapGet("/api/library/resources/{resourceId}/fidelity", (string resourceId) => Results.Ok(workbench.ResourceFidelity(resourceId)));
    app.MapPost("/api/library/eligibility/preview", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<EligibilityInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.PreviewEligibility(input))))));
    app.MapGet("/api/library/schema", () => Results.Ok(new { schema = workbench.ResourceSchema(), roles = Workspace.ResourceSchemaRoles }));
    app.MapGet("/api/library/tag-sets", () => Results.Ok(workbench.ResourceTagSets()));
    app.MapGet("/api/library/duplicates", () => Results.Ok(workbench.ResourceDuplicates()));
    // F5 UX-H2: lista filtrable y paginada, y original frente a extracción.
    app.MapGet("/api/library/resources", (string? text, string? extension, string? tagSet, string? tag, bool? untagged, string? sort, int? page, int? pageSize) =>
        Results.Ok(workbench.ListResources(new ResourceListFilter(text, extension, tagSet, tag, untagged), sort, page, pageSize)));
    app.MapGet("/api/library/resources/{resourceId}/compare", (string resourceId, int? offset, int? limit) =>
        Results.Ok(workbench.CompareResource(resourceId, offset, limit)));
    ResourceExtrasEndpoints.MapRead(app, workbench);
}
if (workbench.ManagesLibrary)
{
    app.MapPost("/api/library/resources/{resourceId}/fields", (string resourceId, HttpContext http) => OperateLibrary<ResourceFieldInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.SetResourceField(resourceId, input, RequestIdentity.Author(http))))));
    app.MapPost("/api/library/resources/{resourceId}/tags", (string resourceId, HttpContext http) => OperateLibrary<ResourceTagInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.SetResourceTag(resourceId, input, RequestIdentity.Author(http))))));
    app.MapPost("/api/library/resources/batch", (Func<HttpContext, Task<IResult>>)(http =>
    {
        ResourceExtrasEndpoints.RaiseBodyLimit(http, ResourceExtrasEndpoints.BatchBodyLimit);
        return OperateLibrary<ResourceBatchInput>(http, (input, _) => Task.FromResult(Results.Ok(workbench.BatchResources(input, RequestIdentity.Author(http)))));
    }));
    app.MapPost("/api/library/resources/batch-access", (Func<HttpContext, Task<IResult>>)(http =>
    {
        ResourceExtrasEndpoints.RaiseBodyLimit(http, ResourceExtrasEndpoints.BatchBodyLimit);
        return OperateLibrary<ResourceAccessBatchInput>(http, (input, _) => Task.FromResult(Results.Ok(workbench.BatchAccess(input))));
    }));
    ResourceExtrasEndpoints.MapWrite(app, workbench, authority);
    app.MapPost("/api/library/resources/{resourceId}/thumbnail/remove", (string resourceId, HttpContext http) => OperateLibrary<ResourceThumbnailRemoveInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.SetResourceThumbnail(resourceId, input.ExpectedRevision ?? -1, null, RequestIdentity.Author(http))))));
    app.MapPost("/api/library/resources/{resourceId}/annotations", (string resourceId, HttpContext http) => OperateLibrary<ResourceAnnotationInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.AddResourceAnnotation(resourceId, input, RequestIdentity.Author(http))))));
    app.MapPost("/api/library/schema/preview", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<ResourceSchemaInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.PreviewResourceSchema(input))))));
    app.MapPost("/api/library/schema/apply", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<ResourceSchemaInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.ApplyResourceSchema(input))))));
    app.MapPost("/api/library/resources/{resourceId}/derive-summary", (string resourceId, HttpContext http) => OperateLibrary<DeriveSummaryInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.DeriveSummary(resourceId, input)))));
    app.MapPost("/api/library/eligibility/derive-summary", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<EligibilityDeriveInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.DeriveForEligible(input))))));
    app.MapPost("/api/library/enrichment/classify", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<ClassifyInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.Classify(input))))));
    app.MapPost("/api/library/enrichment/synthetic-questions", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<SyntheticQuestionsInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.SyntheticQuestions(input))))));
    app.MapPost("/api/library/enrichment/entities", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<EntityCandidatesInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.EntityCandidates(input))))));
    app.MapPost("/api/library/tag-sets/define", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<ResourceTagSetInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.DefineResourceTagSet(input))))));
}
if (workbench.ManagesLibrary)
    app.MapPost("/api/library/read-audiences", (Func<HttpContext, Task<IResult>>)(http => OperateLibrary<LibraryReadAudiencesInput>(http,
        (input, _) => Task.FromResult(Results.Ok(workbench.ChangeReadAudiences(input))))));
if (workbench.ManagesLibrary)
{
    Func<HttpContext, IResult> getIngestionBudget = http =>
    {
        if (http.Request.QueryString.HasValue || http.Request.Query.Count != 0)
            return Results.BadRequest(new { error = "La configuración de presupuesto no admite parámetros en la URL." });
        return Results.Ok(workbench.IngestionBudget());
    };
    app.MapGet("/api/library/ingestion-budget", getIngestionBudget);
    Func<HttpContext, Task<IResult>> ingestionBudgetPreview = http =>
    {
        if (http.Request.QueryString.HasValue || http.Request.Query.Count != 0)
            return Task.FromResult<IResult>(Results.BadRequest(new { error = "La vista previa de presupuesto no admite parámetros en la URL." }));
        return OperateLibrary<LibraryIngestionBudgetPreviewInput>(http, (input, token) =>
            Task.Run<IResult>(() =>
            {
                try { return Results.Ok(workbench.PreviewIngestionBudget(input.Change)); }
                catch (LibraryIngestionBudgetException ex) { return BudgetProblem(ex); }
            }, token));
    };
    Func<HttpContext, Task<IResult>> ingestionBudgetApply = http =>
    {
        if (http.Request.QueryString.HasValue || http.Request.Query.Count != 0)
            return Task.FromResult<IResult>(Results.BadRequest(new { error = "La aplicación de presupuesto no admite parámetros en la URL." }));
        return OperateLibrary<LibraryIngestionBudgetApplyInput>(http, (input, token) =>
            Task.Run<IResult>(() =>
            {
                try { return Results.Ok(workbench.ApplyIngestionBudget(input.Change, input.PreviewId)); }
                catch (LibraryIngestionBudgetException ex) { return BudgetProblem(ex); }
            }, token));
    };
    app.MapPost("/api/library/ingestion-budget/preview", ingestionBudgetPreview);
    app.MapPost("/api/library/ingestion-budget/apply", ingestionBudgetApply);

    IResult BudgetProblem(LibraryIngestionBudgetException ex)
    {
        var status = ex.Code == "budget_invalid" ? StatusCodes.Status400BadRequest : StatusCodes.Status409Conflict;
        var message = ex.Code switch
        {
            "budget_invalid" => "El presupuesto indicado no es válido.",
            "budget_stale" => "La revisión o vista previa cambió. Consulta el estado y vuelve a previsualizar.",
            "budget_operation_conflict" => "El identificador de operación ya se usó con otros datos.",
            "budget_history_full" => "El historial de configuración alcanzó su capacidad.",
            "budget_readonly" => "La configuración de presupuesto no se puede modificar en este modo.",
            _ => "No fue posible aplicar la configuración de presupuesto."
        };
        return Results.Json(new { error = ex.Code, message }, statusCode: status);
    }

    Func<HttpContext, Task<IResult>> sync = http =>
        OperateLibrary<LibrarySyncInput>(http, async (input, token) =>
        {
            try { return Results.Ok(await workbench.SyncWithProductCardsAsync(input, token)); }
            catch (Exception ex)
            {
                var mapped = MapLibraryPdfError(ex, hasPdfTokens: input.PdfPreviewTokens is { Count: > 0 });
                if (mapped is not null) return mapped;
                throw;
            }
        });
    app.MapPost("/api/library/sync", sync);
    app.MapGet("/api/library/maintenance", () => workbench.Maintenance());
    app.MapGet("/api/library/maintenance/files", (CancellationToken token) => workbench.MaintenanceFiles(token));
    app.MapGet("/api/library/maintenance/refresh", (HttpContext http, CancellationToken token) =>
    {
        var query = http.Request.Query;
        var structuredPdf = false;
        if (query.Keys.Any(key => !string.Equals(key, "structuredPdf", StringComparison.Ordinal)))
            return Results.BadRequest(new { error = "structuredPdf debe ser una única opción true o false." });
        if (query.TryGetValue("structuredPdf", out var values))
        {
            if (values.Count != 1 || values[0] is not ("true" or "false"))
                return Results.BadRequest(new { error = "structuredPdf debe ser una única opción true o false." });
            structuredPdf = values[0] == "true";
        }
        return Results.Ok(workbench.PreviewRefresh(token, structuredPdf));
    });
    Func<HttpContext, Task<IResult>> pdfPreview = PreviewLibraryPdfRequest;
    app.MapPost("/api/library/maintenance/refresh/pdf-preview", pdfPreview);
    Func<HttpContext, Task<IResult>> maintenancePreview = http => OperateLibrary<LibraryMaintenanceInput>(http,
        (input, token) => Task.Run(() => Results.Ok(workbench.Maintain(input, false, token)), token));
    Func<HttpContext, Task<IResult>> maintenanceApply = http => OperateLibrary<LibraryMaintenanceInput>(http,
        (input, token) => Task.Run(() => Results.Ok(workbench.Maintain(input, true, token)), token));
    Func<HttpContext, Task<IResult>> upload = UploadDocuments;
    Func<HttpContext, Task<IResult>> archivePreview = PreviewDocumentArchive;
    Func<HttpContext, Task<IResult>> archiveImport = ImportDocumentArchive;
    app.MapPost("/api/library/maintenance/preview", maintenancePreview);
    app.MapPost("/api/library/maintenance/apply", maintenanceApply);
    app.MapPost("/api/library/maintenance/upload", upload);
    app.MapPost("/api/library/maintenance/archive-preview", archivePreview);
    app.MapPost("/api/library/maintenance/archive-import", archiveImport);
}
if(workbench.ManagesLibrary)
    app.MapPost("/api/library/maintenance/pdf-figures", (Func<HttpContext,Task<IResult>>)(http=>OperateLibrary<PdfFigureIngestInput>(http,async(input,token)=>Results.Ok(await workbench.IngestPdfFigures(input,token)))));
VisualEvidenceEndpoints.MapReadOnly(app,workbench);
VisualEvidenceEndpoints.MapCaptureIngest(app,workbench,authority,queryGate);
app.MapGet("/api/evidence/{resultId}/{evidenceId}", (string resultId, string evidenceId, int? sourcePage,string? sourceVersion,CancellationToken cancellation) =>
{
    Wire.Require(sourceVersion is null||sourcePage.HasValue,"La versión requiere un localizador de página.");
    return Results.Ok(sourcePage.HasValue?workbench.SourcePageCitation(resultId,evidenceId,sourcePage.Value,cancellation,sourceVersion):workbench.Evidence(resultId, evidenceId, cancellation).View);
});
PdfOriginalEndpoints.Map(app,workbench);
app.MapGet("/api/evidence/{resultId}/{evidenceId}/docx", (string resultId, string evidenceId, CancellationToken cancellation) =>
{
    var evidence = workbench.EvidenceOriginal(resultId, evidenceId, cancellation);
    Wire.Require(evidence.View.Docx is not null && evidence.Original is not null, "Esta cita no apunta a un documento Word verificable.");
    return evidence.Original.File("application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        SafeDocxDownloadName(evidence.View.UnitPath));
});
app.MapGet("/api/evidence/{resultId}/{evidenceId}/csv", (string resultId, string evidenceId, CancellationToken cancellation) =>
{
    var evidence = workbench.EvidenceOriginal(resultId, evidenceId, cancellation);
    Wire.Require(evidence.View.Csv is not null && evidence.Original is not null, "Esta cita no apunta a un CSV verificable.");
    return evidence.Original.File("text/csv; charset=utf-8", SafeCsvDownloadName(evidence.View.UnitPath));
});
app.MapGet("/api/evidence/{resultId}/{evidenceId}/xlsx", (string resultId, string evidenceId, HttpContext http, CancellationToken cancellation) =>
{
    var evidence = workbench.EvidenceOriginal(resultId, evidenceId, cancellation);
    Wire.Require(evidence.View.Xlsx is not null && evidence.Original is not null, "Esta cita no apunta a un XLSX verificable.");
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers.XContentTypeOptions = "nosniff";
    return evidence.Original.File("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "documento.xlsx");
});
app.MapGet("/api/evidence/{resultId}/{evidenceId}/text", (string resultId, string evidenceId, HttpContext http, CancellationToken cancellation) =>
{
    var evidence = workbench.EvidenceOriginal(resultId, evidenceId, cancellation);
    Wire.Require(!evidence.View.Page.HasValue && evidence.View.Docx is null && evidence.View.Csv is null && evidence.View.Xlsx is null, "Esta cita no apunta a texto plano.");
    http.Response.Headers.ContentDisposition = "inline";
    return evidence.Original!.File("text/plain; charset=utf-8");
});

Console.WriteLine($"Interfaz RAG local: http://{authority}/");
app.Run();
return 0;

static string SafeDocxDownloadName(string unitPath)
{
    var stem = Path.GetFileNameWithoutExtension(unitPath);
    var safeStem = new string(stem.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '-' or '_' or '(' or ')')
        .Take(100).ToArray()).Trim();
    if (safeStem.Length == 0) safeStem = "documento";
    return safeStem + ".docx";
}

static string SafeCsvDownloadName(string unitPath)
{
    var stem = Path.GetFileNameWithoutExtension(unitPath);
    var safeStem = new string(stem.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '-' or '_' or '(' or ')')
        .Take(100).ToArray()).Trim();
    if (safeStem.Length == 0) safeStem = "documento";
    return safeStem + ".csv";
}

static IResult DocxInputProblem(DocumentDocxInputException exception)
{
    var message = exception.Code switch
    {
        "DOCX_INVALID_PACKAGE" => "El paquete Word no es v\u00e1lido; no se incorpor\u00f3.",
        "DOCX_UNSUPPORTED_STRUCTURE" => "El documento Word contiene elementos fuera del subconjunto admitido de p\u00e1rrafos y celdas simples; no se incorpor\u00f3. El c\u00f3digo no identifica qu\u00e9 elemento lo provoc\u00f3.",
        "DOCX_BUDGET_EXCEEDED" => "El documento Word supera los l\u00edmites del extractor; no se incorpor\u00f3.",
        _ => "El documento Word no pudo verificarse y no se incorpor\u00f3."
    };
    return Results.BadRequest(new { error = exception.Code, message });
}

static IResult CsvInputProblem(DocumentCsvInputException exception)
{
    var code = exception.Code switch
    {
        "CSV_INVALID_FORMAT" => "CSV_INVALID_FORMAT",
        "CSV_UNSUPPORTED_ENCODING" => "CSV_UNSUPPORTED_ENCODING",
        "CSV_BUDGET_EXCEEDED" => "CSV_BUDGET_EXCEEDED",
        _ => "CSV_INVALID_FORMAT"
    };
    var message = code switch
    {
        "CSV_INVALID_FORMAT" => "El CSV no respeta el formato admitido; no se incorporó.",
        "CSV_UNSUPPORTED_ENCODING" => "El CSV debe estar codificado en UTF-8; no se incorporó.",
        _ => "El CSV supera los límites del extractor; no se incorporó."
    };
    return Results.BadRequest(new { error = code, message });
}

object Code(HttpContext http, Func<CodeWorkbench, CodeSourceRevision?, object> action, bool writing = false)
{
    if (http.Request.RouteValues["source"] is not string source)
    {
        Wire.Require(!writing || !code.ReadOnlyAnalysis, "La copia de análisis montada está en solo lectura.");
        return action(code, null);
    }
    if (http.Request.RouteValues["repositorySnapshot"] is string repositorySnapshot)
    {
        var revisions = RepositoryRevisions(http, writing);
        return repositoryCode!.Use(source, repositorySnapshot, revisions.Source, revisions.Profile,
            (workbench, configuration) =>
            {
                Wire.Require(!writing || !workbench.ReadOnlyAnalysis, "La copia de análisis montada está en solo lectura.");
                return action(workbench, configuration);
            });
    }
    int? expected = null;
    if (writing)
    {
        Wire.Require(int.TryParse(http.Request.Query["configuration"], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value > 0, "Indica la revisión de configuración de la fuente.");
        expected = value;
    }
    if (http.Request.RouteValues["uploadRevision"] is string uploadRevision)
        return codeUploads.Use(source, uploadRevision, (workbench, configuration) =>
        {
            Wire.Require(!writing || !workbench.ReadOnlyAnalysis, "La copia de análisis montada está en solo lectura.");
            var currentConfiguration = configuration.AnalysisProfileExplicit == true
                ? configuration.ConfigurationRevision : configuration.Number;
            Wire.Require(!expected.HasValue || expected.Value == currentConfiguration,
                "La configuración de la carga cambió; actualiza y previsualiza otra vez.");
            return action(workbench, configuration);
        });
    return managedCode.Use(source, expected, (workbench, configuration) =>
    {
        Wire.Require(!writing || !workbench.ReadOnlyAnalysis, "La copia de análisis montada está en solo lectura.");
        return action(workbench, configuration);
    });
}

async Task<T> ManagedCodeAsync<T>(HttpContext http,
    Func<CodeWorkbench, CodeSourceRevision, Task<T>> action)
{
    var source = http.Request.RouteValues["source"] as string;
    Wire.Require(source is not null,
        "La síntesis generativa solo está disponible para fuentes administradas.");
    Wire.Require(int.TryParse(http.Request.Query["configuration"], NumberStyles.None,
        CultureInfo.InvariantCulture, out var expected) && expected > 0,
        "Indica la revisión de configuración de la fuente.");
    return await managedCode.UseAsync(source!, expected, (workbench, configuration) =>
    {
        Wire.Require(!workbench.ReadOnlyAnalysis, "La copia de análisis montada está en solo lectura.");
        return action(workbench, configuration);
    }).ConfigureAwait(false);
}

(int? Source, int? Profile) RepositoryRevisions(HttpContext http, bool required = false)
{
    int? Read(string key)
    {
        if (!http.Request.Query.TryGetValue(key, out var values)) return null;
        Wire.Require(values.Count == 1 && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out _),
            $"Indica una única revisión positiva para {key}.");
        var value = int.Parse(values[0]!, NumberStyles.None, CultureInfo.InvariantCulture);
        Wire.Require(value > 0, $"Indica una revisión positiva para {key}.");
        return value;
    }
    var source = Read("sourceRevision");
    var compatibility = Read("configuration");
    var profile = Read("profileRevision");
    Wire.Require(!source.HasValue || !compatibility.HasValue || source == compatibility,
        "sourceRevision y configuration deben indicar la misma revisión de origen.");
    Wire.Require(!source.HasValue || profile.HasValue,
        "sourceRevision requiere profileRevision para fijar la selección del repositorio.");
    source ??= compatibility;
    Wire.Require(!profile.HasValue || source.HasValue,
        "profileRevision requiere sourceRevision o su alias configuration.");
    Wire.Require(!required || source.HasValue && profile.HasValue,
        "Indica sourceRevision y profileRevision para operar sobre el código del repositorio.");
    return (source, profile);
}

void MapCodeRoutes(RouteGroupBuilder group, bool inventoryWritable = true)
{
    DocumentCodeEvidenceEndpoints.Map(group, knowledgeWorkspace, workbench, knowledgeEnabled,
        (http, action) => Code(http, action));
    CodeDiscoveryEndpoints.Map(group, (http, action) => Code(http, action));
    group.MapGet("", (HttpContext http) =>
    {
        if (http.Request.RouteValues["repositorySnapshot"] is string snapshot
            && http.Request.RouteValues["source"] is string source)
        {
            var revisions = RepositoryRevisions(http);
            return repositoryCode!.Catalog(source, snapshot, revisions.Source, revisions.Profile);
        }
        return Code(http, (w, config) => w.Catalog(config));
    });
    group.MapGet("/revisions/{id}", (HttpContext http, string id, int? page, string? filter) => Code(http, (w, _) => w.Revision(id, page, filter)));
    group.MapGet("/revisions/{id}/unit", (HttpContext http, string id, string path, int? page) => Code(http, (w, _) => w.Unit(id, path, page)));
    group.MapGet("/revisions/{id}/symbols", (HttpContext http, string id, string? q, int? page) => Code(http, (w, _) => w.Symbols(id, q, page)));
    group.MapGet("/revisions/{id}/symbols/{symbol}", (HttpContext http, string id, string symbol, int? page) => Code(http, (w, _) => w.Symbol(id, symbol, page)));
    group.MapGet("/diff", (HttpContext http, string before, string after, int? page) => Code(http, (w, _) => w.Diff(before, after, page)));
    group.MapGet("/evidence/{snapshot}/{id}", (HttpContext http, string snapshot, string id, CancellationToken token) =>
        Code(http, (w, config) => w.Evidence(snapshot, id, token, config)));
    Func<HttpContext, Task<IResult>> preview = http => OperateLibrary<CodeInventoryInput>(http, (input, token) =>
        Task.Run(() => Results.Ok(InventoryCode(http, input, token, preview: true)), token));
    Func<HttpContext, Task<IResult>> inventory = http => OperateLibrary<CodeInventoryInput>(http, (input, token) =>
        Task.Run(() => Results.Ok(InventoryCode(http, input, token, preview: false)), token));
    Func<HttpContext, Task<IResult>> run = http => RunCode(http, symbols: false);
    Func<HttpContext, Task<IResult>> symbols = http => RunCode(http, symbols: true);
    Func<HttpContext, Task<IResult>> retry = http => OperateLibrary<CodeRetryInput>(http, (input, token) =>
        Task.FromResult(Results.Ok(Code(http, (w, config) =>
        {
            RequireExplicitAnalysisProfile(config);
            if (config is not null) w.RequireConfiguredProfile(input.SnapshotId, config);
            return w.Retry(input, token);
        }, writing: true))));
    if (inventoryWritable)
    {
        group.MapPost("/inventory/preview", preview);
        group.MapPost("/inventory", inventory);
    }
    group.MapPost("/run", run);
    group.MapPost("/symbols/run", symbols);
    group.MapPost("/retry", retry);
}

void MapReadOnlyLineageRoutes(RouteGroupBuilder group)
{
    const string lineage="/revisions/{id}/lineage";
    group.MapGet(lineage, (HttpContext http, string id, long generation) => Code(http, (w, c) => w.LineageCatalog(id, generation, c)));
    group.MapGet(lineage + "/{resultId}/nodes", (HttpContext http, string id, string resultId, long generation, string? q, int? offset, int? take) =>
        Code(http, (w, c) => w.LineageNodes(id, generation, resultId, q, offset ?? 0, take ?? 50, c)));
    group.MapGet(lineage + "/{resultId}/walk", (HttpContext http, string id, string resultId, long generation, string from, string? to, string? direction, int? maxDepth, CancellationToken cancellation) =>
        Code(http, (w, c) => w.LineageWalk(id, generation, resultId, from, to, direction ?? "outgoing", maxDepth ?? 20, c, cancellation)));
}

void MapManagedExplorationRoutes(RouteGroupBuilder group)
{
    const string exploration = "/revisions/{id}/exploration";
    const string evidenceAudits = "/revisions/{id}/evidence-audits";
    group.MapGet(evidenceAudits, (HttpContext http, string id, long generation) => Code(http, (w,c) => w.PackageAuditCatalog(id,generation,c)));
    group.MapGet(evidenceAudits + "/results/{resultId}", (HttpContext http,string id,string resultId,long generation,int? offset) => Code(http,(w,c) => w.PackageAuditDetails(id,generation,resultId,offset ?? 0,c)));
    group.MapPost(evidenceAudits + "/prepare", (HttpContext http,string id) => OperateLibrary<CodeEvidenceAuditPrepare>(http,
        (input,token) => Task.Run(() => Results.Ok(Code(http,(w,c) => w.PreparePackageAudit(id,input,c),writing:true)),token)));
    group.MapPost(evidenceAudits + "/plans/{planId}/run", (HttpContext http,string id,string planId) => OperateLibrary<CodePackageComparisonRun>(http,
        (input,token) => Task.Run(() => Results.Ok(Code(http,(w,c) => w.RunPackageAudit(id,planId,input,c,token),writing:true)),token)));
    const string comparisons = "/revisions/{id}/package-comparisons";
    group.MapGet(comparisons, (HttpContext http, string id, long generation, int? offset) => Code(http, (w, c) => w.PackageComparisonCatalog(id, generation, offset ?? 0, c)));
    group.MapGet(comparisons + "/results/{resultId}", (HttpContext http, string id, string resultId, long generation, int? offset) => Code(http, (w, c) => w.PackageComparisonDetails(id, generation, resultId, offset ?? 0, c)));
    group.MapPost(comparisons + "/prepare", (HttpContext http, string id) => OperateLibrary<CodePackageComparisonPrepare>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.PreparePackageComparison(id, input, c), writing: true)), token)));
    group.MapPost(comparisons + "/plans/{planId}/run", (HttpContext http, string id, string planId) => OperateLibrary<CodePackageComparisonRun>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.RunPackageComparison(id, planId, input, c, token), writing: true)), token)));
    const string evaluations = "/revisions/{id}/evaluations";
    group.MapGet("/revisions/{id}/data-origins", (HttpContext http, string id, long generation, string moduleMapId,
        int? maxStates, int? maxRelations, int? offset, int? take, string? q, string? expectedId, string? originId, string? targetNodeId, CancellationToken cancellation) =>
        Code(http, (w, c) => w.DataOrigins(id, generation, moduleMapId, maxStates ?? 10000, maxRelations ?? 50000,
            offset ?? 0, take ?? 50, q, expectedId, originId, targetNodeId, c, cancellation)));
    group.MapGet("/revisions/{id}/lineage-tasks", (HttpContext http, string id, long generation, int? offset, string? q, bool? onlyProblems) =>
        Code(http, (w, c) => w.LineageTasks(id, generation, offset ?? 0, q, onlyProblems ?? true, c)));
    group.MapPost("/revisions/{id}/lineage-tasks/{taskId}/retry", (HttpContext http, string id, string taskId) => OperateLibrary<CodeLineageRetry>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.RetryLineageTask(id, taskId, input, c, token), writing: true)), token)));
    group.MapGet("/revisions/{id}/includes-tasks", (HttpContext http, string id, long generation, int? offset, string? q, bool? onlyProblems) =>
        Code(http, (w, c) => w.IncludesTasks(id, generation, offset ?? 0, q, onlyProblems ?? true, c)));
    group.MapPost("/revisions/{id}/includes-tasks/{taskId}/retry", (HttpContext http, string id, string taskId) => OperateLibrary<CodeIncludesRetry>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.RetryIncludesTask(id, taskId, input, c, token), writing: true)), token)));
    group.MapGet("/revisions/{id}/candidate-search", (HttpContext http,string id,long generation,string query,int? resultIndex,int? candidateIndex,string? queryId,string? reportId,int? take,CancellationToken cancellation) =>
        Code(http,(w,c)=>w.SearchCandidates(id,generation,query,resultIndex??0,candidateIndex??0,queryId,reportId,take??25,c,cancellation)));
    group.MapGet("/revisions/{id}/error-flow", (HttpContext http,string id,long generation) => Code(http,(w,c)=>w.ErrorFlowCatalog(id,generation,c)));
    group.MapPost("/revisions/{id}/error-flow/build", (HttpContext http,string id) => OperateLibrary<CodeErrorFlowBuild>(http,
        (input,token)=>Task.Run(()=>Results.Ok(Code(http,(w,c)=>w.BuildErrorFlow(id,input,c,token),writing:true)),token)));
    group.MapGet("/revisions/{id}/error-flow/{mapId}/units", (HttpContext http,string id,long generation,string mapId,int? offset,string? q) =>
        Code(http,(w,c)=>w.ErrorFlowUnits(id,generation,mapId,offset??0,q,c)));
    group.MapGet("/revisions/{id}/error-flow/{mapId}", (HttpContext http,string id,long generation,string mapId,string unitPath,int? offset,int? take,CancellationToken cancellation) =>
        Code(http,(w,c)=>w.ErrorFlowPage(id,generation,mapId,unitPath,offset??0,take??25,c,cancellation)));
    group.MapGet("/revisions/{id}/parameter-files", (HttpContext http, string id, long generation, int? offset) =>
        Code(http, (w, c) => w.ParameterCatalog(id, generation, offset ?? 0, c)));
    group.MapPost("/revisions/{id}/parameter-files/inspect", (HttpContext http, string id) => OperateLibrary<CodeParameterSelection>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.InspectParameters(id, input, c, token))), token)));
    group.MapGet("/revisions/{id}/text-search", (HttpContext http, string id, long generation, string query, string? pathFilter,
        bool? caseSensitive, int? unitIndex, int? matchOffset, string? queryId, CancellationToken cancellation) =>
        Code(http, (w, c) => w.SearchText(id, generation, query, pathFilter, caseSensitive ?? false, unitIndex, matchOffset, queryId, c, cancellation)));
    group.MapGet("/revisions/{id}/physical-context", (HttpContext http, string id, long generation, string unitPath,
        long byteOffset, int byteLength, string rangeSha256, int? beforeLines, int? afterLines, int? maxChars, CancellationToken cancellation) =>
        Code(http, (w, c) => w.PhysicalContext(id, generation, unitPath, byteOffset, byteLength, rangeSha256,
            beforeLines ?? 3, afterLines ?? 5, maxChars ?? 2048, c, cancellation)));
    group.MapGet("/revisions/{id}/schemas/change-uses", (HttpContext http, string id, long generation, string beforeId, string afterId,
        string side, string objectId, bool? includeFields, int? offset, bool? allowProfileChange, bool? allowSelectionChange, CancellationToken cancellation) =>
        Code(http, (w, c) => w.SchemaChangeUses(id, generation, beforeId, afterId, side, objectId, includeFields ?? false, offset ?? 0,
            allowProfileChange ?? false, allowSelectionChange ?? false, c, cancellation)));
    group.MapPost("/revisions/{id}/lineage/workflow", (HttpContext http,string id) => OperateLibrary<CodeLineageInputs>(http,
        (input,token) => Task.Run(() => Results.Ok(Code(http,(w,c) => w.RunLineageWorkflow(id,input,c,token),writing:true)),token)));
    group.MapGet("/revisions/{id}/symbols/{symbol}/dependencies", (HttpContext http,string id,string symbol,long generation,string? direction,int? maxDepth,int? maxNodes,CancellationToken cancellation) =>
        Code(http,(w,c) => w.SymbolDependencies(id,generation,symbol,direction??"incoming",maxDepth??8,maxNodes??50,c,cancellation)));
    group.MapPost("/revisions/{id}/lineage-tasks/recovery-plan", (HttpContext http,string id) => OperateLibrary<CodeRecoveryPlanInput>(http,
        (input,token) => Task.Run(() => Results.Ok(Code(http,(w,c) => w.PreviewLineageRecoveryPlan(id,input,c,token))),token)));
    group.MapPost("/revisions/{id}/lineage-tasks/recovery-plan/apply", (HttpContext http,string id) => OperateLibrary<CodeRecoveryPlanInput>(http,
        (input,token) => Task.Run(() => Results.Ok(Code(http,(w,c) => w.ApplyLineageRecoveryPlan(id,input,c,token),writing:true)),token)));
    const string includesProfile = "/revisions/{id}/includes-profile";
    group.MapGet(includesProfile, (HttpContext http, string id, long generation) => Code(http, (w, c) => w.IncludesCatalog(id, generation, c)));
    group.MapPost(includesProfile + "/build", (HttpContext http, string id) => OperateLibrary<CodeIncludesBuild>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.BuildIncludes(id, input, c, token), writing: true)), token)));
    group.MapGet(includesProfile + "/{mapId}/roots", (HttpContext http, string id, string mapId, long generation, int? offset) =>
        Code(http, (w, c) => w.IncludesRoots(id, generation, mapId, offset ?? 0, c)));
    group.MapGet(includesProfile + "/{mapId}/locate", (HttpContext http, string id, string mapId, long generation, string rootPath, long offset) =>
        Code(http, (w, c) => w.IncludesLocate(id, generation, mapId, rootPath, offset, c)));
    group.MapGet("/revisions/{id}/runtime-observations",(HttpContext http,string id,long generation,string? runId)=>Code(http,(w,c)=>w.RuntimeObservations(id,generation,runtimeObservationsFile,runId,c)));
    group.MapGet("/revisions/{id}/dynamic-calls/include-origins",(HttpContext http,string id,long generation,string includeMapId,string rootPath,CancellationToken token)=>Code(http,(w,c)=>w.IncludedDynamicNames(id,generation,includeMapId,rootPath,c,token)));
    group.MapGet("/revisions/{id}/dynamic-calls/persistent-origins",(HttpContext http,string id,long generation,string includeMapId,string rootPath,CancellationToken token)=>Code(http,(w,c)=>w.PersistentDynamicOrigins(id,generation,includeMapId,rootPath,c,token)));
    group.MapGet("/revisions/{id}/query-observations", (HttpContext http,string id,long generation,string? captureId) => Code(http,(w,c)=>w.QueryObservations(id,generation,queryObservationsFile,captureId,c)));
    group.MapGet("/revisions/{id}/query-observations/{captureId}/evidence/{kind}", (HttpContext http,string id,long generation,string captureId,string kind,string expectedCaptureKey) => Code(http,(w,c)=>w.QueryObservationEvidence(id,generation,queryObservationsFile,captureId,kind,expectedCaptureKey,c)));
    const string dynamicCalls = "/revisions/{id}/dynamic-calls";
    group.MapGet(dynamicCalls, (HttpContext http,string id,long generation) => Code(http,(w,c)=>w.DynamicCatalog(id,generation,c)));
    group.MapPost(dynamicCalls+"/build", (HttpContext http,string id) => OperateLibrary<CodeDynamicBuild>(http,
        (input,token)=>Task.Run(()=>Results.Ok(Code(http,(w,c)=>w.BuildDynamic(id,input,c,token),writing:true)),token)));
    group.MapGet(dynamicCalls+"/{mapId}",(HttpContext http,string id,long generation,string mapId,string? q,int? offset,int? take)=>
        Code(http,(w,c)=>w.DynamicCallsPage(id,generation,mapId,q,offset??0,take??25,c)));
    group.MapGet(dynamicCalls+"/{mapId}/{callId}/trace",(HttpContext http,string id,long generation,string mapId,string callId,string? role,int? maxDepth)=>
        Code(http,(w,c)=>w.DynamicTrace(id,generation,mapId,callId,role??"target",maxDepth??20,c)));
    group.MapGet(includesProfile + "/{mapId}/source", (HttpContext http, string id, string mapId, long generation, string unitPath, long offset) =>
        Code(http, (w, c) => w.IncludesSourceUses(id, generation, mapId, unitPath, offset, c)));
    group.MapPost("/revisions/{id}/schemas/triggers",(HttpContext http,string id)=>OperateLibrary<CodeTriggerQuery>(http,
        (input,token)=>Task.Run(()=>Results.Ok(Code(http,(w,c)=>w.SchemaTriggers(id,input,c,token))),token)));
    group.MapPost("/revisions/{id}/menu-business",(HttpContext http,string id)=>OperateLibrary<CodeMenuBusinessQuery>(http,
        (input,token)=>Task.Run(()=>{
            var answer=Code(http,(w,c)=>w.MenuBusiness(id,input,c,token));
            if(input.PackageCaseId is null)return Results.Ok(answer);
            Wire.Require(businessPackages is not null&&http.Request.RouteValues["source"] is string,"Caso importado no disponible en esta fuente.");
            var result=System.Text.Json.JsonSerializer.SerializeToElement(answer,Wire.Json);
            var values=result.EnumerateObject().ToDictionary(p=>p.Name,p=>(object?)p.Value);
            values["importedCase"]=businessPackages!.Answer(input.PackageCaseId,(string)http.Request.RouteValues["source"]!,id,input,token,s=>CanReadPackageSource(http,s));
            return Results.Ok(values);
        },token)));
    group.MapGet("/revisions/{id}/schema-uses/{mapId}/objects",(HttpContext http,string id,long generation,string mapId,string? q,string? kind,int? offset)=>
        Code(http,(w,c)=>w.SchemaUsageObjects(id,generation,mapId,q,kind,offset??0,c)));
    group.MapGet("/revisions/{id}/schema-uses/{mapId}/references",(HttpContext http,string id,long generation,string mapId,string? objectId,bool? includeFields,bool? unmatchedOnly,int? offset)=>
        Code(http,(w,c)=>w.SchemaUsageReferences(id,generation,mapId,objectId,includeFields??false,unmatchedOnly??false,offset??0,c)));
    group.MapGet("/revisions/{id}/reverse-impact/catalog", (HttpContext http, string id, long generation, string schemaMapId) =>
        Code(http, (w,c) => w.ReverseImpactCatalog(id,generation,schemaMapId,c)));
    group.MapGet("/revisions/{id}/reverse-impact", (HttpContext http, string id, long generation, string schemaMapId,
        string dataMapId, string profileId, string targetId, string entries, CancellationToken cancellation) =>
        Code(http, (w,c) => w.ReverseImpact(id,generation,schemaMapId,dataMapId,profileId,targetId,entries,c,cancellation)));
    group.MapGet("/revisions/{id}/ingestion-dossiers",(HttpContext http,string id,long generation)=>
        Code(http,(w,c)=>w.IngestionDossiers(id,generation,c)));
    group.MapGet("/revisions/{id}/ingestion-dossiers/{dossierId}",(HttpContext http,string id,long generation,string dossierId,string profileId)=>
        Code(http,(w,c)=>w.IngestionDossier(id,generation,dossierId,profileId,c)));
    group.MapGet("/revisions/{id}/ingestion-dossiers/{dossierId}/observed-candidates",(HttpContext http,string id,long generation,string dossierId,string profileId,string? admissionId,CancellationToken cancellation)=>
        Code(http,(w,c)=>w.ObservedRules(id,generation,dossierId,profileId,admissionId,runtimeObservationsFile,c,cancellation)));
    group.MapGet("/revisions/{id}/ingestion-dossiers/{dossierId}/observed-hypotheses",(HttpContext http,string id,long generation,string dossierId,string profileId,string admissionId,string? packageId,string? question,CancellationToken cancellation)=>
        Code(http,(w,c)=>w.ObservedHypotheses(id,generation,dossierId,profileId,admissionId,packageId,question,runtimeObservationsFile,c,cancellation)));
    group.MapGet("/revisions/{id}/ingestion-dossiers/{dossierId}/source-meaning",(HttpContext http,string id,long generation,string dossierId,string profileId,string? packageId,string? question,CancellationToken cancellation)=>
        Code(http,(w,c)=>w.SourceMeaning(id,generation,dossierId,profileId,packageId,question,c,cancellation)));
    const string schemas="/revisions/{id}/schemas";
    group.MapGet(schemas,(HttpContext http,string id,long generation,int? offset,int? historyOffset)=>Code(http,(w,c)=>w.SchemaCatalog(id,generation,offset??0,historyOffset??0,c)));
    group.MapPost(schemas+"/build",(HttpContext http,string id)=>OperateLibrary<CodeSchemaBuild>(http,
        (input,token)=>Task.Run(()=>Results.Ok(Code(http,(w,c)=>w.BuildSchema(id,input,c,token),writing:true)),token)));
    group.MapGet(schemas+"/compare",(HttpContext http,string id,long generation,string beforeId,string afterId,string? kind,int? offset,bool? allowProfileChange,bool? allowSelectionChange,CancellationToken cancellation)=>
        Code(http,(w,c)=>w.CompareSchemas(id,generation,beforeId,afterId,kind,offset??0,allowProfileChange??false,allowSelectionChange??false,c,cancellation)));
    group.MapPost("/revisions/{id}/lineage-tasks/retry-batch",(HttpContext http,string id)=>OperateLibrary<CodeLineageBatchRetry>(http,
        (input,token)=>Task.Run(()=>Results.Ok(Code(http,(w,c)=>w.RetryLineageBatch(id,input,c,token),writing:true)),token)));
    const string lineage = "/revisions/{id}/lineage";
    MapReadOnlyLineageRoutes(group);
    group.MapPost(lineage + "/inputs", (HttpContext http, string id) => OperateLibrary<CodeLineageInputs>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.BuildLineageInputs(id, input, c, token), writing: true)), token)));
    group.MapPost(lineage + "/prepare", (HttpContext http, string id) => OperateLibrary<CodeLineagePrepare>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.PrepareLineage(id, input, c, token), writing: true)), token)));
    group.MapPost(lineage + "/plans/{planId}/run", (HttpContext http, string id, string planId) => OperateLibrary<CodeLineageRun>(http,
        (input, token) => Task.Run(() => Results.Ok(Code(http, (w, c) => w.RunLineage(id, planId, input, c, token), writing: true)), token)));

    group.MapGet(evaluations,
        (HttpContext http, string id, long? generation, int? protocolOffset, int? packageOffset, int? take,
            bool? historical, CancellationToken cancellation) => Code(http,
            (workbench, configuration) => workbench.ExplorationEvaluationCatalog(id, generation,
                protocolOffset, packageOffset, take, historical == true, configuration)));
    group.MapGet(evaluations + "/campaigns/shared-files", (HttpContext http, string id, long? generation, int? offset, int? take) =>
        Code(http, (w, c) => w.SharedFileCampaigns(id, generation, offset, take, c)));
    group.MapGet(evaluations + "/campaigns/protocols", (HttpContext http, string id, long? generation, int? offset, int? take) =>
        Code(http, (w, c) => w.CampaignProtocolCatalog(id, generation, offset, take, c)));
    group.MapPost(evaluations + "/campaigns", (HttpContext http, string id) =>
        OperateLibrary<CodeCampaignRegistrationInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (w, c) => w.RegisterCodeCampaign(id, input, c), writing: true)), token)));
    group.MapGet(evaluations + "/campaigns/{campaignId}/shared-files", (HttpContext http, string id, string campaignId, long? generation, int? matchOffset, int? historyOffset, int? take) =>
        Code(http, (w, c) => w.SharedFileReview(id, generation, campaignId, matchOffset, historyOffset, take, c)));
    group.MapGet(evaluations + "/campaigns/{campaignId}/assessment", (HttpContext http, string id, string campaignId, long? generation, int? optionOffset, int? planOffset, int? resultOffset, int? take) =>
        Code(http, (w, c) => w.CampaignAssessmentView(id, generation, campaignId, optionOffset, planOffset, resultOffset, take, c)));
    group.MapGet(evaluations + "/campaigns/{campaignId}/incidents", (HttpContext http, string id, string campaignId, long? generation, int? offset, int? take) =>
        Code(http, (w, c) => w.CampaignIncidentsView(id, generation, campaignId, offset, take, c)));
    group.MapPost(evaluations + "/campaigns/{campaignId}/incidents", (HttpContext http, string id, string campaignId) =>
        OperateLibrary<CodeCampaignIncidentInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (w, c) => w.RecordCodeCampaignIncident(id, campaignId, input, c), writing: true)), token)));
    group.MapGet(evaluations + "/campaigns/{campaignId}/assessment/results/{resultId}", (HttpContext http, string id, string campaignId, string resultId, long? generation) =>
        Code(http, (w, c) => w.CampaignAssessmentDetail(id, generation, campaignId, resultId, c)));
    group.MapPost(evaluations + "/campaigns/{campaignId}/assessment/plans", (HttpContext http, string id, string campaignId) =>
        OperateLibrary<CodeCampaignAssessmentPrepareInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (w, c) => w.PrepareCodeCampaignAssessment(id, campaignId, input, c), writing: true)), token)));
    group.MapPost(evaluations + "/campaigns/{campaignId}/assessment/plans/{planId}/run", (HttpContext http, string id, string campaignId, string planId) =>
        OperateLibrary<CodeCampaignAssessmentRunInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (w, c) => w.RunCodeCampaignAssessment(id, campaignId, planId, input, c, token), writing: true)), token)));
    group.MapPost(evaluations + "/campaigns/{campaignId}/shared-files/decisions", (HttpContext http, string id, string campaignId) =>
        OperateLibrary<CodeSharedDecisionInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (w, c) => w.RecordSharedFileDecision(id, campaignId, input, c), writing: true)), token)));
    group.MapGet(evaluations + "/protocols/{protocolId}",
        (HttpContext http, string id, string protocolId, long? generation, bool? historical,
            int? variantOffset, int? variantTake, int? resultOffset, int? resultTake,
            int? referenceResultOffset, int? referenceResultTake, int? referenceOffset, int? referenceTake) => Code(http,
            (workbench, configuration) => workbench.ExplorationEvaluationDetails(id, protocolId, generation,
                historical == true, variantOffset, variantTake, resultOffset, resultTake,
                referenceResultOffset, referenceResultTake, referenceOffset, referenceTake, configuration)));
    group.MapPost(evaluations + "/protocols", async Task<IResult> (HttpContext http, string id) =>
    {
        const int maxBodyBytes = 24 * 1024;
        if (http.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = maxBodyBytes;
        try
        {
            return await OperateLibrary<CodeEvaluationRegisterInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) =>
                    workbench.RegisterExplorationEvaluation(id, input, configuration), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    group.MapPost(evaluations + "/protocols/{protocolId}/freeze", async Task<IResult> (HttpContext http, string id, string protocolId) =>
    {
        const int maxBodyBytes = 8192;
        if (http.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = maxBodyBytes;
        try
        {
            return await OperateLibrary<CodeEvaluationFreezeInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) =>
                    workbench.FreezeExplorationEvaluation(id, protocolId, input, configuration), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    group.MapPost(evaluations + "/protocols/{protocolId}/outcome", async Task<IResult> (HttpContext http, string id, string protocolId) =>
    {
        const int maxBodyBytes = 8192;
        if (http.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = maxBodyBytes;
        try
        {
            return await OperateLibrary<CodeEvaluationOutcomeInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) =>
                    workbench.RecordExplorationEvaluationOutcome(id, protocolId, input, configuration), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    const string evaluationRuns = evaluations + "/protocols/{protocolId}/runs/{runId}";
    group.MapGet(evaluationRuns + "/claims",
        (HttpContext http, string id, string protocolId, string runId, long? generation,
            int? claimOffset, int? claimTake, int? planOffset, int? planTake, bool? historical,
            string? dimension, string? claimState) => Code(http,
            (workbench, configuration) => workbench.ExplorationEvaluationRunClaims(id, protocolId, runId,
                generation, claimOffset, claimTake, planOffset, planTake, historical == true, configuration, dimension, claimState)));
    group.MapGet(evaluationRuns + "/plans/{planId}",
        (HttpContext http, string id, string protocolId, string runId, string planId, long? generation,
            int? resultOffset, int? resultTake, bool? historical) => Code(http,
            (workbench, configuration) => workbench.ExplorationEvaluationPlan(id, protocolId, runId, planId,
                generation, resultOffset, resultTake, historical == true, configuration)));
    group.MapPost(evaluationRuns + "/plans", async Task<IResult> (HttpContext http, string id, string protocolId, string runId) =>
    {
        if (http.Request.ContentLength is > 256 * 1024) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = 256 * 1024;
        try
        {
            return await OperateLibrary<CodeEvaluationPreparePlanInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) => workbench.PrepareExplorationEvaluationPlan(
                    id, protocolId, runId, input, configuration), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    group.MapPost(evaluationRuns + "/plans/{planId}/run", async Task<IResult> (HttpContext http,
        string id, string protocolId, string runId, string planId) =>
    {
        if (http.Request.ContentLength is > 8192) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = 8192;
        try
        {
            return await OperateLibrary<CodeEvaluationRunPlanInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) => workbench.RunExplorationEvaluationPlan(
                    id, protocolId, runId, planId, input, configuration, token), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    group.MapGet(exploration + "/member-assignments",
        (HttpContext http, string id) => Code(http,
            (workbench, configuration) => workbench.ExplorationMemberAssignmentCatalog(id, configuration)));
    group.MapPost(exploration + "/member-assignments/prepare",
        async Task<IResult> (HttpContext http, string id) =>
        {
            if (http.Request.ContentLength is > 8192) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = 8192;
            try
            {
                return await OperateLibrary<CodeMemberAssignmentPrepareInput>(http, (input, token) => Task.Run(() =>
                    Results.Ok(Code(http, (workbench, configuration) =>
                    {
                        RequireExplicitAnalysisProfile(configuration);
                        return workbench.PrepareExplorationMemberAssignments(id, input, configuration, token);
                    }, writing: true)), token));
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
        });
    group.MapPost(exploration + "/member-assignments/run",
        async Task<IResult> (HttpContext http, string id) =>
        {
            if (http.Request.ContentLength is > 8192) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = 8192;
            try
            {
                return await OperateLibrary<CodeMemberAssignmentRunInput>(http, (input, token) => Task.Run(() =>
                    Results.Ok(Code(http, (workbench, configuration) =>
                    {
                        RequireExplicitAnalysisProfile(configuration);
                        return workbench.RunExplorationMemberAssignments(id, input, configuration, token);
                    }, writing: true)), token));
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
        });
    group.MapGet(exploration + "/{resultId}/rule-candidates",
        (HttpContext http, string id, string resultId, int? maxBindings, int? maxCandidates,
            int? maxEvidenceReferences, int? maxParents, string? memberAssignmentMapId, CancellationToken cancellation) =>
            Code(http, (workbench, configuration) => workbench.ExplorationRuleCandidates(id, resultId,
                new RuleCandidateLimits(maxBindings ?? 20000, maxCandidates ?? 1000,
                    maxEvidenceReferences ?? 20000, maxParents ?? 128), cancellation, configuration, memberAssignmentMapId)));
    group.MapGet("/revisions/{id}/own-member-references/certified-expanded-use-contrast",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.CertifiedExpandedOwnMemberUseContrast(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/rich-expanded-use-contrast",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.RichExpandedOwnMemberUseContrast(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-use-contrast",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberUseContrast(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-diagnostics/export",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,string? expectedReportId,int? maxCitations,int? maxCitationBytes,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExportExpandedDiagnostics(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,expectedReportId,maxCitations??200,maxCitationBytes??65536,c,cancellation)));
    group.MapGet("/revisions/{id}/includes/maps/{mapId}/simple-actions",
        (HttpContext http,string id,long generation,string mapId,string rootPath,string? analysisVersion,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ProjectedSimpleActions(id,generation,mapId,rootPath,c,cancellation,analysisVersion)));
    group.MapGet("/revisions/{id}/includes/maps/{mapId}/simple-actions/export",
        (HttpContext http,string id,long generation,string mapId,string rootPath,string? expectedReportId,string? actionId,int? maxCitations,int? maxCitationBytes,string? analysisVersion,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExportProjectedAction(id,generation,mapId,rootPath,expectedReportId,actionId,maxCitations??200,maxCitationBytes??65536,c,cancellation,analysisVersion)));
    group.MapGet("/revisions/{id}/includes/maps/{mapId}/simple-actions/export-batch",
        (HttpContext http,string id,long generation,string mapId,string rootPath,string? expectedReportId,string? actionIds,int? maxCitations,int? maxCitationBytes,string? analysisVersion,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExportProjectedActions(id,generation,mapId,rootPath,expectedReportId,actionIds,maxCitations??200,maxCitationBytes??65536,c,cancellation,analysisVersion)));
    group.MapGet("/revisions/{id}/own-member-references/included-dependencies-v2",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,string? expectedAssignmentsId,string? declarationId,int? maxDepth,int? maxNodes,int? maxEdges,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.IncludedDependenciesV2(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,expectedAssignmentsId,declarationId,maxDepth??8,maxNodes??250,maxEdges??1000,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/included-dependencies",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,string? expectedAssignmentsId,string? declarationId,int? maxDepth,int? maxNodes,int? maxEdges,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.IncludedDependencies(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,expectedAssignmentsId,declarationId,maxDepth??8,maxNodes??250,maxEdges??1000,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/included-assignments",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.IncludedAssignments(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/included-simple-uses",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.IncludedSimpleUses(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-diagnostics",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedDiagnosticOrigins(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/opaque-names",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.OpaqueOwnMemberNames(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-scopes",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberScopes(id,generation,structureResultId,dataResultId,includeMapId,expectedProvenanceId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-data-scopes",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberScopes(id,generation,structureResultId,dataResultId,includeMapId,expectedProvenanceId,c,cancellation,true)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-available-else-scopes",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberScopes(id,generation,structureResultId,dataResultId,includeMapId,expectedProvenanceId,c,cancellation,true,true,true,true,true)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-labeled-while-scopes",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberScopes(id,generation,structureResultId,dataResultId,includeMapId,expectedProvenanceId,c,cancellation,true,true,true,true)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-terminal-finally-scopes",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberScopes(id,generation,structureResultId,dataResultId,includeMapId,expectedProvenanceId,c,cancellation,true,true,true)));
    group.MapGet("/revisions/{id}/own-member-references/expanded-rich-data-scopes",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExpandedOwnMemberScopes(id,generation,structureResultId,dataResultId,includeMapId,expectedProvenanceId,c,cancellation,true,true)));
    group.MapGet("/revisions/{id}/own-member-references/rich-typed-handle-uses",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.RichTypedHandleUses(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/typed-object-uses",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExplicitTypedObjectUses(id,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/export",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedReportId,int? maxCitations,int? maxCitationBytes,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.ExportOwnMemberEvidence(id,generation,structureResultId,dataResultId,includeMapId,expectedReportId,maxCitations??200,maxCitationBytes??65536,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/provenance/catalog",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.OwnMemberProvenanceCatalog(id,generation,structureResultId,dataResultId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/provenance",
        (HttpContext http,string id,long generation,string? structureResultId,string? dataResultId,string? includeMapId,CancellationToken cancellation) =>
            Code(http,(w,c)=>w.OwnMemberProvenance(id,generation,structureResultId,dataResultId,includeMapId,c,cancellation)));
    group.MapGet("/revisions/{id}/own-member-references/catalog",
        (HttpContext http,string id,long generation,int? offset) =>
            Code(http,(workbench,configuration)=>workbench.OwnMemberReferenceCatalog(id,generation,offset??0,configuration)));
    group.MapGet("/revisions/{id}/own-member-references",
        (HttpContext http, string id, long generation, string? structureResultId, string? dataResultId, CancellationToken cancellation) =>
            Code(http, (workbench, configuration) => workbench.OwnMemberReferences(id, generation, structureResultId, dataResultId, configuration, cancellation)));
    group.MapGet(exploration + "/{resultId}/rule-candidates/projected",
        (HttpContext http, string id, string resultId, string? expectedReportId, string? includeMapId,
            string? memberAssignmentMapId, CancellationToken cancellation) =>
            Code(http, (workbench, configuration) => workbench.ProjectedRuleCandidates(id, resultId,
                expectedReportId, includeMapId, cancellation, configuration, memberAssignmentMapId)));
    group.MapGet(exploration + "/{resultId}/rule-candidates/context-audit",
        (HttpContext http, string id, string resultId, string? expectedReportId, string? candidateKey,
            int? maxBindings, int? maxCandidates, int? maxEvidenceReferences, int? maxParents,
            int? offset, int? take, string? memberAssignmentMapId, CancellationToken cancellation) =>
            Code(http, (workbench, configuration) => workbench.AuditExplorationRuleCandidate(id, resultId,
                expectedReportId, candidateKey, new RuleCandidateLimits(maxBindings ?? 20000, maxCandidates ?? 1000,
                    maxEvidenceReferences ?? 20000, maxParents ?? 128), offset ?? 0, take ?? 50, cancellation,
                    configuration, memberAssignmentMapId)));
    group.MapGet(exploration + "/{resultId}/rule-candidates/export",
        (HttpContext http, string id, string resultId, string? expectedReportId, int? maxBindings, int? maxCandidates,
            int? maxEvidenceReferences, int? maxParents, string? memberAssignmentMapId, CancellationToken cancellation) =>
            Code(http, (workbench, configuration) => workbench.ExportExplorationRuleCandidates(id, resultId, expectedReportId,
                new RuleCandidateLimits(maxBindings ?? 20000, maxCandidates ?? 1000,
                    maxEvidenceReferences ?? 20000, maxParents ?? 128), cancellation, configuration, memberAssignmentMapId)));
    group.MapPost(exploration + "/{resultId}/rule-candidates/prepare",
        async Task<IResult> (HttpContext http, string id, string resultId) =>
        {
            const int maxBytes = 24 * 1024;
            if (http.Request.ContentLength is > maxBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = maxBytes;
            try
            {
                return await OperateLibrary<CodeRuleCandidatePrepareInput>(http, (input, token) => Task.Run(() =>
                    Results.Ok(Code(http, (workbench, configuration) =>
                    {
                        RequireExplicitAnalysisProfile(configuration);
                        return workbench.PrepareExplorationRuleCandidates(id, resultId, input, configuration, token);
                    }, writing: true)), token));
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
        });
    group.MapGet(exploration + "/selection", (HttpContext http,string id,long generation,string kind,string? q,int? offset) =>
        Code(http,(w,c)=>w.ExplorationSelection(id,generation,kind,q,offset??0,c)));
    group.MapGet(exploration + "/preparation", (HttpContext http, string id) =>
        Code(http, (workbench, configuration) => workbench.ExplorationPreparation(id, configuration!)));
    group.MapPost(exploration + "/run", (HttpContext http, string id) =>
        OperateLibrary<CodeExplorationRunInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (workbench, configuration) =>
            {
                RequireExplicitAnalysisProfile(configuration);
                return workbench.ExplorationRun(id, input, configuration!, token);
            }, writing: true)), token)));
    group.MapGet(exploration + "/{resultId}/augmentation", (HttpContext http, string id, string resultId) =>
        Code(http, (workbench, configuration) => workbench.ExplorationAugmentationStatus(id, resultId, configuration!)));
    group.MapPost(exploration + "/{resultId}/augment", (HttpContext http, string id, string resultId) =>
        OperateLibrary<CodeExplorationAugmentationInput>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (workbench, configuration) =>
            {
                RequireExplicitAnalysisProfile(configuration);
                return workbench.RunExplorationAugmentations(id, resultId, input, configuration!, token);
            }, writing: true)), token)));
    group.MapGet(exploration + "/decision-catalog", (HttpContext http, string source, string id) =>
        Code(http, (workbench, _) => workbench.ExplorationDecisionCatalog(source, id)));
    group.MapGet(exploration + "/source-history",
        (HttpContext http, string source, string id, int? offset, int? take, string? viewToken, CancellationToken cancellation) =>
            Code(http, (workbench, configuration) => workbench.ExplorationSourceDecisionHistory(source, id,
                configuration!, offset ?? 0, take ?? 50, viewToken, cancellation)));
    group.MapGet(exploration + "/{resultId}/decisions",
        (HttpContext http, string source, string id, string resultId, string? targetType, string? targetId) =>
            Code(http, (workbench, configuration) => workbench.ExplorationDecisionView(source, id, resultId, configuration!, targetType, targetId)));
    group.MapGet(exploration + "/{resultId}/decisions/export",
        (HttpContext http, string source, string id, string resultId, CancellationToken token) =>
            (IResult)Code(http, (workbench, configuration) =>
            {
                var export = workbench.ExportExplorationDecisions(source, id, resultId, configuration!, token);
                return Results.File(System.Text.Encoding.UTF8.GetBytes(Wire.Encode(export)), "application/json",
                    "revision-codigo-" + resultId[..12] + ".json");
            }));
    group.MapPost(exploration + "/{resultId}/decisions", async Task<IResult> (HttpContext http, string source, string id, string resultId) =>
    {
        const int decisionMaxBytes = 24 * 1024;
        IResult TooLarge() => Results.Json(new { error = "La decisión supera el máximo de 24 KiB." },
            statusCode: StatusCodes.Status413PayloadTooLarge);
        if (http.Request.ContentLength > decisionMaxBytes) return TooLarge();
        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = decisionMaxBytes;
        try
        {
            return await OperateLibrary<CodeDiscoveryDecisionRequest>(http, (input, token) => Task.Run(() =>
            Results.Ok(Code(http, (workbench, configuration) =>
            {
                RequireExplicitAnalysisProfile(configuration);
                return workbench.SaveExplorationDecision(source, id, resultId, configuration!, input, token);
            }, writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }
    });

    const string ablSynthesis = exploration + "/{resultId}/abl-synthesis";
    group.MapGet(ablSynthesis,
        (HttpContext http, string id, string resultId, string? ruleCandidateReportId, long? generation,
            string? memberAssignmentMapId, int? maxCandidates, int? maxEvidenceReferences,
            int? maxContextUtf8Bytes, int? maxOutputUtf8Bytes, bool? partitionPreview,
            CancellationToken cancellation) => Code(http,
            (workbench, configuration) => workbench.ExplorationAblCodeSynthesis(id, resultId,
                ruleCandidateReportId ?? "", generation, memberAssignmentMapId,
                new AblCodeSynthesisLimits(maxCandidates ?? 24, maxEvidenceReferences ?? 256,
                    maxContextUtf8Bytes ?? 32768, maxOutputUtf8Bytes ?? 4096), cancellation, configuration,
                partitionPreview == true)));
    group.MapPost(ablSynthesis + "/plans", async Task<IResult> (HttpContext http, string id, string resultId) =>
    {
        const int maxBodyBytes = 8192;
        if (http.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = maxBodyBytes;
        try
        {
            return await OperateLibrary<CodeAblSynthesisPrepareInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) =>
                    workbench.PrepareExplorationAblCodeSynthesis(id, resultId, input, configuration, token), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    group.MapPost(ablSynthesis + "/plans/{planId}/run", async Task<IResult> (HttpContext http,
        string id, string resultId, string planId) =>
    {
        const int maxBodyBytes = 8192;
        if (http.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = maxBodyBytes;
        try
        {
            return await OperateLibrary<CodeAblSynthesisRunInput>(http, async (input, token) =>
            {
                var report = await ManagedCodeAsync(http,
                    (workbench, configuration) => workbench.RunExplorationAblCodeSynthesis(
                        id, planId, input, configuration, token)).ConfigureAwait(false);
                return Results.Ok(report);
            });
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
    group.MapGet(ablSynthesis + "/plans/{planId}",
        (HttpContext http, string id, string resultId, string planId, long? generation, bool? historical) => Code(http,
            (workbench, _) => workbench.ExplorationAblCodeSynthesisPlan(id, planId, generation, historical == true)));
    group.MapGet(ablSynthesis + "/reports/{reportId}",
        (HttpContext http, string id, string resultId, string reportId, long? generation, bool? historical) => Code(http,
            (workbench, _) => workbench.ExplorationAblCodeSynthesisReport(id, reportId, generation, historical == true)));
    group.MapPost(ablSynthesis + "/reports/{reportId}/prepare-hypothesis", async Task<IResult> (
        HttpContext http, string id, string resultId, string reportId) =>
    {
        const int maxBodyBytes = 8192;
        if (http.Request.ContentLength is > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = maxBodyBytes;
        try
        {
            return await OperateLibrary<CodeAblSynthesisHypothesisInput>(http, (input, token) => Task.Run(() =>
                Results.Ok(Code(http, (workbench, configuration) =>
                    workbench.PrepareExplorationGeneratedHypothesis(id, reportId, input, configuration, token), writing: true)), token));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
    });
}

object InventoryCode(HttpContext http, CodeInventoryInput input, CancellationToken token, bool preview)
{
    if (http.Request.RouteValues["repositorySnapshot"] is string snapshot
        && http.Request.RouteValues["source"] is string source)
    {
        var revisions = RepositoryRevisions(http, required: true);
        Wire.Require(input.Profile is null,
            "El inventario del repositorio usa el perfil confirmado en Mantenimientos; no admite un perfil alternativo.");
        Wire.Require(preview || input.PreviewId is not null, "Genera y revisa una vista previa del inventario.");
        return preview
            ? repositoryCode!.PreviewInventory(source, snapshot, revisions.Source.GetValueOrDefault(), revisions.Profile.GetValueOrDefault(), input, token)
            : repositoryCode!.Inventory(source, snapshot, revisions.Source.GetValueOrDefault(), revisions.Profile.GetValueOrDefault(), input, token);
    }
    return Code(http, (w, config) =>
    {
        Wire.Require(preview || config is null || input.PreviewId is not null,
            "Genera y revisa una vista previa del inventario.");
        var configuredInput = InventoryInput(input, config);
        return preview ? w.PreviewInventory(configuredInput, token) : w.Inventory(configuredInput, token);
    }, writing: true);
}

void RequireExplicitAnalysisProfile(CodeSourceRevision? configuration)
{
    if (configuration?.AnalysisProfileExplicit == false)
        Wire.Require(false, configuration.RepositorySourceId is null
            ? "Configura primero un perfil explícito en Mantenimientos para analizar esta carga."
            : "Configura primero un perfil explícito en Mantenimientos para analizar este repositorio.");
}

CodeInventoryInput InventoryInput(CodeInventoryInput input, CodeSourceRevision? config)
{
    RequireExplicitAnalysisProfile(config);
    Wire.Require(config?.RepositorySourceId is null || input.Profile is null,
        "El inventario del repositorio usa el perfil confirmado en Mantenimientos; no admite un perfil alternativo.");
    return config is null ? input : input with { Profile = config.Profile };
}

Task<IResult> RunCode(HttpContext http, bool symbols) => OperateLibrary<CodeRunInput>(http, (input, token) =>
    Task.Run(() => Results.Ok(Code(http, (w, config) =>
    {
        RequireExplicitAnalysisProfile(config);
        if (config is not null) w.RequireConfiguredProfile(input.SnapshotId, config);
        return symbols ? w.RunSymbols(input, token) : w.Run(input, token);
    }, writing: true)), token));

async Task<IResult> UploadDocuments(HttpContext http)
{
    if (http.Request.Headers.Origin.ToString() != "http://" + authority) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (http.Request.ContentType?.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase) != true)
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    const int maxFile = 1024 * 1024;
    const int maxBatch = 8 * maxFile + 65536;
    if (http.Request.ContentLength > maxBatch) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = maxBatch;
    var token = http.RequestAborted;
    if (!await queryGate.WaitAsync(0, token)) return Results.Json(new { error = "Hay una operación en curso." }, statusCode: 429);
    try
    {
        IFormCollection form;
        try { form = await http.Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = maxFile, ValueLengthLimit = 128 }, token); }
        catch (InvalidDataException) { return Results.BadRequest(new { error = "El lote excede sus límites o no se pudo leer." }); }
        Wire.Require(Guid.TryParseExact(form["batch"].ToString(), "D", out var batch) && form.Files is { Count: >= 1 and <= 8 }
            && form.Files.All(file => file.Name == "files" && file.Length is > 0 and <= maxFile), "Lote de carga o archivo fuera de límites.");
        var language = form["language"].ToString();
        var files = new List<LibraryUploadFile>();
        foreach (var file in form.Files)
        {
            using var data = new MemoryStream((int)file.Length);
            await file.CopyToAsync(data, token);
            files.Add(new(file.FileName, language, data.ToArray()));
        }
        return Results.Ok(workbench.Upload(batch, files, token));
    }
    catch (DocumentDocxInputException ex) { return DocxInputProblem(ex); }
    catch (DocumentCsvInputException ex) { return CsvInputProblem(ex); }
    finally { queryGate.Release(); }
}

async Task<IResult> PreviewDocumentArchive(HttpContext http)
{
    if (http.Request.Headers.Origin.ToString() != "http://" + authority)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!string.Equals(http.Request.ContentType, "application/zip", StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    if (http.Request.ContentLength is not { } length)
        return Results.StatusCode(StatusCodes.Status411LengthRequired);
    if (length is <= 0 or > DocumentArchivePreview.MaxArchiveBytes)
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = DocumentArchivePreview.MaxArchiveBytes;
    var bytes = new byte[(int)length];
    try { await http.Request.Body.ReadExactlyAsync(bytes, http.RequestAborted); }
    catch (EndOfStreamException) { return Results.BadRequest(new { error = "El archivo ZIP llegó incompleto." }); }
    try { return Results.Ok(workbench.PreviewArchive(bytes, http.RequestAborted)); }
    catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
}

async Task<IResult> ImportDocumentArchive(HttpContext http)
{
    if (http.Request.Headers.Origin.ToString() != "http://" + authority)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (http.Request.ContentType?.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase) != true)
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    const int maxZip = DocumentArchivePreview.MaxArchiveBytes;
    const int maxRequest = maxZip + 65536;
    if (http.Request.ContentLength > maxRequest) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = maxRequest;
    var token = http.RequestAborted;
    if (!await queryGate.WaitAsync(0, token))
        return Results.Json(new { error = "Hay una operación en curso. Intenta de nuevo cuando termine." }, statusCode: 429);
    try
    {
        IFormCollection form;
        string[] paths;
        try
        {
            form = await http.Request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = maxZip, MemoryBufferThreshold = maxZip,
                ValueCountLimit = 6, ValueLengthLimit = 40960
            }, token);
            string[] fields = ["archiveSha256", "paths", "language", "batch", "expectedRevision"];
            if (form.Count != fields.Length || fields.Any(field => form[field].Count != 1)
                || form.Files is not [var file] || file.Name != "archive" || file.Length is < 22 or > maxZip)
                return Results.BadRequest(new { error = "La confirmación requiere un ZIP y una sola selección revisada." });
            paths = Wire.Decode<string[]>(form["paths"].ToString());
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        { return Results.BadRequest(new { error = "La confirmación ZIP no se pudo leer o excede sus límites." }); }

        if (!Guid.TryParseExact(form["batch"].ToString(), "D", out var batch) || batch == Guid.Empty
            || !int.TryParse(form["expectedRevision"].ToString(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var revision) || revision is < 1 or > 128)
            return Results.BadRequest(new { error = "El lote o la revisión de mantenimiento son inválidos." });
        var archive = form.Files[0];
        using var data = new MemoryStream((int)archive.Length);
        await archive.CopyToAsync(data, token);
        try
        {
            return Results.Ok(workbench.ImportArchive(batch, revision, data.ToArray(), form["archiveSha256"].ToString(),
                paths, form["language"].ToString(), token));
        }
        catch (DocumentDocxInputException ex) { return DocxInputProblem(ex); }
        catch (DocumentCsvInputException ex) { return CsvInputProblem(ex); }
        catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
    }
    finally { queryGate.Release(); }
}

async Task<IResult> ReceiveCodeUpload(HttpContext http, bool confirm)
{
    if (http.Request.Headers.Origin.ToString() != "http://" + authority)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (http.Request.ContentType?.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase) != true)
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    const int maxFile = 256 * 1024;
    const int maxTotal = 4 * 1024 * 1024;
    const int maxRequest = maxTotal + 256 * 1024;
    if (http.Request.ContentLength > maxRequest) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = maxRequest;
    var token = http.RequestAborted;
    if (!await queryGate.WaitAsync(0, token))
        return Results.Json(new { error = "Hay una operación en curso. Intenta de nuevo cuando termine." }, statusCode: 429);
    try
    {
        IFormCollection form;
        string[] paths;
        try
        {
            form = await http.Request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = maxFile, MemoryBufferThreshold = maxFile,
                ValueCountLimit = 72, ValueLengthLimit = 131072
            }, token);
            var allowedFields = new HashSet<string>(["id", "title", "batch", "paths", "expectedRevision"], StringComparer.Ordinal);
            if (confirm) allowedFields.Add("previewId");
            if (form.Keys.Any(key => !allowedFields.Contains(key) || form[key].Count != 1)
                || !form.ContainsKey("paths") || form.Files is not { Count: >= 1 and <= 64 }
                || form.Files.Any(file => file.Name != "files" || file.Length is < 1 or > maxFile))
                return Results.BadRequest(new { error = "El lote de código tiene campos, nombres o tamaños inválidos." });
            if (form.Files.Sum(file => file.Length) > maxTotal)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            paths = Wire.Decode<string[]>(form["paths"].ToString());
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        { return Results.BadRequest(new { error = "El lote de código no se pudo leer o excede sus límites." }); }

        if (paths.Length != form.Files.Count || paths.Any(string.IsNullOrWhiteSpace)
            || !Guid.TryParseExact(form["batch"].ToString(), "D", out var batch) || batch == Guid.Empty
            || string.IsNullOrWhiteSpace(form["id"].ToString()) || string.IsNullOrWhiteSpace(form["title"].ToString())
            || confirm && string.IsNullOrWhiteSpace(form["previewId"].ToString()))
            return Results.BadRequest(new { error = "Indica la fuente, el lote y una ruta por cada archivo." });
        var files = new List<CodeUploadFile>();
        for (var i = 0; i < paths.Length; i++)
        {
            var file = form.Files[i];
            using var bytes = new MemoryStream((int)file.Length);
            await file.CopyToAsync(bytes, token);
            files.Add(new(paths[i], bytes.ToArray()));
        }
        var id = form["id"].ToString();
        var title = form["title"].ToString();
        var expected = form["expectedRevision"].ToString();
        return Results.Ok(confirm
            ? codeUploads.Confirm(id, title, batch, expected.Length == 0 ? null : expected, files, form["previewId"].ToString(), token)
            : codeUploads.Preview(id, title, batch, expected.Length == 0 ? null : expected, files, token));
    }
    finally { queryGate.Release(); }
}

async Task<IResult> OperateLibrary<T>(HttpContext http, Func<T, CancellationToken, Task<IResult>> operation, bool serialize = true) where T : class
{
    if (http.Request.Headers.Origin.ToString() != "http://" + authority)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    var cancellation = http.RequestAborted;
    T? input;
    try { input = await http.Request.ReadFromJsonAsync<T>(Wire.Json, cancellation); }
    catch (System.Text.Json.JsonException)
    { return Results.BadRequest(new { error = "La solicitud de biblioteca tiene campos desconocidos o inválidos." }); }
    if (input is null) return Results.BadRequest(new { error = "Falta la solicitud de biblioteca." });
    if (!serialize) return await operation(input, cancellation);
    if (!await queryGate.WaitAsync(0, cancellation))
        return Results.Json(new { error = "Hay una operación en curso. Intenta de nuevo cuando termine." }, statusCode: 429);
    try { return await operation(input, cancellation); }
    finally { queryGate.Release(); }
}

async Task<IResult> PreviewLibraryPdfRequest(HttpContext http)
{
    if (http.Request.Headers.Origin.ToString() != "http://" + authority)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (http.Request.QueryString.HasValue || http.Request.Query.Count != 0)
        return Results.BadRequest(new { error = "pdf_preview_invalid", message = "La vista previa PDF no admite parámetros de consulta." });
    if (!http.Request.HasJsonContentType())
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    const int maxBodyBytes = 8 * 1024;
    if (http.Request.ContentLength is > maxBodyBytes)
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

    var cancellation = http.RequestAborted;
    http.Request.EnableBuffering(bufferThreshold: maxBodyBytes, bufferLimit: maxBodyBytes + 1);
    var body = http.Request.Body;
    if (body.CanSeek) body.Position = 0;
    var bytes = new byte[maxBodyBytes + 1];
    var length = 0;
    while (length < bytes.Length)
    {
        var read = await body.ReadAsync(bytes.AsMemory(length, bytes.Length - length), cancellation);
        if (read == 0) break;
        length += read;
    }
    if (body.CanSeek) body.Position = 0;
    if (length > maxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    try
    {
        using var document = System.Text.Json.JsonDocument.Parse(bytes.AsMemory(0, length),
            new System.Text.Json.JsonDocumentOptions { MaxDepth = 16 });
        if (HasDuplicateJsonProperties(document.RootElement))
            return Results.BadRequest(new { error = "pdf_preview_invalid", message = "El JSON contiene propiedades duplicadas." });
    }
    catch (System.Text.Json.JsonException)
    {
        // Let the normal typed request parser return the consistent malformed-JSON response.
    }

    return await OperateLibrary<LibraryPdfPreviewInput>(http, async (input, token) =>
    {
        try { return Results.Ok(await workbench.PreviewLibraryPdfAsync(input, token)); }
        catch (Exception ex)
        {
            var mapped = MapLibraryPdfError(ex, previewRoute: true);
            if (mapped is not null) return mapped;
            throw;
        }
    }, serialize: false);
}

bool HasDuplicateJsonProperties(System.Text.Json.JsonElement value)
{
    if (value.ValueKind == System.Text.Json.JsonValueKind.Object)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name) || HasDuplicateJsonProperties(property.Value)) return true;
        }
    }
    else if (value.ValueKind == System.Text.Json.JsonValueKind.Array)
    {
        foreach (var item in value.EnumerateArray())
            if (HasDuplicateJsonProperties(item)) return true;
    }
    return false;
}

IResult? MapLibraryPdfError(Exception exception, bool previewRoute = false, bool hasPdfTokens = false) => exception switch
{
    LibraryPdfPreviewBadRequestException ex => Results.BadRequest(new { error = "pdf_preview_invalid", message = ex.Message }),
    LibraryPdfPreviewTokenException ex => Results.Json(new { error = ex.Code, message = ex.Message }, statusCode: StatusCodes.Status409Conflict),
    LibraryPdfModeConflictException ex => Results.Json(new { error = ex.Code, message = ex.Message }, statusCode: StatusCodes.Status409Conflict),
    LibraryPdfPreviewStaleException ex => Results.Json(new { error = ex.Code, message = ex.Message }, statusCode: StatusCodes.Status409Conflict),
    LibraryPdfPreviewCheckpointConflictException ex => Results.Json(new { error = ex.Code, message = ex.Message }, statusCode: StatusCodes.Status409Conflict),
    LibraryPdfPreviewNotFoundException => Results.NotFound(new { error = "pdf_preview_not_found", message = "El PDF no pertenece a los candidatos actuales." }),
    LibraryPdfPreviewWorkerUnavailableException ex => Results.Json(new { error = "pdf_preview_worker_unavailable", message = ex.Message }, statusCode: StatusCodes.Status422UnprocessableEntity),
    LibraryPdfPreviewExtractionException ex => Results.Json(new { error = "pdf_preview_extraction_failed", message = ex.Message }, statusCode: StatusCodes.Status422UnprocessableEntity),
    InvalidOperationException when previewRoute || hasPdfTokens => Results.Json(
        new { error = "pdf_preview_stale", message = "No fue posible verificar el archivo o la extracción pendiente. Genera un nuevo diff antes de continuar." },
        statusCode: StatusCodes.Status409Conflict),
    _ => null
};

internal sealed record SnapshotPreviewRequest(string Revision, string RequestId);
internal sealed record SnapshotConfirmRequest(string PreviewSha256);
internal sealed record SnapshotEmptyRequest;





