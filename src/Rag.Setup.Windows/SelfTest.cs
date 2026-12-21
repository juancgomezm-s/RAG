using System.Text.Json;

namespace Rag.Setup.Windows;

internal static class SelfTest
{
    public static int Run(string directory, string? actualWeb = null, string? actualState = null)
    {
        var root = Path.GetFullPath(directory);
        if (Directory.Exists(root)) throw new InvalidOperationException("La carpeta de prueba debe ser nueva.");
        Directory.CreateDirectory(root);
        var state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
        var web = Path.Combine(root, "Rag.Web.dll"); File.WriteAllText(web, "fixture");
        var sample = new SetupOptions("local", web, state, output, 5078, "fixture", false, "0.0.0.0", 5080, "rag.example", "", ["--library", "demo"]);
        var checks = new List<object>();
        void Check(string name, bool result) { checks.Add(new { name, result }); if (!result) throw new InvalidOperationException(name); }
        bool Invalid(SetupOptions x) { try { SetupWriter.Validate(x, false); return false; } catch (ArgumentException) { return true; } }
        Check("modo pendiente rechazado", Invalid(sample with { Mode = "accounts" }));
        Check("opciones incompletas rechazadas", Invalid(sample with { Extra = ["--library"] }));
        Check("opción reservada rechazada", Invalid(sample with { Extra = ["--identity", "windows"] }));
        Check("archivo de aplicación inexistente rechazado", Invalid(sample with { Web = Path.Combine(root, "other.dll") }));
        SetupWriter.Write(sample, false);
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "seguridad.json")))) Check("configuración local", doc.RootElement.GetProperty("mode").GetString() == "local" && !doc.RootElement.GetProperty("allowNetwork").GetBoolean());
        Check("lanzador creado", File.Exists(Path.Combine(output, "Iniciar-RAG.ps1")) && !File.Exists(Path.Combine(output, "politica-acceso.json")));
        var previous = File.ReadAllBytes(Path.Combine(output, "seguridad.json"));
        var refused = false; try { SetupWriter.Write(sample, false); } catch (IOException) { refused = true; }
        Check("no sobrescribe", refused && previous.SequenceEqual(File.ReadAllBytes(Path.Combine(output, "seguridad.json"))));
        var windowsDir = Directory.CreateDirectory(Path.Combine(root, "windows")).FullName;
        var win = sample with { Mode = "windows", Output = windowsDir, Admin = "EQUIPO\\usuario" };
        SetupWriter.Write(win, false);
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(windowsDir, "politica-acceso.json"))))
            Check("administrador inicial", doc.RootElement.GetProperty("grants")[0].GetProperty("principal").GetString() == win.Admin && doc.RootElement.GetProperty("grants")[0].GetProperty("role").GetString() == "administrator");
        var pfx = Path.Combine(root, "fixture.pfx"); File.WriteAllText(pfx, "fixture");
        var networkDir = Directory.CreateDirectory(Path.Combine(root, "network")).FullName;
        var remote = sample with { Output = networkDir, Network = true, Certificate = pfx };
        SetupWriter.Write(remote, false);
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(networkDir, "seguridad.json")))) Check("red explícita", doc.RootElement.GetProperty("allowNetwork").GetBoolean());
        var script = File.ReadAllText(Path.Combine(networkDir, "Iniciar-RAG.ps1"));
        Check("contraseña solicitada al iniciar", script.Contains("Read-Host", StringComparison.Ordinal) && script.Contains("-AsSecureString", StringComparison.Ordinal));
        Check("puertos iguales rechazados", Invalid(sample with { Network = true, Certificate = pfx, NetworkPort = sample.Port }));
        var openDir = Directory.CreateDirectory(Path.Combine(root, "open")).FullName;
        SetupWriter.Write(sample with { Mode = "open", Output = openDir, Network = true, Certificate = "", PublicName = "" }, false);
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(openDir, "seguridad.json"))))
            Check("modo abierto generado", doc.RootElement.GetProperty("mode").GetString() == "open");
        Check("modo abierto no solicita certificado", !File.ReadAllText(Path.Combine(openDir, "Iniciar-RAG.ps1")).Contains("Read-Host", StringComparison.Ordinal));
        if (actualWeb is not null && actualState is not null)
        {
            var live = Directory.CreateDirectory(Path.Combine(root, "real-local")).FullName;
            SetupWriter.Write(sample with { Web = Path.GetFullPath(actualWeb), State = Path.GetFullPath(actualState), Output = live, Port = 5237, Extra = [] }, false);
            var windowsLive = Directory.CreateDirectory(Path.Combine(root, "real-windows")).FullName;
            SetupWriter.Write(sample with { Mode = "windows", Web = Path.GetFullPath(actualWeb), State = Path.GetFullPath(actualState), Output = windowsLive, Port = 5238, Admin = Environment.UserDomainName + "\\" + Environment.UserName, Extra = [] });
            Check("lanzadores para servidor real preparados", File.Exists(Path.Combine(live, "Iniciar-RAG.ps1")) && File.Exists(Path.Combine(windowsLive, "Iniciar-RAG.ps1")));
            var openLive = Directory.CreateDirectory(Path.Combine(root, "real-open")).FullName;
            SetupWriter.Write(sample with { Mode = "open", Web = Path.GetFullPath(actualWeb), State = Path.GetFullPath(actualState), Output = openLive, Port = 5239, Network = true, Bind = "0.0.0.0", NetworkPort = 5240, Extra = [] }, false);
            Check("lanzador abierto para servidor real", File.Exists(Path.Combine(openLive, "Iniciar-RAG.ps1")));
        }
        File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = checks.Count, checks }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
