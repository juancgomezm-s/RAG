using System.Text.Json;
using System.Text.RegularExpressions;
using Rag.Core;

namespace Rag.Cli;

/// <summary>
/// Test seam for the Confluence command. It is honored only for fixture- sites, so a real
/// *.atlassian.net site always uses the default, non-redirecting HTTP handler.
/// </summary>
public static class ConfluenceCliTransport
{
    public static Func<HttpMessageHandler>? FixtureOverride { get; set; }
}

public static partial class Program
{
    private static readonly Regex EnvironmentName = new("^[A-Z_][A-Z0-9_]{0,63}$", RegexOptions.CultureInvariant);

    private static object RunConfluenceSnapshot(Arguments args, CancellationToken cancellation)
    {
        args.Allow("site", "space", "source", "dataset", "config-revision", "email-env", "token-env", "output", "page-size");
        var spec = new ConfluenceCloudSpaceSpec(args.Required("site"), args.Required("space"), args.Required("source"),
            args.Required("dataset"), args.Required("config-revision"), args.Integer("page-size", 25));
        var credential = new ConfluenceCloudCredential(SecretFromEnvironment(args.Required("email-env")),
            SecretFromEnvironment(args.Required("token-env")));
        var output = SafeFile(args.Required("output"));
        Wire.Require(!File.Exists(output), "El archivo de salida ya existe; indique uno nuevo.");

        var host = Uri.TryCreate(spec.SiteUrl, UriKind.Absolute, out var site) ? site.Host : "";
        var handler = host.StartsWith("fixture-", StringComparison.OrdinalIgnoreCase) ? ConfluenceCliTransport.FixtureOverride?.Invoke() : null;
        var snapshot = ConfluenceCloudSnapshotConnector.ReadSpaceAsync(spec, credential, handler, cancellation).GetAwaiter().GetResult();

        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot.Spec, Wire.Json);
        using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(bytes);
        return new
        {
            output,
            specSha256 = Hash(bytes),
            spaceId = snapshot.SpaceId,
            spaceName = snapshot.SpaceName,
            readPrincipal = snapshot.ReadPrincipal,
            watermark = snapshot.Spec.Pages[0].Watermark,
            apiRequests = snapshot.ApiRequests,
            pages = snapshot.Pages,
            limits = snapshot.Limits
        };
    }

    /// <summary>Reads a credential part from an environment variable. The value is never echoed.</summary>
    private static string SecretFromEnvironment(string name)
    {
        Wire.Require(EnvironmentName.IsMatch(name), "El nombre de variable de entorno no es válido (A-Z, 0-9, _).");
        var value = Environment.GetEnvironmentVariable(name);
        Wire.Require(!string.IsNullOrWhiteSpace(value), $"La variable de entorno {name} no está definida o está vacía.");
        return value!;
    }
}
