using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

/// <summary>Selección explícita, leída al arrancar, del modo de identidad de esta instancia.</summary>
internal static class InstanceSecurityConfiguration
{
    public static void Apply(IDictionary<string, string> options)
    {
        if (!options.TryGetValue("--security-config", out var configured)) return;
        Wire.Require(!options.ContainsKey("--identity") && !options.ContainsKey("--access-policy"),
            "--security-config no se combina con --identity ni --access-policy.");
        var path = Path.GetFullPath(configured);
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        var file = new FileInfo(path);
        Wire.Require(file.Exists && file.Length is > 0 and <= 8192 && (file.Attributes & FileAttributes.ReparsePoint) == 0,
            "La configuración de seguridad no existe, es un enlace o supera 8 KiB.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        Wire.Require(root.ValueKind == JsonValueKind.Object, "La configuración de seguridad debe ser un objeto JSON.");
        var fields = root.EnumerateObject().ToArray();
        Wire.Require(fields.All(p => p.Name is "version" or "mode" or "accessPolicy" or "allowNetwork")
            && fields.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == fields.Length,
            "La configuración de seguridad contiene campos desconocidos o duplicados.");
        Wire.Require(root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
            && version.GetString() == "instance-security/1" && root.TryGetProperty("mode", out var mode)
            && mode.ValueKind == JsonValueKind.String, "Indique version instance-security/1 y mode open, local o windows.");
        var selected = root.GetProperty("mode").GetString();
        if (selected == "open")
        {
            Wire.Require(!root.TryGetProperty("accessPolicy", out _) && !root.TryGetProperty("allowNetwork", out _),
                "El modo abierto no acepta política ni allowNetwork; la red se elige con --bind.");
            options.Add("--anonymous-network", "true");
            options.Add("--open-http", "true");
            return;
        }
        if (selected == "local")
        {
            Wire.Require(!root.TryGetProperty("accessPolicy", out _), "El modo local no acepta política de identidad.");
            if (root.TryGetProperty("allowNetwork", out var network))
            {
                Wire.Require(network.ValueKind is JsonValueKind.True or JsonValueKind.False, "allowNetwork debe ser true o false.");
                if (network.GetBoolean()) options.Add("--anonymous-network", "true");
            }
            Wire.Require(!options.ContainsKey("--bind") || options.ContainsKey("--anonymous-network"), "El acceso sin cuentas desde la red requiere allowNetwork: true.");
            return;
        }
        Wire.Require(!root.TryGetProperty("allowNetwork", out _), "allowNetwork solo corresponde al modo local sin cuentas.");
        Wire.Require(selected == "windows" && root.TryGetProperty("accessPolicy", out var policy)
            && policy.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(policy.GetString()),
            "El modo windows requiere accessPolicy; local no admite política.");
        options.Add("--identity", "windows");
        options.Add("--access-policy", Path.GetFullPath(root.GetProperty("accessPolicy").GetString()!, Path.GetDirectoryName(path)!));
    }
}
