using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.RemoteData.Admin;

public sealed record RemoteReadAuditArchivePreview(bool CanArchive, string? PreviewId, string? ActiveSha256,
    string? ArchiveIndexSha256, int EligibleCount, long ArchiveBytes, int PendingCount, int ActiveCount,
    int ArchiveCount, long TotalArchiveBytes, DateTimeOffset? FirstStartedUtc, DateTimeOffset? LastFinishedUtc,
    string? BlockReason);

public sealed record RemoteReadAuditArchiveConfirmRequest(string PreviewId, string ActiveSha256, string? ArchiveIndexSha256);

public sealed record RemoteReadAuditArchiveReceipt(string ArchiveId, string ArchiveSha256, string SourceJournalSha256,
    int RecordCount, long ArchiveBytes, DateTimeOffset ArchivedUtc, string ActiveSha256, int PendingRemaining, bool Recovered);

public sealed record RemoteReadAuditArchiveMetadata(string ArchiveId, string Sha256, string SourceJournalSha256,
    string PreviewId, DateTimeOffset ArchivedUtc, int RecordCount, long Bytes);

public sealed record RemoteReadAuditArchiveList(IReadOnlyList<RemoteReadAuditArchiveMetadata> Items, int Total,
    int Offset, int Limit, string Snapshot, bool HasMore);

public sealed record RemoteReadAuditArchiveRecoveryStatus(bool Required, string? TransactionId, string? Phase,
    string? ArchiveId, string? SourceJournalSha256, string? ArchiveSha256, string? ExpectedActiveSha256,
    string? CurrentJournalSha256, bool CanResume, string? BlockReason, bool LegacyPending,
    IReadOnlyList<string> OrphanArchiveIds);

public sealed record RemoteReadAuditArchiveRecoveryRequest(string TransactionId, string SourceJournalSha256,
    string ArchiveSha256, string ExpectedActiveSha256);

internal enum RemoteReadAuditArchiveFaultPoint
{
    AfterArchiveSealed,
    AfterArchiveIndexPublished,
    AfterActiveJournalSwap
}

/// <summary>Explicit, bounded archiving of completed local read-audit attempts. No file is purged.</summary>
public static class RemoteReadAuditArchiveStore
{
    public const string DirectoryName = "remote-read-audit-archives";
    public const int MaxArchiveCount = 128;
    public const int MaxListPageSize = 50;
    public const long MaxArchiveFileBytes = RemoteReadAuditJournal.MaxBytes;
    public const long MaxTotalArchiveBytes = MaxArchiveCount * MaxArchiveFileBytes;
    private const int MaxIndexBytes = 128 * 1024;
    private const string IndexFileName = "index.json";
    private const string TransactionFileName = "transaction.json";
    private const string TransactionStageName = "transaction.pending";
    private const string IndexStageName = "index.pending";
    private const string ArchivePrefix = "archive-";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record ArchiveIndex(int FormatVersion, List<ArchiveIndexItem> Items);
    private sealed record ArchiveIndexItem(string ArchiveId, string Sha256, string SourceJournalSha256,
        string PreviewId, string TransactionId, string ExpectedActiveSha256, DateTimeOffset ArchivedUtc,
        int RecordCount, long Bytes, int PendingRemaining)
    {
        public RemoteReadAuditArchiveMetadata Public =>
            new(ArchiveId, Sha256, SourceJournalSha256, PreviewId, ArchivedUtc, RecordCount, Bytes);
    }
    private sealed record ArchiveTransaction(int FormatVersion, string TransactionId, string PreviewId,
        string SourceJournalSha256, string? SourceIndexSha256, string ArchiveId, string ArchiveSha256,
        int RecordCount, long ArchiveBytes, DateTimeOffset ArchivedUtc, string ExpectedActiveSha256,
        string ExpectedIndexSha256, int PendingRemaining);
    private sealed record ActiveSnapshot(RemoteReadAuditJournal.Journal Journal, byte[] Bytes, string Sha256, bool Exists);
    private sealed record IndexSnapshot(ArchiveIndex Index, byte[]? Bytes, string? Sha256, bool Exists);
    private sealed record Candidate(ActiveSnapshot Active, IndexSnapshot Index,
        IReadOnlyList<RemoteReadAuditRecord> Eligible, IReadOnlyList<RemoteReadAuditRecord> Pending,
        byte[] ArchiveBytes, string ArchiveSha256, string PreviewId, string BlockReason);

    public static RemoteReadAuditArchivePreview Preview(string stateDirectory)
    {
        var fullState = Path.GetFullPath(stateDirectory);
        try
        {
            EnsureNoUnresolvedOperation(fullState);
            var candidate = BuildCandidate(fullState);
            var archiveCount = candidate.Index.Index.Items.Count;
            var totalBytes = candidate.Index.Index.Items.Sum(item => item.Bytes);
            var reason = candidate.BlockReason;
            if (reason.Length == 0 && candidate.Eligible.Count == 0) reason = "NoCompletedAttempts";
            if (reason.Length == 0 && candidate.ArchiveBytes.LongLength > MaxArchiveFileBytes) reason = "ArchiveFileLimit";
            if (reason.Length == 0 && archiveCount >= MaxArchiveCount) reason = "ArchiveCountLimit";
            if (reason.Length == 0 && totalBytes + candidate.ArchiveBytes.LongLength > MaxTotalArchiveBytes) reason = "ArchiveStorageLimit";
            if (reason.Length == 0 && candidate.Index.Index.Items.Any(item => item.PreviewId == candidate.PreviewId))
                reason = "AlreadyArchived";
            return new(reason.Length == 0, candidate.PreviewId, candidate.Active.Sha256, candidate.Index.Sha256,
                candidate.Eligible.Count, candidate.ArchiveBytes.LongLength, candidate.Pending.Count,
                candidate.Active.Journal.Records.Count, archiveCount, totalBytes,
                candidate.Eligible.Count == 0 ? null : candidate.Eligible.Min(item => item.StartedUtc),
                candidate.Eligible.Count == 0 ? null : candidate.Eligible.Max(item => item.FinishedUtc),
                reason.Length == 0 ? null : reason);
        }
        catch (RemoteReadAuditUnresolvedStageException)
        {
            return BlockedPreview("LegacyPending");
        }
        catch (RemoteReadAuditArchiveUnresolvedException)
        {
            return BlockedPreview("ArchiveRecoveryRequired");
        }
        catch (IOException)
        {
            return BlockedPreview("AuditStorageUnavailable");
        }
        catch (UnauthorizedAccessException)
        {
            return BlockedPreview("AuditStorageUnavailable");
        }
    }

    public static RemoteReadAuditArchiveReceipt Confirm(string stateDirectory, RemoteReadAuditArchiveConfirmRequest request) =>
        Confirm(stateDirectory, request, null);

    internal static RemoteReadAuditArchiveReceipt Confirm(string stateDirectory, RemoteReadAuditArchiveConfirmRequest request,
        Action<RemoteReadAuditArchiveFaultPoint>? faultInjection)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireHash(request.PreviewId, nameof(request.PreviewId));
        RequireHash(request.ActiveSha256, nameof(request.ActiveSha256));
        if (request.ArchiveIndexSha256 is not null) RequireHash(request.ArchiveIndexSha256, nameof(request.ArchiveIndexSha256));

        var state = Path.GetFullPath(stateDirectory);
        if (!Directory.Exists(state)) throw new RemoteReadAuditArchiveConflictException("No hay intentos terminados para archivar.");
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(state);
        using var held = RemoteReadAuditJournal.Acquire(RemoteReadAuditJournal.StatePath(state) + ".lock");
        EnsureNoUnresolvedOperation(state);

        var priorIndex = ReadIndex(state);
        var committed = priorIndex.Index.Items.SingleOrDefault(item => item.PreviewId == request.PreviewId);
        if (committed is not null)
        {
            if (committed.SourceJournalSha256 != request.ActiveSha256)
                throw new RemoteReadAuditArchiveConflictException("La vista previa ya est� archivada con otro origen.");
            var active = ReadRegularFile(RemoteReadAuditJournal.StatePath(state), RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
            if (active is null || Hash(active) != committed.ExpectedActiveSha256)
                throw new RemoteReadAuditArchiveConflictException("El archivo ya figura en el �ndice, pero el diario no coincide con el destino confirmado.");
            VerifyArchiveFile(state, committed);
            return Receipt(committed, recovered: false);
        }

        var candidate = BuildCandidate(state);
        if (!candidate.BlockReason.Equals(string.Empty, StringComparison.Ordinal)
            || candidate.Eligible.Count == 0
            || candidate.PreviewId != request.PreviewId
            || candidate.Active.Sha256 != request.ActiveSha256
            || candidate.Index.Sha256 != request.ArchiveIndexSha256)
            throw new RemoteReadAuditArchiveConflictException(candidate.BlockReason.Length > 0
                ? candidate.BlockReason : "La auditor�a cambi� desde la vista previa; vuelve a revisarla.");
        var preview = PreviewFrom(candidate);
        if (!preview.CanArchive) throw new RemoteReadAuditArchiveConflictException(preview.BlockReason ?? "ArchiveUnavailable");

        var archivedUtc = DateTimeOffset.UtcNow;
        var transactionId = Hash(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N")));
        var expectedActiveBytes = RemoteReadAuditJournal.SerializeJournal(candidate.Pending);
        if (expectedActiveBytes.LongLength > RemoteReadAuditJournal.MaxBytes)
            throw new IOException("El diario activo conservado excede su l�mite.");
        var expectedActiveSha = Hash(expectedActiveBytes);
        var metadata = new ArchiveIndexItem(candidate.ArchiveSha256, candidate.ArchiveSha256,
            candidate.Active.Sha256, candidate.PreviewId, transactionId, expectedActiveSha, archivedUtc,
            candidate.Eligible.Count, candidate.ArchiveBytes.LongLength, candidate.Pending.Count);
        var expectedIndex = new ArchiveIndex(1, candidate.Index.Index.Items.Append(metadata).ToList());
        var expectedIndexBytes = SerializeIndex(expectedIndex);
        if (expectedIndexBytes.LongLength > MaxIndexBytes) throw new IOException("El �ndice de archivos de auditor�a alcanz� su l�mite.");
        var transaction = new ArchiveTransaction(1, transactionId, candidate.PreviewId,
            candidate.Active.Sha256, candidate.Index.Sha256, metadata.ArchiveId, metadata.Sha256,
            metadata.RecordCount, metadata.Bytes, metadata.ArchivedUtc, expectedActiveSha,
            Hash(expectedIndexBytes), candidate.Pending.Count);
        var archiveDirectory = ArchiveDirectory(state);
        Directory.CreateDirectory(archiveDirectory);
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(archiveDirectory);
        WriteDurableNew(TransactionPath(state), SerializeTransaction(transaction));

        var archiveStagePath = ArchiveStagePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        var archivePath = ArchivePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        WriteDurableNew(archiveStagePath, candidate.ArchiveBytes);
        VerifyArchivePayload(ReadRegularFile(archiveStagePath, MaxArchiveFileBytes, missingAllowed: false)!,
            transaction.ArchiveSha256, transaction.RecordCount);
        File.Move(archiveStagePath, archivePath, overwrite: false);
        VerifyArchiveFileForTransaction(state, transaction);
        faultInjection?.Invoke(RemoteReadAuditArchiveFaultPoint.AfterArchiveSealed);

        var indexStagePath = IndexStagePath(state);
        WriteDurableNew(indexStagePath, expectedIndexBytes);
        VerifyHash(indexStagePath, transaction.ExpectedIndexSha256);
        File.Move(indexStagePath, IndexPath(state), overwrite: true);
        faultInjection?.Invoke(RemoteReadAuditArchiveFaultPoint.AfterArchiveIndexPublished);

        var activeStagePath = ActiveStagePath(state, transaction.TransactionId);
        WriteDurableNew(activeStagePath, expectedActiveBytes);
        VerifyHash(activeStagePath, transaction.ExpectedActiveSha256);
        EnsureInitializedMarker(state);
        if (FileOrDirectoryExists(RemoteReadAuditJournal.StatePath(state) + ".pending"))
            throw new RemoteReadAuditArchiveConflictException("Existe un .pending heredado; se conservaron todos los archivos.");
        VerifyArchiveFileForTransaction(state, transaction);
        VerifyHash(IndexPath(state), transaction.ExpectedIndexSha256);
        File.Move(activeStagePath, RemoteReadAuditJournal.StatePath(state), overwrite: true);
        faultInjection?.Invoke(RemoteReadAuditArchiveFaultPoint.AfterActiveJournalSwap);

        VerifyArchiveFileForTransaction(state, transaction);
        VerifyHash(IndexPath(state), transaction.ExpectedIndexSha256);
        VerifyHash(RemoteReadAuditJournal.StatePath(state), transaction.ExpectedActiveSha256);
        DeleteTransactionMarker(state);
        return Receipt(metadata.Public, transaction.ExpectedActiveSha256, transaction.PendingRemaining, recovered: false);
    }
    public static RemoteReadAuditArchiveList List(string stateDirectory, int offset = 0, int limit = 25, string? snapshot = null)
    {
        ValidatePage(offset, limit, snapshot);
        EnsureNoUnresolvedOperation(stateDirectory);
        var index = ReadIndex(stateDirectory);
        EnsureArchiveFilesMatchIndex(stateDirectory, index.Index);
        var sorted = index.Index.Items.OrderByDescending(item => item.ArchivedUtc)
            .ThenBy(item => item.ArchiveId, StringComparer.Ordinal).ToArray();
        var digest = Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { index.Sha256, items = sorted }, Json)));
        if (snapshot is not null && snapshot != digest)
            throw new RemoteReadAuditArchiveConflictException("El listado de archivos cambió; recarga desde la primera página.");
        var items = sorted.Skip(offset).Take(limit).Select(item => item.Public).ToArray();
        return new(items, sorted.Length, offset, limit, digest, offset + items.Length < sorted.Length);
    }

    public static IReadOnlyList<RemoteReadAuditRecord> Read(string stateDirectory, string archiveId)
    {
        RequireHash(archiveId, nameof(archiveId));
        EnsureNoUnresolvedOperation(stateDirectory);
        var index = ReadIndex(stateDirectory);
        var metadata = index.Index.Items.SingleOrDefault(item => item.ArchiveId == archiveId);
        if (metadata is null) throw new KeyNotFoundException("No se encontró ese archivo de auditoría.");
        var records = VerifyArchiveFile(stateDirectory, metadata);
        EnsureNoUnresolvedOperation(stateDirectory);
        var currentIndex = ReadIndex(stateDirectory);
        if (currentIndex.Sha256 != index.Sha256)
            throw new RemoteReadAuditArchiveConflictException("El archivo de auditoría cambió durante la lectura.");
        return records;
    }

    public static RemoteReadAuditArchiveRecoveryStatus RecoveryStatus(string stateDirectory)
    {
        var state = Path.GetFullPath(stateDirectory);
        var activePath = RemoteReadAuditJournal.StatePath(state);
        var activeBytes = ReadRegularFile(activePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
        var currentSha = activeBytes is null ? null : Hash(activeBytes);
        var legacyPending = RegularFileExists(activePath + ".pending");
        var archiveDirectory = ArchiveDirectory(state);
        if (!SafeDirectoryExists(archiveDirectory))
            return new(false, null, null, null, null, null, null, currentSha, false,
                legacyPending ? "LegacyPending" : null, legacyPending, Array.Empty<string>());

        var transactionBytes = ReadRegularFile(TransactionPath(state), MaxIndexBytes, missingAllowed: true);
        IndexSnapshot indexSnapshot;
        try { indexSnapshot = ReadIndex(state); }
        catch (IOException)
        {
            return new(true, null, "Unrecoverable", null, null, null, null, currentSha,
                false, "ArchiveIndexInvalid", legacyPending, Array.Empty<string>());
        }
        var orphanIds = FindOrphanArchiveIds(state, indexSnapshot.Index);
        var indexedIssues = FindIndexedArchiveIssues(state, indexSnapshot.Index);
        if (transactionBytes is null)
        {
            if (indexedIssues.Count > 0)
                return new(true, null, "Unrecoverable", indexedIssues[0], null, null, null, currentSha,
                    false, "ArchiveIndexIntegrityMismatch", legacyPending, orphanIds.Concat(indexedIssues).Distinct(StringComparer.Ordinal).ToArray());
            if (orphanIds.Count > 0 || FileOrDirectoryExists(IndexStagePath(state)) || FileOrDirectoryExists(TransactionStagePath(state)))
                return new(true, null, "Unrecoverable", orphanIds.FirstOrDefault(), null, null, null, currentSha,
                    false, "OrphanArchiveWithoutTransaction", legacyPending, orphanIds);

            var markerAgain = ReadRegularFile(TransactionPath(state), MaxIndexBytes, missingAllowed: true);
            var activeAgainBytes = ReadRegularFile(activePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
            var activeAgainSha = activeAgainBytes is null ? null : Hash(activeAgainBytes);
            var indexAgain = ReadIndex(state);
            if (markerAgain is not null || FileOrDirectoryExists(TransactionStagePath(state))
                || activeAgainSha != currentSha || indexAgain.Sha256 != indexSnapshot.Sha256)
                return new(true, null, "Unrecoverable", null, null, null, null, activeAgainSha,
                    false, "RecoveryStateChanged", legacyPending, orphanIds);
            return new(false, null, null, null, null, null, null, currentSha, false,
                legacyPending ? "LegacyPending" : null, legacyPending, Array.Empty<string>());
        }

        ArchiveTransaction transaction;
        try { transaction = DeserializeTransaction(transactionBytes); }
        catch (IOException)
        {
            return new(true, null, "Unrecoverable", null, null, null, null, currentSha, false,
                "TransactionMarkerInvalid", legacyPending, orphanIds);
        }
        var transactionOrphans = FindOrphanArchiveIds(state, indexSnapshot.Index, transaction.TransactionId);
        var assessment = AssessTransaction(state, transaction, currentSha, indexSnapshot.Sha256);

        var markerAgainBytes = ReadRegularFile(TransactionPath(state), MaxIndexBytes, missingAllowed: true);
        var activeFinalBytes = ReadRegularFile(activePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
        var activeFinalSha = activeFinalBytes is null ? null : Hash(activeFinalBytes);
        var indexFinal = ReadIndex(state);
        if (markerAgainBytes is null)
        {
            if (activeFinalSha == transaction.ExpectedActiveSha256 && indexFinal.Sha256 == transaction.ExpectedIndexSha256)
            {
                try { VerifyArchiveFileForTransaction(state, transaction); }
                catch (IOException)
                {
                    return new(true, transaction.TransactionId, "Unrecoverable", transaction.ArchiveId,
                        transaction.SourceJournalSha256, transaction.ArchiveSha256, transaction.ExpectedActiveSha256,
                        activeFinalSha, false, "ArchiveHashMismatch", legacyPending, transactionOrphans);
                }
                return new(false, null, null, null, null, null, null, activeFinalSha, false,
                    legacyPending ? "LegacyPending" : null, legacyPending, Array.Empty<string>());
            }
            return new(true, transaction.TransactionId, "Unrecoverable", transaction.ArchiveId,
                transaction.SourceJournalSha256, transaction.ArchiveSha256, transaction.ExpectedActiveSha256,
                activeFinalSha, false, "RecoveryStateChanged", legacyPending, transactionOrphans);
        }
        if (Hash(markerAgainBytes) != Hash(transactionBytes) || activeFinalSha != currentSha
            || indexFinal.Sha256 != indexSnapshot.Sha256)
            return new(true, transaction.TransactionId, "Unrecoverable", transaction.ArchiveId,
                transaction.SourceJournalSha256, transaction.ArchiveSha256, transaction.ExpectedActiveSha256,
                activeFinalSha, false, "RecoveryStateChanged", legacyPending, transactionOrphans);

        return new(true, transaction.TransactionId, assessment.Phase, transaction.ArchiveId,
            transaction.SourceJournalSha256, transaction.ArchiveSha256, transaction.ExpectedActiveSha256,
            currentSha, assessment.CanResume, assessment.BlockReason, legacyPending,
            transactionOrphans.Concat(indexedIssues).Distinct(StringComparer.Ordinal).ToArray());
    }
    public static RemoteReadAuditArchiveReceipt Recover(string stateDirectory, RemoteReadAuditArchiveRecoveryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireHash(request.TransactionId, nameof(request.TransactionId));
        RequireHash(request.SourceJournalSha256, nameof(request.SourceJournalSha256));
        RequireHash(request.ArchiveSha256, nameof(request.ArchiveSha256));
        RequireHash(request.ExpectedActiveSha256, nameof(request.ExpectedActiveSha256));
        var state = Path.GetFullPath(stateDirectory);
        if (!Directory.Exists(state)) throw new RemoteReadAuditArchiveConflictException("No hay una transacción local recuperable.");
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(state);
        using var held = RemoteReadAuditJournal.Acquire(RemoteReadAuditJournal.StatePath(state) + ".lock");
        var transactionBytes = ReadRegularFile(TransactionPath(state), MaxIndexBytes, missingAllowed: true)
            ?? throw new RemoteReadAuditArchiveConflictException("No hay una transacción de archivo pendiente.");
        var transaction = DeserializeTransaction(transactionBytes);
        if (transaction.TransactionId != request.TransactionId
            || transaction.SourceJournalSha256 != request.SourceJournalSha256
            || transaction.ArchiveSha256 != request.ArchiveSha256
            || transaction.ExpectedActiveSha256 != request.ExpectedActiveSha256)
            throw new RemoteReadAuditArchiveConflictException("La solicitud de recuperación no coincide con la transacción fijada.");

        var activePath = RemoteReadAuditJournal.StatePath(state);
        var activeBytes = ReadRegularFile(activePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
        var activeSha = activeBytes is null ? null : Hash(activeBytes);
        var index = ReadIndex(state);
        var assessment = AssessTransaction(state, transaction, activeSha, index.Sha256);
        if (!assessment.CanResume)
            throw new RemoteReadAuditArchiveConflictException(assessment.BlockReason ?? "El estado cambió; se conservaron los archivos.");

        if (activeSha == transaction.SourceJournalSha256)
        {
            var source = ReadActiveSnapshot(state, allowPendingStage: false);
            EnsureTransactionMatchesSource(source, transaction);
            EnsureArchiveFile(state, source, transaction);
            EnsureIndexPublished(state, source, transaction);
            EnsureActiveSwapped(state, source, transaction);
        }
        else if (activeSha == transaction.ExpectedActiveSha256)
        {
            EnsureArchiveIsPublished(state, transaction);
            EnsureIndexIsPublished(state, transaction);
            VerifyHash(activePath, transaction.ExpectedActiveSha256);
        }
        else
        {
            throw new RemoteReadAuditArchiveConflictException("El SHA del diario activo difiere de origen y destino; no se modificó ningún archivo.");
        }

        VerifyHash(ArchivePath(state, transaction.SourceJournalSha256, transaction.ArchiveId), transaction.ArchiveSha256);
        VerifyHash(IndexPath(state), transaction.ExpectedIndexSha256);
        VerifyHash(activePath, transaction.ExpectedActiveSha256);
        DeleteTransactionMarker(state);
        var metadata = ReadIndex(state).Index.Items.Single(item => item.ArchiveId == transaction.ArchiveId);
        return Receipt(metadata, recovered: true);
    }

    internal static void EnsureNoUnresolvedOperation(string stateDirectory)
    {
        var state = Path.GetFullPath(stateDirectory);
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(state);
        var directory = ArchiveDirectory(state);
        if (!SafeDirectoryExists(directory)) return;
        if (FileOrDirectoryExists(TransactionPath(state)) || FileOrDirectoryExists(TransactionStagePath(state)))
            throw new RemoteReadAuditArchiveUnresolvedException();
        var index = ReadIndex(state);
        if (FileOrDirectoryExists(IndexStagePath(state))) throw new RemoteReadAuditArchiveUnresolvedException();
        try { EnsureArchiveFilesMatchIndex(state, index.Index); }
        catch (IOException) { throw new RemoteReadAuditArchiveUnresolvedException(); }
    }

    private static Candidate BuildCandidate(string state)
    {
        var active = ReadActiveSnapshot(state, allowPendingStage: false);
        var index = ReadIndex(state);
        var records = active.Journal.Records;
        var eligible = records.Where(item => item.Status != "pending").ToArray();
        var pending = records.Where(item => item.Status == "pending").ToArray();
        var archiveBytes = RemoteReadAuditJournal.SerializeJournal(eligible);
        var archiveSha = Hash(archiveBytes);
        var previewId = PreviewDigest(active.Sha256, index.Sha256, archiveSha, eligible);
        var reason = string.Empty;
        if (eligible.Length == 0) reason = "NoCompletedAttempts";
        else if (archiveBytes.LongLength > MaxArchiveFileBytes) reason = "ArchiveFileLimit";
        else if (index.Index.Items.Count >= MaxArchiveCount) reason = "ArchiveCountLimit";
        else if (index.Index.Items.Sum(item => item.Bytes) + archiveBytes.LongLength > MaxTotalArchiveBytes)
            reason = "ArchiveStorageLimit";
        else if (index.Index.Items.Any(item => item.PreviewId == previewId)) reason = "AlreadyArchived";
        return new(active, index, eligible, pending, archiveBytes, archiveSha, previewId, reason);
    }

    private static RemoteReadAuditArchivePreview PreviewFrom(Candidate candidate)
    {
        var totalBytes = candidate.Index.Index.Items.Sum(item => item.Bytes);
        return new(candidate.BlockReason.Length == 0, candidate.PreviewId, candidate.Active.Sha256,
            candidate.Index.Sha256, candidate.Eligible.Count, candidate.ArchiveBytes.LongLength,
            candidate.Pending.Count, candidate.Active.Journal.Records.Count, candidate.Index.Index.Items.Count,
            totalBytes, candidate.Eligible.Count == 0 ? null : candidate.Eligible.Min(item => item.StartedUtc),
            candidate.Eligible.Count == 0 ? null : candidate.Eligible.Max(item => item.FinishedUtc),
            candidate.BlockReason.Length == 0 ? null : candidate.BlockReason);
    }

    private static ActiveSnapshot ReadActiveSnapshot(string state, bool allowPendingStage)
    {
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(state);
        var path = RemoteReadAuditJournal.StatePath(state);
        if (!allowPendingStage && FileOrDirectoryExists(path + ".pending"))
            throw new RemoteReadAuditUnresolvedStageException();
        var bytes = ReadRegularFile(path, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
        if (bytes is null)
        {
            if (RegularFileExists(path + ".initialized")) throw new IOException("Falta el diario de lecturas inicializado.");
            var empty = RemoteReadAuditJournal.SerializeJournal(Array.Empty<RemoteReadAuditRecord>());
            return new(new RemoteReadAuditJournal.Journal(1, []), empty, Hash(empty), false);
        }
        var journal = RemoteReadAuditJournal.DeserializeJournal(bytes);
        return new(journal, bytes, Hash(bytes), true);
    }

    private static IndexSnapshot ReadIndex(string state)
    {
        var directory = ArchiveDirectory(state);
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(state);
        if (!SafeDirectoryExists(directory)) return new(new ArchiveIndex(1, []), null, null, false);
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(directory);
        var path = IndexPath(state);
        var bytes = ReadRegularFile(path, MaxIndexBytes, missingAllowed: true);
        if (bytes is null) return new(new ArchiveIndex(1, []), null, null, false);
        ArchiveIndex? index;
        try { index = JsonSerializer.Deserialize<ArchiveIndex>(bytes, Json); }
        catch (JsonException ex) { throw new IOException("El índice local de archivos de auditoría no es válido.", ex); }
        if (!ValidIndex(index)) throw new IOException("El índice local de archivos de auditoría no es válido.");
        return new(index!, bytes, Hash(bytes), true);
    }

    private static bool ValidIndex(ArchiveIndex? index)
    {
        if (index is not { FormatVersion: 1, Items.Count: <= MaxArchiveCount }) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var previews = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        foreach (var item in index.Items)
        {
            if (item is null || !Hex(item.ArchiveId) || !Hex(item.Sha256) || item.ArchiveId != item.Sha256
                || !Hex(item.SourceJournalSha256) || !Hex(item.PreviewId) || !Hex(item.TransactionId)
                || !Hex(item.ExpectedActiveSha256) || item.PendingRemaining is < 0 or > RemoteReadAuditJournal.RecordLimit
                || item.ArchivedUtc == default
                || item.ArchivedUtc.Offset != TimeSpan.Zero || item.RecordCount is < 1 or > RemoteReadAuditJournal.RecordLimit
                || item.Bytes is < 1 or > MaxArchiveFileBytes || !ids.Add(item.ArchiveId) || !previews.Add(item.PreviewId)) return false;
            totalBytes += item.Bytes;
            if (totalBytes > MaxTotalArchiveBytes) return false;
        }
        return true;
    }

    private static void EnsureArchiveFilesMatchIndex(string state, ArchiveIndex index)
    {
        var directory = ArchiveDirectory(state);
        if (!SafeDirectoryExists(directory))
        {
            if (index.Items.Count != 0) throw new IOException("Faltan archivos de auditoría sellados.");
            return;
        }
        var expected = new HashSet<string>(StringComparer.Ordinal) { IndexFileName };
        foreach (var item in index.Items)
        {
            var path = ArchivePath(state, item.SourceJournalSha256, item.ArchiveId);
            expected.Add(Path.GetFileName(path));
            var length = RegularFileLength(path, missingAllowed: true);
            if (length is null || length.Value != item.Bytes)
                throw new IOException("Falta o cambió un archivo de auditoría sellado.");
        }
        var entries = Directory.EnumerateFileSystemEntries(directory).Take(MaxArchiveCount + 6).ToArray();
        if (entries.Length > MaxArchiveCount + 5) throw new IOException("El directorio de archivos de auditoría excedió su límite.");
        foreach (var entry in entries)
        {
            var name = Path.GetFileName(entry);
            if (expected.Contains(name)) continue;
            if (name == TransactionFileName || name == TransactionStageName || name == IndexStageName) continue;
            throw new IOException("Hay un archivo de auditoría huérfano pendiente de recuperación.");
        }
        if (entries.Count(entry => Path.GetFileName(entry).StartsWith(ArchivePrefix, StringComparison.Ordinal)) > MaxArchiveCount)
            throw new IOException("El directorio de archivos de auditoría excedió su límite.");
    }

    private static List<string> FindIndexedArchiveIssues(string state, ArchiveIndex index, string? ignoreArchiveId = null)
    {
        var issues = new List<string>();
        var directory = ArchiveDirectory(state);
        try
        {
            if (!SafeDirectoryExists(directory))
            {
                return index.Items.Where(item => item.ArchiveId != ignoreArchiveId)
                    .Select(item => item.ArchiveId).ToList();
            }
            foreach (var item in index.Items)
            {
                if (item.ArchiveId == ignoreArchiveId) continue;
                var path = ArchivePath(state, item.SourceJournalSha256, item.ArchiveId);
                try
                {
                    var length = RegularFileLength(path, missingAllowed: true);
                    if (length is null || length.Value != item.Bytes) issues.Add(item.ArchiveId);
                }
                catch (IOException) { issues.Add(item.ArchiveId); }
            }
        }
        catch (IOException)
        {
            return index.Items.Where(item => item.ArchiveId != ignoreArchiveId)
                .Select(item => item.ArchiveId).DefaultIfEmpty("unknown-file").ToList();
        }
        return issues.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }
    private static List<string> FindOrphanArchiveIds(string state, ArchiveIndex index, string? transactionId = null)
    {
        var directory = ArchiveDirectory(state);
        if (!SafeDirectoryExists(directory)) return [];
        var expected = index.Items.Select(item => Path.GetFileName(ArchivePath(state, item.SourceJournalSha256, item.ArchiveId)))
            .ToHashSet(StringComparer.Ordinal);
        var entries = Directory.EnumerateFileSystemEntries(directory).Take(MaxArchiveCount + 6).ToArray();
        if (entries.Length > MaxArchiveCount + 5) return ["directory-limit"];
        var ids = new List<string>();
        foreach (var entry in entries)
        {
            var name = Path.GetFileName(entry);
            if (expected.Contains(name) || name is IndexFileName or TransactionFileName or TransactionStageName or IndexStageName) continue;
            if (transactionId is not null && name == "active-" + transactionId + ".staging") continue;
            if (TryParseArchiveName(name, out _, out var archiveId)) ids.Add(archiveId);
            else ids.Add("unknown-file");
        }
        return ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    private static (bool CanResume, string Phase, string? BlockReason) AssessTransaction(string state,
        ArchiveTransaction transaction, string? currentSha, string? currentIndexSha)
    {
        if (!ValidTransaction(transaction)) return (false, "Unrecoverable", "TransactionMarkerInvalid");
        var journalPath = RemoteReadAuditJournal.StatePath(state);
        if (FileOrDirectoryExists(journalPath + ".pending"))
            return (false, "Unrecoverable", "LegacyPendingDuringArchiveTransaction");

        try
        {
            var activeIsSource = currentSha == transaction.SourceJournalSha256;
            var activeIsTarget = currentSha == transaction.ExpectedActiveSha256;
            if (!activeIsSource && !activeIsTarget)
                return (false, "Unrecoverable", "ActiveJournalHashMismatch");
            var indexIsSource = currentIndexSha == transaction.SourceIndexSha256;
            var indexIsTarget = currentIndexSha == transaction.ExpectedIndexSha256;
            if (!indexIsSource && !indexIsTarget)
                return (false, "Unrecoverable", "ArchiveIndexHashMismatch");
            if (activeIsTarget && indexIsSource)
                return (false, "Unrecoverable", "UnreachableActiveBeforeArchiveIndex");

            var activeStagePath = ActiveStagePath(state, transaction.TransactionId);
            var indexStagePath = IndexStagePath(state);
            var activeStage = ReadRegularFile(activeStagePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
            var indexStage = ReadRegularFile(indexStagePath, MaxIndexBytes, missingAllowed: true);
            var finalPath = ArchivePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
            var stagePath = ArchiveStagePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
            var final = ReadRegularFile(finalPath, MaxArchiveFileBytes, missingAllowed: true);
            var archiveStage = ReadRegularFile(stagePath, MaxArchiveFileBytes, missingAllowed: true);

            if (activeStage is not null && Hash(activeStage) != transaction.ExpectedActiveSha256)
                return (false, "Unrecoverable", "ActiveStageHashMismatch");
            if (indexStage is not null && Hash(indexStage) != transaction.ExpectedIndexSha256)
                return (false, "Unrecoverable", "IndexStageHashMismatch");
            if (final is not null && (Hash(final) != transaction.ArchiveSha256 || final.LongLength != transaction.ArchiveBytes))
                return (false, "Unrecoverable", "ArchiveHashMismatch");
            if (archiveStage is not null && (Hash(archiveStage) != transaction.ArchiveSha256 || archiveStage.LongLength != transaction.ArchiveBytes))
                return (false, "Unrecoverable", "ArchiveStageHashMismatch");
            if (final is not null && archiveStage is not null)
                return (false, "Unrecoverable", "DuplicateArchiveStage");
            if (activeIsTarget && activeStage is not null)
                return (false, "Unrecoverable", "ActiveStageAfterSwap");
            if (indexIsTarget && indexStage is not null)
                return (false, "Unrecoverable", "IndexStageAfterPublish");

            var index = ReadIndex(state);
            if (index.Sha256 != currentIndexSha)
                return (false, "Unrecoverable", "ArchiveIndexChangedDuringAssessment");
            if (indexIsSource)
            {
                var expectedIndex = new ArchiveIndex(1, index.Index.Items.Append(MetadataFrom(transaction)).ToList());
                var expectedBytes = SerializeIndex(expectedIndex);
                if (Hash(expectedBytes) != transaction.ExpectedIndexSha256 || expectedBytes.LongLength > MaxIndexBytes)
                    return (false, "Unrecoverable", "ExpectedIndexDerivationMismatch");
                if (indexStage is not null && Hash(indexStage) != transaction.ExpectedIndexSha256)
                    return (false, "Unrecoverable", "IndexStageHashMismatch");
            }
            else
            {
                if (!IndexContainsTransaction(index.Index, transaction))
                    return (false, "Unrecoverable", "ExpectedIndexContentsMismatch");
                var sourceItems = index.Index.Items.Where(item => item.ArchiveId != transaction.ArchiveId).ToList();
                var derivedSourceSha = sourceItems.Count == 0 ? null : Hash(SerializeIndex(new ArchiveIndex(1, sourceItems)));
                if (derivedSourceSha != transaction.SourceIndexSha256)
                    return (false, "Unrecoverable", "SourceIndexDerivationMismatch");
            }

            IReadOnlyList<string> indexedIssues = FindIndexedArchiveIssues(state, index.Index,
                activeIsSource ? transaction.ArchiveId : null);
            if (indexedIssues.Count > 0)
                return (false, "Unrecoverable", "ArchiveIndexIntegrityMismatch");

            if (activeIsTarget)
            {
                if (final is null) return (false, "Unrecoverable", "ArchiveMissingAfterActiveSwap");
                VerifyArchivePayload(final, transaction.ArchiveSha256, transaction.RecordCount);
                return (true, "ActiveJournalSwapped", null);
            }

            var source = ReadActiveSnapshot(state, allowPendingStage: false);
            EnsureTransactionMatchesSource(source, transaction);
            if (final is not null) VerifyArchivePayload(final, transaction.ArchiveSha256, transaction.RecordCount);
            if (archiveStage is not null) VerifyArchivePayload(archiveStage, transaction.ArchiveSha256, transaction.RecordCount);
            if (activeStage is not null)
            {
                var expectedActive = RemoteReadAuditJournal.SerializeJournal(source.Journal.Records.Where(item => item.Status == "pending"));
                if (Hash(expectedActive) != transaction.ExpectedActiveSha256)
                    return (false, "Unrecoverable", "ExpectedActiveDerivationMismatch");
            }
            if (indexIsTarget) return (true, "ArchiveIndexPublished", null);
            if (final is not null || archiveStage is not null) return (true, "ArchiveSealed", null);
            return (true, "Prepared", null);
        }
        catch (IOException ex)
        {
            var reason = ex.Message.Contains("sellado", StringComparison.OrdinalIgnoreCase)
                ? "ArchiveHashMismatch" : "TransactionStateInvalid";
            return (false, "Unrecoverable", reason);
        }
    }
    private static void EnsureTransactionMatchesSource(ActiveSnapshot source, ArchiveTransaction transaction)
    {
        if (source.Sha256 != transaction.SourceJournalSha256)
            throw new RemoteReadAuditArchiveConflictException("El SHA del diario activo cambió; se conservaron los archivos.");
        var eligible = source.Journal.Records.Where(item => item.Status != "pending").ToArray();
        var pending = source.Journal.Records.Where(item => item.Status == "pending").ToArray();
        var archiveBytes = RemoteReadAuditJournal.SerializeJournal(eligible);
        var activeBytes = RemoteReadAuditJournal.SerializeJournal(pending);
        if (eligible.Length != transaction.RecordCount || Hash(archiveBytes) != transaction.ArchiveSha256
            || Hash(activeBytes) != transaction.ExpectedActiveSha256 || pending.Length != transaction.PendingRemaining)
            throw new RemoteReadAuditArchiveConflictException("El origen ya no coincide con la selección sellada.");
    }

    private static void EnsureArchiveFile(string state, ActiveSnapshot source, ArchiveTransaction transaction)
    {
        var finalPath = ArchivePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        var stagePath = ArchiveStagePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        var final = ReadRegularFile(finalPath, MaxArchiveFileBytes, missingAllowed: true);
        var stage = ReadRegularFile(stagePath, MaxArchiveFileBytes, missingAllowed: true);
        if (final is not null)
        {
            VerifyArchivePayload(final, transaction.ArchiveSha256, transaction.RecordCount);
            if (stage is not null) throw new RemoteReadAuditArchiveConflictException("Hay un archivo de etapa adicional; se conservaron todos los bytes.");
            return;
        }
        if (stage is not null)
        {
            VerifyArchivePayload(stage, transaction.ArchiveSha256, transaction.RecordCount);
            File.Move(stagePath, finalPath, overwrite: false);
            return;
        }
        var expected = RemoteReadAuditJournal.SerializeJournal(source.Journal.Records.Where(item => item.Status != "pending"));
        VerifyArchivePayload(expected, transaction.ArchiveSha256, transaction.RecordCount);
        WriteDurableNew(stagePath, expected);
        VerifyArchivePayload(ReadRegularFile(stagePath, MaxArchiveFileBytes, missingAllowed: false)!, transaction.ArchiveSha256, transaction.RecordCount);
        File.Move(stagePath, finalPath, overwrite: false);
    }

    private static void EnsureIndexPublished(string state, ActiveSnapshot source, ArchiveTransaction transaction)
    {
        var index = ReadIndex(state);
        if (index.Sha256 == transaction.ExpectedIndexSha256)
        {
            EnsureIndexIsPublished(state, transaction);
            return;
        }
        if (index.Sha256 != transaction.SourceIndexSha256)
            throw new RemoteReadAuditArchiveConflictException("El SHA del índice de archivos difiere; se conservaron los archivos.");
        var metadata = MetadataFrom(transaction);
        var expectedIndex = new ArchiveIndex(1, index.Index.Items.Append(metadata).ToList());
        var expectedBytes = SerializeIndex(expectedIndex);
        VerifyPayload(expectedBytes, transaction.ExpectedIndexSha256, MaxIndexBytes, "índice");
        var stagePath = IndexStagePath(state);
        var existingStage = ReadRegularFile(stagePath, MaxIndexBytes, missingAllowed: true);
        if (existingStage is not null)
        {
            VerifyPayload(existingStage, transaction.ExpectedIndexSha256, MaxIndexBytes, "índice en etapa");
        }
        else WriteDurableNew(stagePath, expectedBytes);
        File.Move(stagePath, IndexPath(state), overwrite: true);
    }

    private static void EnsureActiveSwapped(string state, ActiveSnapshot source, ArchiveTransaction transaction)
    {
        var activePath = RemoteReadAuditJournal.StatePath(state);
        if (FileOrDirectoryExists(activePath + ".pending"))
            throw new RemoteReadAuditArchiveConflictException("Existe un .pending heredado; se conservaron todos los archivos.");
        var current = ReadRegularFile(activePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
        if (current is null || Hash(current) != transaction.SourceJournalSha256)
            throw new RemoteReadAuditArchiveConflictException("El SHA del diario activo difiere; se conservaron los archivos.");
        var expectedActive = RemoteReadAuditJournal.SerializeJournal(source.Journal.Records.Where(item => item.Status == "pending"));
        VerifyPayload(expectedActive, transaction.ExpectedActiveSha256, RemoteReadAuditJournal.MaxBytes, "diario activo");
        var stagePath = ActiveStagePath(state, transaction.TransactionId);
        var existingStage = ReadRegularFile(stagePath, RemoteReadAuditJournal.MaxBytes, missingAllowed: true);
        if (existingStage is not null)
        {
            VerifyPayload(existingStage, transaction.ExpectedActiveSha256, RemoteReadAuditJournal.MaxBytes, "diario activo en etapa");
        }
        else WriteDurableNew(stagePath, expectedActive);
        EnsureInitializedMarker(state);
        VerifyArchiveFileForTransaction(state, transaction);
        VerifyHash(IndexPath(state), transaction.ExpectedIndexSha256);
        File.Move(stagePath, activePath, overwrite: true);
    }
    private static void EnsureArchiveIsPublished(string state, ArchiveTransaction transaction)
    {
        var finalPath = ArchivePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        var stagePath = ArchiveStagePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        var final = ReadRegularFile(finalPath, MaxArchiveFileBytes, missingAllowed: true);
        var stage = ReadRegularFile(stagePath, MaxArchiveFileBytes, missingAllowed: true);
        if (final is not null && stage is not null)
            throw new RemoteReadAuditArchiveConflictException("Hay un archivo sellado y una etapa adicional; se conservaron todos los bytes.");
        if (final is null)
        {
            if (stage is null) throw new RemoteReadAuditArchiveConflictException("Falta el archivo sellado; se conservaron los archivos.");
            VerifyArchivePayload(stage, transaction.ArchiveSha256, transaction.RecordCount);
            File.Move(stagePath, finalPath, overwrite: false);
        }
        VerifyArchiveFileForTransaction(state, transaction);
    }
    private static void EnsureIndexIsPublished(string state, ArchiveTransaction transaction)
    {
        var indexBytes = ReadRegularFile(IndexPath(state), MaxIndexBytes, missingAllowed: true);
        if (indexBytes is null || Hash(indexBytes) != transaction.ExpectedIndexSha256)
            throw new RemoteReadAuditArchiveConflictException("El índice sellado no coincide con la transacción.");
        var index = DeserializeIndex(indexBytes);
        if (!index.Items.Any(item => item.ArchiveId == transaction.ArchiveId && item.Sha256 == transaction.ArchiveSha256
            && item.SourceJournalSha256 == transaction.SourceJournalSha256 && item.PreviewId == transaction.PreviewId))
            throw new RemoteReadAuditArchiveConflictException("El índice no contiene el archivo esperado.");
    }

    private static IReadOnlyList<RemoteReadAuditRecord> VerifyArchiveFile(string state, ArchiveIndexItem metadata)
    {
        var bytes = ReadRegularFile(ArchivePath(state, metadata.SourceJournalSha256, metadata.ArchiveId), MaxArchiveFileBytes, missingAllowed: false)!;
        VerifyArchivePayload(bytes, metadata.Sha256, metadata.RecordCount);
        if (bytes.LongLength != metadata.Bytes) throw new IOException("El tamaño del archivo sellado cambió.");
        return RemoteReadAuditJournal.DeserializeJournal(bytes).Records;
    }

    private static void VerifyArchiveFileForTransaction(string state, ArchiveTransaction transaction)
    {
        var path = ArchivePath(state, transaction.SourceJournalSha256, transaction.ArchiveId);
        var bytes = ReadRegularFile(path, MaxArchiveFileBytes, missingAllowed: false)!;
        if (bytes.LongLength != transaction.ArchiveBytes)
            throw new IOException("El tama�o del archivo sellado difiere de la transacci�n.");
        VerifyArchivePayload(bytes, transaction.ArchiveSha256, transaction.RecordCount);
    }

    private static bool IndexContainsTransaction(ArchiveIndex index, ArchiveTransaction transaction)
    {
        var item = index.Items.SingleOrDefault(entry => entry.ArchiveId == transaction.ArchiveId);
        return item is not null
            && item.Sha256 == transaction.ArchiveSha256
            && item.SourceJournalSha256 == transaction.SourceJournalSha256
            && item.PreviewId == transaction.PreviewId
            && item.TransactionId == transaction.TransactionId
            && item.ExpectedActiveSha256 == transaction.ExpectedActiveSha256
            && item.ArchivedUtc == transaction.ArchivedUtc
            && item.RecordCount == transaction.RecordCount
            && item.Bytes == transaction.ArchiveBytes
            && item.PendingRemaining == transaction.PendingRemaining;
    }
    private static void VerifyArchivePayload(byte[] bytes, string sha256, int recordCount)
    {
        VerifyPayload(bytes, sha256, MaxArchiveFileBytes, "archivo sellado");
        var journal = RemoteReadAuditJournal.DeserializeJournal(bytes);
        if (journal.Records.Count != recordCount || journal.Records.Count == 0
            || journal.Records.Any(item => item.Status == "pending"))
            throw new IOException("El archivo sellado no contiene exactamente intentos terminados.");
    }

    private static ArchiveIndex DeserializeIndex(byte[] bytes)
    {
        ArchiveIndex? index;
        try { index = JsonSerializer.Deserialize<ArchiveIndex>(bytes, Json); }
        catch (JsonException ex) { throw new IOException("El índice local de archivos de auditoría no es válido.", ex); }
        if (!ValidIndex(index)) throw new IOException("El índice local de archivos de auditoría no es válido.");
        return index!;
    }

    private static ArchiveTransaction DeserializeTransaction(byte[] bytes)
    {
        ArchiveTransaction? transaction;
        try { transaction = JsonSerializer.Deserialize<ArchiveTransaction>(bytes, Json); }
        catch (JsonException ex) { throw new IOException("La transacción de archivos de auditoría no es válida.", ex); }
        if (!ValidTransaction(transaction)) throw new IOException("La transacción de archivos de auditoría no es válida.");
        return transaction!;
    }

    private static bool ValidTransaction(ArchiveTransaction? item) => item is { FormatVersion: 1 }
        && Hex(item.TransactionId) && Hex(item.PreviewId) && Hex(item.SourceJournalSha256)
        && (item.SourceIndexSha256 is null || Hex(item.SourceIndexSha256))
        && Hex(item.ArchiveId) && item.ArchiveId == item.ArchiveSha256 && Hex(item.ArchiveSha256)
        && item.RecordCount is >= 1 and <= RemoteReadAuditJournal.RecordLimit
        && item.ArchiveBytes is >= 1 and <= MaxArchiveFileBytes && item.ArchivedUtc != default
        && item.ArchivedUtc.Offset == TimeSpan.Zero && Hex(item.ExpectedActiveSha256) && Hex(item.ExpectedIndexSha256)
        && item.PendingRemaining is >= 0 and <= RemoteReadAuditJournal.RecordLimit;

    private static ArchiveIndex DeserializeIndexForTransaction(string state, ArchiveTransaction transaction)
    {
        var index = ReadIndex(state);
        if (index.Sha256 == transaction.SourceIndexSha256) return index.Index;
        if (index.Sha256 == transaction.ExpectedIndexSha256)
        {
            var metadata = index.Index.Items.SingleOrDefault(item => item.ArchiveId == transaction.ArchiveId);
            if (metadata is not null) return index.Index;
        }
        throw new RemoteReadAuditArchiveConflictException("El índice actual no coincide con el origen ni el destino de la transacción.");
    }

    private static ArchiveIndexItem MetadataFrom(ArchiveTransaction transaction) =>
        new(transaction.ArchiveId, transaction.ArchiveSha256, transaction.SourceJournalSha256,
            transaction.PreviewId, transaction.TransactionId, transaction.ExpectedActiveSha256,
            transaction.ArchivedUtc, transaction.RecordCount, transaction.ArchiveBytes, transaction.PendingRemaining);

    private static RemoteReadAuditArchiveReceipt Receipt(ArchiveIndexItem item, bool recovered) =>
        new(item.ArchiveId, item.Sha256, item.SourceJournalSha256, item.RecordCount, item.Bytes,
            item.ArchivedUtc, item.ExpectedActiveSha256, item.PendingRemaining, recovered);
    private static RemoteReadAuditArchiveReceipt Receipt(RemoteReadAuditArchiveMetadata metadata,
        string activeSha256, int pendingRemaining, bool recovered) =>
        new(metadata.ArchiveId, metadata.Sha256, metadata.SourceJournalSha256, metadata.RecordCount,
            metadata.Bytes, metadata.ArchivedUtc, activeSha256, pendingRemaining, recovered);

    private static RemoteReadAuditArchivePreview BlockedPreview(string reason) =>
        new(false, null, null, null, 0, 0, 0, 0, 0, 0, null, null, reason);

    private static string PreviewDigest(string activeSha, string? indexSha, string archiveSha,
        IReadOnlyList<RemoteReadAuditRecord> eligible) => Hash(Encoding.UTF8.GetBytes(
            "remote-read-archive-preview-v1\n" + activeSha + "\n" + (indexSha ?? "none") + "\n" + archiveSha + "\n"
            + string.Join('\n', eligible.Select(item => item.AttemptId))));

    private static string ArchiveDirectory(string state) => Path.Combine(Path.GetFullPath(state), DirectoryName);
    private static string IndexPath(string state) => Path.Combine(ArchiveDirectory(state), IndexFileName);
    private static string TransactionPath(string state) => Path.Combine(ArchiveDirectory(state), TransactionFileName);
    private static string TransactionStagePath(string state) => Path.Combine(ArchiveDirectory(state), TransactionStageName);
    private static string IndexStagePath(string state) => Path.Combine(ArchiveDirectory(state), IndexStageName);
    private static string ActiveStagePath(string state, string transactionId) =>
        Path.Combine(ArchiveDirectory(state), "active-" + transactionId + ".staging");
    private static string ArchivePath(string state, string sourceSha, string archiveId) =>
        Path.Combine(ArchiveDirectory(state), ArchivePrefix + sourceSha + "-" + archiveId + ".json");
    private static string ArchiveStagePath(string state, string sourceSha, string archiveId) =>
        Path.Combine(ArchiveDirectory(state), ArchivePrefix + sourceSha + "-" + archiveId + ".staging");

    private static byte[] SerializeIndex(ArchiveIndex index) => JsonSerializer.SerializeToUtf8Bytes(index, Json);
    private static byte[] SerializeTransaction(ArchiveTransaction transaction) => JsonSerializer.SerializeToUtf8Bytes(transaction, Json);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool Hex(string value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void RequireHash(string value, string name)
    {
        if (!Hex(value)) throw new ArgumentException("Se requiere una huella SHA-256 en minúsculas.", name);
    }

    private static void ValidatePage(int offset, int limit, string? snapshot)
    {
        if (offset is < 0 or > MaxArchiveCount || limit is < 1 or > MaxListPageSize)
            throw new ArgumentOutOfRangeException(nameof(offset), "La página está fuera del límite.");
        if (offset > 0 && snapshot is null || snapshot is not null && !Hex(snapshot))
            throw new ArgumentException("La página requiere una instantánea SHA-256 válida.", nameof(snapshot));
    }

    private static void VerifyPayload(byte[] bytes, string expectedSha, long maxBytes, string description)
    {
        if (bytes.LongLength > maxBytes || Hash(bytes) != expectedSha)
            throw new IOException("El hash o tamaño del " + description + " no coincide.");
    }

    private static void VerifyHash(string path, string expectedSha)
    {
        var bytes = ReadRegularFile(path, Math.Max(MaxIndexBytes, MaxArchiveFileBytes), missingAllowed: false)!;
        if (Hash(bytes) != expectedSha) throw new IOException("Una huella de transacción de auditoría no coincide.");
    }

    private static void WriteDurableNew(string path, byte[] bytes)
    {
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(bytes);
        stream.Flush(true);
    }

    private static long? RegularFileLength(string path, bool missingAllowed)
    {
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception ex) when (missingAllowed && (ex is FileNotFoundException or DirectoryNotFoundException)) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("El almac�n de auditor�a requiere archivos regulares.");
        return new FileInfo(path).Length;
    }
    private static byte[]? ReadRegularFile(string path, long maxBytes, bool missingAllowed)
    {
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception ex) when (missingAllowed && (ex is FileNotFoundException or DirectoryNotFoundException)) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("El almacén de auditoría requiere archivos regulares.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > maxBytes) throw new IOException("Un archivo del almacén de auditoría excede su límite.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static bool RegularFileExists(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("El almacén de auditoría requiere archivos regulares.");
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static bool FileOrDirectoryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static bool SafeDirectoryExists(string path)
    {
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
        if (!Directory.Exists(path))
        {
            if (File.Exists(path)) throw new IOException("La ruta del almacén de auditoría no es un directorio.");
            return false;
        }
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("La ruta del almacén de auditoría no es segura.");
        return true;
    }

    private static void EnsureInitializedMarker(string state)
    {
        var marker = RemoteReadAuditJournal.StatePath(state) + ".initialized";
        if (RemoteReadAuditJournal.IsRegularFile(marker)) return;
        WriteDurableNew(marker, Encoding.UTF8.GetBytes("RAG remote read audit v1"));
    }

    private static void DeleteTransactionMarker(string state)
    {
        var path = TransactionPath(state);
        if (!RemoteReadAuditJournal.IsRegularFile(path)) throw new IOException("Falta el marcador de transacción de auditoría.");
        File.Delete(path);
    }

    private static bool TryParseArchiveName(string name, out string sourceSha, out string archiveId)
    {
        sourceSha = archiveId = string.Empty;
        if (!name.StartsWith(ArchivePrefix, StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal)) return false;
        var body = name.Substring(ArchivePrefix.Length, name.Length - ArchivePrefix.Length - ".json".Length);
        if (body.Length != 129 || body[64] != '-') return false;
        sourceSha = body[..64]; archiveId = body[65..];
        return Hex(sourceSha) && Hex(archiveId);
    }
}

public sealed class RemoteReadAuditArchiveConflictException(string message) : IOException(message);
public sealed class RemoteReadAuditArchiveUnresolvedException()
    : IOException("La transacción de archivo de auditoría requiere recuperación explícita.");
