using System.Security.Cryptography;

namespace Rag.Core;

public sealed record WorkspaceWriteFile(string Path, string Kind, long? Bytes, string? Attributes, DateTimeOffset? LastWriteUtc, string? Sha256, string? ObservationError);
public sealed record WorkspaceWriteDiagnostic(string Operation, DateTimeOffset AtUtc, string ExceptionType, string HResult,
    WorkspaceWriteFile BeforeDestination, WorkspaceWriteFile AfterDestination, WorkspaceWriteFile Temporary,
    string ExpectedEnvelopeSha256, string Outcome, bool Retried);
public sealed class WorkspaceWriteException(WorkspaceWriteDiagnostic diagnostic, Exception original)
    : IOException("Escritura de estado no confirmada; sin reintento. " + Wire.Encode(diagnostic), original)
{
    public WorkspaceWriteDiagnostic Diagnostic { get; } = diagnostic;
}
internal static class WorkspaceWriteObservation
{
    internal static WorkspaceWriteFile Inspect(string path, bool hash)
    {
        try
        {
            if (Directory.Exists(path)) return new(path, "Directory", null, File.GetAttributes(path).ToString(), Directory.GetLastWriteTimeUtc(path), null, null);
            if (!File.Exists(path)) return new(path, "MissingOrNotVisible", null, null, null, null, null);
            var info = new FileInfo(path); var attributes = info.Attributes; string? digest = null;
            if (hash && !attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length <= 128L * 1024 * 1024)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[8192]; long read = 0; int count;
                while ((count = stream.Read(buffer)) > 0)
                {
                    read += count; if (read > 128L * 1024 * 1024) return new(path, "File", info.Length, attributes.ToString(), info.LastWriteTimeUtc, null, "ObservationByteBudget");
                    hasher.AppendData(buffer, 0, count);
                }
                digest = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            }
            return new(path, "File", info.Length, attributes.ToString(), info.LastWriteTimeUtc, digest, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return new(path, "ObservationFailed", null, null, null, null, ex.GetType().Name + ":0x" + ex.HResult.ToString("X8")); }
    }
    internal static WorkspaceWriteException Failure(string temporary, string destination, byte[] expected, WorkspaceWriteFile before, Exception original)
    {
        var digest = Convert.ToHexString(SHA256.HashData(expected)).ToLowerInvariant(); var after = Inspect(destination, true);
        var outcome = after.Kind == "Directory" ? "DestinationIsDirectory" : after.Sha256 == digest ? "ExpectedDestinationBytesPresentButOperationThrew"
            : after.Sha256 is not null ? "DifferentDestinationBytesPresent" : "DestinationOutcomeNotConfirmed";
        return new(new("File.Move(overwrite:true)", DateTimeOffset.UtcNow, original.GetType().FullName!, "0x" + original.HResult.ToString("X8"),
            before, after, Inspect(temporary, true), digest, outcome, false), original);
    }
}
