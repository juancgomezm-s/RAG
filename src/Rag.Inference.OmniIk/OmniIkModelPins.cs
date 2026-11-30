using System.Security.Cryptography;

namespace Rag.Inference.OmniIk;

/// <summary>
/// Opt-in model pinning for long-running hosts. The first verification of a model opens it read-only with
/// <see cref="FileShare.Read"/> and keeps that handle for the rest of the process: Windows then refuses any
/// writer, rename or delete of that file, so its bytes cannot change and the digest computed through the same
/// handle stays valid. Later acquisitions and revalidations reuse it instead of re-reading multi-GB weights.
/// Hosts that create or remove model files (tests, CLI) leave pinning disabled and keep hashing on every use.
/// </summary>
public static class OmniIkModelPins
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Pin> Pins = new(StringComparer.OrdinalIgnoreCase);
    private static volatile bool _enabled;

    internal static bool Enabled => _enabled;

    /// <summary>Enables pinning until the process exits. It cannot be disabled while pins may be shared.</summary>
    public static void EnableForProcessLifetime() => _enabled = true;

    internal static async ValueTask<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Pins.TryGetValue(fullPath, out var pinned))
            {
                // The retained handle denies write/rename/delete; a size change would mean the guarantee broke.
                if (pinned.Stream.Length != pinned.Length)
                {
                    throw new InvalidDataException("The pinned model artifact changed size while it was held.");
                }

                return pinned.Sha256;
            }

            var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
            try
            {
                var length = stream.Length;
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
                Pins[fullPath] = new Pin(stream, length, digest);
                return digest;
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Test-only release so fixtures can delete their temporary model files.</summary>
    internal static void ReleaseForTesting(string path)
    {
        Gate.Wait();
        try
        {
            if (Pins.Remove(Path.GetFullPath(path), out var pinned)) pinned.Stream.Dispose();
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed record Pin(FileStream Stream, long Length, string Sha256);
}
