using System.Security.Cryptography;

namespace Rag.Core;

internal static class EvidenceAuditReader
{
    internal static EvidenceAuditObservation NotRead(EvidenceAuditUnit u, EvidenceAuditStatus status, string code)
        => new(u.UnitPath, status, 0, null, null, [], code);
    internal static EvidenceAuditObservation Read(string root, EvidenceAuditUnit unit, EvidenceAuditLimits limits, long remaining,
        CancellationToken cancellation, Action<byte[]>? observeVerifiedBytes = null)
    {
        long read = 0; long? observedBytes = null; string? digest = null;
        EvidenceAuditObservation Failure(EvidenceAuditStatus status, string code) => new(unit.UnitPath, status, read, observedBytes, digest, [], code);
        if (unit.ExpectedBytes > limits.MaxFileBytes) return NotRead(unit, EvidenceAuditStatus.BudgetExceeded, "FILE_BUDGET");
        if (unit.ExpectedBytes > remaining) return NotRead(unit, EvidenceAuditStatus.BudgetExceeded, "TOTAL_BYTE_BUDGET");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Paths.SafeRelative(unit.UnitPath)) return Failure(EvidenceAuditStatus.UnsafePath, "UNSAFE_RELATIVE_PATH");
            var path = Paths.Full(Path.Combine(root, unit.UnitPath));
            if (!Paths.Within(path, root)) return Failure(EvidenceAuditStatus.UnsafePath, "OUTSIDE_ROOT");
            bool Safe()
            {
                try { Paths.NoLinks(root); Paths.NoLinks(Path.GetDirectoryName(path)!); }
                catch (IOException) { return false; }
                return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;
            }
            if (!Safe()) return Failure(EvidenceAuditStatus.UnsafePath, "LINK_OR_NON_FILE");
            var before = new FileInfo(path); observedBytes = before.Length; var stamp = before.LastWriteTimeUtc;
            var cap = Math.Min((long)limits.MaxFileBytes, remaining);
            if (observedBytes > cap) return Failure(EvidenceAuditStatus.BudgetExceeded, "OBSERVED_BYTE_BUDGET");
            // Un único buffer acotado. Los bytes nunca entran en la persistencia o el informe.
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bytes = new byte[checked((int)observedBytes.Value)];
                while (read < bytes.Length)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var count = stream.Read(bytes, (int)read, Math.Min(64 * 1024, bytes.Length - (int)read));
                    if (count == 0) return Failure(EvidenceAuditStatus.Unstable, "SHORT_READ"); read += count;
                }
                if (stream.Length != observedBytes) return Failure(EvidenceAuditStatus.Unstable, "LENGTH_CHANGED");
                digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                if (!Safe()) return Failure(EvidenceAuditStatus.UnsafePath, "PATH_CHANGED");
                var after = new FileInfo(path);
                if (after.Length != observedBytes || after.LastWriteTimeUtc != stamp) return Failure(EvidenceAuditStatus.Unstable, "METADATA_CHANGED");
            }
            cancellation.ThrowIfCancellationRequested();
            if (digest != unit.SourceSha256 || observedBytes != unit.ExpectedBytes) return Failure(EvidenceAuditStatus.Changed, "SOURCE_CONTENT_CHANGED");
            var ranges = new List<EvidenceAuditRange>();
            foreach (var anchor in unit.Anchors)
            {
                cancellation.ThrowIfCancellationRequested(); var loc = anchor.Location;
                Wire.Require(loc.ByteOffset >= 0 && loc.ByteLength > 0 && loc.ByteOffset <= read - loc.ByteLength, "Localizador fuera de los bytes verificados.");
                ranges.Add(new(anchor.EvidenceId, loc.ByteOffset, loc.ByteLength,
                    Convert.ToHexString(SHA256.HashData(bytes.AsSpan(checked((int)loc.ByteOffset), checked((int)loc.ByteLength)))).ToLowerInvariant()));
            }
            observeVerifiedBytes?.Invoke(bytes);
            return new(unit.UnitPath, EvidenceAuditStatus.VerifiedAtRead, read, observedBytes, digest, ranges, null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return Failure(EvidenceAuditStatus.Cancelled, "CANCELLED"); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Failure(EvidenceAuditStatus.Missing, "SOURCE_MISSING"); }
        catch (UnauthorizedAccessException) { return Failure(EvidenceAuditStatus.AccessDenied, "SOURCE_ACCESS_DENIED"); }
        catch (IOException ex) { return Failure(EvidenceAuditStatus.IoError, "SOURCE_IO_" + ex.HResult.ToString("x8", System.Globalization.CultureInfo.InvariantCulture)); }
    }
}
