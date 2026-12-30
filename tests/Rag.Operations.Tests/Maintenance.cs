using System.Reflection;
using System.Text;
using Microsoft.Data.Sqlite;
using Rag.Core;

/// <summary>Comprobación de una biblioteca y reconstrucción de su copia de vectores.</summary>
internal static class Maintenance
{
    private const string Id = "pruebas"; private const int Documents = 60;

    internal static async Task Run(string root, Action<string, bool, string?> check)
    {
        void Check(string name, bool pass, string? detail = null) => check(name, pass, detail);
        var input = Path.Combine(root, "fuente"); var state = Path.Combine(root, "estado"); using var embeddings = new BagOfWordsEmbeddings(64);
        var core = await Library(input, state, embeddings); var copy = Path.Combine(state, "document-library", "vector-blocks", Id + ".sqlite");
        async Task<string> Ask(string query, DocumentHybridMode mode = DocumentHybridMode.Vector)
        {
            var report = (await core.SearchDocumentLibraryAsync(Id, new(new DocumentHybridSearchSpec(query, mode, Match: "any", LexicalWindow: 20, VectorWindow: 20, TopK: 8, MinCosine: -1), MaxSegments: 24), embeddings)).Context!.Search;
            return Wire.Encode(report.Hits.Select(h => new { h.Segment.Id, h.VectorRank, h.FusionScore })) + report.VectorMatches;
        }
        string Parts(IEnumerable<LibraryCheckFinding> findings) => string.Join(' ', findings.Select(f => f.Part + (f.Ok ? "+" : "-")));
        string Checked() => Parts(core.CheckLibrary(Id));

        // Todo bien.
        new TeamMemoryStore(state).Add(new("Pruebas", "hallazgo", "Una nota", "Texto.", "vigente", new("proyecto", null), []), new("ana", false), null, null);
        var seen = new List<LibraryUpkeepProgress>(); var good = core.CheckLibrary(Id, p => { lock (seen) seen.Add(p); });
        Check("comprueba-cada-parte", Parts(good) == "estado+ indice+ vectores+ originales+ memoria+ calidad+" && good.Single(f => f.Part == "originales").Items == Documents, Parts(good));
        Check("informa-del-avance", seen.Any(p => p is { Part: "originales", Done: Documents, Total: Documents }) && seen.Any(p => p.Part == "indice"));

        // Reconstruir: mismos resultados, sin restos de otros modelos y sin repetir identificadores.
        var queries = Enumerable.Range(0, 12).Select(i => $"grupo tema{i} palabra{i * 3}").ToList(); var expected = new List<string>(); foreach (var q in queries) expected.Add(await Ask(q));
        (long Min, long Max, long Count) Ids() { using var c = Open(copy); return (Scalar(c, "SELECT min(id) FROM blocks"), Scalar(c, "SELECT max(id) FROM blocks"), Scalar(c, "SELECT count(*) FROM blocks")); }
        var before = Ids();
        using (var c = Open(copy)) Execute(c, "WITH n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<64) INSERT INTO blocks(space_id, version_id, first_seq, segments, data) SELECT 'modelo-retirado', 'v'||i, i, 1, zeroblob(131072) FROM n; PRAGMA wal_checkpoint(TRUNCATE);");
        var heavy = new FileInfo(copy).Length; core.RebuildLibraryVectorCopy(Id); var after = Ids();
        Check("reconstruir-devuelve-el-espacio", heavy > 8 << 20 && new FileInfo(copy).Length < 2 << 20 && after.Count == before.Count, $"de {heavy >> 10} a {new FileInfo(copy).Length >> 10} KiB");
        Check("reconstruir-no-repite-identificadores", after.Min > before.Max + 64);
        var same = true; for (var i = 0; i < queries.Count; i++) same &= await Ask(queries[i]) == expected[i]; Check("reconstruir-conserva-los-resultados", same);

        // Preguntas al mismo tiempo que se reconstruye varias veces, sin memoria entre consultas: todas leen la copia.
        var limit = LibraryVectorMemory.LimitMebibytes; LibraryVectorMemory.LimitMebibytes = 0; var asked = 0;
        using (var stop = new CancellationTokenSource())
        {
            var readers = Enumerable.Range(0, 4).Select(n => Task.Run(async () =>
            {
                for (var i = n; !stop.IsCancellationRequested; i++) { if (await Ask(queries[i % queries.Count]) != expected[i % queries.Count]) return "otra respuesta: " + queries[i % queries.Count]; Interlocked.Increment(ref asked); }
                return null;
            })).ToList();
            for (var i = 0; i < 25; i++) core.RebuildLibraryVectorCopy(Id);
            stop.Cancel(); var errors = await Task.WhenAll(readers); Check("preguntas-durante-la-reconstruccion", errors.All(e => e is null) && asked > 20, string.Join(' ', errors) + asked + " preguntas");
        }
        LibraryVectorMemory.LimitMebibytes = limit;

        // Copia dañada: se detecta, no afecta a lo demás y se repara. Un índice dañado también se detecta.
        Damage(copy); Check("detecta-una-copia-de-vectores-danada", Checked() == "estado+ indice+ vectores- originales+ memoria+ calidad+", Checked());
        core.RebuildLibraryVectorCopy(Id); same = true; for (var i = 0; i < queries.Count; i++) same &= await Ask(queries[i]) == expected[i];
        Check("reconstruir-repara-la-copia", same && Checked() == "estado+ indice+ vectores+ originales+ memoria+ calidad+", Checked());
        var original = Directory.GetFiles(Path.Combine(state, "document-library", "originals"), "doc-007.md", SearchOption.AllDirectories).Single(); var text = File.ReadAllBytes(original); File.WriteAllText(original, "otro contenido");
        File.Delete(Directory.GetFiles(Path.Combine(state, "document-library", "originals"), "doc-011.md", SearchOption.AllDirectories).Single());
        var originals = core.CheckLibrary(Id).Single(f => f.Part == "originales"); Check("detecta-copias-cambiadas-o-ausentes", !originals.Ok && originals.Detail!.StartsWith("2 de 60", StringComparison.Ordinal) && originals.Detail.Contains("doc-007.md") && originals.Detail.Contains("doc-011.md"), originals.Detail);
        Damage(Path.Combine(state, "team-memory.sqlite")); Damage(Path.Combine(state, "document-library", "index", Id + ".sqlite"));
        Check("un-dano-no-oculta-los-demas", Checked() is var damaged && damaged.Contains("estado+") && damaged.Contains("indice-") && damaged.Contains("originales-") && damaged.Contains("memoria-"), damaged);

        // Detener.
        using (var stopped = new CancellationTokenSource())
        {
            stopped.Cancel(); var cancelled = 0;
            try { core.CheckLibrary(Id, null, stopped.Token); } catch (OperationCanceledException) { cancelled++; }
            using var late = new CancellationTokenSource(); var half = await Library(Path.Combine(root, "fuente-2"), Path.Combine(root, "estado-2"), embeddings);
            try { half.CheckLibrary(Id, p => { if (p.Part == "indice") late.Cancel(); }, late.Token); } catch (OperationCanceledException) { cancelled++; }
            try { half.RebuildLibraryVectorCopy(Id, late.Token); } catch (OperationCanceledException) { cancelled++; }
            Check("se-puede-detener", cancelled == 3 && Parts(half.CheckLibrary(Id)) == "estado+ indice+ vectores+ originales+ memoria+ calidad+", cancelled + " " + Parts(half.CheckLibrary(Id)));
        }

        // El almacenamiento anterior: se comprueba y no tiene copia de vectores.
        var small = Directory.CreateDirectory(Path.Combine(root, "fuente-3")).FullName; File.WriteAllText(Path.Combine(small, "a.md"), "# Uno\n\nTexto."); var legacy = new Workspace(Path.Combine(root, "estado-3")); legacy.Initialize();
        while ((await legacy.SyncDocumentLibraryAsync("anterior", small, embeddings)).Outcome == LibrarySyncOutcome.Pending) { }
        var refused = false; try { legacy.RebuildLibraryVectorCopy("anterior"); } catch (ArgumentException) { refused = true; } catch (InvalidOperationException) { refused = true; }
        Check("almacenamiento-anterior", Parts(legacy.CheckLibrary("anterior")) == "estado+ originales+ memoria+ calidad+" && refused, Parts(legacy.CheckLibrary("anterior")));
    }

    internal static async Task<Workspace> Library(string input, string state, IDocumentEmbeddings embeddings)
    {
        Directory.CreateDirectory(input); var core = new Workspace(state); core.RegisterIndexedDocumentLibrary(Id, input);
        for (var i = 0; i < Documents; i++) File.WriteAllText(Path.Combine(input, $"doc-{i:000}.md"), $"# Documento {i}\n\nEl grupo tema{i % 12} contiene palabra{i} y palabra{i * 3 % 40}.\n\n## Detalle\n\nOtra parte con palabra{i * 7 % 40} del tema{i % 5}.\n");
        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Pruebas"); core.ApplyDocumentMaintenance(Id, input, register, core.PreviewDocumentMaintenance(Id, input, register).Id);
        core.AddDocumentMaintenanceBatch(Id, input, core.DocumentMaintenance(Id, input).Maintenance!.Revision, Guid.NewGuid(), [.. Enumerable.Range(0, Documents).Select(i => $"doc-{i:000}.md")]);
        var report = await core.SyncDocumentLibraryAsync(Id, input, embeddings, maxDocuments: Workspace.IndexedLibraryDocumentLimit, previewId: core.PreviewLibraryRefresh(Id).Id);
        if (report.Outcome != LibrarySyncOutcome.Published) throw new InvalidOperationException("No se publicó: " + report.Outcome);
        var administration = core.GetDocumentLibraryAdministration(Id)!;
        core.SetPublishedDocumentLibraryAccessBatch(Id, administration.Library.PublishedId!, [.. administration.Documents.Select(d => d.Document.ResourceId)], true);
        return core;
    }

    /// <summary>Estropea las páginas del medio, con las conexiones cerradas para que nadie las tenga en memoria.</summary>
    private static void Damage(string path)
    {
        using (var c = Open(path)) Execute(c, "PRAGMA wal_checkpoint(TRUNCATE);");
        SqliteConnection.ClearAllPools();
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite); var noise = new byte[(int)(file.Length / 2)]; new Random(5).NextBytes(noise);
        file.Position = file.Length / 4; file.Write(noise); file.Flush(true);
    }

    private static SqliteConnection Open(string path) { var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()); c.Open(); return c; }
    private static void Execute(SqliteConnection c, string sql) { using var command = c.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
    private static long Scalar(SqliteConnection c, string sql) { using var command = c.CreateCommand(); command.CommandText = sql; return (long)command.ExecuteScalar()!; }
}
