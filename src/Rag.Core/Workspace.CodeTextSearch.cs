using System.Text;
namespace Rag.Core;
public sealed record CodeTextCursor(int UnitIndex, int MatchOffset, string QueryId);
public sealed record CodeTextHit(string UnitPath, string SourceSha256, long ByteOffset, int ByteLength, string RangeSha256,
    int Line, string Match, string Excerpt, bool ExcerptTruncated);
public sealed record CodeTextSkipped(string UnitPath, string Reason);
public sealed record CodeTextSearchPage(string SnapshotId, long Generation, string QueryId, List<CodeTextHit> Hits,
    List<CodeTextSkipped> Skipped, int TotalUnits, int UnitsRead, long BytesRead, CodeTextCursor? Next, bool CurrentAtCompletion, string ScopeStatement);
public sealed partial class Workspace
{
    public CodeTextSearchPage SearchCodeText(string sourceId, string snapshotId, long generation, string query,
        string? pathFilter = null, bool caseSensitive = false, CodeTextCursor? cursor = null, CancellationToken cancellation = default, int maxHits = 100)
    {
        Wire.Require(maxHits is >= 1 and <= 100 && !string.IsNullOrWhiteSpace(query) && query.Length <= 160 && !query.Any(char.IsControl)
            && (pathFilter?.Length ?? 0) <= 160, "Consulta literal de 1-160 caracteres en una sola línea; filtro de ruta máximo 160.");
        var input = _store.Read(state =>
        {
            RequireSourceActivation(state, sourceId, snapshotId, generation);
            var snapshot = state.Snapshots[snapshotId];
            return (Snapshot: snapshot, Units: snapshot.Entries.Where(e => e.State == EntryState.Incluida && !e.IsDirectory
                && e.Sha256 is not null && e.Bytes is not null && AblAnalyzer.Supports(e.Path)
                && (string.IsNullOrEmpty(pathFilter) || e.Path.Contains(pathFilter, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.Path, StringComparer.Ordinal).ToList());
        });
        var identity = Wire.Id(snapshotId, generation.ToString(System.Globalization.CultureInfo.InvariantCulture), query, pathFilter ?? "", caseSensitive.ToString());
        Wire.Require(cursor is null || cursor.QueryId == identity && cursor.UnitIndex >= 0 && cursor.UnitIndex <= input.Units.Count
            && cursor.MatchOffset is >= 0 and <= 1000000, "Cursor de otra consulta/revisión o fuera de rango.");
        var index = cursor?.UnitIndex ?? 0; var skip = cursor?.MatchOffset ?? 0;
        var hits = new List<CodeTextHit>(); var skipped = new List<CodeTextSkipped>(); long bytesRead = 0; var readCount = 0;
        CodeTextCursor? next = null;
        var knownEncoding = AblAnalyzer.TryEncoding(input.Snapshot.Profile.EncodingName, out var encoding);
        for (; index < input.Units.Count; index++, skip = 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (readCount >= 25 || bytesRead >= 8 * 1024 * 1024) { next = new(index, skip, identity); break; }
            var unit = input.Units[index];
            if (unit.Bytes <= 1024 * 1024 && unit.Bytes > 8 * 1024 * 1024 - bytesRead) { next = new(index, skip, identity); break; }
            byte[]? verified = null;
            var observation = EvidenceAuditReader.Read(input.Snapshot.ReadRoot, new(unit.Path, unit.Sha256!, unit.Bytes!.Value, []),
                new EvidenceAuditLimits(MaxFileBytes: 1024 * 1024), 8 * 1024 * 1024 - bytesRead, cancellation, bytes => verified = bytes);
            bytesRead += observation.BytesRead; readCount++;
            if (observation.Status != EvidenceAuditStatus.VerifiedAtRead || verified is null)
            { skipped.Add(new(unit.Path, observation.Status + ": " + observation.DiagnosticCode)); continue; }
            var bom = AblAnalyzer.Bom(verified);
            if (!knownEncoding || bom.Length > 0 && bom.CodePage != encoding.CodePage)
            { skipped.Add(new(unit.Path, "ENCODING_UNKNOWN_OR_MISMATCH")); continue; }
            string text;
            try { text = encoding.GetString(verified, bom.Length, verified.Length - bom.Length); }
            catch (DecoderFallbackException) { skipped.Add(new(unit.Path, "ENCODING_INVALID")); continue; }
            var position = 0; var matchNumber = 0;
            while (position <= text.Length - query.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                var found = text.IndexOf(query, position, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                position = found + query.Length;
                if (matchNumber++ < skip) continue;
                if (hits.Count == maxHits) { next = new(index, matchNumber - 1, identity); break; }
                var byteStart = bom.Length + encoding.GetByteCount(text.AsSpan(0, found));
                var byteLength = encoding.GetByteCount(text.AsSpan(found, query.Length));
                var lineStart = found == 0 ? 0 : text.LastIndexOf('\n', found - 1) + 1;
                var lineEnd = text.IndexOf('\n', found); if (lineEnd < 0) lineEnd = text.Length;
                var excerptStart = Math.Max(lineStart, found - 80); var excerptEnd = Math.Min(lineEnd, found + query.Length + 80);
                hits.Add(new(unit.Path, unit.Sha256!, byteStart, byteLength,
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(verified.AsSpan(byteStart, byteLength))).ToLowerInvariant(),
                    text.AsSpan(0, found).Count('\n') + 1, text.Substring(found, query.Length), text[excerptStart..excerptEnd], excerptStart > lineStart || excerptEnd < lineEnd));
            }
            if (next is not null) break;
        }
        var current = _store.Read(state => state.Latest.GetValueOrDefault(sourceId) == snapshotId && state.SourceGenerations.GetValueOrDefault(sourceId) == generation);
        return new(snapshotId, generation, identity, hits, skipped, input.Units.Count, readCount, bytesRead, next, current,
            "Búsqueda literal no solapada en archivos ABL incluidos y físicamente verificados. 25 archivos/8 MiB/100 coincidencias por página; máximo 1 MiB por archivo. Excluidos y omitidos no implican ausencia; no inferencia ni ejecución.");
    }
}
