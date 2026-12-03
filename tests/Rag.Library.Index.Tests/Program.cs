// F7-H6: almacén SQLite por biblioteca. Se compara con la recuperación legada sobre documentos extraídos por el
// pipeline real (léxica y vectorial), se prueban las garantías del almacén y se mide a escala con documentos sintéticos.
// RAG_TEST_INDEX_DOCS fija el tamaño de la prueba de escala (por defecto 20000 documentos de 10 fragmentos).
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Rag.Core;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "rag-library-index-" + Guid.NewGuid().ToString("N")));
if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
Directory.CreateDirectory(output);
var checks = new List<object>();
var metrics = new Dictionary<string, object>();
void Check(string name, bool pass, string detail = "")
{
    checks.Add(new { name, pass, detail });
    File.WriteAllText(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(new { checks, metrics }, new JsonSerializerOptions { WriteIndented = true }));
    if (!pass) throw new Exception(name + (detail.Length > 0 ? ": " + detail : ""));
    Console.WriteLine("PASS " + name + (detail.Length > 0 ? " (" + detail + ")" : ""));
}
void Rejects(Action action, string fragment, string name)
{
    try { action(); Check(name, false, "se aceptó"); }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
    { Check(name, ex.Message.Contains(fragment, StringComparison.Ordinal), ex.Message); }
}

var space = new DocumentVectorSpace("prueba-bolsa-de-palabras", "1", 64);
double[] Embed(string text, int dimensions)
{
    // Proyección determinista de la bolsa de palabras: textos con palabras comunes quedan cerca.
    var vector = new double[dimensions];
    foreach (var term in text.Split((char[])[' ', '.', ',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries))
    {
        var hash = Wire.Hash(term.ToLowerInvariant());
        for (var k = 0; k < 3; k++)
        {
            var slot = Convert.ToInt32(hash.Substring(k * 8, 6), 16) % dimensions;
            vector[slot] += (Convert.ToInt32(hash.Substring(k * 8 + 6, 2), 16) & 1) == 0 ? 1 : -1;
        }
    }
    if (vector.All(v => v == 0)) vector[0] = 1;
    return vector;
}

// ---- 1. Documentos reales: extracción aislada por versión, sin workspace.json compartido.
string[] topics = ["inventario almacén existencias", "facturación cliente impuestos", "nómina empleado vacaciones",
    "pedido proveedor entrega", "garantía devolución producto", "contrato renovación vigencia"];
var scratch = Path.Combine(output, "scratch");
var bundles = new List<LibraryVersionBundle>();
for (var d = 0; d < 12; d++)
{
    var text = new StringBuilder();
    for (var p = 0; p < 80; p++)
    {
        var topic = topics[(d * 7 + p * p) % topics.Length];
        text.Append("Sección ").Append(p).Append(" del documento ").Append(d).Append(". Trata de ").Append(topic)
            .Append((p + d) % 9 == 0 ? " y de la conciliación mensual" : "").Append(". Árbol ÉPICO número ").Append(d * 10 + p).Append(".\n\n");
    }
    var versionId = Wire.Id("prueba-version", d.ToString());
    bundles.Add(Workspace.ExtractLibraryVersion(scratch, versionId, $"doc-{d:00}.md", Encoding.UTF8.GetBytes(text.ToString()), 32));
}
Check("extract-real-bundles", bundles.Count == 12 && bundles.All(b => b.Result.Resources.Single().Segments.Count > 1)
    && (!Directory.Exists(scratch) || Directory.GetFileSystemEntries(scratch).Length == 0),
    $"{bundles.Sum(b => b.Result.Resources.Single().Segments.Count)} fragmentos");

var storePath = Path.Combine(output, "real", "biblioteca.sqlite");
using var store = LibraryIndexStore.Open(storePath);
foreach (var bundle in bundles) store.PutVersion(bundle);
store.PutVersion(bundles[0]);
Check("put-version-idempotent", store.HasVersion(bundles[0].VersionId));
var conflicting = bundles[0] with { Snapshot = bundles[0].Snapshot with { Root = bundles[0].Snapshot.Root + "-otra" } };
Rejects(() => store.PutVersion(conflicting), "otro contenido", "put-version-conflict-rejected");
var broken = bundles[1] with { Evidence = [] };
Rejects(() => store.PutVersion(broken), "sin evidencia", "bundle-without-evidence-rejected");

var versionIds = bundles.Select(b => b.VersionId).ToList();
var publicationId = Wire.Id("prueba-publicacion", "1");
Rejects(() => store.Publish(publicationId, space, versionIds, DateTimeOffset.UnixEpoch), "sin vector", "publish-requires-vectors");
var missing = store.MissingVectors(space, versionIds);
Check("missing-vectors-deduplicated", missing.Count == missing.Select(m => m.Sha256).Distinct().Count() && missing.Count > 0);
store.PutVectors(space, missing.Select(m => (m.Sha256, Embed(m.Text, space.Dimensions))).ToList());
Check("missing-vectors-filled", store.MissingVectors(space, versionIds).Count == 0);
var publication = store.Publish(publicationId, space, versionIds, DateTimeOffset.UnixEpoch);
Check("publish", publication.Versions == 12 && publication.Segments == bundles.Sum(b => b.Result.Resources.Single().Segments.Count));
Check("publish-idempotent", store.Publish(publicationId, space, versionIds, DateTimeOffset.UnixEpoch).Digest == publication.Digest);
Rejects(() => store.Publish(publicationId, space, versionIds.Take(3).ToList(), DateTimeOffset.UnixEpoch), "otro contenido", "publish-conflict-rejected");

// ---- 2. Equivalencia léxica con la búsqueda legada (mismo tokenizador y mismo orden).
var state = Workspace.LibraryIndexState(bundles);
List<(string Segment, int Count)> LegacyLexical(string query, string match, IReadOnlySet<string> excluded)
{
    var terms = DocumentLexicalSearch.Terms(query);
    return bundles.Where(b => !excluded.Contains(b.VersionId))
        .SelectMany(b => DocumentLexicalSearch.Search(state, b.Result, terms, match, 100000, CancellationToken.None).Hits
            .Select(h => (Bundle: b, Hit: h)))
        .OrderByDescending(x => x.Hit.MatchedTerms.Count).ThenBy(x => x.Bundle.Snapshot.SourceId, StringComparer.Ordinal)
        .ThenBy(x => x.Hit.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Hit.Segment.Number)
        .Select(x => (x.Hit.Segment.Id, x.Hit.MatchedTerms.Count)).ToList();
}
var none = new HashSet<string>(StringComparer.Ordinal);
string[] queries = ["inventario", "INVENTARIO conciliación", "árbol épico", "Árbol", "cliente proveedor entrega", "inexistente palabra",
    "documento 7", "vacaciones nómina empleado"];
foreach (var match in new[] { "any", "all" })
foreach (var query in queries)
{
    var legacy = LegacyLexical(query, match, none);
    var found = store.Search(publicationId, none, query, match, 50, null, 20, 0, lexical: true, vector: false);
    var expected = legacy.Take(50).ToList();
    var same = found.LexicalMatches == legacy.Count && found.Lexical.Select(h => (h.SegmentId, h.MatchedTerms.Count)).SequenceEqual(expected);
    Check($"lexical-equivalent-{match}-{query.Replace(' ', '_')}", same, $"{legacy.Count} coincidencias");
}
Check("lexical-zero-when-absent", store.Search(publicationId, none, "inexistente", "any", 20, null, 20, 0, true, false).LexicalMatches == 0);

// ---- 3. Exclusión de versiones (revocadas, retiradas o fuera de audiencia) antes de contar.
var excluded = new HashSet<string>(versionIds.Take(4), StringComparer.Ordinal);
var legacyExcluded = LegacyLexical("inventario", "any", excluded);
var foundExcluded = store.Search(publicationId, excluded, "inventario", "any", 50, Embed("inventario", 64), 50, -1, true, true);
Check("exclusion-lexical", foundExcluded.LexicalMatches == legacyExcluded.Count
    && foundExcluded.Lexical.All(h => !excluded.Contains(h.VersionId)));
Check("exclusion-vector", foundExcluded.Vector.All(h => !excluded.Contains(h.VersionId))
    && foundExcluded.SearchedSegments == bundles.Where(b => !excluded.Contains(b.VersionId)).Sum(b => b.Result.Resources.Single().Segments.Count));

// ---- 4. Equivalencia vectorial con el coseno exacto legado.
List<(string Segment, double Cosine)> LegacyVector(double[] query, double minCosine)
{
    var unit = LibraryIndexStore.Unit(query).Select(v => (double)v).ToArray();
    return bundles.SelectMany(b => b.Result.Resources.Single().Segments.Select(s => (Bundle: b, Segment: s)))
        .Select(x =>
        {
            var v = LibraryIndexStore.Unit(Embed(x.Segment.Text, 64));
            double dot = 0; for (var i = 0; i < unit.Length; i++) dot += unit[i] * v[i];
            return (x.Bundle, x.Segment, Cosine: Math.Clamp(dot, -1, 1));
        }).Where(x => x.Cosine >= minCosine).OrderByDescending(x => x.Cosine).ThenBy(x => x.Bundle.VersionId, StringComparer.Ordinal)
        .ThenBy(x => x.Segment.Number).Select(x => (x.Segment.Id, x.Cosine)).ToList();
}
foreach (var query in new[] { "inventario almacén", "contrato vigencia", "cliente impuestos facturación" })
{
    var vector = Embed(query, 64);
    var legacy = LegacyVector(vector, 0.1);
    var found = store.Search(publicationId, none, query, "any", 20, vector, 10, 0.1, lexical: false, vector: true);
    var expectedTop = legacy.Take(10).Select(x => x.Segment).ToList();
    var closeScores = found.Vector.Zip(legacy.Take(10)).All(p => Math.Abs(p.First.Score - p.Second.Cosine) < 1e-5);
    Check($"vector-equivalent-{query.Replace(' ', '_')}", found.Vector.Select(h => h.SegmentId).SequenceEqual(expectedTop) && closeScores,
        $"{legacy.Count} sobre el umbral");
    Check($"vector-count-{query.Replace(' ', '_')}", Math.Abs(found.VectorMatches - legacy.Count) <= Math.Max(2, legacy.Count / 50),
        $"aprox {found.VectorMatches} vs exacto {legacy.Count}");
}

// ---- 5. Reconstrucción para la proyección de contexto legada (vecinos y citas) a partir del almacén.
var hit = store.Search(publicationId, none, "conciliación mensual", "all", 5, null, 5, 0, true, false).Lexical.First();
var rebuilt = store.ReadVersions([hit.VersionId]);
var rebuiltState = Workspace.LibraryIndexState(rebuilt.Values);
var bundleHit = rebuilt[hit.VersionId];
var segment = bundleHit.Result.Resources.Single().Segments.Single(s => s.Id == hit.SegmentId);
Check("rehydrate-version", Wire.Encode(bundleHit) == Wire.Encode(bundles.Single(b => b.VersionId == hit.VersionId))
    && rebuiltState.Evidence.ContainsKey(segment.EvidenceId));

// ---- 6. Poda: sin publicación que las use, las versiones y sus vectores desaparecen.
var second = Wire.Id("prueba-publicacion", "2");
store.Publish(second, space, versionIds.Skip(6).ToList(), DateTimeOffset.UnixEpoch);
var removed = store.Prune([second]);
Check("prune-unreferenced", removed == 6 && !store.HasVersion(versionIds[0]) && store.HasVersion(versionIds[11])
    && store.ReadPublication(publicationId) is null && store.Search(second, none, "inventario", "any", 50, null, 20, 0, true, false)
        .Lexical.All(h => versionIds.Skip(6).Contains(h.VersionId)));

// ---- 7. Escala: documentos sintéticos clonados de una versión real.
var documents = int.TryParse(Environment.GetEnvironmentVariable("RAG_TEST_INDEX_DOCS"), out var requested) ? requested : 20000;
if (documents > 0)
{
    const int Dimensions = 384, SegmentsPerDocument = 10;
    var scaleSpace = new DocumentVectorSpace("prueba-escala", "1", Dimensions);
    var template = bundles[0];
    var templateSegment = template.Result.Resources.Single().Segments[0];
    var templateEvidence = template.Evidence[0];
    var random = new Random(7);
    var vocabulary = Enumerable.Range(0, 20000).Select(i => "termino" + i.ToString("x")).ToArray();
    string Sentence(int seed)
    {
        var words = new string[60];
        for (var i = 0; i < words.Length; i++) words[i] = vocabulary[(int)Math.Min(vocabulary.Length - 1, Math.Abs(random.NextDouble() * random.NextDouble()) * vocabulary.Length)];
        if (seed % 1000 == 0) words[0] = "aguja";
        return string.Join(' ', words) + ".";
    }
    var scalePath = Path.Combine(output, "scale", "biblioteca.sqlite");
    using var big = LibraryIndexStore.Open(scalePath);
    var watch = Stopwatch.StartNew();
    var scaleVersions = new List<string>(documents);
    var vectorBatch = new List<(string, double[])>();
    for (var d = 0; d < documents; d++)
    {
        var versionId = Wire.Id("escala", d.ToString());
        var resultId = Wire.Id("escala-resultado", d.ToString());
        var segments = new List<DocumentSegment>(SegmentsPerDocument);
        var evidence = new List<EvidenceRecord>(SegmentsPerDocument);
        for (var s = 0; s < SegmentsPerDocument; s++)
        {
            var text = Sentence(d * SegmentsPerDocument + s);
            var evidenceId = Wire.Id("escala-evidencia", d.ToString(), s.ToString());
            segments.Add(templateSegment with { Id = Wire.Id("escala-fragmento", d.ToString(), s.ToString()), Number = s, Text = text,
                Sha256 = Wire.Hash(text), EvidenceId = evidenceId });
            evidence.Add(templateEvidence with { Id = evidenceId, SourceId = versionId });
            var values = new double[Dimensions];
            for (var i = 0; i < Dimensions; i++) values[i] = random.NextDouble() * 2 - 1;
            vectorBatch.Add((Wire.Hash(text), values));
        }
        var resource = template.Result.Resources.Single() with { UnitPath = $"carpeta-{d / 1000:000}/doc-{d:000000}.md", Segments = segments };
        var plan = template.Plan with { Id = Wire.Id("escala-plan", d.ToString()), SnapshotId = Wire.Id("escala-snapshot", d.ToString()) };
        var snapshot = template.Snapshot with { Id = plan.SnapshotId, SourceId = versionId };
        big.PutVersion(new(versionId, template.Result with { Id = resultId, PlanId = plan.Id, Resources = [resource] }, plan, snapshot, evidence));
        scaleVersions.Add(versionId);
        if (vectorBatch.Count >= 5000) { big.PutVectors(scaleSpace, vectorBatch); vectorBatch.Clear(); }
    }
    if (vectorBatch.Count > 0) big.PutVectors(scaleSpace, vectorBatch);
    var ingest = watch.Elapsed.TotalSeconds;
    watch.Restart();
    var scalePublication = big.Publish(Wire.Id("escala-publicacion"), scaleSpace, scaleVersions, DateTimeOffset.UnixEpoch);
    var publish = watch.Elapsed.TotalSeconds;
    var queryVector = Enumerable.Range(0, Dimensions).Select(_ => random.NextDouble() * 2 - 1).ToArray();
    watch.Restart();
    var first = big.Search(scalePublication.Id, none, "aguja", "any", 20, queryVector, 20, 0, true, true);
    var cold = watch.Elapsed.TotalMilliseconds;
    double Time(Func<LibraryIndexSearchResult> run, int repeat = 5)
    {
        var times = new List<double>();
        for (var i = 0; i < repeat; i++) { var w = Stopwatch.StartNew(); run(); times.Add(w.Elapsed.TotalMilliseconds); }
        return times.Order().ElementAt(repeat / 2);
    }
    var rare = Time(() => big.Search(scalePublication.Id, none, "aguja", "any", 20, null, 20, 0, true, false));
    var common = Time(() => big.Search(scalePublication.Id, none, vocabulary[0] + " " + vocabulary[1], "any", 20, null, 20, 0, true, false));
    var vectorOnly = Time(() => big.Search(scalePublication.Id, none, "x", "any", 20, queryVector, 20, 0, false, true));
    var hybrid = Time(() => big.Search(scalePublication.Id, none, "aguja " + vocabulary[5], "any", 20, queryVector, 20, 0, true, true));
    var excludedScale = new HashSet<string>(scaleVersions.Take(documents / 10), StringComparer.Ordinal);
    var withExclusions = Time(() => big.Search(scalePublication.Id, excludedScale, "aguja", "any", 20, queryVector, 20, 0, true, true));
    var size = new FileInfo(scalePath).Length + (File.Exists(scalePath + "-wal") ? new FileInfo(scalePath + "-wal").Length : 0);
    metrics["scale"] = new
    {
        documents, segments = scalePublication.Segments, dimensions = Dimensions, ingestSeconds = Math.Round(ingest, 1),
        publishSeconds = Math.Round(publish, 2), firstQueryWithCacheLoadMs = Math.Round(cold), lexicalRareMs = Math.Round(rare, 1),
        lexicalCommonMs = Math.Round(common, 1), vectorMs = Math.Round(vectorOnly, 1), hybridMs = Math.Round(hybrid, 1),
        hybridWithExclusionsMs = Math.Round(withExclusions, 1), storeMegabytes = Math.Round(size / 1048576.0)
    };
    Check("scale-publication", scalePublication.Segments == documents * SegmentsPerDocument, $"{documents} documentos");
    Check("scale-rare-term-exact", first.LexicalMatches == Enumerable.Range(0, documents * SegmentsPerDocument).Count(i => i % 1000 == 0)
        && first.Lexical.Count == Math.Min(20, first.LexicalMatches), $"{first.LexicalMatches} coincidencias");
    Check("scale-vector-window", first.Vector.Count == 20 && first.SearchedSegments == documents * SegmentsPerDocument);
    Check("scale-latency", hybrid < 2000 && rare < 1000, JsonSerializer.Serialize(metrics["scale"]));
}

Console.WriteLine($"OK {checks.Count} comprobaciones");
