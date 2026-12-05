namespace Rag.Core;

public sealed record LibraryGenerationReceipt(string Operation, string PlanId, string? PreviousGeneration,
    string Generation, string Digest, string Match, string Guard, string BackupSha256, string CandidateSha256,
    string State, long SnapshotBytes, long CandidateBytes, long BeforeObservedBytes, long PreparedObservedBytes)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? AdmissionSha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? PreviousAdmissionSha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? PreviousStorage { get; init; }
    public long NetReclaimedBytes => 0; public long ActiveFileDeltaBytes => SnapshotBytes - CandidateBytes;
}
public sealed record LibraryGenerationPlan(string Library, string? PlanId, long StateRevision, string? Generation,
    LibraryCompactionMetrics? Metrics, bool CanApply, List<string> Blockers, LibraryGenerationReceipt? LastOperation,
    string? RollbackPlanId)
{ public string Version => "library-index-generation-plan/2"; public long NetReclaimedBytes => 0; }

public sealed partial class Workspace
{
    internal Action<string>? LibraryGenerationCheckpoint { get; set; }
    internal static void ValidateLibraryGeneration(DocumentLibraryState l)
    {
        Wire.Require(l.IndexGeneration is null || Guid.TryParseExact(l.IndexGeneration, "N", out _) && l.Storage is LibraryGenerationStorage or LibraryAdmittedGenerationStorage, "Puntero de generación inválido.");
        Wire.Require(l.Storage is not (LibraryGenerationStorage or LibraryAdmittedGenerationStorage) || l.IndexGeneration is not null, "Falta la generación seleccionada.");
        if (l.IndexGenerationJournal is { } journal)
        {
            Wire.Require(journal.Count is > 0 and <= 64 && journal.Select(x => x.Operation).Distinct(StringComparer.Ordinal).Count() == journal.Count,
                "Registro de generaciones inválido.");
            foreach (var entry in journal) ValidateLibraryGenerationReceipt(entry);
            Wire.Require(l.IndexCompaction is { } latest && Wire.Encode(journal.Last()) == Wire.Encode(latest), "Registro y recibo actual incompatibles.");
        }
        if (l.IndexCompaction is not { } r) { Wire.Require(l.IndexGeneration is null, "Generación sin recibo."); return; }
        ValidateLibraryGenerationReceipt(r);
        Wire.Require(IsIndexedLibrary(l) && l.IndexGeneration == (r.State == "Promoted" ? r.Generation : r.PreviousGeneration), "Puntero y recibo incompatibles.");
        Wire.Require((l.Storage == LibraryAdmittedGenerationStorage) == (LibraryAdmissionSeal(l) is not null), "Formato y admisión incompatibles.");
    }
    private static void ValidateLibraryGenerationReceipt(LibraryGenerationReceipt r)
    {
        Wire.Require(Guid.TryParseExact(r.Operation, "N", out _) && r.Generation == r.Operation
            && (r.AdmissionSha256 is null || LibraryDigest(r.AdmissionSha256)) && (r.PreviousAdmissionSha256 is null || LibraryDigest(r.PreviousAdmissionSha256))
            && r.PreviousStorage is null or LibraryIndexStorage or LibraryGenerationStorage or LibraryAdmittedGenerationStorage
            && (r.PreviousStorage != LibraryAdmittedGenerationStorage || r.PreviousGeneration is not null && r.PreviousAdmissionSha256 is not null)
            && (r.PreviousGeneration is null || Guid.TryParseExact(r.PreviousGeneration, "N", out _) && r.PreviousGeneration != r.Generation)
            && new[] { r.PlanId, r.Digest, r.Match, r.Guard, r.BackupSha256, r.CandidateSha256 }.All(LibraryDigest)
            && r.State is "Promoted" or "RolledBack"
            && r.SnapshotBytes is > 0 and <= 32L * 1024 * 1024 && r.CandidateBytes is > 0 and <= 32L * 1024 * 1024
            && r.BeforeObservedBytes >= 0 && r.PreparedObservedBytes >= 0, "Recibo de generación incompatible.");
    }
    private static string? LibraryAdmissionSeal(DocumentLibraryState l)
    {
        if (l.IndexGeneration is null) return null;
        foreach (var r in (l.IndexGenerationJournal ?? []).Concat(l.IndexCompaction is { } current ? [current] : []))
        { if (r.Generation == l.IndexGeneration && r.AdmissionSha256 is not null) return r.AdmissionSha256; if (r.PreviousGeneration == l.IndexGeneration && r.PreviousAdmissionSha256 is not null) return r.PreviousAdmissionSha256; }
        return null;
    }
    private static DocumentLibraryState PreviousLibraryGeneration(DocumentLibraryState l, LibraryGenerationReceipt r) =>
        l with { Storage = r.PreviousStorage ?? (r.PreviousGeneration is null ? LibraryIndexStorage : LibraryGenerationStorage), IndexGeneration = r.PreviousGeneration };
    private static List<LibraryGenerationReceipt> RecordLibraryGeneration(DocumentLibraryState l, LibraryGenerationReceipt receipt)
    {
        var journal = l.IndexGenerationJournal?.ToList() ?? [];
        if (l.IndexGenerationJournal is null && l.IndexCompaction is { } known && known.Operation != receipt.Operation) journal.Add(known);
        if (journal.LastOrDefault()?.Operation == receipt.Operation) journal[^1] = receipt;
        else { Wire.Require(journal.Count < 64, "Registro de generaciones fuera del corte; se conserva todo."); journal.Add(receipt); }
        return journal;
    }
    private static string GenerationGuard(DocumentLibraryState l) => Wire.Hash(Wire.Encode(l with
    { IndexGeneration = null, IndexCompaction = null, IndexGenerationJournal = null, RetirementBatch = null, Storage = LibraryIndexStorage, Revoked = [], ReadAudiences = null, AccessRevision = 0 }));
    private List<string> GenerationBlockers(DocumentLibraryState l)
    {
        var b = new List<string>();
        if (_store.IsReadOnly || File.Exists(Path.Combine(_store.DirectoryPath, "portable-code-bindings.json"))) b.Add("Espacio de sólo lectura.");
        if (!IsIndexedLibrary(l) || l.Published is null) b.Add("Se requiere una publicación SQLite.");
        if (l.Pending is not null || l.ProductPublish is { State: not "Done" } || l.WikipediaImport is { State: "Ready" or "Running" } || l.Blocked is not null) b.Add("Hay trabajo pendiente o estado bloqueado.");
        if (l.IndexMigration is not null) b.Add("Punto de migración/reversión protegido; no se compacta en este corte.");
        return b;
    }
    private string GenerationBackupPath(string id, string generation) => GenerationIndexPath(id, generation) + ".before.sqlite";
    private long GenerationObservedBytes(string id)
    {
        var baseFile = Path.Combine(LibraryStorage, "index", id + ".sqlite"); var folder = Path.Combine(LibraryStorage, "index", id + ".generations");
        var files = new[] { baseFile, baseFile + "-wal", baseFile + "-shm" }.Where(File.Exists).Concat(Directory.Exists(folder) ? Directory.GetFiles(folder) : []);
        long bytes = 0; foreach (var f in files) { Paths.NoLinks(f); bytes = checked(bytes + new FileInfo(f).Length); } return bytes;
    }
    private static string GenerationPlanId(DocumentLibraryState l, long revision, LibraryGenerationSnapshot s) =>
        Wire.Id("library-index-generation-plan/2", Wire.Encode(l), revision.ToString(System.Globalization.CultureInfo.InvariantCulture), s.Digest, s.Match);
    private static string GenerationRollbackId(DocumentLibraryState l, long revision, LibraryGenerationSnapshot s) =>
        Wire.Id("library-index-generation-rollback/1", Wire.Encode(l), revision.ToString(System.Globalization.CultureInfo.InvariantCulture), s.Digest, s.Match);

    public LibraryGenerationPlan PlanDocumentLibraryGeneration(string id, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id), "Biblioteca inválida.");
        using var sync = OpenLibraryLock("sync", sharedRead: true, cancellation: ct); using var access = OpenLibraryLock("access", sharedRead: true, cancellation: ct);
        return _store.Read(s =>
        {
            var l = RequireLibrary(s, id); var blockers = GenerationBlockers(l);
            if (blockers.Count > 0) return new LibraryGenerationPlan(id, null, s.Revision, l.IndexGeneration, null, false, blockers, l.IndexCompaction, null);
            using var index = LibraryIndexStore.OpenReadOnly(LibraryIndexPath(l), pooling: false); var snapshot = index.GenerationSnapshot(ct);
            string? rollback = null;
            if (l.IndexCompaction is { State: "Promoted" } r && GenerationGuard(l) == r.Guard && snapshot.Digest == r.Digest && snapshot.Match == r.Match)
            {
                try
                {
                    Wire.Require(LibraryIndexStore.GenerationFileSha(GenerationBackupPath(id, r.Generation)) == r.BackupSha256, "Respaldo no verificable.");
                    var previous = PreviousLibraryGeneration(l, r);
                    using var maintenance = LibraryGenerationAdmission.UseMaintenance(LibraryIndexPath(previous), LibraryAdmissionSeal(previous));
                    using var retained = LibraryIndexStore.OpenReadOnly(LibraryIndexPath(previous), pooling: false); var old = retained.GenerationSnapshot(ct);
                    Wire.Require(old.Digest == snapshot.Digest && old.Match == snapshot.Match, "La generación anterior cambió.");
                    rollback = GenerationRollbackId(l, s.Revision, snapshot);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
                { blockers.Add("Generación anterior o respaldo no verificables; se conservan y no se ofrece reversión."); }
            }
            if (snapshot.Metrics.ReusablePages == 0) blockers.Add("No hay páginas reutilizables acreditadas para otra promoción.");
            if (!LibraryGenerationAdmission.SupportsRoot(_store.DirectoryPath)) blockers.Add("La nueva generación coordinada requiere Windows local fuera de sincronización conocida; no cambia la actual.");
            return new LibraryGenerationPlan(id, GenerationPlanId(l, s.Revision, snapshot), s.Revision, l.IndexGeneration,
                snapshot.Metrics, blockers.Count == 0, blockers, l.IndexCompaction, rollback);
        });
    }
    public LibraryGenerationReceipt ApplyDocumentLibraryGeneration(string id, string planId, bool confirm, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id) && LibraryDigest(planId) && confirm, "Confirma el plan y el cambio de formato/generación.");
        using var producer = HoldDocumentLibraryPublish(id); using var sync = OpenLibraryLock("sync", create: true); using var access = OpenLibraryLock("access", cancellation: ct);
        var selected = _store.Read(s => (Library: RequireLibrary(s, id), s.Revision)); var l = selected.Library;
        Wire.Require(GenerationBlockers(l).Count == 0, "La biblioteca no admite promoción de generación.");
        using var index = LibraryIndexStore.OpenRetentionWritable(LibraryIndexPath(l)); using var fence = index.HoldGenerationWriterFence();
        var snapshot = index.GenerationSnapshot(ct);
        if (l.IndexCompaction is { State: "Promoted" } replay && replay.PlanId == planId)
        { Wire.Require(replay.Guard == GenerationGuard(l) && snapshot.Digest == replay.Digest && snapshot.Match == replay.Match, "Resultado desplazado."); return replay; }
        Wire.Require(planId == GenerationPlanId(l, selected.Revision, snapshot), "Plan obsoleto; revisa de nuevo.");
        Wire.Require(LibraryGenerationAdmission.SupportsRoot(_store.DirectoryPath), "Raíz no cubierta por el nuevo protocolo; se conserva la generación actual.");
        Wire.Require(snapshot.Metrics.ReusablePages > 0, "No se propone generación sin páginas reutilizables.");
        var beforeObserved = GenerationObservedBytes(id);
        var operation = Guid.NewGuid().ToString("N"); var candidate = GenerationIndexPath(id, operation); var backup = GenerationBackupPath(id, operation);
        var folder = Path.GetDirectoryName(candidate)!; Paths.NoLinks(folder); Directory.CreateDirectory(folder); var files = Directory.GetFiles(folder);
        foreach (var file in files) Paths.NoLinks(file);
        Wire.Require(files.Length < 16 && files.Sum(f => new FileInfo(f).Length) + 64L * 1024 * 1024 <= 256L * 1024 * 1024, "Generaciones retenidas fuera de cuota; no se eliminan automáticamente.");
        index.BuildGeneration(backup, candidate, snapshot, ct); LibraryGenerationCheckpoint?.Invoke("CandidateVerified"); ct.ThrowIfCancellationRequested();
        Wire.Require(new FileInfo(candidate).Length < new FileInfo(backup).Length, "El candidato no acredita reducción; no se promueve.");
        _ = LibraryIndexStore.VerifyGeneration(candidate, snapshot, ct);
        var admissionSeal = LibraryGenerationAdmission.Prepare(candidate);
        using var preparing = LibraryGenerationAdmission.UseMaintenance(candidate, admissionSeal);
        using var destination = LibraryIndexStore.OpenRetentionWritable(candidate); using var candidateFence = destination.HoldGenerationWriterFence();
        var pinned = destination.GenerationSnapshot(ct); Wire.Require(pinned.Digest == snapshot.Digest && pinned.Match == snapshot.Match, "El candidato cambió antes de la promoción.");
        var receipt = new LibraryGenerationReceipt(operation, planId, l.IndexGeneration, operation, snapshot.Digest, snapshot.Match,
            GenerationGuard(l), LibraryIndexStore.GenerationFileSha(backup), LibraryIndexStore.GenerationFileSha(candidate), "Promoted",
            new FileInfo(backup).Length, new FileInfo(candidate).Length, beforeObserved, GenerationObservedBytes(id))
            { AdmissionSha256 = admissionSeal, PreviousAdmissionSha256 = LibraryAdmissionSeal(l), PreviousStorage = l.Storage };
        LibraryGenerationCheckpoint?.Invoke("BeforePromotion"); ct.ThrowIfCancellationRequested();
        _store.Update(s =>
        {
            ct.ThrowIfCancellationRequested();
            Wire.Require(s.Revision == selected.Revision && Wire.Encode(RequireLibrary(s, id)) == Wire.Encode(l), "El estado cambió antes de promover.");
            Wire.Require(LibraryIndexStore.GenerationFileSha(candidate) == receipt.CandidateSha256, "El archivo candidato cambió; no se promueve.");
            return s.DocumentLibraries![id] = l with { Storage = LibraryAdmittedGenerationStorage, IndexGeneration = operation, IndexCompaction = receipt, IndexGenerationJournal = RecordLibraryGeneration(l, receipt) };
        });
        LibraryGenerationCheckpoint?.Invoke("AfterPromotion"); return receipt;
    }
    public LibraryGenerationReceipt RollbackDocumentLibraryGeneration(string id, string operation, string planId, bool confirm, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id) && Guid.TryParseExact(operation, "N", out _) && LibraryDigest(planId) && confirm, "Confirma la revisión de reversión.");
        using var producer = HoldDocumentLibraryPublish(id); using var sync = OpenLibraryLock("sync", create: true); using var access = OpenLibraryLock("access", cancellation: ct);
        var selected = _store.Read(s => (Library: RequireLibrary(s, id), s.Revision)); var l = selected.Library;
        Wire.Require(GenerationBlockers(l).Count == 0 && l.IndexCompaction is { } && l.IndexCompaction.Operation == operation, "Operación ajena o bloqueada."); var r = l.IndexCompaction!;
        using var current = LibraryIndexStore.OpenRetentionWritable(LibraryIndexPath(l)); using var fence = current.HoldGenerationWriterFence(); var snapshot = current.GenerationSnapshot(ct);
        Wire.Require(GenerationGuard(l) == r.Guard && snapshot.Digest == r.Digest && snapshot.Match == r.Match, "Contenido desplazado; no se revierte.");
        if (r.State == "RolledBack") return r;
        Wire.Require(planId == GenerationRollbackId(l, selected.Revision, snapshot), "Revisión de reversión obsoleta.");
        var previous = PreviousLibraryGeneration(l, r);
        using var maintenance = LibraryGenerationAdmission.UseMaintenance(LibraryIndexPath(previous), LibraryAdmissionSeal(previous));
        using var retained = LibraryIndexStore.OpenRetentionWritable(LibraryIndexPath(previous));
        // Keep its admitted native connection alive: last-close WAL checkpointing must
        // not change the physical file between the verification's before/after hashes.
        using var previousConnection = retained.HoldGenerationConnection();
        _ = LibraryIndexStore.VerifyGeneration(LibraryIndexPath(previous), snapshot, ct);
        using var oldFence = retained.HoldGenerationWriterFence();
        var old = retained.GenerationSnapshot(ct); Wire.Require(old.Digest == snapshot.Digest && old.Match == snapshot.Match, "La generación anterior cambió; no se revierte.");
        Wire.Require(LibraryIndexStore.GenerationFileSha(GenerationBackupPath(id, operation)) == r.BackupSha256, "Respaldo no verificable.");
        ct.ThrowIfCancellationRequested(); LibraryGenerationCheckpoint?.Invoke("BeforeRollbackPromotion");
        var restored = r with { State = "RolledBack" };
        _store.Update(s => { ct.ThrowIfCancellationRequested(); Wire.Require(s.Revision == selected.Revision && Wire.Encode(RequireLibrary(s, id)) == Wire.Encode(l), "El acceso o estado cambió antes de revertir."); return s.DocumentLibraries![id] = previous with { IndexCompaction = restored, IndexGenerationJournal = RecordLibraryGeneration(l, restored) }; });
        LibraryGenerationCheckpoint?.Invoke("AfterRollbackPromotion"); return restored;
    }
}
