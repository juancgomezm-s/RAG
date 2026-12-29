using System.Diagnostics;
using Rag.Core;

/// <summary>
/// Bibliotecas con muchos documentos por el mismo camino que usa el producto: registrar, publicar, dar acceso, preguntar, abrir
/// la cita, publicar un cambio y volver a abrir en otro proceso. Los vectores son sintéticos: no mide un modelo.
/// </summary>
internal static class Volume
{
    private const string Id = "volumen"; private const int Dimensions = 256;
    private static readonly string[] Words = Enumerable.Range(0, 6000).Select(i => "palabra" + (char)('a' + i % 26) + (char)('a' + i / 26 % 26) + i.ToString("x")).ToArray();
    private static string PathOf(int i) => $"grupo-{i / 500:000}/doc-{i:000000}.md";

    private static string Body(int i)
    {
        var random = new Random(i); string Sentence() => string.Join(' ', Enumerable.Range(0, 14).Select(_ => Words[(int)(random.NextDouble() * random.NextDouble() * Words.Length)])) + ".";
        return $"# Expediente {i}\n\nEl expediente ficticio EX{i:000000} pertenece al lote {i % 97}. {Sentence()} {Sentence()}\n\n## Detalle\n\n{Sentence()} {Sentence()} {Sentence()} {Sentence()}\n";
    }

    internal static async Task Build(string root, int documents)
    {
        var input = Path.Combine(root, "fuente"); var state = Path.Combine(root, "estado"); var watch = Stopwatch.StartNew(); var last = 0.0;
        double Lap() { var now = watch.Elapsed.TotalSeconds; var lap = now - last; last = now; return Math.Round(lap, 1); }
        for (var i = 0; i < documents; i++) { if (i % 500 == 0) Directory.CreateDirectory(Path.Combine(input, $"grupo-{i / 500:000}")); File.WriteAllText(Path.Combine(input, PathOf(i)), Body(i)); }
        var files = Lap(); Report($"{documents} archivos en {files} s");
        var core = new Workspace(state); core.RegisterIndexedDocumentLibrary(Id, input);
        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Volumen sintético");
        core.ApplyDocumentMaintenance(Id, input, register, core.PreviewDocumentMaintenance(Id, input, register).Id);
        foreach (var chunk in Enumerable.Range(0, documents).Select(PathOf).Chunk(Workspace.MaintenanceBatchMaximumDocuments))
            core.AddDocumentMaintenanceBatch(Id, input, core.DocumentMaintenance(Id, input).Maintenance!.Revision, Guid.NewGuid(), [.. chunk]);
        var registered = Lap(); Report($"registrados en {registered} s");
        using var embeddings = new BagOfWordsEmbeddings(Dimensions);
        using (new Timer(_ => { try { var status = new Workspace(state).GetDocumentLibraryStatus(Id); Report($"{status?.Completed} preparados, {Private()} MiB"); } catch (IOException) { } }, null, 60000, 60000))
        {
            var result = await core.SyncDocumentLibraryAsync(Id, input, embeddings, maxDocuments: Workspace.IndexedLibraryDocumentLimit, previewId: core.PreviewLibraryRefresh(Id).Id);
            if (result.Outcome != LibrarySyncOutcome.Published) throw new InvalidOperationException("No se publicó: " + result.Outcome + " " + result.Library.Blocked);
        }
        var published = Lap(); Report($"publicados en {published} s");
        var administration = core.GetDocumentLibraryAdministration(Id)!;
        core.SetPublishedDocumentLibraryAccessBatch(Id, administration.Library.PublishedId!, [.. administration.Documents.Select(d => d.Document.ResourceId)], true);
        var access = Lap(); Report($"acceso en {access} s");
        Console.WriteLine(Wire.Encode(new { documents, files, registered, published, access, millisecondsPerDocument = Math.Round(published * 1000 / documents, 1), peakMiB = Peak(), space = Space(state) }));
    }

    /// <summary>Un proceso nuevo: arranque, consultas con cita, un documento cambiado y su publicación.</summary>
    internal static async Task Open(string root)
    {
        var input = Path.Combine(root, "fuente"); var state = Path.Combine(root, "estado"); var watch = Stopwatch.StartNew(); double last = 0;
        double Lap() { var now = watch.Elapsed.TotalMilliseconds; var lap = now - last; last = now; return Math.Round(lap); }
        var core = new Workspace(state); var documents = core.GetDocumentLibraryStatus(Id)!.PublishedDocuments; var status = Lap(); using var embeddings = new BagOfWordsEmbeddings(Dimensions);
        async Task<DocumentHybridContextReport> Ask(string query, DocumentHybridMode mode) => (await core.SearchDocumentLibraryAsync(Id,
            new(new DocumentHybridSearchSpec(query, mode, Match: "any", LexicalWindow: 20, VectorWindow: 20, TopK: 8), MaxSegments: 24), embeddings)).Context!;
        await Ask($"expediente EX{7:000000}", DocumentHybridMode.Hybrid); var first = Lap();
        var random = new Random(3); var times = new List<double>(); var cited = new List<double>();
        for (var i = 0; i < 30; i++)
        {
            var wanted = random.Next(documents); Lap();
            var answer = await Ask($"lote del expediente EX{wanted:000000}", i % 2 == 0 ? DocumentHybridMode.Hybrid : DocumentHybridMode.Lexical); times.Add(Lap());
            var hit = answer.Search.Hits.Find(h => h.Segment.Text.Contains($"EX{wanted:000000}", StringComparison.Ordinal)) ?? throw new InvalidOperationException($"No encuentra EX{wanted:000000}.");
            var citation = core.ResolveDocumentLibraryCitation(Id, hit.Citation.Id); cited.Add(Lap());
            if (citation.Document.Path != PathOf(wanted)) throw new InvalidOperationException("Cita de otro documento: " + citation.Document.Path);
        }
        times.Sort(); cited.Sort(); Report($"consulta {times[15]} ms, cita {cited[15]} ms");
        async Task<(double Review, double Publish)> Change(int number)
        {
            File.WriteAllText(Path.Combine(input, PathOf(number)), "# Expediente corregido\n\nEl expediente ficticio CORREGIDO" + Guid.NewGuid().ToString("N") + " se reabrió.\n"); Lap();
            var preview = core.PreviewLibraryRefresh(Id); var review = Lap();
            var result = await core.SyncDocumentLibraryAsync(Id, input, embeddings, maxDocuments: Workspace.IndexedLibraryDocumentLimit, previewId: preview.Id);
            if (result.Outcome != LibrarySyncOutcome.Published) throw new InvalidOperationException("No se publicó el cambio: " + result.Outcome);
            return (review, Lap());
        }
        // El primer cambio de un proceso relee todos los originales; los siguientes, solo lo que cambió.
        var kept = (await Ask($"lote del expediente EX{5:000000}", DocumentHybridMode.Hybrid)).Search.Hits.Find(h => h.Segment.Text.Contains($"EX{5:000000}", StringComparison.Ordinal))!.Citation.Id; var before = core.GetDocumentLibraryStatus(Id)!.PublishedId!;
        var one = await Change(documents / 2); var two = await Change(documents / 3);
        // Una respuesta guardada antes de esos cambios sigue abriendo su cita.
        Lap(); if (core.ResolveDocumentLibraryCitation(Id, kept, default, before).Document.Path != PathOf(5)) throw new InvalidOperationException("La cita anterior abre otro documento."); var older = Lap();
        core.DocumentLibraryHistoricalReviewScopes(Id); var history = Lap();
        var toggled = core.GetDocumentLibraryAdministration(Id)!; Lap(); core.SetDocumentLibraryAccess(Id, toggled.Documents[0].Document.Path, false); var access = Lap();
        Console.WriteLine(Wire.Encode(new { documents, openMs = status, firstQueryMs = first, queryMs = new { median = times[15], max = times[^1] }, citationMs = new { median = cited[15], max = cited[^1] },
            firstChangeMs = new { review = one.Review, publish = one.Publish }, nextChangeMs = new { review = two.Review, publish = two.Publish }, changeAccessMs = access, olderCitationMs = older, historyMs = history, vectorsMiB = LibraryVectorMemory.UsedBytes >> 20, privateMiB = Private(), peakMiB = Peak() }));
    }

    private static object Space(string state) => Directory.EnumerateFiles(state, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f))
        .GroupBy(f => Path.GetRelativePath(state, f.FullName).Split(Path.DirectorySeparatorChar) is ["document-library", var part, _, ..] ? part : "estado").ToDictionary(g => g.Key, g => Math.Round(g.Sum(f => f.Length) / 1048576.0, 1));
    private static void Report(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");
    private static long Private() { using var process = Process.GetCurrentProcess(); return process.PrivateMemorySize64 >> 20; }
    private static long Peak() { using var process = Process.GetCurrentProcess(); return process.PeakPagedMemorySize64 >> 20; }
}
