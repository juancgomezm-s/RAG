using System.Security.Cryptography;

namespace Rag.Core;

public sealed record LibraryRetentionResult(string Operation, string State, int RemovedPublications,
    int RemovedVersions, bool Replayed, string BackupSha256);
public sealed record LibraryRetentionIndexPlan(string Library, int KeepHistoricalVersions, long StateRevision,
    string Publication, string PlanId, bool CanApply, List<string> RedundantPublications, List<string> Blockers,
    LibraryRetentionResult? LastOperation, string? RollbackPlanId)
{
    public string Version => "library-retention-index-plan/1";
    public string Scope => "redundant-publication-metadata-only";
    public int RemovedVersions => 0;
}

public sealed partial class Workspace
{
    internal Action<string>? RetentionActionCheckpoint { get; set; }
    private bool RetentionWritable => !_store.IsReadOnly
        && !File.Exists(Path.Combine(_store.DirectoryPath, "portable-code-bindings.json"));
    private string RetentionFolder => Path.Combine(LibraryStorage, "retention");
    private string RetentionBackupPath(string operation)
    {
        Wire.Require(Guid.TryParseExact(operation, "N", out _), "Operación de retención inválida.");
        return Path.Combine(RetentionFolder, operation + ".sqlite");
    }
    private static string RetentionGuard(DocumentLibraryState l) => Wire.Hash(Wire.Encode(l with
    { Revoked = [], ReadAudiences = null, AccessRevision = 0 }));
    private static List<string> RetentionActionBlockers(DocumentLibraryState l)
    {
        var result = new List<string>();
        if (!IsIndexedLibrary(l) || l.Published is null) result.Add("Se requiere una publicación SQLite existente.");
        if (l.Pending is not null || l.ProductPublish is { State: not "Done" } || l.WikipediaImport is { State: "Ready" or "Running" })
            result.Add("Hay trabajo pendiente o recuperable: no se aplica retención.");
        if (l.IndexMigration is not null) result.Add("Hay un punto de migración/reversión: se conserva sin modificar el índice.");
        if (l.Blocked is not null) result.Add("La biblioteca requiere revisión antes de aplicar.");
        return result;
    }
    private static LibraryRetentionResult RetentionResult(RetentionOperation op, bool replay = false) =>
        new(op.Operation, op.State, op.Removed.Count, 0, replay, op.BackupSha256);
    private static string RetentionIndexPlanId(DocumentLibraryState l, long revision, int keep, RetentionIndexState index,
        List<string> remove) => Wire.Id("library-retention-index-plan/1", l.Id, Wire.Encode(l),
            revision.ToString(System.Globalization.CultureInfo.InvariantCulture), keep.ToString(System.Globalization.CultureInfo.InvariantCulture),
            index.Digest, index.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(remove));
    private static string RetentionRollbackId(DocumentLibraryState l, long revision, RetentionIndexState index, RetentionOperation op) =>
        Wire.Id("library-retention-rollback/1", l.Id, revision.ToString(System.Globalization.CultureInfo.InvariantCulture), index.Digest,
            index.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture), op.Operation);

    private List<string> RetentionRedundancies(DocumentLibraryState library, RetentionIndexState index, int keep)
    {
        var published = library.Published ?? throw new InvalidOperationException("Falta la publicación activa.");
        var active = index.Publications.Single(p => p.Id == published.Manifest.Id);
        Wire.Require(active.Space == LibraryIndexStore.SpaceId(published.Manifest.Space)
            && active.Members.SequenceEqual(published.Manifest.Documents.Select(d => d.VersionId).Order(StringComparer.Ordinal)),
            "El índice no acredita las versiones activas.");
        var duplicates = new List<RetentionPublication>(); long bytes = 0;
        foreach (var publication in index.Publications.Where(p => p.Id != active.Id))
        {
            if (!publication.Members.SequenceEqual(active.Members)) continue;
            try
            {
                var file = LibraryPublicationProofPath(publication.Id); Paths.NoLinks(file);
                var size = new FileInfo(file).Length; bytes = checked(bytes + size);
                if (size is <= 0 or > 512 * 1024 || bytes > 2 * 1024 * 1024) continue;
                var proof = ReadLibraryPublicationProof(publication.Id);
                if (IsEquivalentPublication(proof, library.Id, library.Published.Manifest, ReviewScope(library, library.Published).AccessSha256)) duplicates.Add(publication);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { /* Unknown means keep. */ }
        }
        return duplicates.OrderByDescending(p => DateTimeOffset.Parse(p.Created, System.Globalization.CultureInfo.InvariantCulture))
            .ThenBy(p => p.Id, StringComparer.Ordinal).Skip(keep - 1).Select(p => p.Id).Order(StringComparer.Ordinal).ToList();
    }

    private string VerifyRetentionBackup(RetentionOperation operation)
    {
        var path = RetentionBackupPath(operation.Operation); Paths.NoLinks(path);
        Wire.Require(new FileInfo(path).Length is > 0 and <= 32L * 1024 * 1024, "Respaldo de retención no disponible o fuera de presupuesto.");
        using var stream = File.OpenRead(path);
        Wire.Require(Convert.ToHexStringLower(SHA256.HashData(stream)) == operation.BackupSha256, "Respaldo de retención no verificable.");
        return path;
    }

    public LibraryRetentionIndexPlan PlanDocumentLibraryRetention(string id, int keepHistoricalVersions = 1, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id) && keepHistoricalVersions is >= 1 and <= 20, "Biblioteca u objetivo inválido.");
        ct.ThrowIfCancellationRequested(); using var sync = OpenLibraryLock("sync", sharedRead: true, cancellation: ct);
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: ct);
        return _store.Read<LibraryRetentionIndexPlan>(s =>
        {
            var l = RequireLibrary(s, id); var blockers = RetentionActionBlockers(l);
            if (!RetentionWritable) blockers.Add("El espacio está montado o recuperado en sólo lectura.");
            if (!IsIndexedLibrary(l) || l.Published is null) return new(id, keepHistoricalVersions, s.Revision, "", "", false, [], blockers, null, null);
            using var index = LibraryIndexStore.OpenReadOnly(LibraryIndexPath(id), pooling: false);
            var snapshot = index.RetentionState(ct); var remove = RetentionRedundancies(l, snapshot, keepHistoricalVersions);
            if (remove.Count == 0) blockers.Add("No hay publicaciones redundantes verificadas fuera del objetivo. No se elimina ninguna versión.");
            var op = index.RetentionReceipt(); string? rollback = null;
            if (op is { State: "Applied" } && op.Library == id && RetentionGuard(l) == op.Guard && snapshot.Digest == op.After
                && RetentionActionBlockers(l).Count == 0 && RetentionWritable)
            {
                try { VerifyRetentionBackup(op); rollback = RetentionRollbackId(l, s.Revision, snapshot, op); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { blockers.Add("El respaldo de la operación anterior no pudo verificarse; se conserva sin revertir."); }
            }
            return new(id, keepHistoricalVersions, s.Revision, l.Published.Manifest.Id,
                RetentionIndexPlanId(l, s.Revision, keepHistoricalVersions, snapshot, remove), blockers.Count == 0,
                remove, blockers, op is null ? null : RetentionResult(op), rollback);
        });
    }

    public LibraryRetentionResult ApplyDocumentLibraryRetention(string id, string planId, int keepHistoricalVersions,
        bool confirm, CancellationToken ct = default)
    {
        Wire.Require(RetentionWritable && ValidLibraryId(id) && LibraryDigest(planId) && confirm && keepHistoricalVersions is >= 1 and <= 20,
            "Confirma por separado el plan de retención de esta biblioteca.");
        using var producer = HoldDocumentLibraryPublish(id); using var sync = OpenLibraryLock("sync", create: true);
        using var access = OpenLibraryLock("access", cancellation: ct);
        return _store.Read(s =>
        {
            var l = RequireLibrary(s, id); Wire.Require(RetentionActionBlockers(l).Count == 0, "La biblioteca ya no admite retención.");
            using var index = LibraryIndexStore.OpenRetentionWritable(LibraryIndexPath(id));
            var snapshot = index.RetentionState(ct); var previous = index.RetentionReceipt(plan: planId);
            if (previous is not null)
            {
                Wire.Require(previous.State == "Applied" && previous.Library == id && previous.Guard == RetentionGuard(l)
                    && snapshot.Digest == previous.After, "El resultado anterior fue revertido o desplazado; revisa otro plan.");
                VerifyRetentionBackup(previous); return RetentionResult(previous, true);
            }
            var remove = RetentionRedundancies(l, snapshot, keepHistoricalVersions);
            Wire.Require(remove.Count > 0 && planId == RetentionIndexPlanId(l, s.Revision, keepHistoricalVersions, snapshot, remove),
                "El plan quedó obsoleto; no se modificó el índice.");
            Paths.NoLinks(RetentionFolder); Directory.CreateDirectory(RetentionFolder);
            var files = Directory.GetFiles(RetentionFolder); foreach (var saved in files) Paths.NoLinks(saved);
            Wire.Require(files.Length < 16 && files.Sum(f => new FileInfo(f).Length) + 32L * 1024 * 1024 <= 256L * 1024 * 1024,
                "Los respaldos de retención requieren revisión local; no se eliminan automáticamente.");
            var operation = Guid.NewGuid().ToString("N"); var file = RetentionBackupPath(operation);
            index.RetentionBackup(file, ct);
            string sha; using (var input = File.OpenRead(file)) sha = Convert.ToHexStringLower(SHA256.HashData(input));
            var pending = new RetentionOperation(operation, planId, id, RetentionGuard(l), sha, snapshot.Digest, "", "Prepared", remove);
            VerifyRetentionBackup(pending);
            using (var backup = LibraryIndexStore.OpenReadOnly(file, pooling: false)) Wire.Require(backup.RetentionState(ct).Digest == snapshot.Digest, "El respaldo no coincide con el índice revisado.");
            RetentionActionCheckpoint?.Invoke("BackupVerified"); ct.ThrowIfCancellationRequested();
            return RetentionResult(index.ApplyRetention(operation, planId, id, pending.Guard, sha, snapshot, remove, RetentionActionCheckpoint, ct));
        });
    }

    public LibraryRetentionResult RollbackDocumentLibraryRetention(string id, string operation, string planId, bool confirm, CancellationToken ct = default)
    {
        Wire.Require(RetentionWritable && ValidLibraryId(id) && LibraryDigest(planId) && confirm, "Confirma la vista previa de reversión.");
        using var producer = HoldDocumentLibraryPublish(id); using var sync = OpenLibraryLock("sync", create: true);
        using var access = OpenLibraryLock("access", cancellation: ct);
        return _store.Read(s =>
        {
            var l = RequireLibrary(s, id); Wire.Require(RetentionActionBlockers(l).Count == 0, "Hay trabajo o un punto de recuperación que impide revertir.");
            using var index = LibraryIndexStore.OpenRetentionWritable(LibraryIndexPath(id));
            var op = index.RetentionReceipt(operation: operation); Wire.Require(op is not null && op.Library == id && op.Guard == RetentionGuard(l), "Operación ajena o contenido desplazado.");
            var snapshot = index.RetentionState(ct);
            if (op.State == "RolledBack") { Wire.Require(snapshot.Digest == op.Before, "La reversión fue desplazada."); return RetentionResult(op, true); }
            Wire.Require(op.State == "Applied" && planId == RetentionRollbackId(l, s.Revision, snapshot, op), "La revisión de reversión quedó obsoleta.");
            using var backup = LibraryIndexStore.OpenReadOnly(VerifyRetentionBackup(op), pooling: false);
            var before = backup.RetentionState(ct); Wire.Require(before.Digest == op.Before, "El respaldo pertenece a otro corte.");
            return RetentionResult(index.RollbackRetention(op, before, RetentionActionCheckpoint, ct));
        });
    }
}
