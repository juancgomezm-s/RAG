// F7-H6: almacén SQLite por biblioteca. Se compara con la recuperación legada sobre documentos extraídos por el
// pipeline real (léxica y vectorial), se prueban las garantías del almacén y se mide a escala con documentos sintéticos.
// RAG_TEST_INDEX_DOCS fija el tamaño de la prueba de escala (por defecto 20000 documentos de 10 fragmentos).
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Rag.Core;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "rag-library-index-" + Guid.NewGuid().ToString("N")));
if (Directory.Exists(output)) throw new ArgumentException("Use un directorio nuevo de pruebas sintéticas; no se elimina una salida existente.");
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

if (Environment.GetEnvironmentVariable("RAG_TEST_FIRST_CITATION_ONLY") == "1")
{
    await FirstCitationParity.Run(output, Check);
    Console.WriteLine($"OK {checks.Count} comprobaciones");
    return;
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

// ---- 7. Ciclo de vida de una biblioteca indexada, contra la biblioteca legada sobre la misma carpeta.
var life = Path.Combine(output, "lifecycle");
var source = Path.Combine(life, "fuente");
var migrationSource = Path.Combine(life, "fuente-migracion");
string LibraryText(int d, string extra = "")
{
    var text = new StringBuilder($"# Documento {d}\n\nmarcador{d} {extra}\n\n");
    for (var p = 0; p < 120; p++)
        text.Append("Sección ").Append(p).Append(" del documento ").Append(d).Append(". Trata de ")
            .Append(topics[(d * 5 + p * 3) % topics.Length]).Append((p + d) % 11 == 0 ? " y de la conciliación mensual" : "")
            .Append(". Referencia ").Append(d * 1000 + p).Append(".\n\n");
    return text.ToString();
}
void WriteInitialLibrary(string folder)
{
    Directory.CreateDirectory(folder);
    for (var d = 0; d < 6; d++) File.WriteAllText(Path.Combine(folder, $"doc-{d:00}.txt"), LibraryText(d));
    File.WriteAllText(Path.Combine(folder, "tabla.csv"), "producto,cantidad,almacén\n" + string.Join("\n",
        Enumerable.Range(0, 20).Select(i => $"artículo{i},{i * 3},inventario sur")) + "\n");
    File.WriteAllText(Path.Combine(folder, "nota.txt"), "Nota de garantía y devolución del producto. marcador99 conciliación mensual.\n");
}
WriteInitialLibrary(source);
WriteInitialLibrary(migrationSource);
var embeddings = new BagOfWordsEmbeddings(64);
var legacyDir = Path.Combine(life, "legada");
var indexedDir = Path.Combine(life, "indexada");
var legacyLibrary = new Workspace(legacyDir);
var indexedLibrary = new Workspace(indexedDir);
const string LibraryId = "biblioteca";
var legacyPublished = await legacyLibrary.SyncDocumentLibraryAsync(LibraryId, source, embeddings);
Check("legacy-publish", legacyPublished.Outcome == LibrarySyncOutcome.Published && legacyPublished.Library.PublishedDocuments == 8, $"{legacyPublished.Outcome} {legacyPublished.Library.Blocked} {legacyPublished.Library.Completed}/{legacyPublished.Library.Remaining}");
indexedLibrary.RegisterIndexedDocumentLibrary(LibraryId, source);
Check("indexed-capacity", indexedLibrary.DocumentLibraryCapacity(LibraryId) == Workspace.IndexedLibraryDocumentLimit
    && legacyLibrary.DocumentLibraryCapacity(LibraryId) == Workspace.LibraryDocumentLimit);
var partial = await indexedLibrary.SyncDocumentLibraryAsync(LibraryId, source, embeddings, maxDocuments: 3);
Check("indexed-sync-resumable", partial.Outcome == LibrarySyncOutcome.Pending && partial.Library.Completed == 3 && partial.Library.Remaining == 5,
    $"{partial.Library.Completed} hechos, {partial.Library.Remaining} pendientes");
var indexedPublished = await indexedLibrary.SyncDocumentLibraryAsync(LibraryId, source, embeddings, maxDocuments: 100);
Check("indexed-publish", indexedPublished.Outcome == LibrarySyncOutcome.Published && indexedPublished.Library.PublishedDocuments == 8
    && indexedPublished.Library.PublishedId == legacyPublished.Library.PublishedId, "mismo identificador de publicación que la legada");
var stateText = File.ReadAllText(Path.Combine(indexedDir, "workspace.json"));
Check("indexed-state-has-no-vectors", !stateText.Contains("\"vectors\"", StringComparison.OrdinalIgnoreCase)
    && File.Exists(Path.Combine(indexedDir, "document-library", "index", LibraryId + ".sqlite"))
    && !Directory.Exists(Path.Combine(indexedDir, "document-library", "state")), $"{stateText.Length} bytes de estado");

DocumentHybridContextSpec Spec(string query, DocumentHybridMode mode, string match = "any") =>
    new(new DocumentHybridSearchSpec(query, mode, Match: match, LexicalWindow: 20, VectorWindow: 20, TopK: 8), MaxSegments: 24);
string Shape(DocumentLibraryQuery result, bool scores) => result.Context is not { } context ? "(vacío)"
    : string.Join(" | ", context.Search.Hits.Select(h => $"{h.UnitPath}#{h.Segment.Number}:{h.LexicalRank}:{h.VectorRank}"
        + (scores && h.FusionScore is { } f ? $":{f:F9}" : "")))
      + " || " + string.Join(" | ", context.Context.Fragments.Select(f => $"{f.UnitPath}#{f.Segment.Number}:{f.Anchor}"))
      + $" || citas {context.Citations.Count} limitado {context.Limited}";
string[] lifeQueries = ["inventario almacén", "conciliación mensual", "marcador3", "garantía devolución producto", "artículo7 inventario",
    "Referencia 4017", "contrato renovación vigencia nómina"];
var modes = new[] { DocumentHybridMode.Lexical, DocumentHybridMode.Vector, DocumentHybridMode.Hybrid };
async Task CompareAll(Workspace left, Workspace right, string label)
{
    foreach (var mode in modes)
    foreach (var query in lifeQueries)
    {
        var a = await left.SearchDocumentLibraryAsync(LibraryId, Spec(query, mode), embeddings);
        var b = await right.SearchDocumentLibraryAsync(LibraryId, Spec(query, mode), embeddings);
        var same = Shape(a, true) == Shape(b, true) && a.Generation == b.Generation;
        if (mode == DocumentHybridMode.Lexical) same &= a.Context?.Search.LexicalMatches == b.Context?.Search.LexicalMatches;
        Check($"{label}-{mode}-{query.Replace(' ', '_')}", same, same ? $"{b.Context?.Search.Hits.Count ?? 0} aciertos" : Shape(a, true) + " ≠ " + Shape(b, true));
    }
}
await CompareAll(legacyLibrary, indexedLibrary, "equivalent");

var lexicalSpec = new DocumentHybridSearchSpec("inventario conciliación", DocumentHybridMode.Lexical, Match: "any", LexicalWindow: 20, VectorWindow: 20, TopK: 10);
var legacyLexicalApi = legacyLibrary.SearchDocumentLibraryLexical(LibraryId, lexicalSpec).Search!;
var indexedLexicalApi = indexedLibrary.SearchDocumentLibraryLexical(LibraryId, lexicalSpec).Search!;
Check("lexical-api-equivalent", legacyLexicalApi.LexicalMatches == indexedLexicalApi.LexicalMatches
    && legacyLexicalApi.Hits.Select(h => (h.UnitPath, h.Segment.Number, h.Segment.Text)).SequenceEqual(indexedLexicalApi.Hits.Select(h => (h.UnitPath, h.Segment.Number, h.Segment.Text))),
    $"{indexedLexicalApi.LexicalMatches} coincidencias");

var answerable = await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("marcador2 conciliación mensual", DocumentHybridMode.Hybrid), embeddings);
var cited = answerable.Context!.Citations.Select(c => (c.Evidence.Id, c.Fragment.Segment.Text, c.Fragment.UnitPath)).ToList();
Check("indexed-citations-resolve", cited.Count > 0 && cited.All(c =>
    indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, c.Id).Segment.Text == c.Text), $"{cited.Count} citas");
var csvHit = (await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("artículo7", DocumentHybridMode.Lexical), embeddings)).Context!.Search.Hits.First();
var csvCitation = indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, csvHit.Citation.Id);
Check("indexed-csv-citation", csvCitation.CsvBytes is { Length: > 0 } && csvCitation.CsvOrigin is not null && csvCitation.Segment.Text == csvHit.Segment.Text);
Rejects(() => indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, Wire.Id("evidencia-ajena")), "Cita ajena", "indexed-foreign-citation-rejected");

// Revocación: se excluye antes de contar, igual que en la legada, y sus citas dejan de resolverse.
var doc2Evidence = (await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("marcador2", DocumentHybridMode.Lexical), embeddings))
    .Context!.Search.Hits.Single().Citation.Id;
legacyLibrary.SetDocumentLibraryAccess(LibraryId, "doc-02.txt", false);
indexedLibrary.SetDocumentLibraryAccess(LibraryId, "doc-02.txt", false);
await CompareAll(legacyLibrary, indexedLibrary, "revoked");
var afterRevocation = await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("marcador2 documento", DocumentHybridMode.Hybrid), embeddings);
Check("revoked-hidden", afterRevocation.Context!.Search.Hits.All(h => h.UnitPath != "doc-02.txt"));
Rejects(() => indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, doc2Evidence), "Cita ajena", "revoked-citation-rejected");
legacyLibrary.SetDocumentLibraryAccess(LibraryId, "doc-02.txt", true);
indexedLibrary.SetDocumentLibraryAccess(LibraryId, "doc-02.txt", true);
Check("restored-citation", indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, doc2Evidence).Document.Path == "doc-02.txt");

// Sincronizar sin cambios no vuelve a extraer ni a pedir vectores.
var embeddedBefore = embeddings.DocumentTexts;
var unchanged = await indexedLibrary.SyncDocumentLibraryAsync(LibraryId, source, embeddings, maxDocuments: 100);
Check("indexed-unchanged", unchanged.Outcome == LibrarySyncOutcome.Unchanged && embeddings.DocumentTexts == embeddedBefore);

// Crecimiento: 30 documentos y una edición. La legada no admite más de ocho; la indexada publica y poda la versión anterior.
var oldVersion = indexedLibrary.DocumentLibraryDocuments(LibraryId).Single(d => d.Path == "doc-00.txt").VersionId;
var oldEvidence = (await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("marcador0", DocumentHybridMode.Lexical), embeddings))
    .Context!.Search.Hits.Single().Citation.Id;
File.WriteAllText(Path.Combine(source, "doc-00.txt"), LibraryText(0, "edición posterior con palabra nuevaclave"));
for (var d = 6; d < 28; d++) File.WriteAllText(Path.Combine(source, $"doc-{d:00}.txt"), LibraryText(d));
var legacyGrowth = await legacyLibrary.SyncDocumentLibraryAsync(LibraryId, source, embeddings);
Check("legacy-rejects-growth", legacyGrowth.Outcome == LibrarySyncOutcome.Blocked, legacyGrowth.Library.Blocked ?? "");
embeddedBefore = embeddings.DocumentTexts;
var grown = await indexedLibrary.SyncDocumentLibraryAsync(LibraryId, source, embeddings, maxDocuments: 1000);
Check("indexed-growth", grown.Outcome == LibrarySyncOutcome.Published && grown.Library.PublishedDocuments == 30, $"{grown.Library.PublishedDocuments} documentos");
Check("indexed-growth-embeds-only-new", embeddings.DocumentTexts > embeddedBefore
    && embeddings.DocumentTexts - embeddedBefore < 23 * 8, $"{embeddings.DocumentTexts - embeddedBefore} textos nuevos");
var edited = await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("nuevaclave", DocumentHybridMode.Lexical), embeddings);
var added = await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("marcador25", DocumentHybridMode.Lexical), embeddings);
Check("indexed-growth-searchable", edited.Context!.Search.Hits.Single().UnitPath == "doc-00.txt"
    && added.Context!.Search.Hits.Any(h => h.UnitPath == "doc-25.txt"));
using (var inspect = LibraryIndexStore.Open(Path.Combine(indexedDir, "document-library", "index", LibraryId + ".sqlite")))
    Check("indexed-retains-replaced-version-as-history", inspect.HasVersion(oldVersion)
        && inspect.PublicationVersions(grown.Library.PublishedId!).Count == 30);
Rejects(() => indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, oldEvidence), "Cita ajena", "replaced-version-citation-rejected");

// Reapertura: otro proceso abre el almacén y obtiene lo mismo.
var beforeRestart = Shape(await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("inventario almacén", DocumentHybridMode.Hybrid), embeddings), true);
Workspace.ReleaseLibraryIndexes();
var reopened = new Workspace(indexedDir);
Check("indexed-reopen", Shape(await reopened.SearchDocumentLibraryAsync(LibraryId, Spec("inventario almacén", DocumentHybridMode.Hybrid), embeddings), true) == beforeRestart);

// Migración de una biblioteca legada: sin extraer ni vectorizar de nuevo; misma publicación y mismos resultados.
var migratedDir = Path.Combine(life, "migrada");
var migrated = new Workspace(migratedDir);
var migratedPublication = await migrated.SyncDocumentLibraryAsync(LibraryId, migrationSource, embeddings);
var beforeMigration = new List<string>();
foreach (var mode in modes) foreach (var query in lifeQueries)
    beforeMigration.Add(Shape(await migrated.SearchDocumentLibraryAsync(LibraryId, Spec(query, mode), embeddings), true));
var migrationEvidence = (await migrated.SearchDocumentLibraryAsync(LibraryId, Spec("marcador4", DocumentHybridMode.Lexical), embeddings))
    .Context!.Citations.First().Evidence.Id;
var stateBefore = new FileInfo(Path.Combine(migratedDir, "workspace.json")).Length;
embeddedBefore = embeddings.DocumentTexts;
var migratedStatus = migrated.MigrateDocumentLibraryToIndex(LibraryId);
var afterMigration = new List<string>();
foreach (var mode in modes) foreach (var query in lifeQueries)
    afterMigration.Add(Shape(await migrated.SearchDocumentLibraryAsync(LibraryId, Spec(query, mode), embeddings), true));
Check("migration-keeps-publication", migrated.IsIndexedDocumentLibrary(LibraryId)
    && migratedStatus.PublishedId == migratedPublication.Library.PublishedId && embeddings.DocumentTexts == embeddedBefore);
Check("migration-same-results", beforeMigration.SequenceEqual(afterMigration), $"{afterMigration.Count} consultas");
Check("migration-keeps-citations", migrated.ResolveDocumentLibraryCitation(LibraryId, migrationEvidence).Document.Path == "doc-04.txt");
Check("migration-shrinks-state", new FileInfo(Path.Combine(migratedDir, "workspace.json")).Length < stateBefore,
    $"{stateBefore} → {new FileInfo(Path.Combine(migratedDir, "workspace.json")).Length} bytes");
Check("migration-idempotent", migrated.MigrateDocumentLibraryToIndex(LibraryId).PublishedId == migratedStatus.PublishedId);
File.WriteAllText(Path.Combine(migrationSource, "doc-03.txt"), LibraryText(3, "cambio tras migrar clavemigrada"));
var afterMigrationSync = await migrated.SyncDocumentLibraryAsync(LibraryId, migrationSource, embeddings, maxDocuments: 100);
Check("migration-then-sync", afterMigrationSync.Outcome == LibrarySyncOutcome.Published
    && (await migrated.SearchDocumentLibraryAsync(LibraryId, Spec("clavemigrada", DocumentHybridMode.Lexical), embeddings)).Context!.Search.Hits.Count == 1);
Workspace.ReleaseLibraryIndexes();

// ---- 7b. Etapa 3: pantallas PDF, solo lectura, mantenimiento a escala y revisiones.
// Recurso publicado: la misma extracción y los mismos fragmentos publicados en ambos almacenamientos (doc-01 no cambió).
indexedLibrary = new Workspace(indexedDir);
legacyLibrary = new Workspace(legacyDir);
PublishedLibraryResource PublishedOf(Workspace workspace, string path)
{
    var admin = workspace.GetDocumentLibraryAdministration(LibraryId)!;
    var row = admin.Documents.Single(d => d.Document.Path == path);
    return workspace.ReadPublishedLibraryResource(LibraryId, admin.Library.PublishedId!, row.Document.ResourceId, row.Document.Sha256);
}
var legacyResource = PublishedOf(legacyLibrary, "doc-01.txt");
var indexedResource = PublishedOf(indexedLibrary, "doc-01.txt");
Check("published-resource-equivalent", indexedResource.Complete && legacyResource.Complete && indexedResource.Segments.Count > 1
    && indexedResource.Segments.Select(s => (s.Number, s.Sha256, s.Location)).SequenceEqual(legacyResource.Segments.Select(s => (s.Number, s.Sha256, s.Location)))
    && indexedResource.Segments.All(s => indexedLibrary.ResolveDocumentLibraryCitation(LibraryId, s.EvidenceId).Segment.Id == s.Id),
    $"{indexedResource.Segments.Count} fragmentos");
Rejects(() => indexedLibrary.ReadPublishedLibraryResource(LibraryId, legacyResource.PublicationId, indexedResource.Resource.Id, indexedResource.Resource.SourceSha256),
    "La publicación cambió", "published-resource-stale-publication");

// Solo lectura: otro proceso (almacén de solo lectura) consulta y cita lo mismo sin crear ni cambiar el índice.
var writableShape = Shape(await indexedLibrary.SearchDocumentLibraryAsync(LibraryId, Spec("conciliación mensual", DocumentHybridMode.Hybrid), embeddings), true);
var indexFile = Path.Combine(indexedDir, "document-library", "index", LibraryId + ".sqlite");
Workspace.ReleaseLibraryIndexes();
var indexBytesBefore = new FileInfo(indexFile).Length;
var readOnly = Workspace.OpenReadOnly(indexedDir);
var readOnlyResult = await readOnly.SearchDocumentLibraryAsync(LibraryId, Spec("conciliación mensual", DocumentHybridMode.Hybrid), embeddings);
Check("readonly-query", Shape(readOnlyResult, true) == writableShape);
var readOnlyEvidence = readOnlyResult.Context!.Citations.First().Evidence.Id;
Check("readonly-citation", readOnly.ResolveDocumentLibraryCitation(LibraryId, readOnlyEvidence).Segment.EvidenceId == readOnlyEvidence);
Check("readonly-published-resource", PublishedOf(readOnly, "doc-01.txt").Segments.Count == indexedResource.Segments.Count);
Check("readonly-leaves-index", new FileInfo(indexFile).Length == indexBytesBefore);
Workspace.ReleaseLibraryIndexes();
var missingIndexDir = Path.Combine(life, "sin-indice");
CopyDirectory(indexedDir, missingIndexDir);
File.Delete(Path.Combine(missingIndexDir, "document-library", "index", LibraryId + ".sqlite"));
foreach (var side in Directory.GetFiles(Path.Combine(missingIndexDir, "document-library", "index"))) File.Delete(side);
var readOnlyMissing = Workspace.OpenReadOnly(missingIndexDir);
try
{
    await readOnlyMissing.SearchDocumentLibraryAsync(LibraryId, Spec("conciliación mensual", DocumentHybridMode.Lexical), embeddings);
    Check("readonly-missing-index", false, "se aceptó");
}
catch (InvalidOperationException ex)
{
    Check("readonly-missing-index", ex.Message.Contains("Falta el índice", StringComparison.Ordinal)
        && !File.Exists(Path.Combine(missingIndexDir, "document-library", "index", LibraryId + ".sqlite")), ex.Message);
}
Workspace.ReleaseLibraryIndexes();

// Revisiones: verificar dependencias no vuelve a leer archivos sin cambios, pero detecta un archivo cambiado.
indexedLibrary = new Workspace(indexedDir);
var scopeFirst = indexedLibrary.ReadDocumentLibraryReviewScope(LibraryId, scope => scope);
var reviewWatch = Stopwatch.StartNew();
var scopeSecond = indexedLibrary.ReadDocumentLibraryReviewScope(LibraryId, scope => scope);
reviewWatch.Stop();
Check("review-scope-stable", scopeFirst is not null && scopeFirst == scopeSecond, $"{reviewWatch.Elapsed.TotalMilliseconds:F1} ms con caché");
var reviewTarget = Path.Combine(source, "doc-07.txt");
var reviewOriginal = File.ReadAllBytes(reviewTarget);
File.WriteAllText(reviewTarget, LibraryText(7, "cambio no publicado"));
try { indexedLibrary.ReadDocumentLibraryReviewScope(LibraryId, scope => scope); Check("review-scope-detects-change", false, "se aceptó"); }
catch (InvalidOperationException ex) { Check("review-scope-detects-change", true, ex.Message); }
File.WriteAllBytes(reviewTarget, reviewOriginal);
Check("review-scope-after-restore", indexedLibrary.ReadDocumentLibraryReviewScope(LibraryId, scope => scope) == scopeFirst);

// Mantenimiento a escala: alta por lotes de cientos de archivos, más de 128 revisiones, ventana de historial
// y visibilidad por lotes. La legada conserva su límite de 128.
const string MaintainedId = "mantenida";
var maintainedRoot = Path.Combine(life, "fuente-mantenida");
var maintainedDir = Path.Combine(life, "mantenida");
Directory.CreateDirectory(maintainedRoot);
for (var d = 0; d < 300; d++) File.WriteAllText(Path.Combine(maintainedRoot, $"m-{d:0000}.md"), $"# Ficha {d}\n\nclave{d} inventario sur y conciliación mensual.\n");
var maintained = new Workspace(maintainedDir);
maintained.RegisterIndexedDocumentLibrary(MaintainedId, maintainedRoot);
var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Fichas");
maintained.ApplyDocumentMaintenance(MaintainedId, maintainedRoot, register,
    maintained.PreviewDocumentMaintenance(MaintainedId, maintainedRoot, register).Id);
var batchPaths = Enumerable.Range(0, 300).Select(d => $"m-{d:0000}.md").ToList();
var batchId = Guid.NewGuid();
var batchWatch = Stopwatch.StartNew();
var batched = maintained.AddDocumentMaintenanceBatch(MaintainedId, maintainedRoot, 1, batchId, batchPaths);
batchWatch.Stop();
Check("maintenance-batch-add", batched.Maintenance!.Revision == 301 && batched.Maintenance.Documents.Count == 300
    && batched.Maintenance.History.Count == 301, $"300 altas en {batchWatch.Elapsed.TotalSeconds:F1} s");
Check("maintenance-batch-replay", maintained.AddDocumentMaintenanceBatch(MaintainedId, maintainedRoot, 1, batchId, batchPaths).Maintenance!.Revision == 301);
Rejects(() => maintained.AddDocumentMaintenanceBatch(MaintainedId, maintainedRoot, 1, Guid.NewGuid(), ["m-0000.md"]),
    "Cambió el mantenimiento", "maintenance-batch-stale-revision");
var preview = maintained.PreviewLibraryRefresh(MaintainedId);
var maintainedSync = await maintained.SyncDocumentLibraryAsync(MaintainedId, maintainedRoot, embeddings, maxDocuments: 100000, previewId: preview.Id);
Check("maintenance-batch-publish-hidden", maintainedSync.Outcome == LibrarySyncOutcome.Published
    && maintainedSync.Library.PublishedDocuments == 300 && maintainedSync.Library.AccessibleDocuments == 0,
    $"{maintainedSync.Outcome} {maintainedSync.Library.Blocked} {maintainedSync.Library.PublishedDocuments}");
var maintainedAdmin = maintained.GetDocumentLibraryAdministration(MaintainedId)!;
var shownStatus = maintained.SetPublishedDocumentLibraryAccessBatch(MaintainedId, maintainedAdmin.Library.PublishedId!,
    maintainedAdmin.Documents.Select(d => d.Document.ResourceId).ToList(), true);
Check("visibility-batch", shownStatus.AccessibleDocuments == 300
    && (await maintained.SearchDocumentLibraryAsync(MaintainedId, Spec("clave123", DocumentHybridMode.Lexical), embeddings)).Context!.Search.Hits.Count == 1);
// Ventana de historial: 4096 altas más dejan 4397 revisiones y solo los 4096 eventos recientes; el estado se reabre válido.
for (var d = 300; d < 300 + Workspace.MaintenanceBatchMaximumDocuments; d++)
    File.WriteAllText(Path.Combine(maintainedRoot, $"m-{d:0000}.md"), $"# Ficha {d}\n\nclave{d}.\n");
var windowPaths = Enumerable.Range(300, Workspace.MaintenanceBatchMaximumDocuments).Select(d => $"m-{d:0000}.md").ToList();
var windowed = maintained.AddDocumentMaintenanceBatch(MaintainedId, maintainedRoot, 301, Guid.NewGuid(), windowPaths);
var revisionAfterWindow = 301 + Workspace.MaintenanceBatchMaximumDocuments;
Check("maintenance-history-window", windowed.Maintenance!.Revision == revisionAfterWindow
    && windowed.Maintenance.History.Count == Workspace.MaintenanceBatchMaximumDocuments
    && windowed.Maintenance.History[^1].Revision == revisionAfterWindow, $"{windowed.Maintenance.Revision} revisiones");
var singleAdd = new LibraryMaintenanceChange(LibraryMaintenanceAction.Title, revisionAfterWindow, Guid.NewGuid(), Title: "Fichas ampliadas");
var titled = maintained.ApplyDocumentMaintenance(MaintainedId, maintainedRoot, singleAdd,
    maintained.PreviewDocumentMaintenance(MaintainedId, maintainedRoot, singleAdd).Id);
Check("maintenance-past-128-single", titled.Maintenance!.Revision == revisionAfterWindow + 1
    && titled.Maintenance.History.Count == Workspace.MaintenanceBatchMaximumDocuments);
Check("maintenance-state-reopens", new Workspace(maintainedDir).DocumentMaintenance(MaintainedId, maintainedRoot).Maintenance!.Revision == revisionAfterWindow + 1);
Workspace.ReleaseLibraryIndexes();

static void CopyDirectory(string from, string to)
{
    foreach (var directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(directory.Replace(from, to));
    Directory.CreateDirectory(to);
    foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        File.Copy(file, file.Replace(from, to), overwrite: true);
}

// Escala por el ciclo completo (carpeta → extracción → vectores → publicación → consulta → cita).
// RAG_TEST_LIFECYCLE_DOCS fija el número de documentos (0 = omitir).
var lifecycleDocuments = int.TryParse(Environment.GetEnvironmentVariable("RAG_TEST_LIFECYCLE_DOCS"), out var lifeRequested) ? lifeRequested : 0;
if (lifecycleDocuments > 0)
{
    var bigSource = Path.Combine(life, "fuente-grande");
    var bigDir = Path.Combine(life, "indexada-grande");
    Directory.CreateDirectory(bigSource);
    for (var d = 0; d < lifecycleDocuments; d++)
    {
        var folder = Path.Combine(bigSource, $"lote-{d / 500:000}");
        Directory.CreateDirectory(folder);
        var text = new StringBuilder($"# Expediente {d}\n\nexpediente{d} ");
        for (var p = 0; p < 40; p++)
            text.Append("Párrafo ").Append(p).Append(" del expediente ").Append(d).Append(": ")
                .Append(topics[(d * 13 + p * 7) % topics.Length]).Append(p % 17 == d % 17 ? " con revisión trimestral" : "").Append(".\n\n");
        File.WriteAllText(Path.Combine(folder, $"exp-{d:000000}.md"), text.ToString());
    }
    var bigEmbeddings = new BagOfWordsEmbeddings(384);
    var big = new Workspace(bigDir);
    big.RegisterIndexedDocumentLibrary(LibraryId, bigSource);
    var watch = Stopwatch.StartNew();
    var bigSync = await big.SyncDocumentLibraryAsync(LibraryId, bigSource, bigEmbeddings, maxDocuments: lifecycleDocuments);
    var syncSeconds = watch.Elapsed.TotalSeconds;
    Check("lifecycle-scale-publish", bigSync.Outcome == LibrarySyncOutcome.Published && bigSync.Library.PublishedDocuments == lifecycleDocuments,
        $"{bigSync.Library.PublishedDocuments} documentos en {syncSeconds:F1} s");
    async Task<(double Ms, DocumentLibraryQuery Result)> Timed(Workspace w, string query, DocumentHybridMode mode)
    {
        var t = Stopwatch.StartNew();
        var r = await w.SearchDocumentLibraryAsync(LibraryId, Spec(query, mode), bigEmbeddings);
        return (t.Elapsed.TotalMilliseconds, r);
    }
    var target = lifecycleDocuments / 2;
    var rare = await Timed(big, $"expediente{target}", DocumentHybridMode.Hybrid);
    var common = await Timed(big, "inventario almacén existencias", DocumentHybridMode.Hybrid);
    var lexical = await Timed(big, "revisión trimestral", DocumentHybridMode.Lexical);
    Check("lifecycle-scale-rare-hit", rare.Result.Context!.Search.Hits[0].UnitPath == $"exp-{target:000000}.md");
    var citeWatch = Stopwatch.StartNew();
    var bigCitation = big.ResolveDocumentLibraryCitation(LibraryId, rare.Result.Context.Search.Hits[0].Citation.Id);
    var citeMs = citeWatch.Elapsed.TotalMilliseconds;
    Workspace.ReleaseLibraryIndexes();
    var bigReopened = new Workspace(bigDir);
    var cold = await Timed(bigReopened, "inventario almacén existencias", DocumentHybridMode.Hybrid);
    var warm = await Timed(bigReopened, "contrato renovación vigencia", DocumentHybridMode.Hybrid);
    metrics["lifecycle"] = new
    {
        documents = lifecycleDocuments, syncSeconds = Math.Round(syncSeconds, 1),
        stateKilobytes = new FileInfo(Path.Combine(bigDir, "workspace.json")).Length / 1024,
        indexMegabytes = new FileInfo(Path.Combine(bigDir, "document-library", "index", LibraryId + ".sqlite")).Length / (1024 * 1024),
        hybridRareMs = Math.Round(rare.Ms, 1), hybridCommonMs = Math.Round(common.Ms, 1), lexicalMs = Math.Round(lexical.Ms, 1),
        citationMs = Math.Round(citeMs, 1), coldHybridAfterRestartMs = Math.Round(cold.Ms, 1), warmHybridMs = Math.Round(warm.Ms, 1)
    };
    Check("lifecycle-scale-latency", bigCitation.Segment.Text.Contains($"expediente{target}", StringComparison.Ordinal)
        && warm.Ms < 2000 && common.Ms < 2000, JsonSerializer.Serialize(metrics["lifecycle"]));
    Workspace.ReleaseLibraryIndexes();
}

// ---- 8. Escala: documentos sintéticos clonados de una versión real.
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

await FirstCitationParity.Run(output, Check);
Console.WriteLine($"OK {checks.Count} comprobaciones");
