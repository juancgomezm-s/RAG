using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public sealed record RemoteReadAuditRecord(string AttemptId, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc,
    string? ProfileId, long? ProfileRevision, string? ProviderId, string? CatalogId, int? CatalogRevision, string? QueryId,
    string Action, string? Operation, string Status, string? Reason, string? Detail, int? RowCount, int? BytesRead);

public sealed class RemoteReadAuditUnresolvedStageException()
    : IOException("La auditoría local tiene una escritura sin resolver.");

internal sealed class RemoteReadAuditUnavailableException(Exception inner)
    : IOException("No se pudo guardar el intento en la auditoría local.", inner);

/// <summary>One committed row per attempt, with an explicit pending state until its outcome is durable.</summary>
public static class RemoteReadAuditJournal
{
    public const string JournalFileName = "remote-read-audit.json";
    public const int RecordLimit = 4096;
    internal const int MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    internal sealed record Journal(int FormatVersion, List<RemoteReadAuditRecord> Records);

    public static IReadOnlyList<RemoteReadAuditRecord> Read(string stateDirectory)
    {
        RemoteReadAuditArchiveStore.EnsureNoUnresolvedOperation(stateDirectory);
        var records = ReadJournal(StatePath(stateDirectory)).Records;
        RemoteReadAuditArchiveStore.EnsureNoUnresolvedOperation(stateDirectory);
        return records;
    }

    internal static void Append(string directory, RemoteReadAuditRecord record) => Update(directory, records =>
    {
        if (records.Count >= RecordLimit) throw new IOException("Se alcanzó el límite del diario de lecturas.");
        if (!Valid(record) || records.Any(item => item.AttemptId == record.AttemptId))
            throw new IOException("El intento de auditoría es inválido o ya existe.");
        records.Add(record);
    });

    internal static void Complete(string directory, string id, string status, string? reason, string? detail = null,
        int? rows = null, int? bytes = null) => Update(directory, records =>
    {
        var index = records.FindIndex(item => item.AttemptId == id && item.Status == "pending");
        if (index < 0) throw new IOException("El intento no está pendiente en el diario de lecturas.");
        var item = records[index];
        var completed = item with
        {
            Status = status, Reason = reason, Detail = detail, RowCount = rows, BytesRead = bytes,
            FinishedUtc = Later(item.StartedUtc, DateTimeOffset.UtcNow)
        };
        if (status == "pending" || !Valid(completed))
            throw new IOException("El desenlace del intento de auditoría es inválido.");
        records[index] = completed;
    });

    internal static bool SafeId(string? value) => value is { Length: >= 1 and <= 128 }
        && char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    internal static string StatePath(string directory) => Path.Combine(Path.GetFullPath(directory), JournalFileName);
    private static DateTimeOffset Later(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    internal static Journal ReadJournal(string path)
    {
        RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
        RequireNoStage(path);
        var markerExists = IsRegularFile(path + ".initialized");
        if (!IsRegularFile(path))
        {
            if (markerExists) throw new IOException("Falta el diario de lecturas inicializado.");
            RequireNoStage(path);
            return new(1, []);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > MaxBytes) throw new IOException("El diario de lecturas excede su límite.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var journal = DeserializeJournal(bytes);
        RequireNoStage(path);
        return journal;
    }

    internal static Journal DeserializeJournal(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes) throw new IOException("El diario de lecturas excede su límite.");
        Journal? journal;
        try { journal = JsonSerializer.Deserialize<Journal>(bytes, Json); }
        catch (JsonException ex) { throw new IOException("El diario de lecturas es inválido.", ex); }
        if (journal is not { FormatVersion: 1, Records.Count: <= RecordLimit }
            || journal.Records.Any(item => !Valid(item))
            || journal.Records.Select(item => item.AttemptId).Distinct(StringComparer.Ordinal).Count() != journal.Records.Count)
            throw new IOException("El diario de lecturas es inválido.");
        return journal;
    }

    internal static byte[] SerializeJournal(IEnumerable<RemoteReadAuditRecord> records) =>
        JsonSerializer.SerializeToUtf8Bytes(new Journal(1, records.ToList()), Json);

    private static void RequireNoStage(string path)
    {
        if (IsRegularFile(path + ".pending")) throw new RemoteReadAuditUnresolvedStageException();
    }

    private static void Update(string directory, Action<List<RemoteReadAuditRecord>> change)
    {
        try
        {
            var path = StatePath(directory);
            RemoteCatalogPublicationHistory.RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var held = Acquire(path + ".lock");
            RemoteReadAuditArchiveStore.EnsureNoUnresolvedOperation(directory);
            var journal = ReadJournal(path);
            change(journal.Records);
            var payload = JsonSerializer.SerializeToUtf8Bytes(journal, Json);
            if (payload.Length > MaxBytes) throw new IOException("El diario de lecturas excede su límite.");
            var temporary = path + ".pending";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(payload);
                stream.Flush(true);
            }
            var marker = path + ".initialized";
            if (!IsRegularFile(marker))
            {
                using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
                stream.Write("RAG remote read audit v1"u8);
                stream.Flush(true);
            }
            // Preserve the staged bytes if the final move fails. A later writer cannot silently replace them.
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RemoteReadAuditUnavailableException(ex);
        }
    }

    internal static FileStream Acquire(string path)
    {
        var limit = Environment.TickCount64 + 300;
        while (true)
        {
            _ = IsRegularFile(path);
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && Environment.TickCount64 < limit)
            { Thread.Sleep(15); }
        }
    }

    internal static bool IsRegularFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("El diario de lecturas requiere archivos regulares.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    internal static bool Valid(RemoteReadAuditRecord? item) => item is not null && Guid.TryParseExact(item.AttemptId, "N", out _)
        && item.StartedUtc != default && item.StartedUtc.Offset == TimeSpan.Zero
        && (item.FinishedUtc is null || item.FinishedUtc.Value.Offset == TimeSpan.Zero && item.FinishedUtc >= item.StartedUtc)
        && (item.ProfileId is null ? item.ProfileRevision is null : SafeId(item.ProfileId) && item.ProfileId.Length <= 48 && item.ProfileRevision > 0)
        && (item.ProviderId is null || SafeId(item.ProviderId))
        && (item.CatalogId is null || item.ProviderId is not null && SafeId(item.CatalogId))
        && (item.CatalogRevision is null || item.CatalogId is not null && item.CatalogRevision >= 0)
        && (item.QueryId is null || item.CatalogId is not null && SafeId(item.QueryId))
        && item.Action is "review" or "execute" && item.Operation is null or "SchemaRead" or "DataRead"
        && item.Status is "pending" or "reviewed" or "succeeded" or "denied" or "stale" or "failed" or "cancelled" or "timed-out"
        && (item.Status == "pending") == (item.FinishedUtc is null)
        && (item.Status == "succeeded" ? item.Action == "execute" && item.RowCount >= 0 && item.BytesRead >= 0
            : item.RowCount is null && item.BytesRead is null)
        && (item.Status != "reviewed" || item.Action == "review")
        && (item.Reason is null || item.Reason is "StaleProfile" or "UnregisteredProvider" or "ProfileUnavailable" or "StorageUnavailable"
            || Enum.TryParse<RemoteErrorCode>(item.Reason, out var reason) && Enum.IsDefined(reason) && reason.ToString() == item.Reason)
        && item.Detail is null or "reviewed" or "success" or "denied" or "stale-catalog" or "stale-review" or "stale-before-open"
            or "stale-result-discarded" or "review-mismatch" or "failed" or "cancelled" or "timed-out";
}
