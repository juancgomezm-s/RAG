using System.Diagnostics;
using Rag.Core;

/// <summary>
/// Cost of the manifest alone, with the same synthetic library in either storage. It uses nothing newer than the previous
/// version, so the same file also compiles against it for the "before" figures.
/// </summary>
internal static class Measure
{
    public static async Task Seed(string root, int documents)
    {
        if (Directory.Exists(root)) throw new ArgumentException("Use una salida nueva.");
        var input = Path.Combine(root, "input"); Directory.CreateDirectory(input);
        for (var i = 0; i < documents; i++) File.WriteAllText(Path.Combine(input, $"doc-{i:00000}.txt"), $"FICTICIO documento {i} inventario clave{i}.");
        var state = Path.Combine(root, "state"); var core = new Workspace(state);
        core.RegisterIndexedDocumentLibrary("medida", input);
        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Medida sintética");
        core.ApplyDocumentMaintenance("medida", input, register, core.PreviewDocumentMaintenance("medida", input, register).Id);
        var paths = Enumerable.Range(0, documents).Select(i => $"doc-{i:00000}.txt").ToList();
        for (var i = 0; i < documents; i += 1000) core.AddDocumentMaintenanceBatch("medida", input, core.DocumentMaintenance("medida", input).Maintenance!.Revision, Guid.NewGuid(), paths.Skip(i).Take(1000).ToList());
        using var embeddings = new BagOfWordsEmbeddings(32);
        var published = await core.SyncDocumentLibraryAsync("medida", input, embeddings, maxDocuments: 50_000, previewId: core.PreviewLibraryRefresh("medida").Id);
        if (published.Outcome != LibrarySyncOutcome.Published) throw new Exception("La biblioteca de medida no se publicó: " + published.Library.Blocked);
        for (var i = 0; i < 20; i++) core.SetDocumentLibraryAccess("medida", paths[i], true);
        Console.WriteLine($"Sembrados {documents}; pico {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
    }

    /// <summary>Measures an already seeded copy: its workspace decides which storage is measured.</summary>
    public static void Probe(string root)
    {
        var input = Path.Combine(root, "input"); var state = Path.Combine(root, "state"); var core = new Workspace(state);
        using var embeddings = new BagOfWordsEmbeddings(32);
        var documents = Directory.GetFiles(input).Length; var paths = Enumerable.Range(0, documents).Select(i => $"doc-{i:00000}.txt").ToList();

        (double Ms, double Mib, double WrittenKib) Average(int times, Action<int> action)
        {
            action(-1);
            var bytes = GC.GetTotalAllocatedBytes(true); var written = Written(); var watch = Stopwatch.StartNew();
            for (var i = 0; i < times; i++) action(i);
            return (Math.Round(watch.Elapsed.TotalMilliseconds / times, 2), Math.Round((GC.GetTotalAllocatedBytes(true) - bytes) / 1048576.0 / times, 3),
                Math.Round((Written() - written) / 1024.0 / times, 1));
        }
        object Shape((double Ms, double Mib, double WrittenKib) x) => new { milliseconds = x.Ms, allocatedMiB = x.Mib, writtenKiB = x.WrittenKib };
        var spec = new DocumentHybridContextSpec(new DocumentHybridSearchSpec("clave7", DocumentHybridMode.Lexical, Match: "any", LexicalWindow: 20, VectorWindow: 20, TopK: 8), MaxSegments: 24);
        var read = Average(10, _ => new Workspace(state).GetDocumentLibraryStatus("medida"));
        var access = Average(10, i => core.SetDocumentLibraryAccess("medida", paths[Math.Max(0, i)], i % 2 != 0));
        var search = Average(5, _ => core.SearchDocumentLibraryAsync("medida", spec, embeddings).GetAwaiter().GetResult());
        File.WriteAllText(Path.Combine(input, paths[0]), "FICTICIO edición de un solo documento.");
        var one = Average(1, i => { File.WriteAllText(Path.Combine(input, paths[1]), $"FICTICIO edición {i}."); core.SyncDocumentLibraryAsync("medida", input, embeddings, maxDocuments: 50_000, previewId: core.PreviewLibraryRefresh("medida").Id).GetAwaiter().GetResult(); });
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var catalog = Path.Combine(state, "workspace-catalog.sqlite");
        var report = Wire.Encode(new
        {
            documents,
            read = Shape(read), changeAccess = Shape(access), lexicalSearch = Shape(search), publishOneEdit = Shape(one),
            workspaceJsonKiB = new FileInfo(Path.Combine(state, "workspace.json")).Length / 1024,
            catalogKiB = File.Exists(catalog) ? new FileInfo(catalog).Length / 1024 : 0,
            liveHeapMiB = GC.GetTotalMemory(false) / 1048576, peakWorkingSetMiB = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576
        });
        File.WriteAllText(Path.Combine(root, "measure.json"), report);
        Console.WriteLine(report);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
    private struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    private static long Written() => OperatingSystem.IsWindows() && GetProcessIoCounters(Process.GetCurrentProcess().Handle, out var c) ? (long)c.WriteBytes : 0;
}
