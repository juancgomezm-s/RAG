using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Rag.Core;

/// <summary>
/// Ranking of a publication. Every published segment has a position: versions in the order of their ID and, inside each one,
/// the segment number, which is also the order that breaks ties. Memory holds one entry per version, one byte per segment
/// while a text query runs and the vector blocks that fit in <see cref="LibraryVectorMemory"/>; the rest is read from disk.
/// </summary>
internal sealed partial class LibraryIndexStore
{
    private const int ParallelSegments = 50_000;
    private const int MaximumWorkers = 4;
    private readonly object _rankingGate = new();
    // Preparing a publication can take a while: the searches of the one that is ready do not wait for it.
    private readonly object _preparationGate = new();
    // The one in use and, while a publication is prepared, the one that readers still query.
    private readonly List<RankingMap> _maps = [];
    private LibraryVectorBlocks? _blocks;
    private bool _blocksOpened;
    private bool _released;

    /// <summary>Segments whose vectors were read from disk by the last search of this store, for measurements.</summary>
    internal long LastStreamedSegments { get; private set; }

    /// <summary>A run of segments with consecutive row numbers; a version is normally one run.</summary>
    private readonly record struct Run(long FirstSeq, int Count, int Version, int Position);

    private sealed class RankingMap
    {
        internal required string PublicationId { get; init; }
        internal required DocumentVectorSpace Space { get; init; }
        internal required string[] Versions { get; init; }
        /// <summary>Position of the first segment of each version, and the total at the end.</summary>
        internal required int[] Offsets { get; init; }
        /// <summary>Runs ordered by row number, the order in which the text index lists its matches.</summary>
        internal required Run[] Runs { get; init; }
        internal required long[] FirstSeqs { get; init; }
        internal int Total => Offsets[^1];
        internal int Segments(int version) => Offsets[version + 1] - Offsets[version];
        internal int VersionAt(int position)
        {
            var index = Array.BinarySearch(Offsets, position);
            if (index < 0) return ~index - 1;
            // Versions without segments share the offset of the next one.
            while (Offsets[index + 1] == position) index++;
            return index;
        }

        // Filled by the first search that needs vectors: the blocks and the order in which they are on disk.
        internal Block[]? Blocks;
        internal int[]? DiskOrder;
        internal bool Incomplete;
    }

    /// <summary>Vectors of a version: where its copy is and, when it fits in the limit, its content. Maps share them.</summary>
    private sealed class Block
    {
        private static readonly byte[] Released = [];
        internal long Id;
        private byte[]? _data;
        internal ReadOnlySpan<byte> Data => Volatile.Read(ref _data);

        internal void Keep(ReadOnlySpan<byte> data)
        {
            if (Volatile.Read(ref _data) is not null || !LibraryVectorMemory.TryReserve(data.Length)) return;
            // Another search may have kept it, or its publication may have been released meanwhile.
            if (Interlocked.CompareExchange(ref _data, data.ToArray(), null) is not null) LibraryVectorMemory.Release(data.Length);
        }

        internal void Release()
        {
            if (Interlocked.Exchange(ref _data, Released) is { Length: > 0 } data) LibraryVectorMemory.Release(data.Length);
        }
    }

    // ---------------------------------------------------------------- map

    private RankingMap MapFor(LibraryIndexPublication publication, bool vectors, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Ready(publication.Id, vectors) is { } ready) return ready;
        lock (_preparationGate)
        {
            if (Ready(publication.Id, vectors) is { } prepared) return prepared;
            var map = Ready(publication.Id, vectors: false) ?? LoadMap(publication, cancellation);
            if (vectors) LoadBlocks(map, cancellation);
            lock (_rankingGate)
            {
                if (_maps.Contains(map)) return map;
                if (_released)
                {
                    // The library moved to another index while this search was starting: it ends without keeping anything.
                    foreach (var block in map.Blocks ?? []) block.Release();
                    return map;
                }
                if (_maps.Count == 2) Forget(_maps[0]);
                _maps.Add(map);
                return map;
            }
        }
    }

    private RankingMap? Ready(string publicationId, bool vectors)
    {
        lock (_rankingGate)
        {
            if (_maps.Find(x => x.PublicationId == publicationId) is not { } map || vectors && (map.Blocks is null || map.Incomplete)) return null;
            if (_maps[^1] != map) { _maps.Remove(map); _maps.Add(map); }
            return map;
        }
    }

    private RankingMap LoadMap(LibraryIndexPublication publication, CancellationToken cancellation)
    {
        var versions = new List<string>(publication.Versions);
        var offsets = new List<int>(publication.Versions + 1) { 0 };
        var runs = new List<Run>(publication.Versions);
        var first = new List<long>(publication.Versions);
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.version_id, v.segment_count,
                   (SELECT s.seq FROM segments s WHERE s.version_id=p.version_id AND s.number=0),
                   (SELECT s.seq FROM segments s WHERE s.version_id=p.version_id AND s.number=v.segment_count-1)
            FROM publication_versions p CROSS JOIN versions v ON v.version_id=p.version_id
            WHERE p.publication_id=$p ORDER BY p.version_id
            """;
        command.Parameters.AddWithValue("$p", publication.Id);
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                if ((versions.Count & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                var version = versions.Count; var count = reader.GetInt32(1);
                versions.Add(reader.GetString(0));
                Wire.Require(count == 0 || !reader.IsDBNull(2) && !reader.IsDBNull(3), "El índice no contiene los fragmentos de una versión publicada.");
                if (count == 0) first.Add(0);
                else if (reader.GetInt64(3) - reader.GetInt64(2) == count - 1)
                { first.Add(reader.GetInt64(2)); runs.Add(new(reader.GetInt64(2), count, version, offsets[^1])); }
                else { first.Add(reader.GetInt64(2)); runs.AddRange(SplitRuns(versions[^1], version, offsets[^1], count)); }
                offsets.Add(checked(offsets[^1] + count));
            }
        Wire.Require(versions.Count == publication.Versions && offsets[^1] == publication.Segments, "El índice no coincide con el tamaño de su publicación.");
        runs.Sort((a, b) => a.FirstSeq.CompareTo(b.FirstSeq));
        return new()
        {
            PublicationId = publication.Id, Space = publication.Space, Versions = [.. versions], Offsets = [.. offsets], Runs = [.. runs], FirstSeqs = [.. first]
        };
    }

    private List<Run> SplitRuns(string id, int version, int position, int count)
    {
        var result = new List<Run>();
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT seq, number FROM segments WHERE version_id=$v ORDER BY number";
        command.Parameters.AddWithValue("$v", id);
        using var reader = command.ExecuteReader();
        var row = 0;
        while (reader.Read())
        {
            Wire.Require(reader.GetInt32(1) == row, "Los fragmentos de una versión no están completos.");
            var seq = reader.GetInt64(0);
            if (result.Count > 0 && result[^1] is var last && last.FirstSeq + last.Count == seq) result[^1] = last with { Count = last.Count + 1 };
            else result.Add(new(seq, 1, version, position + row));
            row++;
        }
        Wire.Require(row == count, "Los fragmentos de una versión no están completos.");
        return result;
    }

    /// <summary>Leaves a publication out of memory. A search that is still using it ends normally.</summary>
    private void Forget(RankingMap map)
    {
        _maps.Remove(map);
        if (map.Blocks is null) return;
        var shared = _maps.SelectMany(other => other.Blocks ?? []).ToHashSet();
        foreach (var block in map.Blocks) if (!shared.Contains(block)) block.Release();
    }

    private void ForgetPublications(Func<string, bool> forget)
    {
        lock (_preparationGate)
            lock (_rankingGate)
                foreach (var map in _maps.Where(map => forget(map.PublicationId)).ToList()) Forget(map);
    }

    private void ReleaseRanking()
    {
        lock (_preparationGate)
        {
            lock (_rankingGate)
            {
                _released = true;
                while (_maps.Count > 0) Forget(_maps[^1]);
            }
            _blocks?.Dispose();
            _blocks = null;
            _blocksOpened = false;
        }
    }

    // ---------------------------------------------------------------- upkeep

    internal string? CheckContent(CancellationToken cancellation)
    {
        using var connection = Connect();
        return DatabaseCheck.Problem(connection, cancellation);
    }

    /// <summary>Problem of the copy of the vectors; null when it is right or this index does not use one.</summary>
    internal string? CheckVectorCopy(CancellationToken cancellation)
    {
        lock (_preparationGate) if (OpenBlocks() is null) return null;
        using var connection = _blocks!.Connect();
        return DatabaseCheck.Problem(connection, cancellation);
    }

    internal void RebuildVectorCopy(string publicationId, CancellationToken cancellation)
    {
        var publication = ReadPublication(publicationId) ?? throw new InvalidOperationException("Publicación de índice desconocida.");
        using var tenure = LibraryGenerationAdmission.Enter(_path, _admissionSeal);
        lock (_preparationGate)
        {
            Wire.Require(OpenBlocks() is { IsReadOnly: false }, "La copia de vectores no se puede escribir en este momento.");
            // A search that is still running finishes with the vectors of the index.
            lock (_rankingGate) while (_maps.Count > 0) Forget(_maps[^1]);
            try { _blocks!.Clear(); }
            catch (SqliteException)
            {
                // Damaged beyond what a deletion can fix: it only holds copies, so the file starts again.
                _blocks!.Dispose(); _blocksOpened = false;
                LibraryVectorBlocks.Delete(_path);
                Wire.Require(OpenBlocks() is not null, "La copia de vectores no se puede escribir en este momento.");
            }
            MapFor(publication, vectors: true, cancellation);
        }
    }

    private LibraryVectorBlocks? OpenBlocks()
    {
        if (!_blocksOpened) { _blocks = _inspection ? null : LibraryVectorBlocks.TryOpen(_path, IsReadOnly); _blocksOpened = true; }
        return _blocks;
    }

    // ---------------------------------------------------------------- vector blocks

    private const int BuildBytes = 32 * 1024 * 1024;

    /// <summary>Finds the block of every version, building the missing ones when this store may write.</summary>
    private void LoadBlocks(RankingMap map, CancellationToken cancellation)
    {
        var spaceId = SpaceId(map.Space);
        var ids = new long[map.Versions.Length];
        if (OpenBlocks() is { } blocks)
            try
            {
                var known = blocks.List(spaceId, cancellation);
                if (!SameVectors(map, blocks, known, cancellation))
                {
                    if (!blocks.IsReadOnly) blocks.Remove(spaceId, null);
                    known.Clear();
                }
                var missing = new List<int>();
                for (var version = 0; version < ids.Length; version++)
                {
                    if (map.Segments(version) == 0) continue;
                    if (known.TryGetValue(map.Versions[version], out var block) && block.FirstSeq == map.FirstSeqs[version] && block.Segments == map.Segments(version)) ids[version] = block.Id;
                    else missing.Add(version);
                }
                if (!blocks.IsReadOnly)
                {
                    BuildBlocks(map, blocks, spaceId, missing, ids, cancellation);
                    if (known.Count > 2 * ids.Length + 1000) RemoveUnusedBlocks(blocks, spaceId, known, cancellation);
                }
            }
            catch (Exception ex) when (ex is SqliteException or IOException)
            {
                // Without the copy (full disk, damaged file) the search reads the index: slower, same result.
                Array.Clear(ids);
            }
        var order = Enumerable.Range(0, ids.Length).Where(version => map.Segments(version) > 0).ToArray();
        Array.Sort(order, (a, b) => ids[a] != ids[b] ? ids[a].CompareTo(ids[b]) : a.CompareTo(b));
        lock (_rankingGate)
        {
            // A new publication shares nearly all its versions with the previous one, and what is already in memory.
            var known = new Dictionary<string, Block>(StringComparer.Ordinal);
            foreach (var other in _maps.Where(other => other.Blocks is not null && other.Space == map.Space))
                for (var version = 0; version < other.Versions.Length; version++) known[other.Versions[version]] = other.Blocks![version];
            var result = new Block[ids.Length];
            for (var version = 0; version < result.Length; version++)
            {
                result[version] = known.GetValueOrDefault(map.Versions[version]) ?? new();
                Volatile.Write(ref result[version].Id, ids[version]);
            }
            map.DiskOrder = order;
            map.Blocks = result;
            map.Incomplete = false;
        }
    }

    /// <summary>
    /// Compares some blocks with the index. An index created again for the same documents can hold vectors computed another
    /// day; a copy of the previous ones would order the candidates with them.
    /// </summary>
    private bool SameVectors(RankingMap map, LibraryVectorBlocks blocks, Dictionary<string, (long Id, long FirstSeq, int Segments)> known, CancellationToken cancellation)
    {
        var stored = Enumerable.Range(0, map.Versions.Length).Where(version => map.Segments(version) > 0 && known.ContainsKey(map.Versions[version])).ToList();
        if (stored.Count == 0) return true;
        const int samples = 16;
        using var assembler = new BlockAssembler(this, map.Space);
        using var reader = new LibraryVectorBlocks.Reader(blocks);
        foreach (var version in Enumerable.Range(0, Math.Min(samples, stored.Count)).Select(i => stored[(int)((long)i * stored.Count / Math.Min(samples, stored.Count))]))
        {
            cancellation.ThrowIfCancellationRequested();
            var block = known[map.Versions[version]];
            if (block.Segments == map.Segments(version) && !reader.Read(block.Id).SequenceEqual(assembler.Read(map.Versions[version], map.Segments(version)))) return false;
        }
        return true;
    }

    private void BuildBlocks(RankingMap map, LibraryVectorBlocks blocks, string spaceId, List<int> missing, long[] ids, CancellationToken cancellation)
    {
        if (missing.Count == 0) return;
        using var assembler = new BlockAssembler(this, map.Space);
        var batch = new List<(string, long, int, byte[])>(); var members = new List<int>(); long bytes = 0;
        void Save()
        {
            var added = blocks.Add(spaceId, batch);
            for (var i = 0; i < added.Count; i++) ids[members[i]] = added[i];
            batch.Clear(); members.Clear(); bytes = 0;
        }
        // In the order of the index, so that reading it is sequential.
        foreach (var version in missing.OrderBy(version => map.FirstSeqs[version]))
        {
            cancellation.ThrowIfCancellationRequested();
            var data = assembler.Read(map.Versions[version], map.Segments(version));
            batch.Add((map.Versions[version], map.FirstSeqs[version], map.Segments(version), data)); members.Add(version); bytes += data.Length;
            if (bytes >= BuildBytes || batch.Count == 4096) Save();
        }
        if (batch.Count > 0) Save();
    }

    private void RemoveUnusedBlocks(LibraryVectorBlocks blocks, string spaceId, Dictionary<string, (long Id, long FirstSeq, int Segments)> known, CancellationToken cancellation)
    {
        var alive = new HashSet<string>(StringComparer.Ordinal);
        using (var connection = Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT version_id FROM versions";
            using var reader = command.ExecuteReader();
            while (reader.Read()) alive.Add(reader.GetString(0));
        }
        cancellation.ThrowIfCancellationRequested();
        var unused = known.Where(x => !alive.Contains(x.Key)).Select(x => x.Value.Id).ToList();
        if (unused.Count > 0) blocks.Remove(spaceId, unused);
    }

    /// <summary>Reads the vectors of a version from the index in the layout of a block.</summary>
    private sealed class BlockAssembler : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteCommand _command;
        private readonly SqliteParameter _version;
        private readonly int _dimensions;

        internal BlockAssembler(LibraryIndexStore store, DocumentVectorSpace space)
        {
            _dimensions = space.Dimensions;
            _connection = store.Connect();
            _command = _connection.CreateCommand();
            _command.CommandText = """
                SELECT x.scale, x.q8 FROM segments s CROSS JOIN vectors x ON x.space_id=$space AND x.segment_sha256=s.sha256
                WHERE s.version_id=$v ORDER BY s.number
                """;
            _command.Parameters.AddWithValue("$space", SpaceId(space));
            _version = _command.Parameters.Add("$v", SqliteType.Text);
        }

        internal byte[] Read(string version, int segments)
        {
            lock (_command)
            {
                var data = new byte[BlockBytes(segments, _dimensions)];
                var scales = MemoryMarshal.Cast<byte, float>(data.AsSpan(0, segments * sizeof(float)));
                _version.Value = version;
                using var reader = _command.ExecuteReader();
                var row = 0;
                while (reader.Read())
                {
                    Wire.Require(row < segments, "El índice contiene más fragmentos que su publicación.");
                    scales[row] = (float)reader.GetDouble(0);
                    var vector = raw.sqlite3_column_blob(reader.Handle, 1);
                    Wire.Require(vector.Length == _dimensions, "Vector cuantizado con dimensión incorrecta.");
                    vector.CopyTo(data.AsSpan(segments * sizeof(float) + row * _dimensions));
                    row++;
                }
                Wire.Require(row == segments, "El índice no tiene un vector por cada fragmento publicado.");
                return data;
            }
        }

        public void Dispose() { _command.Dispose(); _connection.Dispose(); }
    }

    private static int BlockBytes(int segments, int dimensions) => checked(segments * (sizeof(float) + dimensions));

    // ---------------------------------------------------------------- text

    /// <summary>
    /// Legacy order: more query words first, then version, path and segment number. The text index says which segments have
    /// each word; the text of a candidate is read only to confirm it with the exact words before it enters the window.
    /// </summary>
    private (List<LibraryIndexSegmentHit> Hits, int Total, bool Capped) SearchLexical(RankingMap map, bool[]? excluded, List<string> terms,
        string match, int window, CancellationToken cancellation)
    {
        var counts = CountTerms(map, excluded, terms, cancellation);
        var least = match == "all" ? terms.Count : 1;
        var perCount = new int[terms.Count + 1];
        foreach (var count in counts) perCount[count]++;
        var total = 0;
        for (var level = least; level <= terms.Count; level++) total += perCount[level];

        var hits = new List<(int Position, LibraryIndexSegmentHit Hit)>();
        // Candidates with fewer exact words than the text index announced wait for the level that corresponds to them.
        var demoted = new SortedDictionary<int, LibraryIndexSegmentHit>[terms.Count + 1];
        var examined = 0; var capped = false;
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.seq, s.segment_id, s.text, v.unit_path FROM segments s CROSS JOIN versions v ON v.version_id=s.version_id
            WHERE s.version_id=$v AND s.number=$n
            """;
        var version = command.Parameters.Add("$v", SqliteType.Text);
        var number = command.Parameters.Add("$n", SqliteType.Integer);
        for (var level = terms.Count; level >= least && hits.Count < window && !capped; level--)
        {
            IEnumerator<KeyValuePair<int, LibraryIndexSegmentHit>>? waiting = demoted[level]?.GetEnumerator();
            var hasWaiting = waiting?.MoveNext() == true;
            var position = perCount[level] == 0 ? -1 : Array.IndexOf(counts, (byte)level);
            while (hits.Count < window && (position >= 0 || hasWaiting))
            {
                if (position < 0 || hasWaiting && waiting!.Current.Key < position)
                {
                    hits.Add((waiting!.Current.Key, waiting.Current.Value));
                    hasWaiting = waiting.MoveNext();
                    continue;
                }
                cancellation.ThrowIfCancellationRequested();
                if (++examined > MaxLexicalCandidates) { capped = true; break; }
                var owner = map.VersionAt(position);
                version.Value = map.Versions[owner]; number.Value = position - map.Offsets[owner];
                using (var reader = command.ExecuteReader())
                {
                    Wire.Require(reader.Read(), "El índice no contiene un fragmento publicado.");
                    var words = DocumentLexicalSearch.Terms(reader.GetString(2)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var matched = terms.Where(words.Contains).ToList();
                    if (matched.Count < least) total--;
                    else
                    {
                        var hit = new LibraryIndexSegmentHit(reader.GetInt64(0), reader.GetString(1), map.Versions[owner], reader.GetString(3),
                            position - map.Offsets[owner], matched.Count, matched);
                        if (matched.Count >= level) hits.Add((position, hit));
                        else (demoted[matched.Count] ??= []).Add(position, hit);
                    }
                }
                position = position + 1 < counts.Length ? Array.IndexOf(counts, (byte)level, position + 1) : -1;
            }
        }
        // The exact words can also find more than the text index announced.
        return (hits.OrderByDescending(x => x.Hit.MatchedTerms.Count).ThenBy(x => x.Position).Select(x => x.Hit).ToList(), total, capped);
    }

    /// <summary>
    /// The passages whose matched words are the most informative first, then version, path and segment number. Reads the text
    /// of a candidate only to confirm it, like <see cref="SearchLexical"/>. The weights count only what this reader can see.
    /// </summary>
    private (List<LibraryIndexSegmentHit> Hits, int Total, bool Capped, List<DocumentTermWeight> Weights) SearchInformative(RankingMap map,
        bool[]? excluded, int searchable, List<string> terms, int window, CancellationToken cancellation)
    {
        var query = new InformativeQuery(terms);
        var weights = new int[query.Ranking.Count];
        var passages = new int[query.Ranking.Count];
        var related = new bool[query.Ranking.Count];
        var scores = WeighTerms(map, excluded, searchable, query, weights, passages, related, cancellation);
        for (var i = 0; i < related.Length; i++) if (related[i]) query.Widen(query.Ranking[i]);
        var weightOf = query.Ranking.Select((term, i) => (term, weights[i])).ToDictionary(x => x.term, x => x.Item2, StringComparer.Ordinal);
        var perScore = new int[weights.Sum() + 1];
        foreach (var score in scores) perScore[score]++;
        var total = map.Total - perScore[0];

        var hits = new List<(int Score, int Position, LibraryIndexSegmentHit Hit)>();
        // Candidates with fewer exact words than the text index announced wait for the turn of their real score.
        var waiting = new PriorityQueue<LibraryIndexSegmentHit, (int Below, int Position)>();
        var examined = 0; var capped = false;
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.seq, s.segment_id, s.text, v.unit_path FROM segments s CROSS JOIN versions v ON v.version_id=s.version_id
            WHERE s.version_id=$v AND s.number=$n
            """;
        var version = command.Parameters.Add("$v", SqliteType.Text);
        var number = command.Parameters.Add("$n", SqliteType.Integer);
        var level = perScore.Length - 1; var next = -1;
        while (hits.Count < window)
        {
            while (level > 0 && next < 0)
            {
                if (perScore[level] == 0) { level--; continue; }
                next = Array.IndexOf(scores, (ushort)level);
            }
            if (waiting.TryPeek(out var held, out var turn) && (level == 0 || (turn.Below, turn.Position).CompareTo((-level, next)) < 0))
            {
                hits.Add((-turn.Below, turn.Position, held));
                waiting.Dequeue();
                continue;
            }
            if (level == 0) break;
            cancellation.ThrowIfCancellationRequested();
            if (++examined > MaxLexicalCandidates) { capped = true; break; }
            var position = next;
            next = position + 1 < scores.Length ? Array.IndexOf(scores, (ushort)level, position + 1) : -1;
            var owner = map.VersionAt(position);
            version.Value = map.Versions[owner]; number.Value = position - map.Offsets[owner];
            using (var reader = command.ExecuteReader())
            {
                Wire.Require(reader.Read(), "El índice no contiene un fragmento publicado.");
                var text = reader.GetString(2);
                var matched = query.Matched(DocumentLexicalSearch.Terms(text).ToHashSet(StringComparer.OrdinalIgnoreCase));
                var score = matched.Sum(t => weightOf.GetValueOrDefault(t));
                if (score == 0) total--;
                else
                {
                    var hit = new LibraryIndexSegmentHit(reader.GetInt64(0), reader.GetString(1), map.Versions[owner], reader.GetString(3),
                        position - map.Offsets[owner], (double)score / InformativeRanking.Scale, matched) { NamedTerms = query.Named(text, matched) };
                    if (score >= level) hits.Add((score, position, hit));
                    else waiting.Enqueue(hit, (-score, position));
                }
            }
            if (next < 0) level--;
        }
        return (hits.OrderByDescending(x => x.Score).ThenBy(x => x.Position).Select(x => x.Hit).ToList(), total, capped,
            query.Ranking.Select((term, i) => new DocumentTermWeight(term, passages[i], (double)weights[i] / InformativeRanking.Scale) { Related = related[i] }).ToList());
    }

    /// <summary>The added weight of the query words of each position. The rarity of a word is known only after reading its matches.</summary>
    private ushort[] WeighTerms(RankingMap map, bool[]? excluded, int searchable, InformativeQuery query, int[] weights, int[] passages, bool[] related,
        CancellationToken cancellation)
    {
        var workers = map.Total < ParallelSegments ? 1 : Math.Clamp(Math.Min(weights.Length, Environment.ProcessorCount / 2), 1, MaximumWorkers);
        var connections = new List<SqliteConnection>();
        try
        {
            for (var i = 0; i < workers; i++) connections.Add(Connect());
            var scores = Enumerable.Range(0, workers).Select(_ => new ushort[map.Total]).ToArray();
            var next = -1;
            InParallel(workers, worker =>
            {
                var target = scores[worker];
                var marks = new Marks(new ulong[(map.Total + 63) / 64]);
                for (var term = Interlocked.Increment(ref next); term < weights.Length; term = Interlocked.Increment(ref next))
                {
                    Array.Clear(marks.Bits); marks.Count = 0;
                    WalkTerm(connections[worker], map, excluded, string.Join(" OR ", query.Spellings(query.Ranking[term]).Select(FtsPhrase)), ref marks, cancellation);
                    if (marks.Count == 0 && DocumentWordForms.For(query.Ranking[term]) is { Count: > 0 } forms)
                    {
                        WalkTerm(connections[worker], map, excluded, string.Join(" OR ", forms.Select(FtsPhrase)), ref marks, cancellation);
                        related[term] = marks.Count > 0;
                    }
                    passages[term] = marks.Count;
                    var weight = weights[term] = InformativeRanking.Weight(marks.Count, searchable);
                    for (var word = 0; word < marks.Bits.Length; word++)
                        for (var bits = marks.Bits[word]; bits != 0; bits &= bits - 1)
                            target[word * 64 + BitOperations.TrailingZeroCount(bits)] += (ushort)weight;
                }
            });
            for (var i = 1; i < workers; i++)
                for (var position = 0; position < scores[0].Length; position++) scores[0][position] += scores[i][position];
            return scores[0];
        }
        finally { foreach (var connection in connections) connection.Dispose(); }
    }

    private interface IPositions { void Add(int position); }
    private readonly struct Counts(byte[] values) : IPositions { public void Add(int position) => values[position]++; }
    private struct Marks(ulong[] bits) : IPositions
    {
        internal readonly ulong[] Bits = bits;
        internal int Count;
        public void Add(int position) { Bits[position >> 6] |= 1UL << position; Count++; }
    }

    /// <summary>How many query terms each position has, one byte per published segment.</summary>
    private byte[] CountTerms(RankingMap map, bool[]? excluded, List<string> terms, CancellationToken cancellation)
    {
        var workers = map.Total < ParallelSegments ? 1 : Math.Clamp(Math.Min(terms.Count, Environment.ProcessorCount / 2), 1, MaximumWorkers);
        var connections = new List<SqliteConnection>();
        try
        {
            // Opened one by one: a coordinated index admits its readers through an exclusive gate.
            for (var i = 0; i < workers; i++) connections.Add(Connect());
            var counts = Enumerable.Range(0, workers).Select(_ => new byte[map.Total]).ToArray();
            var next = -1;
            InParallel(workers, worker =>
            {
                for (var term = Interlocked.Increment(ref next); term < terms.Count; term = Interlocked.Increment(ref next))
                    CountTerm(connections[worker], map, excluded, terms[term], counts[worker], cancellation);
            });
            for (var i = 1; i < workers; i++) AddBytes(counts[0], counts[i]);
            return counts[0];
        }
        finally { foreach (var connection in connections) connection.Dispose(); }
    }

    private static void CountTerm(SqliteConnection connection, RankingMap map, bool[]? excluded, string term, byte[] counts, CancellationToken cancellation)
    {
        var target = new Counts(counts);
        WalkTerm(connection, map, excluded, FtsPhrase(term), ref target, cancellation);
    }

    private static void WalkTerm<T>(SqliteConnection connection, RankingMap map, bool[]? excluded, string expression, ref T target,
        CancellationToken cancellation) where T : struct, IPositions
    {
        var code = raw.sqlite3_prepare_v2(connection.Handle, "SELECT rowid FROM segments_fts WHERE segments_fts MATCH ?1 ORDER BY rowid", out var statement);
        using (statement)
        {
            if (code == raw.SQLITE_OK) code = raw.sqlite3_bind_text(statement, 1, expression);
            if (code != raw.SQLITE_OK) throw new SqliteException("No se pudo consultar el índice de texto.", code);
            var runs = map.Runs; var run = 0; var rows = 0;
            while ((code = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
            {
                if ((++rows & 8191) == 0) cancellation.ThrowIfCancellationRequested();
                var seq = raw.sqlite3_column_int64(statement, 0);
                // Matches come in row order, like the runs: older versions of the library fall between them.
                while (run < runs.Length && seq >= runs[run].FirstSeq + runs[run].Count) run++;
                if (run == runs.Length) return;
                if (seq < runs[run].FirstSeq || excluded is not null && excluded[runs[run].Version]) continue;
                target.Add(runs[run].Position + (int)(seq - runs[run].FirstSeq));
            }
            if (code != raw.SQLITE_DONE) throw new SqliteException("No se pudo consultar el índice de texto.", code);
        }
    }

    private static void AddBytes(byte[] target, byte[] source)
    {
        var i = 0;
        for (; i <= target.Length - Vector<byte>.Count; i += Vector<byte>.Count) (new Vector<byte>(target, i) + new Vector<byte>(source, i)).CopyTo(target, i);
        for (; i < target.Length; i++) target[i] += source[i];
    }

    private static void InParallel(int workers, Action<int> work)
    {
        if (workers == 1) { work(0); return; }
        try { Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, work); }
        catch (AggregateException ex) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw(); }
    }

    // ---------------------------------------------------------------- vectors

    private readonly record struct Candidate(float Cosine, int Position) : IComparable<Candidate>
    {
        // The worst goes first: lower cosine and, with the same one, later position.
        public int CompareTo(Candidate other) => Cosine != other.Cosine ? Cosine.CompareTo(other.Cosine) : other.Position.CompareTo(Position);
    }

    private sealed class Scan(int keep)
    {
        internal readonly PriorityQueue<Candidate, Candidate> Best = new(keep + 1);
        internal int Total; internal long Streamed;
        internal void Offer(Candidate candidate)
        {
            if (Best.Count < keep) Best.Enqueue(candidate, candidate);
            else if (candidate.CompareTo(Best.Peek()) > 0) Best.EnqueueDequeue(candidate, candidate);
        }
    }

    private (List<LibraryIndexSegmentHit> Hits, int Total) SearchVector(RankingMap map, bool[]? excluded, double[] queryVector,
        int window, double minCosine, CancellationToken cancellation)
    {
        var query = Unit(queryVector);
        var (quantized, queryScale) = Quantize(query);
        var wide = Array.ConvertAll(quantized, value => (short)value);
        var keep = Math.Max(MinRerank, window * RerankFactor);
        var (blocks, order) = (map.Blocks!, map.DiskOrder!);
        var dimensions = map.Space.Dimensions;
        var workers = map.Total < ParallelSegments ? 1 : Math.Clamp(Environment.ProcessorCount / 2, 1, MaximumWorkers);
        var limits = Partition(map, order, workers);
        var scans = Enumerable.Range(0, workers).Select(_ => new Scan(keep)).ToArray();
        // Approximate cosines decide the counts; the threshold has a small margin and exact reranking decides membership.
        var margin = 2.5f / 127f;
        BlockAssembler? assembler = null;
        try
        {
            if (order.Any(version => blocks[version].Id == 0 && blocks[version].Data.IsEmpty)) assembler = new BlockAssembler(this, map.Space);
            InParallel(workers, worker =>
            {
                LibraryVectorBlocks.Reader? reader = null;
                try
                {
                    for (var i = limits[worker]; i < limits[worker + 1]; i++)
                    {
                        if ((i & 63) == 0) cancellation.ThrowIfCancellationRequested();
                        var version = order[i];
                        if (excluded is not null && excluded[version]) continue;
                        var segments = map.Segments(version); var bytes = BlockBytes(segments, dimensions);
                        var data = blocks[version].Data;
                        if (data.IsEmpty)
                        {
                            data = ReadCopy(ref reader, blocks[version].Id);
                            if (data.Length != bytes)
                            {
                                // Never copied, or removed by another process: the index has the same vectors.
                                if (blocks[version].Id != 0) map.Incomplete = true;
                                data = ReadFromIndex(ref assembler, map, version, segments);
                            }
                            scans[worker].Streamed += segments;
                            blocks[version].Keep(data);
                        }
                        Score(data, segments, dimensions, wide, queryScale, map.Offsets[version], minCosine, margin, scans[worker]);
                    }
                }
                finally { reader?.Dispose(); }
            });
        }
        finally { assembler?.Dispose(); }
        LastStreamedSegments = scans.Sum(scan => scan.Streamed);
        var best = scans.SelectMany(scan => scan.Best.UnorderedItems.Select(item => item.Element)).OrderDescending().Take(keep).ToList();
        return (Rerank(map, best, query, window, minCosine, cancellation), scans.Sum(scan => scan.Total));
    }

    private ReadOnlySpan<byte> ReadCopy(scoped ref LibraryVectorBlocks.Reader? reader, long id)
    {
        if (id == 0 || _blocks is not { } blocks) return default;
        try { return (reader ??= new(blocks)).Read(id); }
        catch (SqliteException) { return default; }
    }

    private byte[] ReadFromIndex(ref BlockAssembler? assembler, RankingMap map, int version, int segments)
    {
        lock (map) assembler ??= new BlockAssembler(this, map.Space);
        return assembler.Read(map.Versions[version], segments);
    }

    private static int[] Partition(RankingMap map, int[] order, int workers)
    {
        var limits = new int[workers + 1]; limits[workers] = order.Length;
        long seen = 0; var next = 1;
        for (var i = 0; i < order.Length && next < workers; i++)
        {
            seen += map.Segments(order[i]);
            if (seen >= (long)map.Total * next / workers) limits[next++] = i + 1;
        }
        while (next < workers) limits[next++] = order.Length;
        return limits;
    }

    private static void Score(ReadOnlySpan<byte> block, int segments, int dimensions, short[] query, float queryScale, int position,
        double minCosine, float margin, Scan scan)
    {
        var scales = MemoryMarshal.Cast<byte, float>(block[..(segments * sizeof(float))]);
        var vectors = MemoryMarshal.Cast<byte, sbyte>(block[(segments * sizeof(float))..]);
        for (var row = 0; row < segments; row++)
        {
            var approx = Dot(vectors.Slice(row * dimensions, dimensions), query) * scales[row] * queryScale;
            if (approx >= minCosine) scan.Total++;
            if (approx < minCosine - margin) continue;
            scan.Offer(new(approx, position + row));
        }
    }

    private List<LibraryIndexSegmentHit> Rerank(RankingMap map, List<Candidate> best, float[] query, int window, double minCosine, CancellationToken cancellation)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.seq, s.segment_id, v.unit_path, x.f32 FROM segments s CROSS JOIN versions v ON v.version_id=s.version_id
            CROSS JOIN vectors_exact x ON x.space_id=$space AND x.segment_sha256=s.sha256 WHERE s.version_id=$v AND s.number=$n
            """;
        command.Parameters.AddWithValue("$space", SpaceId(map.Space));
        var version = command.Parameters.Add("$v", SqliteType.Text);
        var number = command.Parameters.Add("$n", SqliteType.Integer);
        var ranked = new List<(int Position, LibraryIndexSegmentHit Hit)>(best.Count);
        foreach (var candidate in best.OrderBy(x => x.Position))
        {
            cancellation.ThrowIfCancellationRequested();
            var owner = map.VersionAt(candidate.Position);
            version.Value = map.Versions[owner]; number.Value = candidate.Position - map.Offsets[owner];
            using var reader = command.ExecuteReader();
            Wire.Require(reader.Read(), "Falta un vector del índice.");
            var bytes = raw.sqlite3_column_blob(reader.Handle, 3);
            Wire.Require(bytes.Length == query.Length * sizeof(float), "Vector almacenado con dimensión incorrecta.");
            var vector = MemoryMarshal.Cast<byte, float>(bytes);
            double dot = 0;
            for (var i = 0; i < query.Length; i++) dot += query[i] * vector[i];
            var cosine = Math.Clamp(dot, -1, 1);
            if (cosine >= minCosine)
                ranked.Add((candidate.Position, new(reader.GetInt64(0), reader.GetString(1), map.Versions[owner], reader.GetString(2),
                    candidate.Position - map.Offsets[owner], cosine, [])));
        }
        return ranked.OrderByDescending(x => x.Hit.Score).ThenBy(x => x.Position).Take(window).Select(x => x.Hit).ToList();
    }

    /// <summary>Exact integer product. The components stay between -127 and 127, so two products fit in 16 bits.</summary>
    private static float Dot(ReadOnlySpan<sbyte> left, ReadOnlySpan<short> right)
    {
        var i = 0;
        long sum = 0;
        if (Avx2.IsSupported && left.Length >= Vector128<sbyte>.Count)
        {
            ref var l = ref MemoryMarshal.GetReference(left);
            ref var r = ref MemoryMarshal.GetReference(right);
            var accumulator = Vector256<int>.Zero;
            for (; i <= left.Length - Vector128<sbyte>.Count; i += Vector128<sbyte>.Count)
                accumulator += Avx2.MultiplyAddAdjacent(Avx2.ConvertToVector256Int16(Vector128.LoadUnsafe(ref l, (nuint)i)), Vector256.LoadUnsafe(ref r, (nuint)i));
            sum = Vector256.Sum(accumulator);
        }
        else if (Vector.IsHardwareAccelerated && left.Length >= Vector<sbyte>.Count)
        {
            var accumulator = Vector<int>.Zero;
            for (; i <= left.Length - Vector<sbyte>.Count; i += Vector<sbyte>.Count)
            {
                Vector.Widen(new Vector<sbyte>(left[i..]), out var low, out var high);
                Vector.Widen(low * new Vector<short>(right[i..]) + high * new Vector<short>(right[(i + Vector<short>.Count)..]), out var a, out var b);
                accumulator += a + b;
            }
            sum = Vector.Sum(accumulator);
        }
        for (; i < left.Length; i++) sum += left[i] * right[i];
        return sum;
    }
}
