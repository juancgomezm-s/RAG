using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Rag.Core;
using static Test;

/// <summary>Resumable uploads: interruptions, repeated requests, invalid files, duplicates, conflicts and limits.</summary>
internal static class Uploads
{
    private const string Id = "cargas", Me = "persona-1";
    private static readonly DateTimeOffset Date = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static byte[] Text(string value) => Encoding.UTF8.GetBytes(value);

    private static void Register(string state, string input, bool indexed = true)
    {
        Directory.CreateDirectory(input);
        var core = new Workspace(state);
        if (indexed) core.RegisterIndexedDocumentLibrary(Id, input); else core.Initialize();
        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Carga sintética");
        core.ApplyDocumentMaintenance(Id, input, register, core.PreviewDocumentMaintenance(Id, input, register).Id);
    }

    private static async Task<LibraryUploadItem> Send(Workspace core, string input, string session, int number, byte[] bytes, int chunk = 4 * 1024 * 1024, long from = 0)
    {
        LibraryUploadItem item;
        do
        {
            var length = (int)Math.Min(chunk, bytes.Length - from);
            item = await core.ReceiveLibraryUploadAsync(Id, input, session, Me, number, from, length, new MemoryStream(bytes, (int)from, length), Sha(bytes.AsSpan((int)from, length).ToArray()));
            from = item.Received;
        } while (item.State == "Waiting");
        return item;
    }

    private static async Task<(string Session, List<LibraryUploadItem> Files)> Upload(string state, string input, params (string Path, byte[] Bytes)[] files)
    {
        var core = new Workspace(state);
        var session = core.CreateLibraryUpload(Id, input, Me).Id;
        var declared = core.DeclareLibraryUploadFiles(Id, input, session, Me, files.Select(f => new LibraryUploadEntry(f.Path, f.Bytes.Length, Date)).ToList(), true).Files;
        var sent = new List<LibraryUploadItem>();
        for (var i = 0; i < files.Length; i++) sent.Add(declared[i].State == "Waiting" ? await Send(core, input, session, declared[i].Number, files[i].Bytes) : declared[i]);
        return (session, sent);
    }

    private static string Folder(string input, string session) => Path.Combine(input, ".rag-state", "uploads", session);
    private static Dictionary<string, LibraryUploadItem> Items(string state, string input, string session) =>
        new Workspace(state).ListLibraryUploadFiles(Id, input, session, Me, null, 0, 1000).Files.ToDictionary(f => f.Path);

    internal static async Task<int> Child(string mode, string state, string input, string session)
    {
        var core = new Workspace(state);
        if (mode == "bytes")
        {
            var row = core.ListLibraryUploadFiles(Id, input, session, Me, ["Waiting"], 0, 1).Files.Single();
            var hits = 0;
            core.UploadCheckpoint = name => { if (name == "AfterBytes" && ++hits == 3) Environment.Exit(77); };
            await Send(core, input, session, row.Number, Big(), 1024 * 1024);
        }
        else
        {
            core.UploadCheckpoint = name => { if (name == mode) Environment.Exit(77); };
            core.CommitLibraryUpload(Id, input, session, Me, "replace");
        }
        return 0;
    }

    private static byte[] Big()
    {
        var text = new StringBuilder();
        for (var i = 0; text.Length < 6_500_000; i++) text.Append($"Línea {i} del documento ficticio reanudable.\n");
        return Text(text.ToString());
    }

    internal static async Task Run(string root)
    {
        var input = Path.Combine(root, "carpeta"); var state = Path.Combine(root, "estado");
        Register(state, input);
        var core = new Workspace(state);
        int Died(string mode, string session) { using var child = Spawn("upload", mode, state, input, session); child.WaitForExit(); return child.ExitCode; }

        // ---- declaration
        var session = core.CreateLibraryUpload(Id, input, Me).Id;
        LibraryUploadEntry Entry(string path, long bytes = 10) => new(path, bytes, Date);
        var refused = core.DeclareLibraryUploadFiles(Id, input, session, Me,
        [
            Entry("Proyecto/a.txt"), Entry("Proyecto/foto.png"), Entry("Proyecto/~$b.docx"), Entry("Proyecto/node_modules/x/readme.md"), Entry(new string('a', 100) + "/" + new string('b', 100) + "/" + new string('c', 60) + ".txt"),
            Entry("Proyecto/CON.txt"), Entry("Proyecto/vacío.txt", 0), Entry("Proyecto/enorme.docx", 65L * 1048576), Entry("Proyecto/plano.pdf"), Entry("../fuera.txt"), Entry("Proyecto/a:b.txt"), Entry("Proyecto\\sub\\c.csv", 192L * 1048576)
        ], allowPdf: false).Files;
        Check("solo se admiten los archivos publicables", string.Join(",", refused.Select(f => f.State == "Waiting" ? 1 : 0)) == "1,0,0,0,0,0,0,0,0,0,0,1", string.Join(" | ", refused.Where(f => f.Reason is not null).Select(f => f.Path[^Math.Min(20, f.Path.Length)..] + ": " + f.Reason)));
        Check("la ruta se guarda con barras normales", refused[^1].Path == "Proyecto/sub/c.csv");
        var again = core.DeclareLibraryUploadFiles(Id, input, session, Me, [Entry("proyecto/A.txt"), Entry("Proyecto/plano.pdf")], allowPdf: true).Files;
        Check("volver a declarar reconoce el mismo archivo y revisa lo rechazado", again[0].Number == refused[0].Number && again[1] is { State: "Waiting" } && again[1].Number == refused[8].Number);
        Rejects("no se aceptan más de mil archivos por petición", () => core.DeclareLibraryUploadFiles(Id, input, session, Me, Enumerable.Range(0, 1001).Select(i => Entry(i + ".txt")).ToList(), true), "entre 1 y 1000");
        core.UploadFreeSpace = _ => 3L * 1073741824;
        Rejects("el disco insuficiente se avisa antes de enviar", () => core.DeclareLibraryUploadFiles(Id, input, session, Me, Enumerable.Range(0, 8).Select(i => Entry($"lote/{i}.csv", 200L * 1048576)).ToList(), true), "No hay espacio");
        Check("y no deja nada anotado", Items(state, input, session).Keys.All(p => !p.StartsWith("lote")));
        core.UploadFreeSpace = _ => long.MaxValue;
        Rejects("una selección mayor que la biblioteca se rechaza", () =>
        {
            for (var block = 0; block < 101; block++) core.DeclareLibraryUploadFiles(Id, input, session, Me, Enumerable.Range(block * 1000, 1000).Select(i => Entry($"muchos/{i}.txt")).ToList(), true);
        }, "admite 100000 documentos");
        core.DiscardLibraryUpload(Id, input, session, Me);
        Check("descartar borra lo temporal", !Directory.Exists(Folder(input, session)) && core.ListLibraryUploads(Id, input, Me).Count == 0);

        // ---- pieces, retries and cancellation
        core = new Workspace(state);
        var big = Big();
        session = core.CreateLibraryUpload(Id, input, Me).Id;
        var number = core.DeclareLibraryUploadFiles(Id, input, session, Me, [new("Informes/grande.txt", big.Length, Date)], true).Files.Single().Number;
        const int Piece = 1024 * 1024;
        async Task<LibraryUploadItem> Put(long offset, int length, byte[]? body = null, string? sha = null, CancellationToken token = default) =>
            await new Workspace(state).ReceiveLibraryUploadAsync(Id, input, session, Me, number, offset, length, new MemoryStream(body ?? big.AsSpan((int)offset, length).ToArray()), sha, token);
        Check("primer fragmento", await Put(0, Piece) is { Received: Piece, State: "Waiting" });
        Check("repetir un fragmento ya recibido no lo duplica", await Put(0, Piece) is { Received: Piece });
        Check("un fragmento adelantado no se escribe", await Put(3 * Piece, Piece) is { Received: Piece });
        async Task Fails(string name, Func<Task> action, string fragment)
        {
            try { await action(); } catch (Exception ex) when (ex is InvalidOperationException or IOException) { Check(name, ex.Message.Contains(fragment), ex.Message); return; }
            Check(name, false);
        }
        await Fails("un fragmento dañado se rechaza", () => Put(Piece, Piece, sha: new string('0', 64)), "dañado");
        await Fails("un fragmento cortado se rechaza", () => Put(Piece, Piece, body: new byte[100]), "incompleto");
        await Fails("no se admite más de lo declarado", () => Put(Piece, 8 * Piece, body: new byte[8 * Piece]), "tamaño declarado");
        Check("tras los fallos se sigue en el mismo byte", Items(state, input, session)["Informes/grande.txt"].Received == Piece);
        using (var stop = new CancellationTokenSource())
        {
            var cancelled = false;
            try { await new Workspace(state).ReceiveLibraryUploadAsync(Id, input, session, Me, number, Piece, Piece, new Cutting(big, Piece, 300_000, stop), null, stop.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check("cerrar la página a mitad de un fragmento no pierde lo confirmado", cancelled && Items(state, input, session)["Informes/grande.txt"].Received == Piece);
        }
        Check("el proceso muere con bytes sin confirmar", Died("bytes", session) == 77 && new FileInfo(Path.Combine(Folder(input, session), number + ".part")).Length == 4 * Piece
            && Items(state, input, session)["Informes/grande.txt"].Received == 3 * Piece);
        core = new Workspace(state);
        Check("tras reiniciar la carga aparece sin terminar", core.ListLibraryUploads(Id, input, Me) is [{ State: "Open", Received: 3 * Piece }]);
        var resumed = core.DeclareLibraryUploadFiles(Id, input, session, Me, [new("Informes/grande.txt", big.Length, Date)], true).Files.Single();
        Check("al elegir otra vez el archivo continúa donde iba", resumed.Received == 3 * Piece && (await Send(core, input, session, number, big, from: resumed.Received)).State == "Ready");
        var done = core.CommitLibraryUpload(Id, input, session, Me);
        var stored = Path.Combine(input, "Informes", "grande.txt");
        Check("el archivo final es idéntico y conserva ruta y fecha", done.State == "Done" && Sha(File.ReadAllBytes(stored)) == Sha(big) && File.GetLastWriteTimeUtc(stored) == Date.UtcDateTime);
        Check("repetir «terminar» no falla ni cambia nada", core.CommitLibraryUpload(Id, input, session, Me).State == "Done" && core.ListLibraryUploads(Id, input, Me).Count == 0);

        session = core.CreateLibraryUpload(Id, input, Me).Id;
        number = core.DeclareLibraryUploadFiles(Id, input, session, Me, [new("cambia.txt", 2 * Piece, Date)], true).Files.Single().Number;
        await core.ReceiveLibraryUploadAsync(Id, input, session, Me, number, 0, Piece, new MemoryStream(big, 0, Piece));
        var changed = core.DeclareLibraryUploadFiles(Id, input, session, Me, [new("cambia.txt", 2 * Piece, Date.AddSeconds(1))], true).Files.Single();
        Check("un archivo modificado empieza de nuevo", changed is { Received: 0, State: "Waiting" } && !File.Exists(Path.Combine(Folder(input, session), number + ".part")));
        core.DiscardLibraryUpload(Id, input, session, Me);

        // ---- parallel requests
        {
            session = core.CreateLibraryUpload(Id, input, Me).Id;
            var bodies = Enumerable.Range(0, 24).Select(i => Text(string.Concat(Enumerable.Repeat($"Documento paralelo {i}. ", 9000)))).ToArray();
            var rows = core.DeclareLibraryUploadFiles(Id, input, session, Me, bodies.Select((b, i) => new LibraryUploadEntry($"paralelo/{i}.txt", b.Length, Date)).ToList(), true).Files;
            await Parallel.ForEachAsync(rows, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (row, _) =>
                await Send(new Workspace(state), input, session, row.Number, bodies[row.Number - 1], 60_000));
            Check("ocho envíos a la vez", Items(state, input, session).Values.All(f => f.State == "Ready"));
            number = core.DeclareLibraryUploadFiles(Id, input, session, Me, [new("paralelo/uno.txt", big.Length, Date)], true).Files.Single().Number;
            var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
            {
                try { return (await new Workspace(state).ReceiveLibraryUploadAsync(Id, input, session, Me, number, 0, Piece, new MemoryStream(big, 0, Piece))).Received; }
                catch (LibraryUploadBusyException) { return -1; }
            }));
            Check("dos pestañas con el mismo archivo no lo corrompen", outcomes.All(r => r == Piece || r == -1) && outcomes.Contains(Piece) && (await Send(core, input, session, number, big, from: Piece)).State == "Ready");
            core.CommitLibraryUpload(Id, input, session, Me);
            Check("todos llegan íntegros", bodies.Select((b, i) => Sha(File.ReadAllBytes(Path.Combine(input, "paralelo", i + ".txt"))) == Sha(b)).All(x => x) && Sha(File.ReadAllBytes(Path.Combine(input, "Informes", "grande.txt"))) == Sha(big)
                && !File.Exists(Path.Combine(input, "paralelo", "uno.txt")));
        }

        // ---- formats
        {
            var csv = Path.Combine(root, "x.csv"); Files.Csv(csv, 6_000);
            var docx = Path.Combine(root, "x.docx"); Files.Docx(docx, 300);
            var xlsx = Path.Combine(root, "x.xlsx"); Files.Xlsx(xlsx, 1, 6_000);
            var pdf = Path.Combine(root, "x.pdf"); Files.Pdf(pdf, 70);
            var formula = Path.Combine(root, "f.xlsx"); Files.Zip(formula, Files.XlsxParts(1, (w, _) => w.Write("<row r='1'>" + Files.Cell("A1", "a") + "</row><row r='2'><c r='A2'><f>1+1</f><v>2</v></c></row>")));
            var (formats, sent) = await Upload(state, input, ("f/x.csv", File.ReadAllBytes(csv)), ("f/x.docx", File.ReadAllBytes(docx)), ("f/x.xlsx", File.ReadAllBytes(xlsx)), ("f/x.pdf", File.ReadAllBytes(pdf)), ("f/x.md", Text("# Título ñ")),
                ("f/roto.docx", [80, 75, 3, 4, 9]), ("f/formula.xlsx", File.ReadAllBytes(formula)), ("f/filas.csv", Text("a,b\n1\n")), ("f/no.pdf", Text("hola mundo")), ("f/latin.txt", [0x61, 0xf1, 0x62]));
            Check("cada formato válido queda listo", sent.Take(5).All(f => f.State == "Ready"), string.Join(",", sent.Select(f => f.State)));
            Check("cada inválido se rechaza con su motivo", sent.Skip(5).All(f => f is { State: "Rejected", Reason.Length: > 10 }), string.Join(" | ", sent.Skip(5).Select(f => f.Path + ": " + f.Reason)));
            Check("lo rechazado no ocupa disco", Directory.GetFiles(Folder(input, formats), "*.part").Length == 5);
            var finished = core.CommitLibraryUpload(Id, input, formats, Me);
            Check("los inválidos no frenan a los demás", finished is { State: "Done" } && finished.States["Stored"] == 5 && finished.States["Rejected"] == 5 && !File.Exists(Path.Combine(input, "f", "no.pdf")));
        }

        // ---- duplicates and conflicts
        {
            Directory.CreateDirectory(Path.Combine(input, "inbox-anterior"));
            File.WriteAllBytes(Path.Combine(input, "inbox-anterior", "politica.txt"), Text("Política ficticia, versión uno."));
            File.WriteAllBytes(Path.Combine(input, "contrato.txt"), Text("Contrato ficticio original."));
            var (upload, _) = await Upload(state, input, ("INFORMES/Grande.txt", big), ("copia/otra.txt", big), ("copia/a.txt", Text("mismo texto")), ("copia/b.txt", Text("mismo texto")),
                ("contrato.txt", Text("Contrato ficticio nuevo.")), ("politica.txt", Text("Política ficticia, versión dos.")), ("informes/nuevo.txt", Text("Nuevo en carpeta existente.")));
            var partial = core.CommitLibraryUpload(Id, input, upload, Me);
            var rows = Items(state, input, upload);
            Check("el mismo contenido no se guarda dos veces", rows["INFORMES/Grande.txt"] is { State: "Duplicate", Target: "Informes/grande.txt" } && rows["copia/otra.txt"] is { State: "Duplicate", Target: "Informes/grande.txt" }
                && rows["copia/a.txt"].State == "Stored" && rows["copia/b.txt"] is { State: "Duplicate", Target: "copia/a.txt" }, string.Join(" | ", rows.Values.Select(r => $"{r.Path}: {r.State} {r.Reason}")));
            Check("otra versión del mismo archivo espera decisión", partial.State == "Open" && rows["contrato.txt"] is { State: "Conflict", Target: "contrato.txt" } && rows["politica.txt"] is { State: "Conflict", Target: "inbox-anterior/politica.txt" }
                && File.ReadAllText(Path.Combine(input, "contrato.txt")) == "Contrato ficticio original.");
            Check("una carpeta existente conserva sus mayúsculas", rows["informes/nuevo.txt"].Target == "Informes/nuevo.txt");
            Check("el proceso muere a mitad de una sustitución", Died("AfterRetire", upload) == 77 && !File.Exists(Path.Combine(input, "contrato.txt")));
            partial = new Workspace(state).CommitLibraryUpload(Id, input, upload, Me);
            Check("al repetir, la sustitución termina", File.ReadAllText(Path.Combine(input, "contrato.txt")) == "Contrato ficticio nuevo." && partial.States["Conflict"] == 1);
            Check("la versión anterior se conserva aparte", File.ReadAllText(Path.Combine(input, ".rag-state", "replaced", upload, "contrato.txt")) == "Contrato ficticio original.");
            partial = core.CommitLibraryUpload(Id, input, upload, Me, "replace");
            Check("sustituir una carga antigua deja un solo documento", partial.State == "Done" && File.ReadAllText(Path.Combine(input, "inbox-anterior", "politica.txt")).EndsWith("dos.") && !File.Exists(Path.Combine(input, "politica.txt")));
            (upload, _) = await Upload(state, input, ("contrato.txt", Text("Contrato ficticio tercero.")), ("Informes/nuevo.txt", Text("Otra versión.")));
            core.CommitLibraryUpload(Id, input, upload, Me);
            rows = Items(state, input, upload);
            core.CommitLibraryUpload(Id, input, upload, Me, "keep", [rows["contrato.txt"].Number]);
            var both = core.CommitLibraryUpload(Id, input, upload, Me, "both");
            rows = Items(state, input, upload);
            Check("se puede conservar la actual o guardar ambas", both.State == "Done" && rows["contrato.txt"].State == "Kept" && File.ReadAllText(Path.Combine(input, "contrato.txt")) == "Contrato ficticio nuevo."
                && rows["Informes/nuevo.txt"].Target == "Informes/nuevo (2).txt" && File.ReadAllText(Path.Combine(input, "Informes", "nuevo (2).txt")) == "Otra versión.");
            (upload, _) = await Upload(state, input, ("tarde/uno.txt", Text("Uno, antes de la caída.")), ("tarde/dos.txt", Text("Dos, después de la caída.")));
            Check("el proceso muere tras mover un archivo", Died("AfterMove", upload) == 77 && File.Exists(Path.Combine(input, "tarde", "uno.txt")));
            var recovered = new Workspace(state).CommitLibraryUpload(Id, input, upload, Me);
            Check("al repetir no se pierde ni se duplica nada", recovered is { State: "Done" } && recovered.States["Stored"] == 2 && Directory.GetFiles(Path.Combine(input, "tarde")).Length == 2);
        }

        // ---- people, publication in progress and history
        {
            var (mine, _) = await Upload(state, input, ("propio.txt", Text("Documento propio.")));
            Check("cada persona ve solo sus cargas", core.ListLibraryUploads(Id, input, "persona-2").Count == 0 && core.ListLibraryUploads(Id, input, null).Count == 1);
            var hidden = false; try { core.ReadLibraryUpload(Id, input, mine, "persona-2"); } catch (KeyNotFoundException) { hidden = true; }
            Check("y no puede abrir la de otra", hidden);
            using (core.HoldDocumentLibraryPublish(Id))
                Rejects("no se cambia la carpeta durante una publicación", () => new Workspace(state).CommitLibraryUpload(Id, input, mine, Me), "publicando");
            Check("lo recibido se conserva mientras tanto", Items(state, input, mine)["propio.txt"].State == "Ready");
            core.CommitLibraryUpload(Id, input, mine, Me);
            var later = new Workspace(state, new Later(TimeSpan.FromDays(8)));
            var next = later.CreateLibraryUpload(Id, input, Me).Id;
            Check("el historial de cargas terminadas caduca", Directory.GetDirectories(Path.Combine(input, ".rag-state", "uploads")).Select(Path.GetFileName).SequenceEqual([next]));
            core.DiscardLibraryUpload(Id, input, next, Me);
        }

        // ---- memory and throughput
        {
            session = core.CreateLibraryUpload(Id, input, Me).Id;
            var size = 120 * 1048576; var line = Text(string.Concat(Enumerable.Repeat("Texto ficticio de volumen para medir la memoria.\n", 1000)));
            number = core.DeclareLibraryUploadFiles(Id, input, session, Me, [new("volumen.txt", size, Date)], true).Files.Single().Number;
            var before = GC.GetTotalAllocatedBytes(true); var clock = Stopwatch.StartNew(); LibraryUploadItem item = null!;
            for (long offset = 0; offset < size; offset = item.Received)
                item = await core.ReceiveLibraryUploadAsync(Id, input, session, Me, number, offset, Math.Min(4 * 1048576, size - offset), new Repeating(line, offset));
            using var process = Process.GetCurrentProcess();
            Check("recibir 120 MiB no los carga en memoria", item.State == "Ready" && process.PeakWorkingSet64 < 400L * 1048576, $"pico del proceso {process.PeakWorkingSet64 / 1048576} MiB, {clock.ElapsedMilliseconds} ms");
            core.DiscardLibraryUpload(Id, input, session, Me);

            session = core.CreateLibraryUpload(Id, input, Me).Id; clock.Restart();
            var many = Enumerable.Range(0, 2000).Select(i => Text($"Documento corto número {i}, con texto ficticio único.")).ToArray();
            var rows = many.Select((b, i) => new LibraryUploadEntry($"cortos/{i % 40}/{i}.txt", b.Length, Date)).Chunk(1000).SelectMany(c => core.DeclareLibraryUploadFiles(Id, input, session, Me, c, true).Files).ToList();
            var declared = clock.ElapsedMilliseconds;
            await Parallel.ForEachAsync(rows, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (row, _) => await Send(core, input, session, row.Number, many[row.Number - 1]));
            var received = clock.ElapsedMilliseconds;
            var finished = core.CommitLibraryUpload(Id, input, session, Me);
            Check("dos mil archivos cortos", finished.States["Stored"] == 2000, $"declarar {declared} ms, recibir {received - declared} ms, guardar {clock.ElapsedMilliseconds - received} ms");
        }

        // ---- the uploaded folder is published and answers
        {
            Files.Pdf(Path.Combine(root, "p.pdf"), 1);
            File.Delete(Path.Combine(input, "f", "x.pdf")); // the PDF worker has its own test
            var maintenance = core.DocumentMaintenance(Id, input).Maintenance!;
            foreach (var chunk in core.PreviewDocumentSource(Id, input).Select(d => d.Path).Chunk(1000))
                core.AddDocumentMaintenanceBatch(Id, input, core.DocumentMaintenance(Id, input).Maintenance!.Revision, Guid.NewGuid(), chunk);
            using var embeddings = new BagOfWordsEmbeddings(32);
            var report = await core.SyncDocumentLibraryAsync(Id, input, embeddings, maxDocuments: 50_000, previewId: core.PreviewLibraryRefresh(Id).Id);
            Check("lo cargado se publica", report.Outcome == LibrarySyncOutcome.Published, $"{report.Library.PublishedDocuments} documentos");
            Workspace.ReleaseLibraryIndexes();
        }

        // ---- a library in the previous storage keeps its limits
        {
            var oldInput = Path.Combine(root, "anterior"); var oldState = Path.Combine(root, "estado-anterior");
            Register(oldState, oldInput, indexed: false);
            var old = new Workspace(oldState);
            session = old.CreateLibraryUpload(Id, oldInput, Me).Id;
            var limit = old.DeclareLibraryUploadFiles(Id, oldInput, session, Me, [Entry("a.txt", 1048577), Entry("b.txt", 1048576)], true).Files;
            Check("una biblioteca del formato anterior admite 1 MiB por archivo", limit[0] is { State: "Rejected" } && limit[0].Reason!.Contains("1 MiB") && limit[1].State == "Waiting");
            Rejects("y ocho documentos", () => old.DeclareLibraryUploadFiles(Id, oldInput, session, Me, Enumerable.Range(0, 8).Select(i => Entry(i + ".txt")).ToList(), true), "admite 8 documentos");
        }
    }

    private sealed class Later(TimeSpan ahead) : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + ahead; }

    /// <summary>Gives some bytes and then the person closes the page.</summary>
    private sealed class Cutting(byte[] bytes, int offset, int give, CancellationTokenSource stop) : MemoryStream(bytes, offset, give)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == Length) { stop.Cancel(); cancellationToken.ThrowIfCancellationRequested(); }
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class Repeating(byte[] line, long position) : Stream
    {
        private long _position = position;
        public override int Read(Span<byte> buffer)
        {
            for (var done = 0; done < buffer.Length;)
            {
                var from = (int)(_position % line.Length); var take = Math.Min(buffer.Length - done, line.Length - from);
                line.AsSpan(from, take).CopyTo(buffer[done..]); done += take; _position += take;
            }
            return buffer.Length;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(Read(buffer.Span));
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
