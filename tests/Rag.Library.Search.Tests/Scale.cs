using System.Diagnostics;
using System.Text.Json;
using Rag.Core;

/// <summary>Libraries of a chosen size, measured in a process of their own so that its memory is only that of the search.</summary>
internal static class Scale
{
    private const int SegmentsPerVersion = 10;
    private static string IndexPath(string output) => Path.Combine(output, "document-library", "index", "biblioteca.sqlite");
    private static string PublicationId => Wire.Id("escala-publicacion");
    private static Corpus Create(string output, int seed, int dimensions) => new(seed, 40000, dimensions, 400, Path.Combine(output, "scratch"));

    internal static void Build(string output, int segments, int dimensions)
    {
        if (Directory.Exists(output)) throw new ArgumentException("Use un directorio nuevo de pruebas sintéticas.");
        Directory.CreateDirectory(output); var watch = Stopwatch.StartNew();
        File.WriteAllText(Path.Combine(output, "dimensiones.txt"), dimensions.ToString());
        var corpus = Create(output, 5, dimensions); var versions = new List<string>(); var batch = new List<(string, double[])>();
        using var store = LibraryIndexStore.Open(IndexPath(output));
        for (var d = 0; d < segments / SegmentsPerVersion; d++)
        {
            var texts = Enumerable.Range(0, SegmentsPerVersion).Select(_ => corpus.Text(60, false)).ToList();
            var bundle = corpus.Version(d.ToString("0000000"), texts); store.PutVersion(bundle); versions.Add(bundle.VersionId);
            var subject = corpus.Next(400); foreach (var text in texts) batch.Add((Wire.Hash(text), corpus.Vector(subject, 0.9)));
            if (batch.Count >= 20000) { store.PutVectors(corpus.Space, [.. batch.OrderBy(x => x.Item1, StringComparer.Ordinal)]); batch.Clear(); }
        }
        if (batch.Count > 0) store.PutVectors(corpus.Space, batch);
        store.Publish(PublicationId, corpus.Space, versions, DateTimeOffset.UnixEpoch);
        Console.WriteLine($"{segments} fragmentos, {dimensions} dimensiones, {watch.Elapsed.TotalSeconds:0} s, {new FileInfo(IndexPath(output)).Length >> 20} MiB");
    }

    internal static void Measure(string output, string engine, int limit)
    {
        var corpus = Create(output, 77, int.Parse(File.ReadAllText(Path.Combine(output, "dimensiones.txt"))));
        LibraryVectorMemory.LimitMebibytes = limit;
        using var store = LibraryIndexStore.Open(IndexPath(output));
        var publication = store.ReadPublication(PublicationId)!; var none = new HashSet<string>();
        using var reference = new ReferenceRanking(IndexPath(output), publication);
        LibraryIndexSearchResult Search(string query, string match, double[]? vector, bool lexical) => engine == "new"
            ? store.Search(PublicationId, none, query, match, 20, vector, 20, 0.2, lexical, vector is not null)
            : reference.Search(none, query, match, 20, vector, 20, 0.2, lexical, vector is not null);
        var before = Private(); var watch = Stopwatch.StartNew();
        _ = Search("de", "any", corpus.Vector(0, 0.9), false); var prepare = watch.Elapsed.TotalMilliseconds;
        // The space of the corpus is the same; its queries depend only on the seed, so both engines receive the same ones.
        var sets = new Dictionary<string, Func<(string, string, double[]?, bool)>>
        {
            ["vector"] = () => ("x", "any", corpus.Vector(corpus.Next(400), 0.9), false),
            ["texto raro"] = () => (corpus.Vocabulary[20000 + corpus.Next(19000)] + " " + corpus.Vocabulary[10000 + corpus.Next(9000)], "any", null, true),
            ["texto comun"] = () => (corpus.Query(6, false) + " de la en", "any", null, true),
            ["hibrida"] = () => (corpus.Query(6, false), "any", corpus.Vector(corpus.Next(400), 0.9), true)
        };
        var latency = new Dictionary<string, object>(); var digest = new List<string>();
        foreach (var (name, make) in sets)
        {
            var times = new List<double>(); var budget = Stopwatch.StartNew();
            for (var i = 0; i < 12; i++)
            {
                var (query, match, vector, lexical) = make(); watch.Restart(); var result = Search(query, match, vector, lexical); times.Add(watch.Elapsed.TotalMilliseconds);
                digest.Add(string.Join(',', result.Lexical.Concat(result.Vector).Select(h => h.SegmentId + h.Score.ToString("R"))) + result.VectorMatches);
            }
            times.Sort(); latency[name] = new { median = Math.Round(times[6], 1), max = Math.Round(times[^1], 1) };
        }
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            engine, limit, segments = publication.Segments, dimensions = publication.Space.Dimensions, prepareMs = Math.Round(prepare), latency,
            streamed = store.LastStreamedSegments, privateMiB = Private() - before, peakMiB = process.PeakPagedMemorySize64 >> 20,
            results = Wire.Hash(string.Join('\n', digest))[..16]
        }));
    }

    private static long Private()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        using var process = Process.GetCurrentProcess(); return process.PrivateMemorySize64 >> 20;
    }
}
