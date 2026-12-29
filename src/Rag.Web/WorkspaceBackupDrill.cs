using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Rag.Core;

namespace Rag.Web;

internal static class WorkspaceBackupDrill
{
    internal sealed record Result(bool Completed, int FilesVerified, long BytesVerified, long ElapsedMilliseconds,
        bool TemporaryFilesRemoved, bool ApplicationStarted, string[] Issues);

    internal static Result Run(string package, LocalWorkspaceBackupVerifyResult verification, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        if (!verification.Valid) return new(false, 0, 0, clock.ElapsedMilliseconds, true, false, ["PackageInvalid"]);
        var tempParent = Path.GetFullPath(Path.GetTempPath());
        var directory = Path.GetFullPath(Path.Combine(tempParent, "rag-backup-drill-" + Guid.NewGuid().ToString("N")));
        var prefix = directory + Path.DirectorySeparatorChar;
        int files = 0; long bytes = 0; var issues = new List<string>(); bool removed = false;
        try
        {
            Directory.CreateDirectory(directory);
            using var stream = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), verification.PackageSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("PackageChanged");
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            foreach (var file in verification.Files)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.GetFullPath(Path.Combine(directory, file.RelativePath));
                if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("UnsafeEntry");
                var entry = archive.GetEntry("files/" + file.RelativePath) ?? throw new InvalidDataException("MissingEntry");
                if (entry.Length != file.Bytes) throw new InvalidDataException("LengthMismatch");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var input = entry.Open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[65536]; long copied = 0; int count;
                    while ((count = input.Read(buffer)) != 0)
                    {
                        token.ThrowIfCancellationRequested(); copied += count;
                        if (copied > file.Bytes || bytes + copied > WorkspaceBackupEndpoints.ContentLimit) throw new InvalidDataException("ExpandedLimit");
                        output.Write(buffer, 0, count);
                    }
                    if (copied != file.Bytes) throw new InvalidDataException("LengthMismatch");
                    output.Flush(true);
                }
                using var materialized = File.OpenRead(target);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(materialized)), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("MaterializedHashMismatch");
                files++; bytes += file.Bytes;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { issues.Add("ExtractionOrReadbackFailed"); }
        finally
        {
            // The only recursive deletion is our generated direct child of the temporary directory.
            if (Path.GetDirectoryName(directory) != tempParent.TrimEnd(Path.DirectorySeparatorChar))
                throw new InvalidOperationException("Unexpected temporary parent");
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); removed = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { issues.Add("TemporaryCleanupFailed"); }
        }
        return new(issues.Count == 0 && files == verification.FileCount && bytes == verification.TotalBytes,
            files, bytes, clock.ElapsedMilliseconds, removed, false, issues.ToArray());
    }
}
