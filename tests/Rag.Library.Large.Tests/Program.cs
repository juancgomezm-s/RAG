using System.Diagnostics;
using System.Text;
using Rag.Core;

Console.OutputEncoding = new UTF8Encoding(false);
if (args[0] == "golden") { Golden.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2])); return 0; }
if (args[0] == "read") return Memory.Read(args[1]);
if (args[0] == "upload") return await Uploads.Child(args[1], args[2], args[3], args[4]);
if (args[0] == "publish") return await Documents.Child(args[1], args[2], args[3]);

var root = Path.GetFullPath(args[1]);
if (Directory.Exists(root)) throw new ArgumentException("Use una salida nueva.");
Directory.CreateDirectory(root);
if (args[0] == "documents") { await Documents.Run(root); await Documents.Previews(Path.Combine(root, "vistas")); }
else if (args[0] == "uploads") await Uploads.Run(root);
else if (args[0] == "memory") Memory.Run(root, args.Length > 2 ? int.Parse(args[2]) : 128);
else if (args[0] == "pdf") await Documents.Pdf(root, args[2], args[3]);
else throw new ArgumentException("documents, uploads, memory, pdf o golden");
Console.WriteLine($"PASS {Test.Passed} comprobaciones");
return 0;

internal static class Test
{
    internal static int Passed;
    internal static void Check(string name, bool pass, string detail = "")
    {
        Console.WriteLine((pass ? "PASS " : "FAIL ") + name + (detail.Length > 0 ? " · " + detail : ""));
        if (!pass) throw new Exception(name);
        Passed++;
    }

    internal static void Rejects(string name, Action action, string fragment)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or ArgumentException)
        { Check(name, ex.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase), ex.Message); return; }
        Check(name, false, "no se rechazó");
    }

    internal static Process Spawn(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in new[] { typeof(Test).Assembly.Location }.Concat(arguments)) start.ArgumentList.Add(a);
        return Process.Start(start)!;
    }
}

/// <summary>Reading a large file must not need memory in proportion to its size.</summary>
internal static class Memory
{
    internal static int Read(string file)
    {
        var name = Path.GetFileName(file);
        var clock = Stopwatch.StartNew();
        var totals = DocumentLargeExtraction.Inspect(file, name, default);
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"{totals.Parts} {totals.Fragments} {process.PeakWorkingSet64 / 1048576} {clock.ElapsedMilliseconds}");
        return 0;
    }

    internal static void Run(string root, int megabytes)
    {
        (int Parts, int Fragments, int Peak, int Time) Measure(string file)
        {
            using var child = Test.Spawn("read", file);
            var values = child.StandardOutput.ReadToEnd().Trim().Split(' ');
            child.WaitForExit();
            Test.Check("lectura completa de " + Path.GetFileName(file), child.ExitCode == 0 && values.Length == 4);
            return (int.Parse(values[0]), int.Parse(values[1]), int.Parse(values[2]), int.Parse(values[3]));
        }
        var small = Path.Combine(root, "pequeño.txt");
        Files.Text(small, 2000);
        var floor = Measure(small).Peak;
        // The number of fragments is capped, so the size grows with long rows, long lines and compressed XML.
        var text = Path.Combine(root, "grande.txt"); Files.Text(text, megabytes * 1048576 / 80);
        var csv = Path.Combine(root, "grande.csv");
        using (var w = new StreamWriter(csv, false, new UTF8Encoding(false)))
        {
            w.Write("folio,nota\n");
            for (var i = 0; i < Math.Min(95_000, megabytes * 1048576 / 1400); i++) w.Write($"F{i},{new string((char)('a' + i % 26), 1380)}\n");
        }
        var docx = Path.Combine(root, "grande.docx"); Files.Docx(docx, 60_000, 700);
        var xlsx = Path.Combine(root, "grande.xlsx"); Files.Xlsx(xlsx, 4, 20_000);
        var shared = Path.Combine(root, "compartido.xlsx"); Files.Xlsx(shared, 1, 80_000, shared: true);
        foreach (var file in new[] { text, csv, docx, xlsx, shared })
        {
            var m = Measure(file);
            var size = new FileInfo(file).Length / 1048576;
            // A package is held compressed in memory; text and CSV only need their window.
            var allowed = floor + 160 + (Path.GetExtension(file) is ".docx" ? 2 * (int)size : 0);
            Test.Check("memoria acotada en " + Path.GetFileName(file), m.Peak <= allowed,
                $"{size} MiB, {m.Parts} partes, {m.Fragments} fragmentos, pico {m.Peak} MiB (base {floor}, tope {allowed}), {m.Time} ms");
        }
    }
}
