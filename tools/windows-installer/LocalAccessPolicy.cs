using System.Security.Principal;
using System.Text.Json;

namespace RagWindowsSetup;

internal static class LocalAccessPolicy
{
    internal static string Prepare(string data, bool existingOwnedData)
    {
        var file = Path.Combine(data, "config", "access-policy.json");
        if (File.Exists(file))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("La política local no puede ser un enlace.");
            return file; // Preserve operator policy; the Web validates its content and roles.
        }
        if (existingOwnedData)
            throw new IOException("Los datos anteriores no tienen política Windows. Conserva la instalación y prepara config/access-policy.json con un administrador explícito antes de actualizar; no se concedieron permisos.");
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new IOException("No se pudo acreditar al propietario Windows de la instalación.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, new { version = "access-policy/1", grants = new[] { new { principal = sid, role = "administrator", space = "*" } } });
        return file;
    }
}
