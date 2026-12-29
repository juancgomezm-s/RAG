using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Rag.Core;

/// <summary>
/// Ranking of the index as it was before the memory limit (commit b712f9f), kept as the reference of this suite: it loads
/// every vector of the publication and orders all the matches in SQL. Only the ties at the edge of the vector window, that
/// were arbitrary, are now resolved by position.
/// </summary>
internal sealed class ReferenceRanking(string path, LibraryIndexPublication publication) : IDisposable
{
    private const int MaxLexicalCandidates = 200000;
    private const int RerankFactor = 8;
    private const int MinRerank = 200;
    private VectorCache? _cache;

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open();
        return connection;
    }

    internal LibraryIndexSearchResult Search(IReadOnlySet<string> excluded, string query, string match, int lexicalWindow, double[]? queryVector,
        int vectorWindow, double minCosine, bool lexical, bool vector)
    {
        var terms = DocumentLexicalSearch.Terms(query);
        var cache = vector ? _cache ??= VectorCache.Load(this, publication, default) : null;
        var searchable = cache is not null ? cache.CountVisible(excluded) : CountVisibleSegments(publication.Id, excluded);
        var (lexicalHits, lexicalTotal, capped) = lexical ? SearchLexical(publication.Id, excluded, terms, match, lexicalWindow, default) : ([], 0, false);
        var (vectorHits, vectorTotal) = vector ? SearchVector(cache!, excluded, queryVector!, vectorWindow, minCosine, default) : ([], 0);
        return new(publication.Id, terms, lexicalTotal, capped, lexicalHits, vectorTotal, vector ? searchable - vectorTotal : 0, vectorHits, searchable);
    }

    public void Dispose() => _cache = null;

    private int CountVisibleSegments(string publicationId, IReadOnlySet<string> excluded)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT v.version_id, v.segment_count FROM publication_versions p CROSS JOIN versions v ON v.version_id=p.version_id
            WHERE p.publication_id=$p
            """;
        command.Parameters.AddWithValue("$p", publicationId);
        using var reader = command.ExecuteReader();
        long total = 0;
        while (reader.Read()) if (!excluded.Contains(reader.GetString(0))) total += reader.GetInt64(1);
        return (int)Math.Min(total, int.MaxValue);
    }

    private static string FtsPhrase(string term) => "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private (List<LibraryIndexSegmentHit> Hits, int Total, bool Capped) SearchLexical(string publicationId,
        IReadOnlySet<string> excluded, List<string> terms, string match, int window, CancellationToken cancellation)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        // One FTS lookup per term; the count of distinct matching terms reproduces the legacy ranking key.
        var union = string.Join(" UNION ALL ", terms.Select((_, i) =>
            $"SELECT rowid AS seq FROM segments_fts WHERE segments_fts MATCH $t{i}"));
        command.CommandText = $"""
            WITH hits AS ({union}), counted AS (SELECT seq, COUNT(*) AS c FROM hits GROUP BY seq)
            SELECT c.seq, c.c, s.segment_id, s.version_id, v.unit_path, s.number, s.text
            FROM counted c CROSS JOIN segments s ON s.seq=c.seq
            CROSS JOIN publication_versions p ON p.publication_id=$p AND p.version_id=s.version_id
            CROSS JOIN versions v ON v.version_id=s.version_id
            {(match == "all" ? "WHERE c.c = $n" : "")}
            ORDER BY c.c DESC, s.version_id, v.unit_path, s.number
            """;
        for (var i = 0; i < terms.Count; i++) command.Parameters.AddWithValue("$t" + i, FtsPhrase(terms[i]));
        command.Parameters.AddWithValue("$p", publicationId);
        command.Parameters.AddWithValue("$n", terms.Count);
        using var reader = command.ExecuteReader();
        var verified = new List<LibraryIndexSegmentHit>();
        var total = 0;
        var capped = false;
        var currentBand = int.MaxValue;
        var band = new List<LibraryIndexSegmentHit>();
        void Flush()
        {
            // Within a band of equal FTS counts, re-sort the exactly verified hits by the legacy key.
            verified.AddRange(band.OrderByDescending(h => h.MatchedTerms.Count).ThenBy(h => h.VersionId, StringComparer.Ordinal)
                .ThenBy(h => h.UnitPath, StringComparer.Ordinal).ThenBy(h => h.Number));
            band.Clear();
        }
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var version = reader.GetString(3);
            if (excluded.Contains(version)) continue;
            if (total >= MaxLexicalCandidates) { capped = true; break; }
            var ftsCount = reader.GetInt32(1);
            if (verified.Count >= window && ftsCount < currentBand) { total++; continue; }
            if (ftsCount != currentBand) { Flush(); currentBand = ftsCount; }
            // FTS5 proposes candidates; the legacy tokenizer decides the matched terms exactly.
            var words = DocumentLexicalSearch.Terms(reader.GetString(6)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matched = terms.Where(words.Contains).ToList();
            if (match == "all" ? matched.Count != terms.Count : matched.Count == 0) continue;
            total++;
            band.Add(new(reader.GetInt64(0), reader.GetString(2), version, reader.GetString(4), reader.GetInt32(5),
                matched.Count, matched));
        }
        Flush();
        var hits = verified.OrderByDescending(h => h.MatchedTerms.Count).ThenBy(h => h.VersionId, StringComparer.Ordinal)
            .ThenBy(h => h.UnitPath, StringComparer.Ordinal).ThenBy(h => h.Number).Take(window).ToList();
        return (hits, total, capped);
    }

    private (List<LibraryIndexSegmentHit> Hits, int Total) SearchVector(VectorCache cache, IReadOnlySet<string> excluded,
        double[] queryVector, int window, double minCosine, CancellationToken cancellation)
    {
        var query = LibraryIndexStore.Unit(queryVector);
        var (queryQ, queryScale) = Quantize(query);
        var keep = Math.Max(MinRerank, window * RerankFactor);
        var best = new PriorityQueue<int, (float Approx, int Row)>(keep + 1, Comparer<(float Approx, int Row)>.Create((a, b) =>
            a.Approx != b.Approx ? a.Approx.CompareTo(b.Approx) : b.Row.CompareTo(a.Row)));
        var excludedIndexes = cache.ExcludedVersionIndexes(excluded);
        var dimensions = cache.Dimensions;
        var total = 0;
        // Approximate cosines decide the counts; the threshold has a small margin and exact reranking decides membership.
        var margin = 2.5f / 127f;
        for (var row = 0; row < cache.Count; row++)
        {
            if ((row & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            if (excludedIndexes is not null && excludedIndexes.Contains(cache.VersionIndex[row])) continue;
            var approx = Dot(cache.Quantized.AsSpan(row * dimensions, dimensions), queryQ) * cache.Scales[row] * queryScale;
            if (approx >= minCosine) total++;
            if (approx < minCosine - margin) continue;
            if (best.Count < keep) best.Enqueue(row, (approx, row));
            else if (best.TryPeek(out _, out var lowest) && approx > lowest.Approx) best.EnqueueDequeue(row, (approx, row));
        }
        var rows = new List<int>(best.Count);
        while (best.Count > 0) rows.Add(best.Dequeue());
        var exact = ReadExact(cache, rows, cancellation);
        var ranked = rows.Select(row =>
        {
            var vector = exact[row];
            double dot = 0;
            for (var i = 0; i < query.Length; i++) dot += query[i] * vector[i];
            return (Row: row, Cosine: Math.Clamp(dot, -1, 1));
        }).Where(x => x.Cosine >= minCosine)
            .OrderByDescending(x => x.Cosine).ThenBy(x => cache.Versions[cache.VersionIndex[x.Row]], StringComparer.Ordinal)
            .ThenBy(x => cache.Paths[cache.VersionIndex[x.Row]], StringComparer.Ordinal).ThenBy(x => cache.Numbers[x.Row])
            .Take(window).ToList();
        return (ranked.Select(x => new LibraryIndexSegmentHit(cache.Sequences[x.Row], cache.SegmentIds[x.Row],
            cache.Versions[cache.VersionIndex[x.Row]], cache.Paths[cache.VersionIndex[x.Row]], cache.Numbers[x.Row], x.Cosine, [])).ToList(),
            total);
    }

    private Dictionary<int, float[]> ReadExact(VectorCache cache, List<int> rows, CancellationToken cancellation)
    {
        var result = new Dictionary<int, float[]>();
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT f32 FROM vectors_exact WHERE space_id=$space AND segment_sha256=$sha";
        command.Parameters.AddWithValue("$space", cache.SpaceId);
        var sha = command.Parameters.Add("$sha", SqliteType.Text);
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            sha.Value = cache.Hashes[row];
            var bytes = (byte[])command.ExecuteScalar()!;
            Wire.Require(bytes.Length == cache.Dimensions * sizeof(float), "Vector almacenado con dimensión incorrecta.");
            result[row] = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        }
        return result;
    }

    private sealed class VectorCache
    {
        internal required string PublicationId { get; init; }
        internal required string SpaceId { get; init; }
        internal required int Dimensions { get; init; }
        internal required int Count { get; init; }
        internal required sbyte[] Quantized { get; init; }
        internal required float[] Scales { get; init; }
        internal required long[] Sequences { get; init; }
        internal required string[] SegmentIds { get; init; }
        internal required string[] Hashes { get; init; }
        internal required int[] Numbers { get; init; }
        internal required int[] VersionIndex { get; init; }
        internal required string[] Versions { get; init; }
        internal required string[] Paths { get; init; }
        internal required int[] SegmentsPerVersion { get; init; }

        internal HashSet<int>? ExcludedVersionIndexes(IReadOnlySet<string> excluded)
        {
            if (excluded.Count == 0) return null;
            var result = new HashSet<int>();
            for (var i = 0; i < Versions.Length; i++) if (excluded.Contains(Versions[i])) result.Add(i);
            return result;
        }

        internal int CountVisible(IReadOnlySet<string> excluded)
        {
            if (excluded.Count == 0) return Count;
            var total = 0;
            for (var i = 0; i < Versions.Length; i++) if (!excluded.Contains(Versions[i])) total += SegmentsPerVersion[i];
            return total;
        }

        internal static VectorCache Load(ReferenceRanking store, LibraryIndexPublication publication, CancellationToken cancellation)
        {
            var spaceId = LibraryIndexStore.SpaceId(publication.Space);
            var dimensions = publication.Space.Dimensions;
            var count = publication.Segments;
            var quantized = new sbyte[(long)count * dimensions];
            var scales = new float[count];
            var sequences = new long[count];
            var segmentIds = new string[count];
            var hashes = new string[count];
            var numbers = new int[count];
            var versionIndex = new int[count];
            var versions = new List<string>();
            var paths = new List<string>();
            var perVersion = new List<int>();
            using var connection = store.Connect();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.seq, s.segment_id, s.sha256, s.number, s.version_id, v.unit_path, x.scale, x.q8
                FROM publication_versions p
                CROSS JOIN versions v ON v.version_id=p.version_id
                CROSS JOIN segments s ON s.version_id=p.version_id
                CROSS JOIN vectors x ON x.space_id=$space AND x.segment_sha256=s.sha256
                WHERE p.publication_id=$p
                ORDER BY s.version_id, s.number
                """;
            command.Parameters.AddWithValue("$space", spaceId);
            command.Parameters.AddWithValue("$p", publication.Id);
            using var reader = command.ExecuteReader();
            var row = 0;
            string? currentVersion = null;
            while (reader.Read())
            {
                if ((row & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                Wire.Require(row < count, "El índice contiene más fragmentos que su publicación.");
                var version = reader.GetString(4);
                if (version != currentVersion)
                {
                    versions.Add(version); paths.Add(reader.GetString(5)); perVersion.Add(0); currentVersion = version;
                }
                perVersion[^1]++;
                sequences[row] = reader.GetInt64(0);
                segmentIds[row] = reader.GetString(1);
                hashes[row] = reader.GetString(2);
                numbers[row] = reader.GetInt32(3);
                versionIndex[row] = versions.Count - 1;
                scales[row] = (float)reader.GetDouble(6);
                var blob = (byte[])reader.GetValue(7);
                Wire.Require(blob.Length == dimensions, "Vector cuantizado con dimensión incorrecta.");
                MemoryMarshal.Cast<byte, sbyte>(blob).CopyTo(quantized.AsSpan(row * dimensions, dimensions));
                row++;
            }
            Wire.Require(row == count, "El índice no tiene un vector por cada fragmento publicado.");
            return new()
            {
                PublicationId = publication.Id, SpaceId = spaceId, Dimensions = dimensions, Count = count,
                Quantized = quantized, Scales = scales, Sequences = sequences, SegmentIds = segmentIds, Hashes = hashes,
                Numbers = numbers, VersionIndex = versionIndex, Versions = [.. versions], Paths = [.. paths],
                SegmentsPerVersion = [.. perVersion]
            };
        }
    }

    private static (sbyte[] Values, float Scale) Quantize(float[] unit)
    {
        var max = 0f;
        foreach (var value in unit) max = Math.Max(max, Math.Abs(value));
        var factor = max == 0 ? 1f : max / 127f;
        var result = new sbyte[unit.Length];
        for (var i = 0; i < unit.Length; i++) result[i] = (sbyte)Math.Clamp(MathF.Round(unit[i] / factor), -127, 127);
        return (result, factor);
    }

    private static float Dot(ReadOnlySpan<sbyte> left, ReadOnlySpan<sbyte> right)
    {
        var i = 0;
        long sum = 0;
        if (Vector.IsHardwareAccelerated && left.Length >= Vector<sbyte>.Count)
        {
            var accumulator = Vector<int>.Zero;
            for (; i <= left.Length - Vector<sbyte>.Count; i += Vector<sbyte>.Count)
            {
                Vector.Widen(new Vector<sbyte>(left[i..]), out var l0, out var l1);
                Vector.Widen(new Vector<sbyte>(right[i..]), out var r0, out var r1);
                Vector.Widen(l0 * r0, out var a, out var b);
                Vector.Widen(l1 * r1, out var c, out var d);
                accumulator += a + b + c + d;
            }
            sum = Vector.Sum(accumulator);
        }
        for (; i < left.Length; i++) sum += left[i] * right[i];
        return sum;
    }
}
