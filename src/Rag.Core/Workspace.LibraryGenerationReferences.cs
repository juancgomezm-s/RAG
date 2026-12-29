using System.Text.Json;
namespace Rag.Core;

public sealed record LibraryManagedReference(string Id, string Publication, string ContentVersion, string Kind,
    int EvidenceCount, string? EvidenceSetSha256, List<string> PhysicalCopies, string CurrentAccess,
    string Original, string Figures)
{ public bool Protected => true; public bool IndependentCopyProven => false; public List<string> ManagedDependencies { get; init; } = []; }
public sealed record LibraryManagedDependency(string Id, string Kind, string ContentSha256)
{ public bool Protected => true; public string Status => "BytesObservedRecheckAtUse"; }
public sealed record LibraryManagedRecovery(string Id, string Kind, string Status, List<string> PhysicalCopies)
{ public bool Protected => true; public string? ReceiptSha256 { get; init; } public string? BackupSha256 { get; init; } public List<LibraryPortableReference> PortableReferences { get; init; } = []; public List<LibraryPortableFile> PortableFiles { get; init; } = []; public string? ExportRevision { get; init; } }
public sealed record LibraryPortableReference(string Publication,string Version,int EvidenceCount,string EvidenceSetSha256,string Match);
public sealed record LibraryPortableFile(string Id,string Kind,long Bytes,string Sha256);
public sealed record LibraryGenerationReferences(string Library, long StateRevision, string ReviewId,
    bool InventoryComplete, List<LibraryGenerationArtifact> Generations, List<LibraryManagedReference> References,
    List<LibraryManagedRecovery> RecoveryPoints, List<string> Blockers)
{
    public string Version => "library-generation-references/1";
    public bool CanRetire => false;
    public bool HistoryRegistryComplete => false;
    public List<LibraryManagedDependency> ManagedDependencies { get; init; } = [];
    public long MovedBytes => 0;
    public long NetReclaimedBytes => 0;
}

public sealed partial class Workspace
{
    internal Action? LibraryReferenceInspectionCheckpoint { get; set; }
    // Explicit admin review, separate from the metadata-only generation inventory.
    // Normal readonly SQLite admission applies, including closed/unknown generations.
    public LibraryGenerationReferences ReviewDocumentLibraryGenerationReferences(string id, string? expectedReviewId = null, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id) && (expectedReviewId is null || LibraryDigest(expectedReviewId)), "Revisión de referencias inválida.");
        var files = ReviewDocumentLibraryGenerations(id, ct: ct);
        using var sync = OpenLibraryLock("sync", sharedRead: true, cancellation: ct);
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: ct);
        return _store.Read(state =>
        {
            Wire.Require(state.Revision == files.StateRevision, "Revisión obsoleta; revisa de nuevo.");
            var library = RequireLibrary(state, id); var refs = new Dictionary<string, LibraryManagedReference>(StringComparer.Ordinal);
            var recovery = new List<LibraryManagedRecovery>(); var blockers = new List<string> {
                "Todas las generaciones se conservan. Copias lógicas duplicadas no prueban independencia de originales, figuras o recuperación.",
                "Sin inventario exhaustivo: citas exportadas, conversaciones/clientes externos, respaldos fuera del estado y herramientas SQLite directas siguen sin acreditar.",
                "El pin protege el archivo principal, no acredita exclusión global de productores WAL externos. Se comprueba también la familia de archivos antes/después y se conserva lo no clasificable.",
                "Esta revisión no concede acceso a citas ni acredita aplicabilidad de una reversión. Prevalecen permisos y revocaciones vigentes."
            };
            bool complete = files.InventoryComplete; long bytes = 0;
            if (!IsIndexedLibrary(library)) { complete = false; blockers.Add("Formato fuera de este inventario SQLite: se conserva íntegro, sin inferir ausencia de dependencias."); }
            var unclassifiedRecovery = new List<string>();
            var observed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dependencies = new Dictionary<string, LibraryManagedDependency>(StringComparer.OrdinalIgnoreCase);
            string DependencyId(string path) => Wire.Id("managed-generation-dependency", id, Path.GetRelativePath(_store.DirectoryPath, path));
            string Observe(string path, long limit = 8 * 1024 * 1024)
            {
                ct.ThrowIfCancellationRequested(); Paths.NoLinks(path); var f = new FileInfo(path);
                Wire.Require(f.Exists && f.Length <= limit && (f.Attributes & FileAttributes.Directory) == 0, "Dependencia no verificable en el presupuesto.");
                bytes = checked(bytes + f.Length); Wire.Require(bytes <= 256L * 1024 * 1024, "Presupuesto total agotado.");
                var length = f.Length; var written = f.LastWriteTimeUtc.Ticks; var sha = LibraryIndexStore.GenerationFileSha(path);
                f.Refresh(); Wire.Require(f.Length == length && f.LastWriteTimeUtc.Ticks == written, "Dependencia cambió.");
                var stamp = Wire.Encode(new { length, written, sha });
                Wire.Require(!observed.TryGetValue(path, out var old) || old == stamp, "Dependencia cambió durante la revisión.");
                observed[path] = stamp; return sha;
            }
            var proofs = new Dictionary<string, LibrarySync>(StringComparer.Ordinal);
            if (library.Published is { } current) proofs[current.Manifest.Id] = current.Manifest;
            var proofFolder = Path.Combine(LibraryStorage, "publication-proofs");
            try
            {
                Paths.NoLinks(proofFolder);
                if (Directory.Exists(proofFolder))
                {
                    var entries = Directory.EnumerateFileSystemEntries(proofFolder).Take(33).ToList();
                    if (entries.Count > 32) { complete = false; blockers.Add("Comprobantes truncados a 32; los no revisados quedan protegidos."); }
                    foreach (var file in entries.Take(32))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var key = Path.GetFileNameWithoutExtension(file);
                            Wire.Require(Path.GetExtension(file) == ".json" && LibraryDigest(key), "Comprobante no clasificado.");
                            _ = Observe(file, 512 * 1024); var proof = ReadLibraryPublicationProof(key);
                            if (proof?.LibraryId == id) proofs.TryAdd(key, proof.Manifest);
                        }
                        catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; blockers.Add("Comprobante ausente, corrupto o no clasificable: conservar dependencias desconocidas."); }
                    }
                }
            }
            catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; blockers.Add("Historial no verificable: conservar todo."); }
            var receipts = (library.IndexGenerationJournal ?? []).Concat(library.IndexCompaction is { } last ? [last] : []).DistinctBy(r => r.Operation).ToList();
            var physical = files.Artifacts.Where(a => a.Kind is "Index" or "Backup").ToList();
            if (physical.Count > 8) { complete = false; blockers.Add("Índices truncados a ocho; el resto queda protegido."); }
            foreach (var artifact in physical.Take(8))
            {
                ct.ThrowIfCancellationRequested();
                var beforeRefs = new Dictionary<string, LibraryManagedReference>(refs, StringComparer.Ordinal);
                try
                {
                    Wire.Require(IsIndexedLibrary(library) && artifact.Exists, "Formato o archivo no cubierto.");
                    var path = artifact.Kind == "Backup" ? GenerationBackupPath(id, artifact.Generation!)
                        : artifact.Generation is { } generation ? GenerationIndexPath(id, generation) : Path.Combine(LibraryStorage, "index", id + ".sqlite");
                    var before = Observe(path, 32 * 1024 * 1024);
                    var familyBefore = new[] { "-wal", "-shm", "-journal" }.Select(suffix => File.Exists(path + suffix) ? Observe(path + suffix, 64 * 1024 * 1024) : "absent").ToList();
                    foreach (var suffix in new[] { "-wal", "-shm" }) if (File.Exists(path + suffix)) _ = Observe(path + suffix, 64 * 1024 * 1024);
                    string? seal = null;
                    if (artifact.Generation is { } g && artifact.Kind != "Backup")
                        seal = receipts.SelectMany(r => new[] { (r.Generation, r.AdmissionSha256), (r.PreviousGeneration, r.PreviousAdmissionSha256) }).FirstOrDefault(x => x.Item1 == g).Item2;
                    if (artifact.Kind == "Backup") Wire.Require(receipts.Any(r => r.Generation == artifact.Generation && r.BackupSha256 == before), "Respaldo ajeno al recibo.");
                    // Exact known generation only; this scope still respects a durable closure.
                    using var scope = LibraryGenerationAdmission.UseMaintenance(path, seal);
                    using var index = LibraryIndexStore.OpenInspectionReadOnly(path);
                    LibraryReferenceInspectionCheckpoint?.Invoke();
                    var inventory = index.RetentionState(ct);
                    foreach (var publication in inventory.Publications)
                    {
                        if (!proofs.TryGetValue(publication.Id, out var proof)) { complete = false; blockers.Add("Publicación sin comprobante administrado: dependencia no clasificada, conservar."); continue; }
                        Wire.Require(ManifestVersions(proof).Order(StringComparer.Ordinal).SequenceEqual(publication.Members.Order(StringComparer.Ordinal)), "Miembros de publicación incompatibles.");
                        foreach (var step in proof.Completed)
                        {
                            Wire.Require(refs.Count < 256 || refs.ContainsKey(Wire.Id(publication.Id, step.Document.VersionId)), "Referencias truncadas a 256; conservar el resto.");
                            var doc = step.Document; var key = Wire.Id(publication.Id, doc.VersionId);
                            foreach (var version in CheckpointVersions(step))
                            {
                                ct.ThrowIfCancellationRequested();
                                var bundle = index.ReadVersions([version])[version];
                                Wire.Require((step.Parts is not null || bundle.Result.Id == step.ResultId) && bundle.VersionId == version
                                    && bundle.Result.Resources.Single().SourceSha256 == doc.Sha256, "Bundle no corresponde al manifiesto.");
                            }
                            var evidence = index.EvidenceIds(CheckpointVersions(step)).Order(StringComparer.Ordinal).ToList();
                            Wire.Require(evidence.Count == CheckpointSegments(step), "Extracción incompleta.");
                            var visible = VisibleLibraryDocuments(library).Any(s => s.Document.ResourceId == doc.ResourceId && s.Document.Path == doc.Path);
                            var linked = new List<string>();
                            var original = "UnverifiedProtected"; var figures = DocumentPdfExtraction.IsPdf(doc.Path) ? "UnverifiedProtected" : "NotPdfOtherVisualsUnclassified";
                            try { var file = Path.Combine(LibraryVersionRoot(doc), Path.GetFileName(doc.Path)); Wire.Require(new FileInfo(file).Length == doc.Bytes && Observe(file) == doc.Sha256, "Original distinto."); original = "ManagedOriginalVerified"; dependencies[file] = new(DependencyId(file), "ManagedOriginal", doc.Sha256); linked.Add(DependencyId(file)); }
                            catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; }
                            if (DocumentPdfExtraction.IsPdf(doc.Path))
                            {
                                try
                                {
                                    var store = new PdfFigureEvidenceStore(Path.Combine(_store.DirectoryPath, "pdf-figure-evidence")); var found = false;
                                    foreach (var figureKey in new[] { PdfFigureEvidenceStore.Key(publication.Id, doc.Sha256, doc.VersionId), PdfFigureEvidenceStore.LayoutKey(publication.Id, doc.Sha256, doc.VersionId) })
                                    {
                                        var file = Path.Combine(_store.DirectoryPath, "pdf-figure-evidence", figureKey + ".json");
                                        if (!File.Exists(file)) continue; var sha = Observe(file); var report = store.Load(figureKey, doc.Sha256);
                                        Wire.Require(report?.PublicationId == publication.Id && report.ContentVersionId == doc.VersionId, "Figura de otra versión."); found = true;
                                        dependencies[file] = new(DependencyId(file), "VersionedPdfFigureReport", sha); linked.Add(DependencyId(file));
                                    }
                                    if (found) figures = "VersionedReportVerified"; else complete = false; // Not an authorization to open it.
                                }
                                catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; }
                            }
                            var item = new LibraryManagedReference(key, publication.Id, doc.VersionId, publication.Id == library.Published?.Manifest.Id ? "CurrentPublication" : "HistoricalPublication",
                                evidence.Count, Wire.Hash(Wire.Encode(evidence)), [artifact.Id], visible ? "RecheckAtRead" : "DeniedOrNotCurrent", original, figures) { ManagedDependencies = linked };
                            if (refs.TryGetValue(key, out var prior))
                            {
                                Wire.Require(prior.EvidenceSetSha256 == item.EvidenceSetSha256, "Evidencia divergente entre copias.");
                                item = item with { PhysicalCopies = prior.PhysicalCopies.Append(artifact.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), ManagedDependencies = prior.ManagedDependencies.Concat(linked).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() };
                            }
                            refs[key] = item;
                        }
                    }
                    Wire.Require(index.RetentionState(ct).Digest == inventory.Digest && Observe(path, 32 * 1024 * 1024) == before, "Índice cambió durante la revisión.");
                    var familyAfter = new[] { "-wal", "-shm", "-journal" }.Select(suffix => File.Exists(path + suffix) ? Observe(path + suffix, 64 * 1024 * 1024) : "absent").ToList();
                    Wire.Require(familyBefore.SequenceEqual(familyAfter), "La familia física cambió durante la revisión.");
                }
                catch (Exception e) when (ReferenceReviewFailure(e)) { refs = beforeRefs; complete = false; blockers.Add("Una generación/respaldo no acredita todas sus referencias dentro de los límites: se conserva sin clasificar."); }
            }
            foreach (var receipt in receipts)
                recovery.Add(new(receipt.Operation, "GenerationRollbackAndBackup",
                    files.Artifacts.Any(a => a.Kind == "Backup" && a.Generation == receipt.Generation && a.Sha256 == receipt.BackupSha256 && a.Bytes == receipt.SnapshotBytes) ? "BackupBytesVerifiedRollbackNotAuthorized" : "UnverifiedProtected",
                    files.Artifacts.Where(a => a.Generation == receipt.Generation || a.Generation == receipt.PreviousGeneration).Select(a => a.Id).Distinct().ToList()) { ReceiptSha256 = Wire.Hash(Wire.Encode(receipt)), BackupSha256 = receipt.BackupSha256 });
            if (library.IndexMigration is { } migration)
            {
                var status = "UnverifiedProtected";
                try { _ = Observe(MigrationBackupPath(migration.Id)); var backup = ReadMigrationBackup(migration); Wire.Require(backup.Library.Id == id, "Respaldo ajeno."); status = "RegisteredBackupVerifiedCurrentAccessRequired"; }
                catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; }
                recovery.Add(new(migration.Id.ToString("N"), "MigrationRecoveryPoint", status, files.Artifacts.Select(a => a.Id).ToList()) { ReceiptSha256 = Wire.Hash(Wire.Encode(migration)), BackupSha256 = migration.BackupSha256 });
            }
            // Other managed recovery files do not acquire ownership from their filename.
            // Observe metadata only; never deserialize another library's unbound backup.
            foreach (var kind in new[] { "migrations", "retention" })
            {
                try
                {
                    var directory = Path.Combine(LibraryStorage, kind); Paths.NoLinks(directory); if (!Directory.Exists(directory)) continue;
                    var entries = Directory.EnumerateFileSystemEntries(directory).Take(33).ToList();
                    if (entries.Count > 32) { complete = false; blockers.Add("Puntos de recuperación truncados a 32 por carpeta; conservar los no clasificados."); }
                    foreach (var file in entries.Take(32))
                    {
                        ct.ThrowIfCancellationRequested(); Paths.NoLinks(file);
                        if (kind == "migrations" && library.IndexMigration is { } known && file == MigrationBackupPath(known.Id)) continue;
                        complete = false; var info = new FileInfo(file); var key = DependencyId(file);
                        unclassifiedRecovery.Add(Wire.Encode(new { key, exists = info.Exists, bytes = info.Exists ? info.Length : -1, written = info.Exists ? info.LastWriteTimeUtc.Ticks : 0 }));
                        recovery.Add(new(key, "UnclassifiedManagedRecoveryPoint", "UnverifiedProtected", files.Artifacts.Select(a => a.Id).ToList()));
                    }
                }
                catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; blockers.Add("Almacén de recuperación no verificable; conservar todas sus dependencias."); }
            }
            if (library.Pending is not null || library.ProductPublish is { State: not "Done" }) { complete = false; blockers.Add("Trabajo pendiente o recuperable protege todas sus dependencias."); }
            // Only this product's explicit offline registration is classified. Never follow an output path.
            blockers.Add("Paquetes portables: el registro protege dependencias; no prueba disponibilidad externa, restauración actual ni independencia. Exportaciones sin registro, enlaces reenviados y respaldos manuales siguen sin acreditar.");
            var portableFolder = Path.Combine(_store.DirectoryPath, PortableReferenceRegistry.Folder);
            try
            {
                Paths.NoLinks(portableFolder);
                if (Directory.Exists(portableFolder))
                {
                    var entries = Directory.EnumerateFileSystemEntries(portableFolder).Take(33).ToList();
                    if (entries.Count > 32) { complete = false; blockers.Add("Registros portables truncados a 32; conservar los no clasificados."); }
                    foreach (var file in entries.Take(32))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var sha = Observe(file,1024 * 1024); Wire.Require(Path.GetFileName(file) == sha + ".json", "Sello de registro inválido.");
                            var receipt = Wire.Decode<PortableReferenceReceipt>(File.ReadAllText(file)); PortableReferenceRegistry.Validate(receipt);
                            var selected = receipt.References.Where(r => r.Library == id).ToList(); if (selected.Count == 0) continue;
                            var matches = selected.Select(r => {
                                var digest = Wire.Hash(Wire.Encode(r.EvidenceIds.Order(StringComparer.Ordinal).ToList()));
                                return new LibraryPortableReference(r.Publication,r.Version,r.EvidenceIds.Count,digest,
                                    refs.TryGetValue(Wire.Id(r.Publication,r.Version),out var known) && known.EvidenceSetSha256 == digest ? "ExactProtected" : "UnclassifiedProtected");
                            }).ToList();
                            var unclassified = matches.Any(r => r.Match != "ExactProtected");
                            if (unclassified) complete = false;
                            var copies = refs.Values.Where(r => matches.Any(m => m.Match == "ExactProtected" && m.Publication == r.Publication && m.Version == r.ContentVersion)).SelectMany(r => r.PhysicalCopies).Distinct(StringComparer.Ordinal).ToList();
                            recovery.Add(new(sha,"ManagedPortablePackage","RecordedDependencyProtected",unclassified || copies.Count == 0 ? files.Artifacts.Select(a => a.Id).ToList() : copies) {
                                ReceiptSha256 = sha, BackupSha256 = receipt.PackageSha256, ExportRevision = receipt.ExportRevision, PortableReferences = matches,
                                PortableFiles = receipt.RequiredFiles.Select(f => new LibraryPortableFile(f.Id,f.Kind,f.Bytes,f.Sha256)).ToList()
                            });
                        }
                        catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; blockers.Add("Registro portable ausente, corrupto o no clasificable: conservar todas las dependencias."); }
                    }
                }
            }
            catch (Exception e) when (ReferenceReviewFailure(e)) { complete = false; blockers.Add("Registro portable no verificable; conservar todo."); }
            if (files.Artifacts.Any(a => a.Classification == "Unclassified")) { complete = false; blockers.Add("Artefactos sin clasificar protegen referencias desconocidas."); }
            if (proofs.Values.Any(p => p.Completed.Any(c => !refs.ContainsKey(Wire.Id(p.Id, c.Document.VersionId))))) { complete = false; blockers.Add("Manifiestos con referencias no mapeadas: ninguna ausencia acredita independencia."); }
            // Recheck every observed dependency; no token derived from only a path or last result.
            foreach (var file in observed.Keys.ToList()) _ = Observe(file, 64 * 1024 * 1024);
            var ordered = refs.Values.OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
            var review = Wire.Id("library-generation-references/1", files.ReviewId, Wire.Encode(ordered), Wire.Encode(recovery), Wire.Encode(observed.OrderBy(x => x.Key, StringComparer.Ordinal).ToList()), Wire.Encode(unclassifiedRecovery.Order(StringComparer.Ordinal).ToList()), complete.ToString());
            Wire.Require(expectedReviewId is null || review == expectedReviewId, "Revisión obsoleta; actualiza las referencias.");
            return new LibraryGenerationReferences(id, state.Revision, review, complete, files.Artifacts, ordered, recovery, blockers.Distinct().ToList()) { ManagedDependencies = dependencies.Values.Where(d => ordered.Any(r => r.ManagedDependencies.Contains(d.Id))).OrderBy(x => x.Id, StringComparer.Ordinal).ToList() };
        });
    }
    private static bool ReferenceReviewFailure(Exception e) => e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or JsonException or Microsoft.Data.Sqlite.SqliteException or KeyNotFoundException or FormatException or OverflowException;
}
