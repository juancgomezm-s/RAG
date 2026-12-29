using System.Diagnostics;
using System.Text;
using Rag.Core;
using static Test;

/// <summary>Large documents in an indexed library: publication, search, citations, interruptions and files that cannot be read.</summary>
internal static class Documents
{
    private const string Id = "grande";

    private static DocumentHybridContextSpec Spec(string query) =>
        new(new DocumentHybridSearchSpec(query, DocumentHybridMode.Hybrid, Match: "any", LexicalWindow: 20, VectorWindow: 20, TopK: 8), MaxSegments: 24);

    private static async Task<List<DocumentHybridHit>> Search(string state, string query)
    {
        using var embeddings = new BagOfWordsEmbeddings(32);
        return (await new Workspace(state).SearchDocumentLibraryAsync(Id, Spec(query), embeddings)).Context?.Search.Hits ?? [];
    }

    private static DocumentLibraryState Library(string state) => new WorkspaceStore(state).Read(s => s.DocumentLibraries![Id]);

    private static void Register(string state, string input)
    {
        var core = new Workspace(state);
        core.RegisterIndexedDocumentLibrary(Id, input);
        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Carga sintética");
        core.ApplyDocumentMaintenance(Id, input, register, core.PreviewDocumentMaintenance(Id, input, register).Id);
    }

    private static async Task<DocumentLibrarySyncReport> Publish(string state, string input, IDocumentEmbeddings? embeddings = null,
        DocumentPdfWindowExtractor? windows = null, Func<string, string, CancellationToken, Task<DocumentPdfReport>>? single = null, CancellationToken cancellation = default)
    {
        var core = new Workspace(state);
        var maintenance = core.DocumentMaintenance(Id, input).Maintenance!;
        var known = maintenance.Documents.Values.Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
        var added = core.PreviewDocumentSource(Id, input).Select(d => d.Path).Where(p => !known.Contains(p)).ToList();
        if (added.Count > 0) core.AddDocumentMaintenanceBatch(Id, input, maintenance.Revision, Guid.NewGuid(), added);
        using var own = embeddings is null ? new BagOfWordsEmbeddings(32) : null;
        var result = await core.SyncDocumentLibraryWithExtractionAsync(Id, input, embeddings ?? own!, single ?? ((_, _, _) =>
            throw new InvalidOperationException("Extractor de un solo informe no disponible.")), 1000, cancellation, core.PreviewLibraryRefresh(Id).Id, extractPdfWindows: windows);
        if (result.Outcome == LibrarySyncOutcome.Published)
            foreach (var row in core.GetDocumentLibraryAdministration(Id)!.Documents.Where(d => !d.Allowed)) core.SetDocumentLibraryAccess(Id, row.Document.Path, true);
        return result;
    }

    /// <summary>Stands in for the Docling worker: page p of a file named n-PAGES.pdf says so.</summary>
    private static DocumentPdfWindowExtractor FakePdf() => (path, extractor, from, token) => Read(path, extractor, from);
    private static async IAsyncEnumerable<DocumentPdfWindow> Read(string path, string extractor, int from)
    {
        await Task.Yield();
        var pages = int.Parse(Path.GetFileNameWithoutExtension(path).Split('-')[^1]);
        var blank = path.Contains("escaneado", StringComparison.Ordinal);
        var sha = DocumentLargeExtraction.HashFile(path, default);
        for (var first = from; first <= pages; first += 32)
            yield return new(pages, new(extractor, sha, Enumerable.Range(first, Math.Min(32, pages - first + 1))
                .Select(p => new DocumentPdfPage(p, blank ? "" : $"Página {p}: la póliza ficticia PD{p:00000} ampara el lote {p * 7}.")).ToList()));
    }

    internal static async Task<int> Child(string state, string input, string delay)
    {
        await Publish(state, input, new SlowEmbeddings(int.Parse(delay)), FakePdf());
        return 0;
    }

    private sealed class SlowEmbeddings(int milliseconds) : IDocumentEmbeddings
    {
        private readonly BagOfWordsEmbeddings _inner = new(32);
        internal int Texts => _inner.DocumentTexts;
        internal Action? BeforeBatch { get; init; }
        public DocumentVectorSpace Space => _inner.Space;
        public async Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
        {
            BeforeBatch?.Invoke();
            await Task.Delay(milliseconds, cancellation);
            return await _inner.EmbedDocumentsAsync(texts, cancellation);
        }
        public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => _inner.EmbedQueriesAsync(texts, cancellation);
        public void Dispose() { }
    }

    internal static async Task Run(string root)
    {
        var input = Path.Combine(root, "carpeta"); Directory.CreateDirectory(Path.Combine(input, "manuales", "2026"));
        var state = Path.Combine(root, "estado");
        Files.Text(Path.Combine(input, "corto.txt"), 3, "aviso");
        Register(state, input);
        var first = await Publish(state, input);
        Check("publicación inicial de un archivo corto", first.Outcome == LibrarySyncOutcome.Published && Library(state).Published!.Manifest.Completed.Single() is { Parts: null, Unreadable: null, SegmentCount: 1 });
        var shortStep = Wire.Encode(Library(state).Published!.Manifest.Completed.Single());
        Check("un estado sin archivos grandes no cambia de forma", !shortStep.Contains("parts", StringComparison.OrdinalIgnoreCase) && !shortStep.Contains("unreadable", StringComparison.OrdinalIgnoreCase));

        Files.Text(Path.Combine(input, "manuales", "grande.txt"), 40_000);
        Files.Csv(Path.Combine(input, "manuales", "grande.csv"), 12_000);
        Files.Docx(Path.Combine(input, "manuales", "2026", "grande.docx"), 9_000, 900);
        Files.Xlsx(Path.Combine(input, "manuales", "2026", "grande.xlsx"), 2, 7_000);
        Files.Text(Path.Combine(input, "mediano.txt"), 1_500, "acuerdo");      // under 1 MiB, over 32 fragments
        Files.Csv(Path.Combine(input, "mediano.csv"), 200);
        Files.Pdf(Path.Combine(input, "poliza-100.pdf"), 100);
        var sizes = Directory.EnumerateFiles(input, "grande.*", SearchOption.AllDirectories).ToDictionary(p => Path.GetExtension(p), p => new FileInfo(p).Length);
        Check("los archivos de prueba superan 1 MiB", sizes.Where(s => s.Key != ".xlsx").All(s => s.Value > 1048576), string.Join(", ", sizes.Select(s => $"{s.Key} {s.Value / 1024} KiB")));

        // ---- interruption while reading and while indexing; the previous publication keeps answering
        using (var stop = new CancellationTokenSource())
        {
            var batches = 0;
            var slow = new SlowEmbeddings(0) { BeforeBatch = () => { if (++batches == 40) stop.Cancel(); } };
            var cancelled = false;
            try { await Publish(state, input, slow, FakePdf(), cancellation: stop.Token); } catch (OperationCanceledException) { cancelled = true; }
            Check("cancelar a mitad de un archivo grande", cancelled && Library(state).Published!.Manifest.Documents.Count == 1 && Library(state).Pending is not null);
            Check("la publicación anterior sigue contestando", (await Search(state, "aviso ficticio número 2")).FirstOrDefault()?.UnitPath == "corto.txt");
        }
        // ---- the process dies while it publishes
        using (var child = Spawn("publish", state, input, "15"))
        {
            await Task.Delay(9000);
            var alive = !child.HasExited; child.Kill(); child.WaitForExit();
            Workspace.ReleaseLibraryIndexes();
            Check("el proceso muere a mitad de la publicación", alive && Library(state).Published!.Manifest.Documents.Count == 1);
            Check("tras la caída se sigue consultando lo publicado", (await Search(state, "aviso ficticio número 2")).FirstOrDefault()?.UnitPath == "corto.txt");
        }
        var rest = new SlowEmbeddings(0);
        var clock = Stopwatch.StartNew();
        var published = await Publish(state, input, rest, FakePdf());
        var steps = Library(state).Published!.Manifest.Completed.ToDictionary(s => s.Document.Path);
        var total = steps.Values.Sum(Workspace.CheckpointSegments);
        Check("reanudar publica todo", published.Outcome == LibrarySyncOutcome.Published && steps.Count == 8, $"{total} fragmentos en {clock.ElapsedMilliseconds} ms");
        Check("reanudar no repite lo ya indexado", rest.Texts > 0 && rest.Texts < total - 2000, $"{rest.Texts} de {total}");
        Check("los archivos grandes van por partes", steps["manuales/grande.txt"].Parts > 1 && steps["manuales/grande.csv"] is { Parts: > 1, SegmentCount: 12_000 }
            && steps["manuales/2026/grande.docx"].Parts > 1 && steps["manuales/2026/grande.xlsx"] is { Parts: > 1, SegmentCount: 14_000 } && steps["poliza-100.pdf"] is { Parts: 4, SegmentCount: 100 },
            string.Join(", ", steps.Values.Select(s => $"{s.Document.Path}:{s.Parts?.ToString() ?? "-"}/{s.SegmentCount}")));
        Check("un archivo pequeño con muchos fragmentos ya no bloquea", steps["mediano.txt"].Parts >= 1 && steps["mediano.csv"] is { Parts: 1, SegmentCount: 200 });
        Check("el archivo corto conserva sus identificadores", Wire.Encode(steps["corto.txt"]) == shortStep);

        // ---- each format answers with a citation that points at the right place of the original
        async Task<DocumentLibraryCitation> Cite(string query, string path, string key)
        {
            var hits = await Search(state, query);
            var hit = hits.FirstOrDefault(h => h.Segment.Text.Contains(key, StringComparison.Ordinal));
            Check("se encuentra " + key, hit is not null, string.Join(" | ", hits.Select(h => h.UnitPath + "#" + h.Segment.Number)));
            var citation = new Workspace(state).ResolveDocumentLibraryCitation(Id, hit!.Citation.Id);
            Check("la cita de " + key + " es del documento", citation.Document.Path == path && citation.Segment.Text.Contains(key, StringComparison.Ordinal));
            return citation;
        }
        var text = await Cite("clave TX038111", "manuales/grande.txt", "TX038111");
        var bytes = File.ReadAllBytes(Path.Combine(input, "manuales", "grande.txt"));
        Check("la cita de texto es el rango exacto del original", text.OriginalPath is not null && text.TextBytes is null
            && Encoding.UTF8.GetString(bytes, (int)text.Segment.Location.ByteOffset, (int)text.Segment.Location.ByteLength) == text.Segment.Text);
        var csv = await Cite("folio CS011987", "manuales/grande.csv", "CS011987");
        Check("la cita CSV conserva la fila del archivo", csv.Segment.Location.Csv!.RowOrdinal == 11_988 && csv.CsvOrigin!.DataRowCount == 12_000 && csv.OriginalPath is not null);
        var docx = await Cite("cláusula DX008764", "manuales/2026/grande.docx", "DX008764");
        Check("la cita DOCX conserva el párrafo del documento", docx.Segment.Location.Docx is { BlockOrdinal: > 8_000 });
        var xlsx = await Cite("folio XL02006543", "manuales/2026/grande.xlsx", "XL02006543");
        Check("la cita XLSX conserva hoja y fila", xlsx.Segment.Location.Xlsx is { Sheet: "Hoja 2", RowOrdinal: 6_543 } && xlsx.XlsxOrigin is { SheetCount: 2, DataRowCount: 14_000 });
        var pdf = await Cite("póliza PD00077", "poliza-100.pdf", "PD00077");
        Check("la cita PDF conserva la página", pdf.Segment.Location.PdfPage == 77 && pdf.PdfBytes is { Length: > 0 });
        var medium = await Cite("acuerdo TX001444", "mediano.txt", "TX001444");
        Check("un archivo pequeño por partes conserva sus bytes", medium.TextBytes is { Length: > 0 } && medium.OriginalPath is null);

        // ---- comparison with the original, resources and stored evidence
        var core = new Workspace(state);
        var resource = steps["manuales/grande.txt"].Document.ResourceId;
        clock.Restart();
        var comparison = core.CompareResource(Id, resource, 2_000 % steps["manuales/grande.txt"].SegmentCount!.Value, 5);
        Check("comparar un documento grande solo lee lo pedido", comparison.Segments.Count == 5 && comparison.Segments.All(s => s.Fidelity == "ByteIdentical" && s.Original == s.Extracted), $"{comparison.Total} fragmentos, {clock.ElapsedMilliseconds} ms");
        Check("la fidelidad de un CSV grande avisa de su alcance", core.ResourceFidelity(Id, steps["mediano.csv"].Document.ResourceId).Totals["DerivedFromStructure"] == 200);
        core.VerifyPortablePublishedLibraries(default);
        Check("la verificación completa del estado admite partes", true);
        Workspace.OpenReadOnly(state).ValidateDocumentLibraryReader(Id);
        Check("el lector de solo lectura admite partes", true);
        var retention = core.PreviewDocumentLibraryRetention(Id, 1);
        Check("las partes publicadas cuentan como publicación activa", retention.Versions.Count > 8 && retention.Versions.Where(v => v.Reasons.Contains("Publicación activa.")).All(v => v.Resource is not null)
            && retention.Versions.Count(v => v.Reasons.Contains("Publicación activa.")) == Math.Min(200, steps.Values.Sum(s => Workspace.CheckpointVersions(s).Count)), $"{retention.Versions.Count} versiones");

        // ---- row context and reading rights
        using (var embeddings = new BagOfWordsEmbeddings(32))
        {
            var rows = await core.SearchDocumentLibraryAsync(Id, Spec("folio CS011987") with { ExpandDocxTableRows = true }, embeddings);
            Check("el contexto de filas revalida partes", rows.Context!.Search.Hits.Any(h => h.Segment.Text.Contains("CS011987")));
        }
        core.SetDocumentLibraryAccess(Id, "manuales/grande.csv", false);
        Check("quitar el acceso oculta todas las partes", (await Search(state, "folio CS011987 CS000001 compañía nota")).All(h => h.UnitPath != "grande.csv"));
        Rejects("una cita sin acceso no se abre", () => new Workspace(state).ResolveDocumentLibraryCitation(Id, csv.Segment.EvidenceId), "ajena a la publicación");
        core.SetDocumentLibraryAccess(Id, "manuales/grande.csv", true);

        // ---- a changed original is detected
        var large = Path.Combine(input, "manuales", "grande.txt");
        var stamp = File.GetLastWriteTimeUtc(large);
        using (var stream = new FileStream(large, FileMode.Open)) { stream.Position = 3_000_000; stream.WriteByte((byte)'#'); }
        Rejects("un original grande modificado deja de citarse", () => new Workspace(state).ResolveDocumentLibraryCitation(Id, text.Segment.EvidenceId), "grande.txt");
        File.WriteAllBytes(large, bytes); File.SetLastWriteTimeUtc(large, stamp);
        Check("al restaurarlo vuelve a citarse", new Workspace(state).ResolveDocumentLibraryCitation(Id, text.Segment.EvidenceId).Segment.Text == text.Segment.Text);

        // ---- files that cannot be read do not stop the others
        File.WriteAllBytes(Path.Combine(input, "roto.docx"), [1, 2, 3, 4, 5]);
        File.WriteAllText(Path.Combine(input, "filas.csv"), "a,b\n1,2\n1,2,3\n");
        File.WriteAllBytes(Path.Combine(input, "binario.txt"), [0x41, 0x00, 0xff, 0x42]);
        Files.Pdf(Path.Combine(input, "escaneado-40.pdf"), 40, text: false);
        Files.Text(Path.Combine(input, "nuevo.txt"), 2, "nuevo");
        var mixed = await Publish(state, input, windows: FakePdf());
        steps = Library(state).Published!.Manifest.Completed.ToDictionary(s => s.Document.Path);
        Check("los ilegibles no frenan la publicación", mixed.Outcome == LibrarySyncOutcome.Published && steps["nuevo.txt"].SegmentCount == 1,
            string.Join(", ", steps.Values.Where(s => s.Unreadable is not null).Select(s => s.Document.Path + "=" + s.Unreadable)));
        Check("cada ilegible guarda su motivo", steps["roto.docx"].Unreadable == "DOCX_INVALID_PACKAGE" && steps["filas.csv"].Unreadable == "CSV_INVALID_FORMAT"
            && steps["binario.txt"].Unreadable is "TEXT_NOT_UTF8" or "TEXT_ENCODING" && steps["escaneado-40.pdf"].Unreadable == "PDF_NO_TEXT");
        Check("se responde lo nuevo", (await Search(state, "nuevo ficticio número 1")).Any(h => h.UnitPath == "nuevo.txt"));
        new Workspace(state).VerifyPortablePublishedLibraries(default);
        File.WriteAllText(Path.Combine(input, "filas.csv"), "a,b\n1,2\n3,corregido\n");
        var embedded = new SlowEmbeddings(0);
        await Publish(state, input, embedded, FakePdf());
        steps = Library(state).Published!.Manifest.Completed.ToDictionary(s => s.Document.Path);
        Check("corregir un ilegible lo publica sin releer el resto", steps["filas.csv"] is { Unreadable: null, SegmentCount: 2 } && steps["roto.docx"].Unreadable is not null && embedded.Texts <= 2, $"{embedded.Texts} textos nuevos");

        // ---- the SQLite catalog of block 2 keeps parts and reasons
        var before = Wire.Encode(Library(state));
        foreach (var rollback in new[] { true, false })
        {
            var preview = new Workspace(state).PreviewDocumentLibraryCatalog(Id, rollback);
            new Workspace(state).ApplyDocumentLibraryCatalog(Id, preview.PreviewId!, true, rollback);
            Workspace.ReleaseLibraryIndexes();
            Check((rollback ? "volver al JSON" : "pasar al catálogo SQLite") + " conserva partes e ilegibles", Wire.Encode(Library(state)) == before);
        }
        Files.Text(Path.Combine(input, "otro.txt"), 2, "posterior");
        await Publish(state, input, windows: FakePdf());
        Workspace.ReleaseLibraryIndexes();
        steps = Library(state).Published!.Manifest.Completed.ToDictionary(s => s.Document.Path);
        Check("y publica encima", steps["otro.txt"].SegmentCount == 1 && steps["manuales/grande.txt"].Parts > 1 && steps["roto.docx"].Unreadable is not null
            && (await Search(state, "clave TX038111")).Any(h => h.Segment.Text.Contains("TX038111")));

        // ---- limits
        using (var oversized = new FileStream(Path.Combine(input, "enorme.docx"), FileMode.Create)) oversized.SetLength(65L * 1048576);
        var blocked = false; var reason = "";
        try { await Publish(state, input, windows: FakePdf()); } catch (InvalidOperationException ex) { blocked = true; reason = ex.Message; }
        Check("un archivo sobre el máximo se nombra", blocked && reason.Contains("enorme.docx") && reason.Contains("64 MiB"), reason);
        File.Delete(Path.Combine(input, "enorme.docx"));

        var legacy = Path.Combine(root, "heredada"); Directory.CreateDirectory(legacy);
        Files.Text(Path.Combine(legacy, "a.txt"), 20_000);
        using (var embeddings = new BagOfWordsEmbeddings(32))
        {
            var report = await new Workspace(Path.Combine(root, "estado-heredado")).SyncDocumentLibraryAsync("vieja", legacy, embeddings);
            Check("una biblioteca del formato anterior conserva su límite", report.Outcome == LibrarySyncOutcome.Blocked && report.Library.Blocked!.Contains("1 MiB"), report.Library.Blocked!);
            Files.Text(Path.Combine(legacy, "a.txt"), 1_500);
            report = await new Workspace(Path.Combine(root, "estado-heredado")).SyncDocumentLibraryAsync("vieja", legacy, embeddings);
            Check("y su máximo de fragmentos", report.Outcome == LibrarySyncOutcome.Blocked && report.Library.Blocked!.Contains("ingesta completa"), report.Library.Blocked!);
        }
        Workspace.ReleaseLibraryIndexes();
    }

    /// <summary>Previews reuse the digest of a large file while its size and dates stay the same; publishing reads every byte.</summary>
    internal static async Task Previews(string root)
    {
        var input = Path.Combine(root, "carpeta"); Directory.CreateDirectory(input);
        var state = Path.Combine(root, "estado"); var file = Path.Combine(input, "grande.txt");
        var date = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        void Write(char mark) { File.WriteAllText(file, string.Concat(Enumerable.Range(0, 60_000).Select(i => $"Renglón {mark} del documento {i:00000} con texto.\n"))); File.SetLastWriteTimeUtc(file, date); }
        LibraryRefreshPreview Preview() => new Workspace(state).PreviewLibraryRefresh(Id);
        Write('A'); Register(state, input); await Publish(state, input);
        Check("sin cambios la vista previa no propone nada", Preview().Changes.Count == 0 && InventoryScanner.KnownDigest(new(file)) is not null);
        date = date.AddMinutes(1); Write('B');
        Check("un cambio normal se ve en la vista previa", Preview().Changes.Count == 1);
        await Publish(state, input);
        Write('C'); // another program kept the size and both dates
        var stale = Preview();
        Check("un cambio que conserva tamaño y fechas no se ve en la vista previa", stale.Changes.Count == 0);
        var published = Library(state).Published!.Manifest.Id;
        using (var embeddings = new BagOfWordsEmbeddings(32))
        {
            var refused = await new Workspace(state).SyncDocumentLibraryAsync(Id, input, embeddings, maxDocuments: 100, previewId: stale.Id);
            Check("publicar lee todo y no acepta la vista previa vieja", refused.Outcome == LibrarySyncOutcome.Blocked && Library(state).Published!.Manifest.Id == published, refused.Library.Blocked ?? "");
        }
        Check("y desde entonces la vista previa lo muestra", Preview().Changes.Any(c => c.Path == "grande.txt"));
        await Publish(state, input);
        Check("queda publicado el contenido real", Library(state).Published!.Manifest.Completed.Single(c => c.Document.Path == "grande.txt").Document.Sha256 == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));
        Workspace.ReleaseLibraryIndexes();
    }

    /// <summary>The real Docling worker, with files under and over the limits of a single report.</summary>
    internal static async Task Pdf(string root, string python, string worker)
    {
        var input = Path.Combine(root, "carpeta"); Directory.CreateDirectory(input);
        var state = Path.Combine(root, "estado");
        Files.Pdf(Path.Combine(input, "corto.pdf"), 2);
        Files.Pdf(Path.Combine(input, "medio.pdf"), 40, lines: 30);
        Files.Pdf(Path.Combine(input, "largo.pdf"), 90);
        Files.Pdf(Path.Combine(input, "pesado.pdf"), 300, padding: 20_000);
        Files.Pdf(Path.Combine(input, "escaneado.pdf"), 33, text: false);
        File.WriteAllText(Path.Combine(input, "roto.pdf"), "%PDF-1.4\nno es un PDF");
        Register(state, input);
        DocumentPdfWindowExtractor windows = (path, extractor, from, token) => LocalDoclingWorker.ExtractPdfWindowsAsync(python, worker, path, from, extractor == LocalDoclingWorker.StructuredExtractor, token);
        Func<string, string, CancellationToken, Task<DocumentPdfReport>> single = (path, extractor, token) => LocalDoclingWorker.ExtractPdfAsync(python, worker, path, token, extractor == LocalDoclingWorker.StructuredExtractor);
        var clock = Stopwatch.StartNew();
        using (var stop = new CancellationTokenSource())
        {
            var windowsRead = 0;
            async IAsyncEnumerable<DocumentPdfWindow> Interrupted(string path, string extractor, int from, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
            {
                await foreach (var window in windows(path, extractor, from, token))
                {
                    yield return window;
                    if (path.EndsWith("pesado.pdf", StringComparison.Ordinal) && ++windowsRead == 3) stop.Cancel();
                }
            }
            var cancelled = false;
            try { await Publish(state, input, windows: (p, e, f, t) => Interrupted(p, e, f, t), single: single, cancellation: stop.Token); } catch (OperationCanceledException) { cancelled = true; }
            Check("cancelar a mitad de un PDF grande", cancelled && Library(state).Published is null, $"{clock.ElapsedMilliseconds} ms");
        }
        var starts = new List<int>();
        var report = await Publish(state, input, windows: (p, e, f, t) => { if (p.EndsWith("pesado.pdf", StringComparison.Ordinal)) starts.Add(f); return windows(p, e, f, t); }, single: single);
        var steps = Library(state).Published!.Manifest.Completed.ToDictionary(s => s.Document.Path);
        Check("publicar PDF reales", report.Outcome == LibrarySyncOutcome.Published, string.Join(", ", steps.Values.Select(s => $"{s.Document.Path} {s.Document.Bytes / 1024} KiB:{s.Parts?.ToString() ?? "-"}/{s.SegmentCount}{s.Unreadable}")) + $", {clock.ElapsedMilliseconds} ms");
        Check("la reanudación sigue en la página pendiente", starts is [> 64], string.Join(",", starts));
        Check("los PDF se dividen por páginas", steps["corto.pdf"].Parts is null && steps["medio.pdf"].Parts == 2 && steps["largo.pdf"].Parts == 3 && steps["pesado.pdf"].Parts == 10 && steps["pesado.pdf"].Document.Bytes > 1048576);
        Check("los PDF ilegibles dicen por qué", steps["escaneado.pdf"].Unreadable == "PDF_NO_TEXT" && steps["roto.pdf"].Unreadable == "PDF_UNREADABLE");
        var hit = (await Search(state, "poliza PD00287L05")).First(h => h.Segment.Text.Contains("PD00287L05"));
        var citation = new Workspace(state).ResolveDocumentLibraryCitation(Id, hit.Citation.Id);
        Check("la cita abre la página correcta", hit.Segment.Location.PdfPage == 287 && citation.OriginalPath is not null);
        Workspace.ReleaseLibraryIndexes();
    }
}
