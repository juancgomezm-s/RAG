// Búsqueda con memoria acotada: mismos resultados que la referencia anterior, con cualquier límite de memoria, con la copia
// de vectores presente, ausente, dañada o de otra época, y medida con bibliotecas crecientes.
//   Rag.IntegrationTests <salida>                                    comprobaciones
//   Rag.IntegrationTests <salida> build <fragmentos> <dimensiones>    prepara una biblioteca para medir
//   Rag.IntegrationTests <salida> measure <new|reference> [MiB]       la mide en este proceso
using Microsoft.Data.Sqlite;
using Rag.Core;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : throw new ArgumentException("Indica un directorio de salida."));
if (args.Length > 1 && args[1] == "build") { Scale.Build(output, int.Parse(args[2]), int.Parse(args[3])); return; }
if (args.Length > 1 && args[1] == "measure") { Scale.Measure(output, args[2], args.Length > 3 ? int.Parse(args[3]) : LibraryVectorMemory.DefaultMebibytes); return; }
if (Directory.Exists(output)) throw new ArgumentException("Use un directorio nuevo de pruebas sintéticas; no se elimina una salida existente.");
Directory.CreateDirectory(output);

var passed = 0;
void Check(string name, bool pass, string detail = "")
{
    if (!pass) throw new Exception("FALLA " + name + (detail.Length > 0 ? ": " + detail : ""));
    passed++; Console.WriteLine("PASS " + name + (detail.Length > 0 ? " (" + detail + ")" : ""));
}

var none = new HashSet<string>();
var corpus = new Corpus(11, 4000, 96, 12, Path.Combine(output, "scratch"));
var folder = Path.Combine(output, "estado", "document-library", "index");
var path = Path.Combine(folder, "biblioteca.sqlite");
var copy = Path.Combine(output, "estado", "document-library", LibraryVectorBlocks.Folder, "biblioteca.sqlite");
var store = LibraryIndexStore.Open(path);
Check("copy-path", LibraryVectorBlocks.PathFor(path) == copy
    && LibraryVectorBlocks.PathFor(Path.Combine(folder, "biblioteca.generations", Guid.NewGuid().ToString("N") + ".sqlite")) == copy
    && LibraryVectorBlocks.PathFor(Path.Combine(output, "otro", "biblioteca.sqlite")) is null);

// ---- Biblioteca con versiones de tamaño muy distinto, fragmentos repetidos y palabras que cada índice separa a su manera.
var vectors = new Dictionary<string, double[]>(); var textOf = new Dictionary<string, string>();
var repeated = Enumerable.Range(0, 6).Select(_ => corpus.Text(30, false)).ToArray();
LibraryVersionBundle Make(string key, int segments)
{
    var texts = Enumerable.Range(0, segments).Select(_ => corpus.Next(10) == 0 ? repeated[corpus.Next(repeated.Length)] : corpus.Text(8 + corpus.Next(50), true)).ToList();
    foreach (var text in texts) vectors.TryAdd(Wire.Hash(text), corpus.Vector(corpus.Next(12), 0.8));
    var bundle = corpus.Version(key, texts);
    foreach (var segment in bundle.Result.Resources[0].Segments) textOf[segment.Id] = segment.Text;
    return bundle;
}
List<string> Add(string prefix, int versions)
{
    var result = new List<string>();
    for (var i = 0; i < versions; i++)
    {
        var bundle = Make(prefix + i, i % 97 == 5 ? 0 : i % 40 == 0 ? 256 : 1 + corpus.Next(12));
        store.PutVersion(bundle); result.Add(bundle.VersionId);
    }
    store.PutVectors(corpus.Space, store.MissingVectors(corpus.Space, result).Select(x => (x.Sha256, vectors[x.Sha256])).ToList());
    return result;
}
var first = Add("a", 900);
var one = store.Publish(Wire.Id("pub", "1"), corpus.Space, first, DateTimeOffset.UnixEpoch);
// La segunda quita la mitad de las versiones y añade otras: los fragmentos publicados quedan salteados en el índice.
var second = first.Where((_, i) => i % 2 == 0).Concat(Add("b", 500)).ToList();
var two = store.Publish(Wire.Id("pub", "2"), corpus.Space, second, DateTimeOffset.UnixEpoch);

static string Text(LibraryIndexSearchResult r) => string.Join('\n', [
    $"{r.LexicalMatches} {r.LexicalCapped} {r.VectorMatches} {r.BelowCosine} {r.SearchedSegments} {string.Join(',', r.Terms)}",
    .. r.Lexical.Concat(r.Vector).Select(h => $"{h.Sequence} {h.SegmentId} {h.VersionId} {h.UnitPath} {h.Number} {h.Score:R} {string.Join(',', h.MatchedTerms)}")]);

void Compare(LibraryIndexStore target, LibraryIndexPublication publication, List<string> versions, int queries, string name)
{
    using var reference = new ReferenceRanking(path, publication); var hits = 0;
    foreach (var (i, excluded, spec) in Queries(versions, queries, odd: false))
    {
        var (query, match, lexicalWindow, vector, vectorWindow, cosine) = spec;
        var expected = reference.Search(excluded, query, match, lexicalWindow, vector, vectorWindow, cosine, true, true);
        var actual = target.Search(publication.Id, excluded, query, match, lexicalWindow, vector, vectorWindow, cosine, true, true);
        if (Text(expected) != Text(actual)) Check(name, false, $"consulta {i} «{query}» {match}\n--- referencia\n{Text(expected)}\n--- nueva\n{Text(actual)}");
        hits += actual.Lexical.Count + actual.Vector.Count;
        var lexicalOnly = target.Search(publication.Id, excluded, query, match, lexicalWindow, null, vectorWindow, cosine, true, false);
        if (lexicalOnly.SearchedSegments != expected.SearchedSegments || !lexicalOnly.Lexical.Select(x => x.SegmentId).SequenceEqual(actual.Lexical.Select(x => x.SegmentId))) Check(name, false, "sólo texto: " + query);
    }
    Check(name, hits > queries, $"{queries} consultas, {hits} resultados iguales");
}

// Palabras pegadas a signos que el índice de texto une («m²», acentos descompuestos). La referencia las reconocía sólo en los
// fragmentos que otra palabra de la consulta ya había encontrado; aquí se exige que lo devuelto sea exacto y se cuenta la diferencia.
void CompareOdd(LibraryIndexStore target, LibraryIndexPublication publication, List<string> versions, int queries, string name)
{
    using var reference = new ReferenceRanking(path, publication); var different = 0; var total = 0;
    foreach (var (i, excluded, spec) in Queries(versions, queries, odd: true))
    {
        var (query, match, lexicalWindow, vector, vectorWindow, cosine) = spec; total++;
        var expected = reference.Search(excluded, query, match, lexicalWindow, vector, vectorWindow, cosine, true, true);
        var actual = target.Search(publication.Id, excluded, query, match, lexicalWindow, vector, vectorWindow, cosine, true, true);
        if (Text(expected with { Lexical = [], LexicalMatches = 0 }) != Text(actual with { Lexical = [], LexicalMatches = 0 })) Check(name, false, "vectores: " + query);
        foreach (var hit in actual.Lexical)
        {
            var words = DocumentLexicalSearch.Terms(textOf[hit.SegmentId]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (excluded.Contains(hit.VersionId) || !hit.MatchedTerms.SequenceEqual(actual.Terms.Where(words.Contains)) || match == "all" && hit.MatchedTerms.Count != actual.Terms.Count) Check(name, false, "resultado inexacto: " + query);
        }
        var order = actual.Lexical.OrderByDescending(x => x.MatchedTerms.Count).ThenBy(x => x.VersionId, StringComparer.Ordinal).ThenBy(x => x.Number).Select(x => x.SegmentId);
        if (!order.SequenceEqual(actual.Lexical.Select(x => x.SegmentId)) || actual.Lexical.DistinctBy(x => x.SegmentId).Count() != actual.Lexical.Count) Check(name, false, "orden: " + query);
        if (actual.Lexical.Count != expected.Lexical.Count) Check(name, false, $"cantidad: {query} {expected.Lexical.Count} {actual.Lexical.Count}");
        if (!expected.Lexical.Select(x => x.SegmentId).SequenceEqual(actual.Lexical.Select(x => x.SegmentId)) || expected.LexicalMatches != actual.LexicalMatches) different++;
    }
    Check(name, true, $"{total} consultas, {different} con otro orden o total de texto");
}

IEnumerable<(int, HashSet<string>, (string, string, int, double[], int, double))> Queries(List<string> versions, int queries, bool odd)
{
    for (var i = 0; i < queries; i++)
    {
        var excluded = (i % 4) switch { 0 => none, 1 => versions.Where((_, v) => v % 7 == i % 7).ToHashSet(), 2 => versions.Take(versions.Count / 2).ToHashSet(), _ => versions.Skip(3).ToHashSet() };
        var query = corpus.Query(1 + corpus.Next(6), odd); if (DocumentLexicalSearch.Terms(query).Count == 0) continue;
        yield return (i, excluded, (query, i % 3 == 0 ? "all" : "any", 1 + corpus.Next(50), corpus.Vector(corpus.Next(12), 0.8), 1 + corpus.Next(50), new[] { -1, 0, 0.3, 0.6 }[corpus.Next(4)]));
    }
}

LibraryVectorMemory.LimitMebibytes = 256;
Compare(store, one, first, 250, "same-results-in-memory");
Check("memory-counted", LibraryVectorMemory.UsedBytes == (long)one.Segments * (corpus.Space.Dimensions + 4), $"{LibraryVectorMemory.UsedBytes} bytes");
Compare(store, two, second, 250, "same-results-after-another-publication");
Compare(store, one, first, 40, "same-results-back-to-the-previous-one");
CompareOdd(store, two, second, 250, "exact-results-with-odd-words");
Check("copy-created", File.Exists(copy) && store.LastStreamedSegments == 0);

// ---- Cualquier límite da el mismo resultado y no se supera.
foreach (var limit in new[] { 0, 1 })
{
    store.Dispose(); Check($"memory-released-{limit}", LibraryVectorMemory.UsedBytes == 0, $"{LibraryVectorMemory.UsedBytes} bytes");
    LibraryVectorMemory.LimitMebibytes = limit; store = LibraryIndexStore.Open(path);
    Compare(store, two, second, 120, $"same-results-with-{limit}-MiB");
    Check($"limit-respected-{limit}", LibraryVectorMemory.UsedBytes <= limit * 1048576L);
    _ = store.Search(two.Id, none, "de", "any", 5, corpus.Vector(1, 0.8), 5, 0, false, true);
    Check($"streamed-{limit}", limit == 0 ? store.LastStreamedSegments == two.Segments : store.LastStreamedSegments < two.Segments, $"{store.LastStreamedSegments} de {two.Segments} fragmentos leídos del disco");
}
LibraryVectorMemory.LimitMebibytes = 256;

// ---- Lector de otro proceso, con la copia, sin ella y con ella dañada.
void Released() { store.Dispose(); SqliteConnection.ClearAllPools(); }
void DeleteCopy() { foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(copy + suffix); }
Released();
using (var reader = LibraryIndexStore.OpenReadOnly(path)) Compare(reader, two, second, 60, "read-only-with-copy");
SqliteConnection.ClearAllPools(); DeleteCopy();
using (var reader = LibraryIndexStore.OpenReadOnly(path)) Compare(reader, two, second, 60, "read-only-without-copy");
Check("read-only-writes-nothing", !File.Exists(copy));
File.WriteAllBytes(copy, new byte[5000]);
using (var reader = LibraryIndexStore.OpenReadOnly(path)) Compare(reader, two, second, 30, "read-only-with-damaged-copy");
SqliteConnection.ClearAllPools();
store = LibraryIndexStore.Open(path);
Compare(store, two, second, 60, "damaged-copy-is-built-again");
Check("copy-is-valid-again", Count("SELECT COUNT(*) FROM blocks") == second.Count(v => store.VersionInfo(v)!.Value.Segments > 0));

long Count(string sql)
{
    using var connection = new SqliteConnection("Data Source=" + copy); connection.Open();
    using var command = connection.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar());
}

// ---- Otro proceso borra la copia mientras esta biblioteca la usa: se lee el índice y luego se repone.
LibraryVectorMemory.LimitMebibytes = 0; Released(); store = LibraryIndexStore.Open(path);
Compare(store, two, second, 5, "before-removal");
Count("DELETE FROM blocks WHERE id % 3 = 0; SELECT 1");
Compare(store, two, second, 20, "blocks-removed-meanwhile");
Check("blocks-restored", Count("SELECT COUNT(*) FROM blocks") >= second.Count(v => store.VersionInfo(v)!.Value.Segments > 0));

// ---- Una copia con vectores de otro cálculo no se usa.
Released(); Count("UPDATE blocks SET data=zeroblob(length(data)); SELECT 1"); SqliteConnection.ClearAllPools();
store = LibraryIndexStore.Open(path);
Compare(store, two, second, 40, "stale-copy-is-discarded");

// ---- Dos procesos preparan la misma biblioteca a la vez.
Released(); DeleteCopy();
using (var left = LibraryIndexStore.Open(path)) using (var right = LibraryIndexStore.Open(path))
{
    Parallel.Invoke(() => left.Warm(two.Id), () => right.Warm(two.Id));
    Compare(left, two, second, 20, "concurrent-builders-left"); Compare(right, two, second, 20, "concurrent-builders-right");
    Check("concurrent-builders-share-blocks", left.LastStreamedSegments <= two.Segments && Count("SELECT COUNT(*)-COUNT(DISTINCT version_id) FROM blocks") == 0);
}

// ---- Búsquedas simultáneas mientras se prepara otra publicación, con memoria para una parte.
LibraryVectorMemory.LimitMebibytes = 1; store = LibraryIndexStore.Open(path);
var three = store.Publish(Wire.Id("pub", "3"), corpus.Space, first.Concat(second).Distinct().ToList(), DateTimeOffset.UnixEpoch);
var probes = Enumerable.Range(0, 12).Select(_ => (Query: corpus.Query(3, false), Vector: corpus.Vector(corpus.Next(12), 0.8))).ToList();
var baseline = new[] { one, two, three }.ToDictionary(p => p.Id, p => { using var reference = new ReferenceRanking(path, p); return probes.Select(x => Text(reference.Search(none, x.Query, "any", 20, x.Vector, 20, 0, true, true))).ToList(); });
var errors = 0; var done = 0;
Parallel.For(0, 240, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
{
    var publication = new[] { one, two, three }[i % 3]; var probe = i % probes.Count;
    if (Text(store.Search(publication.Id, none, probes[probe].Query, "any", 20, probes[probe].Vector, 20, 0, true, true)) != baseline[publication.Id][probe]) Interlocked.Increment(ref errors);
    Interlocked.Increment(ref done);
});
Check("concurrent-searches", errors == 0 && done == 240, $"{done} búsquedas de 3 publicaciones");
Check("concurrent-limit", LibraryVectorMemory.UsedBytes is > 0 and <= 1048576, $"{LibraryVectorMemory.UsedBytes} bytes");

// ---- Mantenimiento: retirar publicaciones libera memoria y las versiones retiradas dejan de ocupar la copia.
store.Prune([two.Id]);
Compare(store, two, second, 40, "after-prune");
try { store.Search(one.Id, none, "de", "any", 5, null, 5, 0, true, false); Check("pruned-publication-rejected", false); }
catch (InvalidOperationException) { Check("pruned-publication-rejected", true); }
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try { store.Search(two.Id, none, "de", "any", 5, null, 5, 0, true, false, cancelled.Token); Check("cancellation", false); }
    catch (OperationCanceledException) { Check("cancellation", true); }
}
store.Dispose();
Check("memory-released", LibraryVectorMemory.UsedBytes == 0);
Compare(store, two, second, 5, "late-search-on-a-released-index");
Check("late-search-keeps-nothing", LibraryVectorMemory.UsedBytes == 0);
Console.WriteLine($"OK {passed} comprobaciones");
