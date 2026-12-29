using System.Diagnostics;
using System.Security.Cryptography;
using Rag.Core;

/// <summary>El inventario lee varios archivos a la vez: debe dar lo mismo que leerlos de uno en uno.</summary>
internal static class Scan
{
    private static readonly string[] Extensions = [".md", ".txt"];
    private static readonly AnalysisProfile Profile = new() { Name = "pruebas" };

    internal static void Run(string root, Action<string, bool, string?> check)
    {
        var random = new Random(11); var clock = new Fixed(); var trees = 0; string? different = null;
        for (var tree = 0; tree < 40 && different is null; tree++, trees++)
        {
            var folder = Path.Combine(root, "arbol-" + tree); Fill(folder, random, 0);
            var snapshot = new InventoryScanner(clock).Scan(folder, "fuente", Profile, Extensions); var expected = Reference(folder);
            if (!snapshot.Entries.SequenceEqual(expected) || snapshot.Issues.Count != 0) different = folder;
            if (snapshot.Id != snapshot.CalculateId() || new InventoryScanner(clock).Scan(folder, "fuente", Profile, Extensions).Id != snapshot.Id) different = folder + " (identidad)";
            // Solo algunos archivos: los mismos registros, y los enlaces de toda la carpeta se siguen viendo.
            var some = expected.Where(e => e is { State: EntryState.Incluida } && random.Next(3) == 0).Select(e => e.Path).ToHashSet(StringComparer.Ordinal);
            var partial = new InventoryScanner(clock).Scan(folder, "fuente", Profile, Extensions, default, false, some);
            if (!partial.Entries.SequenceEqual(expected.Where(e => some.Contains(e.Path) || e.Reason?.StartsWith("Enlace", StringComparison.Ordinal) == true || e.IsDirectory))) different = folder + " (parcial)";
        }
        check("inventario-igual-que-de-uno-en-uno", different is null, different ?? trees + " carpetas");

        var locked = Path.Combine(root, "ocupado"); Directory.CreateDirectory(locked); for (var i = 0; i < 50; i++) File.WriteAllText(Path.Combine(locked, i + ".md"), "texto " + i);
        using (new FileStream(Path.Combine(locked, "7.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var busy = new InventoryScanner(clock).Scan(locked, "fuente", Profile, Extensions);
            check("un-archivo-ocupado-se-dice-y-no-detiene-el-resto", busy.Entries.Count == 50 && busy.Entries.Single(e => e.State == EntryState.Inaccesible) is { Path: "7.md", Reason: "IOException" }, null);
        }
        using var stop = new CancellationTokenSource(); stop.Cancel(); var cancelled = new InventoryScanner(clock).Scan(locked, "fuente", Profile, Extensions, stop.Token);
        check("cancelado-queda-parcial", cancelled.IsPartial && cancelled.Issues.Single().Reason.StartsWith("Inventario cancelado", StringComparison.Ordinal), null);
    }

    private static void Fill(string folder, Random random, int depth)
    {
        Directory.CreateDirectory(folder);
        foreach (var i in Enumerable.Range(0, random.Next(0, 9))) File.WriteAllText(Path.Combine(folder, "a" + i + new[] { ".md", ".TXT", ".png", "" }[random.Next(4)]), new string('x', random.Next(0, 3000)) + i);
        if (depth == 3) return;
        foreach (var i in Enumerable.Range(0, random.Next(0, 4)))
        {
            var child = Path.Combine(folder, new[] { "Zeta", "alfa", "bin", ".rag-state", "Ñandú" }[random.Next(5)] + (random.Next(4) == 0 ? "" : i)); if (Directory.Exists(child)) continue;
            Fill(child, random, depth + 1);
            if (random.Next(6) == 0) { var link = Path.Combine(folder, "enlace" + i); using var made = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, child]) { RedirectStandardOutput = true, UseShellExecute = false })!; made.WaitForExit(); }
        }
    }

    private static List<InventoryEntry> Reference(string root)
    {
        var entries = new List<InventoryEntry>(); var pending = new Stack<string>([root]);
        while (pending.TryPop(out var directory))
            foreach (var child in Directory.GetFileSystemEntries(directory))
            {
                var relative = Path.GetRelativePath(root, child).Replace('\\', '/'); var attributes = File.GetAttributes(child); var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) entries.Add(new(relative, isDirectory, null, null, EntryState.Excluida, "Enlace/reparse point: no seguido", null));
                else if (isDirectory && Path.GetFileName(child) is "bin" or ".rag-state" && isDirectory) entries.Add(new(relative, true, null, null, EntryState.Excluida, "Directorio excluido explícitamente", null));
                else if (isDirectory) pending.Push(child);
                else
                {
                    var file = new FileInfo(child); var included = Path.GetExtension(child).ToLowerInvariant() is ".md" or ".txt";
                    entries.Add(included ? new(relative, false, file.Length, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(child))).ToLowerInvariant(), EntryState.Incluida, null, file.LastWriteTimeUtc)
                        : new(relative, false, file.Length, null, EntryState.Excluida, "Extensión fuera del alcance", file.LastWriteTimeUtc));
                }
            }
        return [.. entries.OrderBy(e => e.Path, StringComparer.Ordinal)];
    }

    private sealed class Fixed : TimeProvider { public override DateTimeOffset GetUtcNow() => new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero); }
}
