using System.Security.Cryptography;
using Rag.Inference.OmniIk;

namespace Rag.Core;

internal static class OmniIkManifestPin
{
    internal static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    internal static async Task RequireAsync(FileStream manifest, int schemaVersion, string? expected,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (expected is null && schemaVersion == 1) return;
        if (!IsSha256(expected))
            throw new InvalidDataException("El manifiesto OmniIk requiere una huella SHA-256 externa.");
        if (manifest.Length is <= 0 or > 65536)
            throw new InvalidDataException("El manifiesto OmniIk está vacío o fuera de presupuesto.");
        manifest.Position = 0;
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(manifest, cancellation).ConfigureAwait(false));
        if (!digest.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Los bytes del manifiesto OmniIk difieren de la huella fijada.");
    }

    internal static async Task<VerifiedOmniIkRuntimeManifest> VerifyAsync(FileStream manifest, string expectedBundle,
        string? expectedManifest, CancellationToken cancellation)
    {
        if (manifest.Length is <= 0 or > 65536)
            throw new InvalidDataException("El manifiesto OmniIk está vacío o fuera de presupuesto.");
        var verified = await OmniIkRuntimeManifestVerifier.LoadAndVerifyAsync(manifest.Name, cancellation, expectedManifest)
            .ConfigureAwait(false);
        if (!verified.BundleSha256.Equals(expectedBundle, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El paquete verificado no coincide con la huella del perfil.");
        if (expectedManifest is not null && !verified.ManifestSha256.Equals(expectedManifest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El manifiesto verificado no coincide con la huella del perfil.");
        return verified;
    }
}
