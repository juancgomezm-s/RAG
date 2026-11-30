using Rag.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Web;

// F5-H1 (SEG-005, SEG-006): credenciales de servicio para clientes de la API (por ejemplo, agentes). Las emite un
// administrador autenticado, con alcance por espacio, rol máximo de contribuidor, propietario y caducidad. El token se muestra
// una sola vez y solo se guarda su SHA-256; la revocación es inmediata en servidor. Nunca aparece en listados ni registros.
internal sealed record ServiceGrant(string Space, AccessRole Role);
internal sealed record ServiceCredential(string Id, string Name, string Owner, List<ServiceGrant> Grants, DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc, DateTimeOffset? RevokedUtc, string TokenSha256);
internal sealed record ServiceCredentialView(string Id, string Name, string Owner, List<ServiceGrant> Grants, DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc, DateTimeOffset? RevokedUtc, string State);
internal sealed record ServiceCredentialInput(string? Name, List<ServiceGrantInput>? Grants, int? ExpiresInDays);
internal sealed record ServiceGrantInput(string? Space, string? Role);

internal sealed class ServiceCredentialStore(string stateDirectory)
{
    public const string TokenPrefix = "rag_";
    private readonly string _file = Path.Combine(stateDirectory, "service-credentials.json");
    private readonly object _gate = new();
    private sealed record State(int Format, List<ServiceCredential> Credentials);

    private State Read() => File.Exists(_file)
        ? JsonSerializer.Deserialize<State>(File.ReadAllBytes(_file), Wire.Json) ?? throw new InvalidOperationException("Almacén de credenciales vacío.")
        : new State(1, []);

    private void Write(State state)
    {
        var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Wire.Json));
        File.Move(temp, _file, overwrite: true);
    }

    public static ServiceCredentialView View(ServiceCredential c, DateTimeOffset now) =>
        new(c.Id, c.Name, c.Owner, c.Grants, c.CreatedUtc, c.ExpiresUtc, c.RevokedUtc, c.RevokedUtc is not null ? "Revoked" : now >= c.ExpiresUtc ? "Expired" : "Active");

    public (ServiceCredentialView View, string Token) Issue(ServiceCredentialInput input, string owner, DateTimeOffset now)
    {
        Wire.Require(input.Name is { Length: >= 3 and <= 64 } && input.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && input.ExpiresInDays is >= 1 and <= 90 && input.Grants is { Count: >= 1 and <= 16 },
            "Indica nombre (3-64: letras, dígitos, - o _), caducidad de 1-90 días y 1-16 concesiones.");
        var grants = input.Grants.Select(g =>
        {
            Wire.Require(g.Space is not null && (g.Space == "*" || g.Space.StartsWith("library:", StringComparison.Ordinal) || g.Space.StartsWith("code:", StringComparison.Ordinal))
                && g.Space.Length <= 80, "Espacio inválido en la concesión.");
            var role = g.Role switch
            {
                "reader" => AccessRole.Reader, "contributor" => AccessRole.Contributor,
                "administrator" => throw new InvalidOperationException("Una credencial de servicio no puede administrar: los cambios de permisos y fuentes los hace una persona."),
                _ => throw new InvalidOperationException("Rol inválido: reader o contributor.")
            };
            return new ServiceGrant(g.Space, role);
        }).ToList();
        var token = TokenPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var credential = new ServiceCredential(Guid.NewGuid().ToString("N"), input.Name, owner, grants, now, now.AddDays(input.ExpiresInDays.Value), null, Hash(token));
        lock (_gate)
        {
            var state = Read();
            Wire.Require(state.Credentials.Count(c => c.RevokedUtc is null && now < c.ExpiresUtc) < 50, "Máximo de 50 credenciales activas.");
            Wire.Require(state.Credentials.All(c => c.Name != input.Name || c.RevokedUtc is not null || now >= c.ExpiresUtc), "Ya existe una credencial activa con ese nombre.");
            Write(state with { Credentials = [.. state.Credentials, credential] });
        }
        return (View(credential, now), token);
    }

    public List<ServiceCredentialView> List(DateTimeOffset now)
    {
        lock (_gate) return Read().Credentials.Select(c => View(c, now)).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
    }

    public ServiceCredentialView Revoke(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            var state = Read();
            var credential = state.Credentials.SingleOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("Credencial desconocida.");
            if (credential.RevokedUtc is not null) return View(credential, now);
            var revoked = credential with { RevokedUtc = now };
            Write(state with { Credentials = state.Credentials.Select(c => c.Id == id ? revoked : c).ToList() });
            return View(revoked, now);
        }
    }

    /// <summary>Resuelve un token vigente; la comparación se hace sobre su huella en tiempo constante.</summary>
    public ServiceCredential? Resolve(string token, DateTimeOffset now)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || token.Length is < 20 or > 100) return null;
        var hash = Encoding.ASCII.GetBytes(Hash(token));
        lock (_gate)
            return Read().Credentials.SingleOrDefault(c => c.RevokedUtc is null && now < c.ExpiresUtc
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(c.TokenSha256), hash));
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
