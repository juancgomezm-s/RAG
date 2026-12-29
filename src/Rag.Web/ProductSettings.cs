using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.Core;

namespace Rag.Web;

// F7-H3: configuración del producto en pantalla. Un único archivo <estado>/rag-settings.json (rag-settings/1) guarda lo que
// antes solo existía como opción de arranque: interfaz, identidad y política, red, diario de actividad, fuente de negocio de
// ejemplo y MCP. Una opción explícita al arrancar manda sobre el archivo, y la pantalla muestra el origen de cada valor.
// El archivo se valida grupo a grupo antes de aplicarlo: un grupo inválido se ignora y se informa, y el servidor arranca igual,
// de modo que una configuración guardada nunca impide abrir la pantalla para corregirla.
internal sealed record ProductIdentitySettings(string? Mode, string? AccessPolicy);
internal sealed record ProductNetworkSettings(bool Enabled, string? Bind, int? Port, string? PublicName, string? AllowedClients,
    string? Certificate, string? CertificatePasswordEnv);
internal sealed record ProductActivitySettings(bool Enabled, int? RetentionDays);
internal sealed record ProductBusinessSettings(bool Fixture, string? ScopePolicy, int? SourceAgeMinutes);
internal sealed record ProductMcpSettings(bool Enabled);
/// <summary>F8-W: búsqueda web de respaldo. Las claves se guardan por NOMBRE de variable de entorno, nunca su valor.</summary>
internal sealed record ProductWebSettings(bool Enabled, string? Provider, string? Endpoint, string? KeyEnv, string? EngineEnv,
    string? AllowedDomains, string? ExcludedDomains, string? Freshness, int? MaxResults, List<string>? AllowedLibraries = null);
/// <summary>Bloque 6: memoria que las búsquedas por significado pueden conservar entre consultas.</summary>
internal sealed record ProductResourceSettings(int? VectorMemoryMiB);
internal sealed record ProductSettingsDocument(string? Version, string? Ui, ProductIdentitySettings? Identity, ProductNetworkSettings? Network,
    ProductActivitySettings? Activity, ProductBusinessSettings? Business, ProductMcpSettings? Mcp, ProductWebSettings? Web = null,
    ProductResourceSettings? Resources = null);
internal sealed record ProductSettingsChangeInput(ProductSettingsDocument? Settings, string? PreviewId);
internal sealed record ProductSettingsIssue(string Group, string Message);

internal sealed class ProductSettings
{
    public const string Version = "rag-settings/1";
    public const string FileName = "rag-settings.json";
    private const string HistoryFolder = "rag-settings.history";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal const string VectorMemoryOption = "--vector-memory-mib", VectorMemoryVariable = "RAG_VECTOR_MEMORY_MIB";

    // Grupos y las opciones de arranque que sustituyen.
    internal static readonly (string Id, string Label, string[] Options)[] Groups =
    [
        ("ui", "Interfaz", ["--ui"]),
        ("identity", "Identidad y acceso", ["--identity", "--access-policy"]),
        ("network", "Acceso desde la red", ["--bind", "--bind-port", "--public-name", "--allowed-clients", "--https-certificate", "--https-certificate-password-env"]),
        ("activity", "Diario de actividad", ["--activity-journal", "--activity-retention-days"]),
        ("business", "Fuente de negocio", ["--business-operations-fixture", "--business-scope", "--business-source-age-minutes"]),
        ("mcp", "Clientes MCP", ["--mcp"]),
        ("web", "Búsqueda web", WebSearchConfiguration.OptionNames),
        ("resources", "Recursos", [VectorMemoryOption])
    ];

    // Modos de ensayo o especiales que tienen opciones fijas: el archivo no se aplica en ellos.
    private static readonly string[] SpecialModes = ["--snapshot-fixture", "--repository-fixture", "--remote-database-fixture", "--editorial-fixture",
        "--query-libraries", "--business-package"];

    public required string StateDirectory { get; init; }
    public string FilePath => Path.Combine(StateDirectory, FileName);
    public string? LoadedSha256 { get; private set; }
    public bool Applies { get; private set; }
    public Dictionary<string, string> Origins { get; } = new(StringComparer.Ordinal);
    public List<ProductSettingsIssue> StartupIssues { get; } = [];
    public string? LibrarySpace { get; init; }

    public static string Sha256(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    public string? CurrentSha256() => File.Exists(FilePath) ? Sha256(File.ReadAllBytes(FilePath)) : null;

    public ProductSettingsDocument? ReadFile(out string? error)
    {
        error = null;
        if (!File.Exists(FilePath)) return null;
        var info = new FileInfo(FilePath);
        if (info.Length > 65536 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { error = "El archivo de configuración es un enlace o supera 64 KiB."; return null; }
        try
        {
            var document = JsonSerializer.Deserialize<ProductSettingsDocument>(File.ReadAllBytes(FilePath), Json);
            if (document?.Version != Version) { error = $"El archivo de configuración no declara {Version}."; return null; }
            return document;
        }
        catch (JsonException ex) { error = "El archivo de configuración no es JSON válido: " + ex.Message; return null; }
    }

    /// <summary>
    /// Completa las opciones de arranque con el archivo. Lo explícito en la línea de órdenes manda; un grupo inválido no se aplica.
    /// </summary>
    public void Overlay(Dictionary<string, string> options)
    {
        foreach (var (id, _, keys) in Groups) Origins[id] = keys.Any(options.ContainsKey) ? "arranque" : "defecto";
        if (options.ContainsKey("--security-config")) Origins["identity"] = "arranque";
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(VectorMemoryVariable))) Origins["resources"] = "arranque";
        if (SpecialModes.Any(options.ContainsKey)) return;
        Applies = true;
        var document = ReadFile(out var error);
        if (File.Exists(FilePath)) LoadedSha256 = CurrentSha256();
        if (error is not null) { StartupIssues.Add(new("archivo", error)); return; }
        if (document is null) return;
        var identityFromCli = options.ContainsKey("--identity");
        foreach (var issue in Validate(document, identityFromCli ? options.GetValueOrDefault("--identity") : null, checkLockout: false))
            StartupIssues.Add(issue);
        var invalid = StartupIssues.Select(i => i.Group).ToHashSet(StringComparer.Ordinal);
        void Apply(string group, IEnumerable<(string Key, string? Value)> values)
        {
            if (Origins[group] == "arranque" || invalid.Contains(group)) return;
            var list = values.Where(v => v.Value is not null).ToList();
            if (list.Count == 0) return;
            foreach (var (key, value) in list) options[key] = value!;
            Origins[group] = "archivo";
        }
        Apply("ui", [("--ui", document.Ui)]);
        if (document.Identity is { Mode: "windows" } identity)
            Apply("identity", [("--identity", "windows"), ("--access-policy", identity.AccessPolicy)]);
        else if (document.Identity is { Mode: "local" } && Origins["identity"] != "arranque") Origins["identity"] = "archivo";
        if (document.Network is { Enabled: true } network && (options.GetValueOrDefault("--identity") == "windows"))
            Apply("network", [("--bind", network.Bind), ("--bind-port", network.Port?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("--public-name", network.PublicName), ("--allowed-clients", network.AllowedClients), ("--https-certificate", network.Certificate),
                ("--https-certificate-password-env", network.CertificatePasswordEnv)]);
        else if (document.Network is { Enabled: true } && Origins["network"] != "arranque" && !options.ContainsKey("--security-config"))
            StartupIssues.Add(new("network", "El acceso desde la red requiere identidad Windows activa; no se aplicó."));
        if (document.Activity is { Enabled: true } activity)
            Apply("activity", [("--activity-journal", "true"), ("--activity-retention-days", activity.RetentionDays?.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        if (document.Business is { Fixture: true } business)
            Apply("business", [("--business-operations-fixture", "true"), ("--business-scope", business.ScopePolicy),
                ("--business-source-age-minutes", business.SourceAgeMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        if (document.Mcp is { } mcp) Apply("mcp", [("--mcp", mcp.Enabled ? "true" : "false")]);
        if (document.Web is { Enabled: true } web)
            Apply("web", [("--web-search", web.Provider), ("--web-search-endpoint", web.Endpoint), ("--web-search-key-env", web.KeyEnv),
                ("--web-search-engine-env", web.EngineEnv), ("--web-search-allowed-domains", web.AllowedDomains),
                ("--web-search-excluded-domains", web.ExcludedDomains), ("--web-search-freshness", web.Freshness),
                ("--web-search-max-results", web.MaxResults?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("--web-search-libraries", web.AllowedLibraries is null ? null : web.AllowedLibraries.Count == 0 ? "[]" : string.Join(',', web.AllowedLibraries))]);
        else if (document.Web is { Enabled: false } && Origins["web"] != "arranque") Origins["web"] = "archivo";
        Apply("resources", [(VectorMemoryOption, document.Resources?.VectorMemoryMiB?.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
    }

    /// <summary>Normaliza el documento: rellena la versión y quita lo que no aplica a un grupo desactivado.</summary>
    public static ProductSettingsDocument Normalize(ProductSettingsDocument input) => new(
        Version,
        input.Ui,
        input.Identity is null ? null : input.Identity.Mode == "windows" ? input.Identity with { AccessPolicy = Trim(input.Identity.AccessPolicy) } : new("local", null),
        input.Network is null ? null : input.Network.Enabled
            ? input.Network with { Bind = Trim(input.Network.Bind), PublicName = Trim(input.Network.PublicName), AllowedClients = Trim(input.Network.AllowedClients),
                Certificate = Trim(input.Network.Certificate), CertificatePasswordEnv = Trim(input.Network.CertificatePasswordEnv) }
            : new(false, null, null, null, null, null, null),
        input.Activity is null ? null : input.Activity.Enabled ? input.Activity : new(false, null),
        input.Business is null ? null : input.Business.Fixture ? input.Business with { ScopePolicy = Trim(input.Business.ScopePolicy) } : new(false, null, null),
        input.Mcp,
        input.Web is null ? null : input.Web.Enabled
            ? new(true, Trim(input.Web.Provider), Trim(input.Web.Endpoint), input.Web.Provider == "searxng" ? null : Trim(input.Web.KeyEnv),
                input.Web.Provider == "google" ? Trim(input.Web.EngineEnv) : null, Trim(input.Web.AllowedDomains), Trim(input.Web.ExcludedDomains),
                Trim(input.Web.Freshness), input.Web.MaxResults, input.Web.AllowedLibraries)
            : new(false, null, null, null, null, null, null, null, null, input.Web.AllowedLibraries),
        // Un programa anterior a este grupo rechaza el archivo entero si lo encuentra: solo se guarda cuando cambia algo.
        input.Resources?.VectorMemoryMiB is null or LibraryVectorMemory.DefaultMebibytes ? null : input.Resources);

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Valida cada grupo con las mismas reglas que el arranque. <paramref name="checkLockout"/> exige que la política deje como
    /// administrador a quien la aplica (usuario de Windows de este proceso o de la petición).
    /// </summary>
    public List<ProductSettingsIssue> Validate(ProductSettingsDocument document, string? identityFromCli, bool checkLockout, IdentityPrincipal? requester = null)
    {
        var issues = new List<ProductSettingsIssue>();
        void Fail(string group, string message) => issues.Add(new(group, message));
        if (document.Ui is not (null or "product" or "workbench")) Fail("ui", "La interfaz admite «product» o «workbench».");
        var windowsIdentity = identityFromCli == "windows" || document.Identity?.Mode == "windows";
        if (document.Identity is { } identity)
        {
            if (identity.Mode is not ("local" or "windows")) Fail("identity", "La identidad admite «local» o «windows».");
            else if (identity.Mode == "windows")
            {
                if (!OperatingSystem.IsWindows()) Fail("identity", "La identidad Windows solo está disponible en Windows.");
                else if (identity.AccessPolicy is not { Length: > 0 } || !Path.IsPathFullyQualified(identity.AccessPolicy))
                    Fail("identity", "Indica la ruta absoluta de la política de acceso (access-policy/1).");
                else
                {
                    try
                    {
                        var policy = AccessPolicy.Load(identity.AccessPolicy);
                        if (checkLockout)
                        {
                            var who = requester ?? CurrentProcessPrincipal();
                            if (who is null || policy.RoleFor(who, LibrarySpace ?? "*") != AccessRole.Administrator)
                                Fail("identity", $"La política no deja como administrador a {who?.Name ?? "quien la aplica"}. Añade una concesión «administrator» para tu usuario o un grupo tuyo antes de activarla, o perderías el acceso a esta pantalla.");
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or JsonException)
                    { Fail("identity", "La política de acceso no es válida: " + ex.Message); }
                }
            }
        }
        if (document.Network is { Enabled: true } network)
        {
            if (!windowsIdentity) Fail("network", "El acceso desde la red requiere identidad Windows: ninguna ruta queda sin autenticación.");
            if (!IPAddress.TryParse(network.Bind, out var address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || IPAddress.IsLoopback(address))
                Fail("network", "Indica la dirección IP concreta de este equipo en la red (no 0.0.0.0 ni 127.0.0.1).");
            if (network.Port is not null and not (>= 1024 and <= 65535)) Fail("network", "El puerto de red debe estar entre 1024 y 65535.");
            if (network.PublicName is { } name && Uri.CheckHostName(name) == UriHostNameType.Unknown) Fail("network", "El nombre público no es un nombre de equipo válido.");
            try
            {
                var ranges = (network.AllowedClients ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(IpRange.Parse).ToList();
                if (ranges.Count is < 1 or > 16) Fail("network", "Indica de 1 a 16 rangos de clientes permitidos, por ejemplo 192.168.1.0/24.");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { Fail("network", ex.Message); }
            if (network.CertificatePasswordEnv is not { Length: >= 1 and <= 128 } variable || !variable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                Fail("network", "Indica el NOMBRE de la variable de entorno que guarda la contraseña del certificado.");
            else if (Environment.GetEnvironmentVariable(variable) is not { } password)
                Fail("network", $"La variable de entorno {variable} no está definida para este servidor.");
            else if (network.Certificate is not { Length: > 0 } pfx || !File.Exists(pfx))
                Fail("network", "Indica la ruta de un certificado PFX existente.");
            else
            {
                try
                {
                    using var certificate = X509CertificateLoader.LoadPkcs12FromFile(Path.GetFullPath(pfx), password, X509KeyStorageFlags.EphemeralKeySet);
                    if (!certificate.HasPrivateKey || certificate.NotBefore > DateTime.Now || DateTime.Now >= certificate.NotAfter)
                        Fail("network", "El certificado no tiene clave privada o está fuera de vigencia.");
                }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
                { Fail("network", "No se pudo abrir el certificado con esa contraseña."); }
            }
        }
        if (document.Activity is { Enabled: true } activity && activity.RetentionDays is not null and not (>= 1 and <= 3650))
            Fail("activity", "La retención del diario debe estar entre 1 y 3650 días.");
        if (document.Business is { Fixture: true } business)
        {
            if (business.ScopePolicy is not { Length: > 0 } scope || !Path.IsPathFullyQualified(scope) || !File.Exists(scope))
                Fail("business", "La fuente de ejemplo necesita la ruta absoluta de una política business-scope/1 existente.");
            if (business.SourceAgeMinutes is not null and not (>= 0 and <= 10080)) Fail("business", "La antigüedad simulada debe estar entre 0 y 10080 minutos.");
        }
        if (document.Web is { Enabled: true } web)
        {
            try
            {
                WebSearchConfiguration.Create(web.Provider, web.Endpoint, web.KeyEnv, web.EngineEnv, web.AllowedDomains, web.ExcludedDomains,
                    web.Freshness, web.MaxResults, allowedLibraries: web.AllowedLibraries);
            }
            catch (ArgumentException ex) { Fail("web", ex.Message); }
        }
        if (document.Resources?.VectorMemoryMiB is not null and not (>= 0 and <= LibraryVectorMemory.MaximumMebibytes))
            Fail("resources", $"La memoria para vectores debe estar entre 0 y {LibraryVectorMemory.MaximumMebibytes} MiB.");
        return issues;
    }

    private static IdentityPrincipal? CurrentProcessPrincipal()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return Current();
        [SupportedOSPlatform("windows")]
        static IdentityPrincipal? Current()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var groups = new List<string>();
            if (identity.Groups is { } list) foreach (var group in list) groups.Add(group.Value);
            return identity.User is { } user ? new IdentityPrincipal(identity.Name, user.Value, groups, "proceso") : null;
        }
    }

    public static string Serialize(ProductSettingsDocument document) => JsonSerializer.Serialize(document, Json);

    public string PreviewId(ProductSettingsDocument normalized) =>
        Wire.Id("product-settings-preview/1", Serialize(normalized), CurrentSha256() ?? "");

    /// <summary>Escribe el archivo de forma atómica y guarda la versión anterior en el historial (máximo 20).</summary>
    public void Save(ProductSettingsDocument normalized)
    {
        var history = Path.Combine(StateDirectory, HistoryFolder);
        if (File.Exists(FilePath))
        {
            Directory.CreateDirectory(history);
            File.Copy(FilePath, Path.Combine(history, DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6] + ".json"));
            foreach (var old in Directory.GetFiles(history, "*.json").Order(StringComparer.Ordinal).SkipLast(20)) File.Delete(old);
        }
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, Serialize(normalized));
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>Diferencias legibles entre lo guardado y lo propuesto.</summary>
    public static List<string> Describe(ProductSettingsDocument? before, ProductSettingsDocument after)
    {
        var changes = new List<string>();
        string Ui(string? v) => v switch { "product" => "Producto (Preguntar como inicio)", "workbench" => "Banco de pruebas", _ => "por defecto" };
        if (before?.Ui != after.Ui) changes.Add($"Interfaz: {Ui(before?.Ui)} → {Ui(after.Ui)}");
        string Id(ProductIdentitySettings? v) => v?.Mode == "windows" ? $"Windows con política {v.AccessPolicy}" : "local, sin identidad";
        if (Id(before?.Identity) != Id(after.Identity)) changes.Add($"Identidad: {Id(before?.Identity)} → {Id(after.Identity)}");
        string Net(ProductNetworkSettings? v) => v is { Enabled: true } ? $"https://{v.PublicName ?? v.Bind}:{v.Port?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "puerto+1"} para {v.AllowedClients}" : "solo este equipo";
        if (Net(before?.Network) != Net(after.Network)) changes.Add($"Red: {Net(before?.Network)} → {Net(after.Network)}");
        string Act(ProductActivitySettings? v) => v is { Enabled: true } ? $"activo, {v.RetentionDays ?? 30} días" : "inactivo";
        if (Act(before?.Activity) != Act(after.Activity)) changes.Add($"Diario de actividad: {Act(before?.Activity)} → {Act(after.Activity)}");
        string Bus(ProductBusinessSettings? v) => v is { Fixture: true } ? "ejemplo ficticio" : "ninguna";
        if (Bus(before?.Business) != Bus(after.Business)) changes.Add($"Fuente de negocio: {Bus(before?.Business)} → {Bus(after.Business)}");
        string Mcp(ProductMcpSettings? v) => v is { Enabled: false } ? "desactivado" : "activo";
        if (Mcp(before?.Mcp) != Mcp(after.Mcp)) changes.Add($"Clientes MCP: {Mcp(before?.Mcp)} → {Mcp(after.Mcp)}");
        static string Web(ProductWebSettings? v)
        {
            if (v is not { Enabled: true }) return "desactivada";
            try { var c = WebSearchConfiguration.Create(v.Provider, v.Endpoint, v.KeyEnv, v.EngineEnv, v.AllowedDomains, v.ExcludedDomains, v.Freshness, v.MaxResults, requireSecrets: false, allowedLibraries: v.AllowedLibraries);
                  return c.Describe() + (c.External ? " (la pregunta sale a " + c.Endpoint.Host + ")" : ""); }
            catch (ArgumentException) { return "activa (" + v.Provider + ")"; }
        }
        if (Web(before?.Web) != Web(after.Web)) changes.Add($"Búsqueda web: {Web(before?.Web)} → {Web(after.Web)}");
        static int Memory(ProductResourceSettings? v) => v?.VectorMemoryMiB ?? LibraryVectorMemory.DefaultMebibytes;
        if (Memory(before?.Resources) != Memory(after.Resources)) changes.Add($"Memoria para vectores: {Memory(before?.Resources)} MiB → {Memory(after.Resources)} MiB");
        return changes;
    }
}
