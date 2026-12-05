namespace Rag.Core;

public sealed record LibraryGenerationArtifact(string Id, string? Generation, string Kind, string Classification,
    bool Exists, long? Bytes, string? Sha256, List<string> Protections)
{ public bool CanRetire => false; }
public sealed record LibraryGenerationReview(string Library, long StateRevision, string ReviewId,
    string? ActiveGeneration, bool InventoryComplete, int RegisteredOperations, List<LibraryGenerationArtifact> Artifacts,
    List<string> Blockers, long? CandidateBytes)
{
    public string Version => "library-generation-review/1";
    public bool CanRetire => false;
    public bool ReaderRegistryComplete => false;
    public bool HistoryRegistryComplete => false;
    public long MovedBytes => 0;
    public long NetReclaimedBytes => 0;
}

public sealed partial class Workspace
{
    // Read-only inventory, deliberately not a retirement authorization or a scan of open handles.
    public LibraryGenerationReview ReviewDocumentLibraryGenerations(string id, string? expectedReviewId = null, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id) && (expectedReviewId is null || LibraryDigest(expectedReviewId)), "Revisión de generaciones inválida.");
        using var sync = OpenLibraryLock("sync", sharedRead: true, cancellation: ct);
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: ct);
        return _store.Read(state =>
        {
            var l = RequireLibrary(state, id); var artifacts = new List<LibraryGenerationArtifact>(); var fingerprints = new List<string>();
            var blockers = new List<string>
            {
                "Retiro bloqueado: la admisión coordinada de Web, CLI y MCP sólo cubre participantes del formato /2 en Windows local; no acredita clientes anteriores ni herramientas directas. No se infiere ausencia por una sonda instantánea.",
                "El registro de promociones conocidas no acredita historia completa ni referencias externas/históricas; lo no clasificado se conserva."
            };
            bool complete = true; long hashedBytes = 0;
            var folder = Path.Combine(LibraryStorage, "index"); var generations = Path.Combine(folder, id + ".generations");
            var active = l.IndexGeneration is { } g ? g + ".sqlite" : "original";
            var receipts = (l.IndexGenerationJournal ?? []).ToList();
            if (l.IndexCompaction is { } current && receipts.All(r => r.Operation != current.Operation)) receipts.Add(current);
            var candidates = new Dictionary<string, (string Path, string? Generation, string Kind)>(StringComparer.OrdinalIgnoreCase);
            void Add(string key, string path, string? generation, string kind) => candidates.TryAdd(key, (path, generation, kind));
            void Family(string key, string path, string? generation)
            { Add(key, path, generation, "Index"); foreach (var suffix in new[] { "-wal", "-shm" }) if (File.Exists(path + suffix)) Add(key + suffix, path + suffix, generation, suffix == "-wal" ? "WAL" : "SHM"); }
            if (IsIndexedLibrary(l))
            {
                Family("original", Path.Combine(folder, id + ".sqlite"), null);
                if (l.IndexGeneration is { } selected) Family(selected + ".sqlite", GenerationIndexPath(id, selected), selected);
                foreach (var r in receipts)
                {
                    Family(r.Generation + ".sqlite", GenerationIndexPath(id, r.Generation), r.Generation);
                    if (r.PreviousGeneration is { } previous) Family(previous + ".sqlite", GenerationIndexPath(id, previous), previous);
                    Add(r.Generation + ".sqlite.before.sqlite", GenerationBackupPath(id, r.Generation), r.Generation, "Backup");
                }
                try
                {
                    Paths.NoLinks(generations);
                    if (Directory.Exists(generations))
                    {
                        var entries = Directory.EnumerateFileSystemEntries(generations).Take(65).ToList();
                        if (entries.Count > 64) { complete = false; blockers.Add("Inventario excede 64 entradas: revisión parcial; se conserva todo."); }
                        foreach (var entry in entries.Take(64))
                        {
                            var name = Path.GetFileName(entry);
                            if (candidates.TryGetValue(name, out var known) && string.Equals(Paths.Full(known.Path), Paths.Full(entry), StringComparison.OrdinalIgnoreCase)) continue;
                            var stem = name.EndsWith(".sqlite", StringComparison.Ordinal) ? name[..^7] : "";
                            Add("observed/" + name, entry, Guid.TryParseExact(stem, "N", out _) ? stem : null, "Unclassified");
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                { complete = false; blockers.Add("Carpeta de generaciones no verificable; no se sigue ningún enlace."); }
            }
            else blockers.Add("La biblioteca no usa índice SQLite; no se inspeccionan otros formatos.");
            foreach (var entry in candidates.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested(); var (path, generation, kind) = entry.Value; var reasons = new List<string>();
                var mainKey = kind is "WAL" or "SHM" ? entry.Key[..^4] : entry.Key;
                var classification = "Unclassified";
                if (mainKey == active && kind != "Backup") { classification = "Active"; reasons.Add("Seleccionado por el estado actual; sus archivos auxiliares se conservan."); }
                else if (l.IndexCompaction is { State: "Promoted" } r && (mainKey == (r.PreviousGeneration is null ? "original" : r.PreviousGeneration + ".sqlite") || entry.Key == r.Generation + ".sqlite.before.sqlite"))
                { classification = "RecoveryDependency"; reasons.Add("Destino o respaldo del recibo vigente de reversión; esto no acredita que la reversión sea aplicable ahora."); }
                else if (kind == "Backup" || receipts.Any(r => r.Generation == generation || r.PreviousGeneration is not null && r.PreviousGeneration == generation))
                { classification = "RegisteredRetained"; reasons.Add("Vinculado a una promoción conocida; conserva respaldo, lectores y referencias no clasificadas."); }
                if (l.IndexMigration is not null) reasons.Add("Existe un punto de migración/reversión protegido; no se presume independencia.");
                reasons.Add("No se acredita ausencia de lectores ni de referencias históricas por generación.");
                bool exists = false; long? size = null; string? sha = null; string observation = "missing";
                try
                {
                    Paths.NoLinks(path); var file = new FileInfo(path); exists = file.Exists;
                    if (exists)
                    {
                        size = file.Length; var written = file.LastWriteTimeUtc.Ticks;
                        if (kind != "Unclassified" && size <= 64L * 1024 * 1024 && hashedBytes + size <= 256L * 1024 * 1024)
                        { sha = LibraryIndexStore.GenerationFileSha(path); hashedBytes += size.Value; }
                        else reasons.Add("Sin huella de contenido verificada dentro del presupuesto; conservar.");
                        file.Refresh(); if (file.Length != size || file.LastWriteTimeUtc.Ticks != written) { complete = false; sha = null; reasons.Add("El archivo cambió durante la observación; revisar de nuevo."); }
                        observation = Wire.Encode(new { size, written, sha });
                    }
                    else { complete = false; reasons.Add("Archivo ausente o no verificable; no se recrea ni se sustituye."); }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                { complete = false; reasons.Add("Acceso no verificable; no se sigue ningún enlace ni se modifica el archivo."); }
                fingerprints.Add(Wire.Encode(new { key = entry.Key, observation }));
                artifacts.Add(new(Wire.Id("generation-artifact", id, entry.Key), generation, kind, classification, exists, size, sha, reasons));
            }
            var review = Wire.Id("library-generation-review/1", Wire.Encode(l), state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(fingerprints));
            Wire.Require(expectedReviewId is null || review == expectedReviewId, "Revisión obsoleta: actualiza el inventario; no se movió nada.");
            return new LibraryGenerationReview(id, state.Revision, review, l.IndexGeneration, complete, (l.IndexGenerationJournal ?? []).Count,
                artifacts, blockers, l.IndexCompaction?.CandidateBytes);
        });
    }
}
