using System.Text.Json;
using System.Security.Principal;

namespace Rag.Setup.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--self-test", var directory]) return SelfTest.Run(directory);
        if (args is ["--self-test", var testDirectory, var actualWeb, var actualState]) return SelfTest.Run(testDirectory, actualWeb, actualState);
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
        return 0;
    }
}

internal sealed record SetupOptions(string Mode, string Web, string State, string Output, int Port,
    string Admin, bool Network, string Bind, int NetworkPort, string PublicName, string Certificate, string[] Extra);

internal static class SetupWriter
{
    private static readonly string[] Reserved = ["--state", "--port", "--security-config", "--identity", "--access-policy", "--bind", "--bind-port", "--public-name", "--allowed-clients", "--https-certificate", "--https-certificate-password-env"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void Validate(SetupOptions x, bool verifyAccount = true)
    {
        if (x.Mode is not ("open" or "local" or "windows")) throw new ArgumentException("Selecciona un modo disponible.");
        if (!Path.IsPathFullyQualified(x.Web) || !File.Exists(x.Web) || !string.Equals(Path.GetFileName(x.Web), "Rag.Web.dll", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Selecciona el archivo Rag.Web.dll de una versión compatible.");
        if (!Path.IsPathFullyQualified(x.State) || !Directory.Exists(x.State)) throw new ArgumentException("Selecciona una carpeta de datos existente.");
        if (!Path.IsPathFullyQualified(x.Output) || !Directory.Exists(x.Output)) throw new ArgumentException("Selecciona una carpeta de destino existente.");
        if (x.Port is < 1024 or > 65535) throw new ArgumentException("El puerto local debe estar entre 1024 y 65535.");
        if (x.Mode == "windows")
        {
            if (string.IsNullOrWhiteSpace(x.Admin)) throw new ArgumentException("Indica la cuenta o grupo Windows administrador.");
            if (verifyAccount) try { _ = (SecurityIdentifier)new NTAccount(x.Admin).Translate(typeof(SecurityIdentifier)); }
            catch (IdentityNotMappedException) { throw new ArgumentException("No se encontró la cuenta o grupo Windows indicado."); }
        }
        if (x.Network)
        {
            if (!System.Net.IPAddress.TryParse(x.Bind, out var ip) || System.Net.IPAddress.IsLoopback(ip)) throw new ArgumentException("Indica una dirección de escucha válida para la red.");
            if (x.Mode == "windows" && (ip.Equals(System.Net.IPAddress.Any) || ip.Equals(System.Net.IPAddress.IPv6Any))) throw new ArgumentException("Con Windows indica la dirección concreta de este equipo.");
            if (x.NetworkPort is < 1024 or > 65535 || x.NetworkPort == x.Port) throw new ArgumentException("El puerto de red debe ser válido y distinto del puerto local.");
            if (x.Mode != "open" && Uri.CheckHostName(x.PublicName) == UriHostNameType.Unknown) throw new ArgumentException("Indica el nombre o dirección pública del servidor.");
            if (x.Mode != "open" && (!Path.IsPathFullyQualified(x.Certificate) || !File.Exists(x.Certificate) || !x.Certificate.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Selecciona un certificado PFX existente para ese nombre.");
        }
        if (x.Extra.Length % 2 != 0 || x.Extra.Where((_, i) => i % 2 == 0).Any(k => !k.StartsWith("--", StringComparison.Ordinal) || Reserved.Contains(k, StringComparer.Ordinal)) || x.Extra.Where((_, i) => i % 2 == 1).Any(v => v.StartsWith("--", StringComparison.Ordinal)))
            throw new ArgumentException("Las opciones adicionales deben ser pares opción y valor, una línea por elemento, sin repetir las opciones que configura el asistente.");
        if (x.Extra.Where((_, i) => i % 2 == 0).Distinct(StringComparer.Ordinal).Count() != x.Extra.Length / 2) throw new ArgumentException("Hay opciones adicionales repetidas.");
        foreach (var name in new[] { "seguridad.json", "politica-acceso.json", "Iniciar-RAG.ps1" })
            if (File.Exists(Path.Combine(x.Output, name))) throw new IOException("Ya existe " + name + " en la carpeta elegida; selecciona otra carpeta para evitar sobrescribir.");
    }

    public static void Write(SetupOptions x, bool verifyAccount = true)
    {
        Validate(x, verifyAccount);
        var security = x.Mode == "open" ? new Dictionary<string, object> { ["version"] = "instance-security/1", ["mode"] = "open" }
            : x.Mode == "local" ? new Dictionary<string, object> { ["version"] = "instance-security/1", ["mode"] = "local", ["allowNetwork"] = x.Network }
            : new Dictionary<string, object> { ["version"] = "instance-security/1", ["mode"] = "windows", ["accessPolicy"] = "politica-acceso.json" };
        var policy = new { version = "access-policy/1", grants = new[] { new { principal = x.Admin, role = "administrator", space = "*" } } };
        var list = new List<string> { x.Web, "--state", x.State, "--port", x.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--security-config", Path.Combine(x.Output, "seguridad.json") };
        if (x.Network)
        {
            list.AddRange(["--bind", x.Bind, "--bind-port", x.NetworkPort.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            if (x.Mode != "open") list.AddRange(["--public-name", x.PublicName, "--https-certificate", x.Certificate, "--https-certificate-password-env", "RAG_SETUP_CERT_PASSWORD"]);
            if (x.Mode == "windows") list.AddRange(["--allowed-clients", "0.0.0.0/0,::/0"]);
        }
        list.AddRange(x.Extra);
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(list, Json)));
        var script = "# Lanzador generado por el asistente de RAG.\r\n$ragArgs = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + encoded + "')) | ConvertFrom-Json\r\n";
        if (x.Network && x.Mode != "open") script += "$ragSecure = Read-Host 'Contraseña del certificado PFX' -AsSecureString\r\n$ragPtr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($ragSecure)\r\ntry {\r\n  $env:RAG_SETUP_CERT_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ragPtr)\r\n  & dotnet @ragArgs\r\n} finally {\r\n  [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ragPtr)\r\n  Remove-Item Env:RAG_SETUP_CERT_PASSWORD -ErrorAction SilentlyContinue\r\n}\r\n";
        else script += "& dotnet @ragArgs\r\n";
        var written = new List<string>();
        try
        {
            void Create(string name, string content) { var path = Path.Combine(x.Output, name); using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); written.Add(path); using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)); writer.Write(content); }
            Create("seguridad.json", JsonSerializer.Serialize(security, Json));
            if (x.Mode == "windows") Create("politica-acceso.json", JsonSerializer.Serialize(policy, Json));
            Create("Iniciar-RAG.ps1", script);
        }
        catch { foreach (var file in written) try { File.Delete(file); } catch (IOException) { } throw; }
    }
}
