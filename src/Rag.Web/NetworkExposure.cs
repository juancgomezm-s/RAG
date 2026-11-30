using Rag.Core;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Rag.Web;

// F5-H1 (SEG-026, SEG-008): exposición de red opcional. Un listener HTTPS adicional en --bind, solo con identidad Windows,
// certificado PFX cuya contraseña llega por variable de entorno, y clientes limitados a rangos CIDR declarados. La puerta
// valida la petición de red completa (listener, HTTPS, IP, Host y Origin exactos) y después la presenta al resto del servidor
// con Host/Origin canónicos locales, de modo que todas las comprobaciones de origen existentes siguen aplicándose.
internal sealed record IpRange(IPAddress Network, int PrefixLength)
{
    public static IpRange Parse(string text)
    {
        var parts = text.Trim().Split('/');
        IPAddress? address = null; var prefix = -1;
        Wire.Require(parts.Length == 2 && IPAddress.TryParse(parts[0], out address) && int.TryParse(parts[1], out prefix)
            && prefix >= 0 && prefix <= (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128), "Rango CIDR inválido: " + text);
        return new(address!, prefix);
    }

    public bool Contains(IPAddress candidate)
    {
        if (candidate.IsIPv4MappedToIPv6) candidate = candidate.MapToIPv4();
        if (candidate.AddressFamily != Network.AddressFamily) return false;
        var a = Network.GetAddressBytes(); var b = candidate.GetAddressBytes();
        var full = PrefixLength / 8; var rest = PrefixLength % 8;
        for (var i = 0; i < full; i++) if (a[i] != b[i]) return false;
        return rest == 0 || (a[full] & (byte)(0xFF << (8 - rest))) == (b[full] & (byte)(0xFF << (8 - rest)));
    }
}

internal sealed class NetworkExposure
{
    public required IPAddress Address { get; init; }
    public required int Port { get; init; }
    public required string PublicAuthority { get; init; }
    public required IReadOnlyList<IpRange> AllowedClients { get; init; }
    public required X509Certificate2 Certificate { get; init; }

    public static NetworkExposure Load(IReadOnlyDictionary<string, string> options, int loopbackPort)
    {
        Wire.Require(options.GetValueOrDefault("--identity") == "windows",
            "Exponer el servidor en la red requiere --identity windows: ninguna ruta queda sin autenticación.");
        Wire.Require(IPAddress.TryParse(options["--bind"], out var address) && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any)
            && !address.Equals(IPAddress.Loopback), "--bind requiere una dirección concreta distinta de 127.0.0.1 y de todas las interfaces.");
        Wire.Require(int.TryParse(options.GetValueOrDefault("--bind-port", (loopbackPort + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            out var port) && port is >= 1024 and <= 65535, "--bind-port debe estar entre 1024 y 65535.");
        var name = options.GetValueOrDefault("--public-name") ?? address.ToString();
        Wire.Require(name.Length is >= 1 and <= 253 && Uri.CheckHostName(name) != UriHostNameType.Unknown, "--public-name inválido.");
        var ranges = (options.GetValueOrDefault("--allowed-clients") ?? throw new ArgumentException("--bind requiere --allowed-clients (rangos CIDR)."))
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(IpRange.Parse).ToList();
        Wire.Require(ranges.Count is >= 1 and <= 16, "Declara de 1 a 16 rangos CIDR en --allowed-clients.");
        var pfx = options.GetValueOrDefault("--https-certificate") ?? throw new ArgumentException("--bind requiere --https-certificate (PFX).");
        var variable = options.GetValueOrDefault("--https-certificate-password-env")
            ?? throw new ArgumentException("--bind requiere --https-certificate-password-env con el NOMBRE de la variable de entorno de la contraseña.");
        Wire.Require(variable.Length is >= 1 and <= 128 && variable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'), "Nombre de variable de entorno inválido.");
        var password = Environment.GetEnvironmentVariable(variable) ?? throw new ArgumentException($"La variable de entorno {variable} no está definida.");
        var file = new FileInfo(Path.GetFullPath(pfx));
        Wire.Require(file.Exists && file.Length is > 0 and <= 65536 && (file.Attributes & FileAttributes.ReparsePoint) == 0, "Certificado PFX inexistente, enlace o mayor de 64 KiB.");
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(file.FullName, password, X509KeyStorageFlags.UserKeySet);
        Wire.Require(certificate.HasPrivateKey && certificate.NotBefore <= DateTime.Now && DateTime.Now < certificate.NotAfter,
            "El certificado no tiene clave privada o está fuera de vigencia.");
        var authority = address.AddressFamily == AddressFamily.InterNetworkV6 && name == address.ToString() ? $"[{name}]:{port}" : $"{name}:{port}";
        return new NetworkExposure { Address = address, Port = port, PublicAuthority = authority, AllowedClients = ranges, Certificate = certificate };
    }

    public bool IsNetworkRequest(HttpContext context) =>
        context.Connection.LocalIpAddress is { } local && Normalize(local).Equals(Normalize(Address)) && context.Connection.LocalPort == Port;

    /// <summary>Valida la petición de red y la canoniza; null si se acepta, o el motivo del rechazo.</summary>
    public string? Admit(HttpContext context, string loopbackAuthority)
    {
        if (!context.Request.IsHttps) return "https";
        if (context.Connection.RemoteIpAddress is not { } remote || !AllowedClients.Any(r => r.Contains(remote))) return "client";
        if (!string.Equals(context.Request.Host.Value, PublicAuthority, StringComparison.OrdinalIgnoreCase)) return "host";
        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length != 0 && !string.Equals(origin, "https://" + PublicAuthority, StringComparison.OrdinalIgnoreCase)) return "origin";
        context.Request.Host = new HostString(loopbackAuthority);
        if (origin.Length != 0) context.Request.Headers.Origin = "http://" + loopbackAuthority;
        context.Response.Headers["Strict-Transport-Security"] = "max-age=31536000";
        return null;
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
