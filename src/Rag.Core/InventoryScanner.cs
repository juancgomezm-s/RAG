using System.Security.Cryptography;

namespace Rag.Core;

public sealed class InventoryScanner(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public static readonly string[] DefaultExtensions = [".p", ".w", ".i", ".cls", ".df"];
    internal static readonly IReadOnlySet<string> ExcludedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", "bin", "obj", "artifacts", ".rag-state" };

    /// <summary>
    /// Digests of files over 1 MiB that this process has read, for previews of a folder with gigabytes. A digest is used
    /// again only while size and dates stay the same, and a file written just before it was read is always read again.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LargeDigest> LargeDigests = new(StringComparer.OrdinalIgnoreCase);
    private sealed record LargeDigest(long Bytes, DateTime WriteUtc, DateTime CreationUtc, string Sha256);
    private const long LargeFileBytes = 1024 * 1024;

    internal static string? KnownDigest(FileInfo file) => file.Length > LargeFileBytes && LargeDigests.TryGetValue(file.FullName, out var known)
        && known.Bytes == file.Length && known.WriteUtc == file.LastWriteTimeUtc && known.CreationUtc == file.CreationTimeUtc ? known.Sha256 : null;

    internal static void ForgetDigest(string path) => LargeDigests.TryRemove(path, out _);

    internal static void RememberDigest(FileInfo file, string sha256)
    {
        if (file.Length <= LargeFileBytes || file.LastWriteTimeUtc > DateTime.UtcNow.AddSeconds(-2)) return;
        if (LargeDigests.Count > 100_000) LargeDigests.Clear();
        LargeDigests[file.FullName] = new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc, sha256);
    }

    public Snapshot Scan(string root, string sourceId, AnalysisProfile profile,
        IEnumerable<string>? extensions = null, CancellationToken cancellation = default, bool reuseLargeDigests = false) =>
        Scan(root, sourceId, profile, extensions, cancellation, reuseLargeDigests, only: null);

    /// <param name="only">Relative paths to read. The other files are walked, so links are still seen, but neither read nor listed.</param>
    internal Snapshot Scan(string root, string sourceId, AnalysisProfile profile, IEnumerable<string>? extensions,
        CancellationToken cancellation, bool reuseLargeDigests, IReadOnlySet<string>? only)
    {
        root = Paths.Full(root);
        Paths.NoLinks(root);
        Wire.Text(sourceId, "identificador de fuente");
        Wire.Text(profile.Name, "nombre de perfil");
        AblIncludePathPolicy.Validate(profile.IncludePathComparison);
        Wire.Require(profile.ProPath is null || profile.ProPath.All(x => !string.IsNullOrWhiteSpace(x)), "PROPATH contiene un elemento vacío.");
        Wire.Require(profile.Defines is null || profile.Defines.All(x => !string.IsNullOrWhiteSpace(x.Key) && x.Value is not null),
            "Los defines requieren nombre y valor explícitos.");
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("La fuente no está disponible; no se sustituye la revisión anterior.");
        var selected = (extensions ?? DefaultExtensions).Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Wire.Require(selected.Count > 0 && selected.All(x => x.StartsWith('.') && x.Length > 1 && !x.Contains('/') && !x.Contains('\\')),
            "Las extensiones deben tener formato .p, .i, etc.");
        var entries = new List<InventoryEntry>();
        var issues = new List<InventoryIssue>();
        var folders = new List<string> { root };
        InventoryEntry?[] found = [];
        try
        {
            while (folders.Count > 0)
            {
                var children = new List<string>();
                foreach (var directory in folders)
                {
                    cancellation.ThrowIfCancellationRequested();
                    try { children.AddRange(Directory.GetFileSystemEntries(directory)); }
                    catch (Exception ex) when (Recoverable(ex))
                    { issues.Add(new(directory == root ? "." : Paths.Relative(root, directory), ex.GetType().Name)); }
                }
                found = new InventoryEntry?[children.Count];
                var inner = new bool[children.Count];
                var (level, results) = (children, found);
                FileReaders.InParallel(children.Count, cancellation, i => results[i] = Inspect(root, level[i], selected, reuseLargeDigests, only, out inner[i], cancellation));
                entries.AddRange(found.OfType<InventoryEntry>());
                found = [];
                folders = children.Where((_, i) => inner[i]).ToList();
            }
        }
        catch (OperationCanceledException)
        {
            entries.AddRange(found.OfType<InventoryEntry>());
            issues.Add(new(".", "Inventario cancelado: enumeración y lectura parciales"));
        }
        var snapshot = new Snapshot
        {
            SourceId = sourceId, Root = root, Profile = profile, Extensions = selected,
            CapturedUtc = _clock.GetUtcNow(), Entries = entries.OrderBy(x => x.Path, StringComparer.Ordinal).ToList(),
            Issues = issues.OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Reason, StringComparer.Ordinal).ToList()
        };
        return snapshot with { Id = snapshot.CalculateId() };
    }

    /// <summary>One child of a folder: its entry, or null when it is a folder to walk or a file that was not asked for.</summary>
    private static InventoryEntry? Inspect(string root, string child, List<string> selected, bool reuseLargeDigests, IReadOnlySet<string>? only,
        out bool folder, CancellationToken cancellation)
    {
        folder = false;
        var relative = Paths.Relative(root, child);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(child); }
        catch (Exception ex) when (Recoverable(ex)) { return new(relative, false, null, null, EntryState.Inaccesible, ex.GetType().Name, null); }
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            return new(relative, isDirectory, null, null, EntryState.Excluida, "Enlace/reparse point: no seguido", null);
        if (isDirectory)
        {
            if (ExcludedDirectories.Contains(Path.GetFileName(child)))
                return new(relative, true, null, null, EntryState.Excluida, "Directorio excluido explícitamente", null);
            folder = true;
            return null;
        }
        if (only is not null && !only.Contains(relative)) return null;
        try
        {
            var before = new FileInfo(child);
            var bytes = before.Length;
            var write = before.LastWriteTimeUtc;
            if (!selected.Contains(Path.GetExtension(child).ToLowerInvariant(), StringComparer.Ordinal))
                return new(relative, false, bytes, null, EntryState.Excluida, "Extensión fuera del alcance", write);
            if (reuseLargeDigests && KnownDigest(before) is { } known) return new(relative, false, bytes, known, EntryState.Incluida, null, write);
            var (readBytes, digest) = Digest(child, cancellation);
            var after = new FileInfo(child);
            var stable = after.Exists && after.Length == bytes && after.LastWriteTimeUtc == write && readBytes == bytes;
            if (stable) RememberDigest(after, digest);
            return new(relative, false, bytes, stable ? digest : null, stable ? EntryState.Incluida : EntryState.Inestable,
                stable ? null : "Cambió durante la lectura; hash no aceptado", write);
        }
        catch (Exception ex) when (Recoverable(ex)) { return new(relative, false, null, null, EntryState.Inaccesible, ex.GetType().Name, null); }
    }

    private static (long Bytes, string Sha256) Digest(string path, CancellationToken cancellation)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long total = 0;
            int count;
            while ((count = stream.Read(buffer)) != 0)
            { cancellation.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, count); total += count; }
            return (total, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException;

    public static SnapshotDiff Diff(Snapshot? previous, Snapshot current)
    {
        if (previous is not null) Wire.Require(previous.SourceId == current.SourceId, "La comparación requiere la misma fuente.");
        var old = previous?.Entries.ToDictionary(x => x.Path, StringComparer.Ordinal) ?? new();
        var latest = current.Entries.ToDictionary(x => x.Path, StringComparer.Ordinal);
        var changes = new List<UnitChange>();
        foreach (var path in old.Keys.Union(latest.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!old.TryGetValue(path, out var before)) changes.Add(new(path, "Añadida"));
            else if (!latest.TryGetValue(path, out var after))
                changes.Add(new(path, current.IsPartial ? "AusenciaNoConfirmada" : "RetiradaDelInventario"));
            else if (before.State != after.State || before.IsDirectory != after.IsDirectory || before.Reason != after.Reason)
                changes.Add(new(path, "CambioDeEstadoOAlcance"));
            else if (before.Sha256 != after.Sha256 || before.Bytes != after.Bytes) changes.Add(new(path, "ContenidoModificado"));
        }
        return new(previous?.Id, current.Id, previous is not null && previous.Profile.Fingerprint != current.Profile.Fingerprint, changes);
    }
}
