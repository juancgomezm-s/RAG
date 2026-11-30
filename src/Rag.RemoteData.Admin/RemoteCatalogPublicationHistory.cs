using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public sealed record RemoteCatalogAuditEvent(string ProviderId, string CatalogId, RemoteOperation Operation, int Revision,
    DateTimeOffset AtUtc, bool Published);

/// <summary>Reads committed publication history without requiring the provider to be enabled.</summary>
public static class RemoteCatalogPublicationHistory
{
    internal const int MaxFileBytes = 4 * 1024 * 1024;
    internal const string LegacyFileName = "remote-database-catalog-publications.json";
    private const string Prefix = "remote-database-catalog-publications-";
    private const int MaxFiles = 64;
    private const int MaxEvents = 50_000;

    internal static string FileName(string providerId) =>
        $"{Prefix}{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(providerId)))}.json";

    public static IReadOnlyList<RemoteCatalogAuditEvent> Read(string stateDirectory)
    {
        var directory = Path.GetFullPath(stateDirectory);
        RequireUnlinkedDirectory(directory);
        var paths = Directory.EnumerateFileSystemEntries(directory)
            .Where(path => IsPublicationFile(Path.GetFileName(path))).Take(MaxFiles + 1).ToArray();
        if (paths.Length > MaxFiles) throw new IOException("Se alcanzó el límite de catálogos de auditoría.");
        var events = new List<RemoteCatalogAuditEvent>();
        foreach (var path in paths)
        {
            var file = ReadFile(path);
            foreach (var item in file.Items)
            {
                if (item.History.Count > MaxEvents - events.Count)
                    throw new IOException("Se alcanzó el límite de historial de catálogos de auditoría.");
                events.AddRange(item.History.Select(row => new RemoteCatalogAuditEvent(item.ProviderId!, item.CatalogId!,
                    item.Operation, row.Revision, row.AtUtc, row.Version is not null)));
            }
        }
        if (events.Select(row => (row.ProviderId, row.CatalogId, row.Operation, row.Revision)).Distinct().Count() != events.Count)
            throw Invalid();
        return events;
    }

    internal static PublicationFile ReadFile(string path)
    {
        RequireUnlinkedDirectory(Path.GetDirectoryName(path)!);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(2, []); }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw Invalid();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > MaxFileBytes) throw new IOException("El estado de publicaciones excede su límite.");

        PublicationFile? file;
        try { file = JsonSerializer.Deserialize<PublicationFile>(stream); }
        catch (JsonException ex) { throw new IOException("El estado de publicaciones no es válido.", ex); }
        if (file is not { FormatVersion: 1 or 2, Items.Count: <= 2 }
            || file.Items.Any(item => !Valid(item))
            || file.Items.Select(item => item.Operation).Distinct().Count() != file.Items.Count)
            throw Invalid();

        var name = Path.GetFileName(path);
        if (name == LegacyFileName)
        {
            if (file.FormatVersion == 1)
            {
                if (file.Items.Any(item => item.ProviderId is not null || item.CatalogId is not null)) throw Invalid();
                return file with
                {
                    Items = file.Items.Select(item => item with
                    {
                        ProviderId = RemoteDatabaseFixture.ProviderId,
                        CatalogId = LegacyCatalog(item.Operation)
                    }).ToArray()
                };
            }
            if (file.Items.Any(item => item.ProviderId != RemoteDatabaseFixture.ProviderId
                || item.CatalogId != LegacyCatalog(item.Operation))) throw Invalid();
        }
        else if (file.FormatVersion != 2 || file.Items.Any(item =>
            !SafeId(item.ProviderId) || !SafeId(item.CatalogId) || FileName(item.ProviderId!) != name))
            throw Invalid();

        return file;
    }

    private static bool Valid(StoredPublication? item) =>
        item is not null && Enum.IsDefined(item.Operation) && item.Revision is >= 1 and <= 10_000
        && item.History is not null && item.History.Count == item.Revision
        && item.History.Select((row, index) => row is not null && row.Revision == index + 1
            && row.AtUtc != default && (row.Version is null || Hex(row.Version))).All(valid => valid)
        && item.ActiveVersion == item.History[^1].Version;

    private static bool IsPublicationFile(string name) => name == LegacyFileName
        || name.Length == Prefix.Length + 64 + 5 && name.StartsWith(Prefix, StringComparison.Ordinal)
            && name.EndsWith(".json", StringComparison.Ordinal) && Hex(name.Substring(Prefix.Length, 64));

    private static bool Hex(string value) => value.Length == 64
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool SafeId(string? value) => value is { Length: >= 1 and <= 128 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    private static string LegacyCatalog(RemoteOperation operation) => operation == RemoteOperation.SchemaRead
        ? RemoteDatabaseFixture.SchemaCatalog : RemoteDatabaseFixture.DataCatalog;

    internal static void RequireUnlinkedDirectory(string directory)
    {
        for (DirectoryInfo? cursor = new(directory); cursor is not null; cursor = cursor.Parent)
            if (cursor.Exists && (cursor.Attributes & FileAttributes.ReparsePoint) != 0) throw Invalid();
    }

    private static IOException Invalid() => new("El estado de publicaciones no es válido o pertenece a otro proveedor o catálogo.");

    internal sealed record StoredPublication(string? ProviderId, string? CatalogId, [property: JsonRequired] RemoteOperation Operation,
        int Revision, [property: JsonRequired] string? ActiveVersion, IReadOnlyList<RemoteDatabaseCatalogHistory> History);
    internal sealed record PublicationFile(int FormatVersion, IReadOnlyList<StoredPublication> Items);
}
