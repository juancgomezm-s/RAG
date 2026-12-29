using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Rag.Core;

// Operación y escala: respaldo de estados grandes, uso de recursos y mantenimiento. Todo es sintético y local.
var mode = args[0]; var root = Path.GetFullPath(args[1]);
if (mode == "volumen-abrir") { await Volume.Open(root); return; }
if (Directory.Exists(root)) throw new InvalidOperationException("Usa una carpeta nueva.");
Directory.CreateDirectory(root);
var clock = Stopwatch.StartNew(); var checks = 0;
void Check(string name, bool pass, string? detail = null)
{
    if (!pass) throw new InvalidOperationException("FAIL " + name + (detail is null ? "" : " · " + detail));
    checks++;
    Console.WriteLine($"PASS {clock.Elapsed.TotalSeconds,6:0.0} s {name}{(detail is null ? "" : " · " + detail)}");
}
static bool Rejects(string package, string code) => LocalWorkspaceBackup.Verify(package) is { Valid: false } result && (code.Length == 0 || result.Issues.Any(i => i.Code == code));
static string State(string root, string name, int files, long bytes, bool random = false)
{
    var state = Path.Combine(root, name); new Workspace(state).Initialize();
    for (var i = 0; i < files; i++)
    {
        var folder = Path.Combine(state, "document-library", "originals", (i % 200).ToString("000"));
        if (i < 200) Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, i + ".txt"), "original " + i);
    }
    Directory.CreateDirectory(Path.Combine(state, "document-library", "index"));
    foreach (var name1 in new[] { "sync.lock", "access.lock" }) File.WriteAllText(Path.Combine(state, "document-library", name1), "");
    using (var large = new FileStream(Path.Combine(state, "document-library", "index", "grande.sqlite"), FileMode.CreateNew))
    {
        // El principio y el final tienen contenido propio; el resto son ceros o, si se pide, datos que no se comprimen.
        var noise = new Random(7); var block = new byte[1 << 20];
        for (long written = 0; random && written < bytes; written += block.Length) { noise.NextBytes(block); large.Write(block); }
        large.SetLength(bytes); large.Position = 0; large.Write("principio"u8); large.Position = bytes - 5; large.Write("final"u8);
    }
    return state;
}

if (mode == "mantenimiento") { await Maintenance.Run(root, Check); Console.WriteLine($"PASS {checks} comprobaciones"); return; }
if (mode == "panel") { await Panel.Run(root, Check); Console.WriteLine($"PASS {checks} comprobaciones"); return; }
if (mode == "inventario") { Scan.Run(root, Check); Console.WriteLine($"PASS {checks} comprobaciones"); return; }
if (mode == "comprobantes") { await Proofs.Run(root, Check); Console.WriteLine($"PASS {checks} comprobaciones"); return; }
if (mode == "volumen") { await Volume.Build(root, int.Parse(args[2])); return; }

if (mode == "grande")
{
    // Más entradas y bytes de los que admite un ZIP clásico: 65.534 archivos y 4 GiB.
    var files = int.Parse(args[2]); var bytes = long.Parse(args[3]) << 20;
    var state = State(root, "estado", files, bytes, args.Contains("aleatorio")); Check("estado-grande-creado", true, $"{files} archivos y {bytes >> 20} MiB");
    var package = Path.Combine(root, "copia.zip"); var created = LocalWorkspaceBackup.Create(state, package, true);
    Check("respaldo-creado-y-verificado", created.FileCount > files && created.TotalBytes > bytes, $"{new FileInfo(package).Length >> 20} MiB");
    using (var zip = ZipFile.OpenRead(package)) Check("lo-abre-un-lector-zip-normal", zip.Entries.Count == created.FileCount + 1 && zip.GetEntry("files/document-library/index/grande.sqlite")!.Length == bytes);
    Check("memoria-del-proceso", true, $"{Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MiB como máximo");
    if (args.Contains("restaurar"))
    {
        var target = Path.Combine(root, "restaurado"); LocalWorkspaceBackup.RestoreForVerification(package, target);
        using var large = File.OpenRead(Path.Combine(target, "document-library", "index", "grande.sqlite")); var tail = new byte[5]; large.Position = bytes - 5; large.ReadExactly(tail);
        Check("restaurado-completo", large.Length == bytes && Encoding.UTF8.GetString(tail) == "final" && Directory.EnumerateFiles(target, "*.txt", SearchOption.AllDirectories).Count() == files);
    }
    Console.WriteLine($"PASS {checks} comprobaciones"); return;
}

if (mode == "biblioteca")
{
    // Una biblioteca real de medida: el respaldo la reproduce con su búsqueda.
    var state = Path.GetFullPath(args[2]); var package = Path.Combine(root, "copia.zip"); var created = LocalWorkspaceBackup.Create(state, package, true);
    Check("respaldo-de-biblioteca", created.TotalBytes > 0, $"{created.TotalBytes >> 20} MiB en {new FileInfo(package).Length >> 20} MiB");
    var target = Path.Combine(root, "restaurado"); LocalWorkspaceBackup.RestoreForVerification(package, target); Check("restaurada", !Directory.Exists(Path.Combine(target, "document-library", "vector-blocks")));
    Console.WriteLine($"PASS {checks} comprobaciones"); return;
}

// ---------------------------------------------------------------- respaldo
{
    var state = State(root, "estado", 5000, 200L << 20); var package = Path.Combine(root, "copia.zip");
    var created = LocalWorkspaceBackup.Create(state, package, true); var verified = LocalWorkspaceBackup.Verify(package);
    Check("respaldo-por-encima-de-los-limites-anteriores", verified.Valid && created.FileCount > 4096 && created.TotalBytes > 128L << 20, $"{created.FileCount} archivos, {created.TotalBytes >> 20} MiB en {new FileInfo(package).Length >> 20} MiB");
    var target = Path.Combine(root, "restaurado"); LocalWorkspaceBackup.RestoreForVerification(package, target);
    Check("restauracion-identica", LocalWorkspaceBackup.Inspect(target).Files.SequenceEqual(LocalWorkspaceBackup.Inspect(state).Files));
    Check("limite-de-contenido-de-la-pantalla", LocalWorkspaceBackup.Verify(package, 100L << 20, default) is { Valid: false } bounded && bounded.Issues.Single().Code == "TotalSizeLimit");

    // Un paquete alterado se rechaza por su contenido, por su directorio y por su final.
    var bytes = File.ReadAllBytes(package); string Altered(string name, Action<byte[]> change) { var copy = (byte[])bytes.Clone(); change(copy); var path = Path.Combine(root, name + ".zip"); File.WriteAllBytes(path, copy); return path; }
    int Find(uint signature, int from) { for (var i = from; ; i++) if (BitConverter.ToUInt32(bytes, i) == signature) return i; }
    var central = (int)BitConverter.ToUInt32(bytes, bytes.Length - 6);
    Check("rechaza-contenido-alterado", Rejects(Altered("contenido", b => b[30 + BitConverter.ToUInt16(b, 26) + BitConverter.ToUInt16(b, 28) + 10] ^= 1), ""));
    Check("rechaza-final-zip64-inventado", Rejects(Altered("final", b => BitConverter.TryWriteBytes(b.AsSpan(b.Length - 6), uint.MaxValue)), "PackageInvalid"));
    Check("rechaza-tamano-zip64-sin-su-campo", Rejects(Altered("campo", b => BitConverter.TryWriteBytes(b.AsSpan(Find(0x02014b50, central) + 24), uint.MaxValue)), "PackageInvalid"));
    Check("rechaza-paquete-cortado", Rejects(Altered("cortado", b => Array.Clear(b, b.Length - 22, 22)), "PackageInvalid"));
}
Console.WriteLine($"PASS {checks} comprobaciones");
