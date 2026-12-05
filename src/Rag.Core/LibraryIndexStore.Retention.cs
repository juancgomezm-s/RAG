namespace Rag.Core;

internal sealed record RetentionIndexVersion(string Version, string ExtractionResource, string Path,
    int Segments, long PublicationReferences, DateTimeOffset? LastPublicationCreated);
internal sealed record RetentionIndexInventory(long Total, List<RetentionIndexVersion> Versions, List<string> Publications);

internal sealed partial class LibraryIndexStore
{
    // Metadata only: never inflates bundles, vectors, text or images. One SQLite read snapshot.
    internal RetentionIndexInventory RetentionInventory(int limit, CancellationToken ct)
    {
        using var connection = Connect();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 5;
        using var cancelled = ct.Register(command.Cancel);
        command.CommandText = "SELECT COUNT(*) FROM versions";
        var total = (long)command.ExecuteScalar()!;
        command.CommandText = """
            WITH history AS (
                SELECT pv.version_id, COUNT(*) AS refs, MAX(p.created_utc) AS last_seen
                FROM publication_versions pv JOIN publications p USING(publication_id)
                GROUP BY pv.version_id
            )
            SELECT v.version_id, v.resource_id, v.unit_path, v.segment_count,
                COALESCE(h.refs,0), h.last_seen
            FROM versions v LEFT JOIN history h ON h.version_id=v.version_id
            ORDER BY v.resource_id, h.last_seen DESC, v.version_id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var rows = new List<RetentionIndexVersion>();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var version = reader.GetString(0); var resource = reader.GetString(1); var path = reader.GetString(2);
            Wire.Require(Workspace.LibraryDigest(version) && Workspace.LibraryDigest(resource)
                && path.Length is > 0 and <= 1024 && !Path.IsPathRooted(path)
                && !path.Split('/', '\\').Contains("..") && !path.Any(char.IsControl),
                "Metadatos de versión no verificables.");
            rows.Add(new(version, resource, path, reader.GetInt32(3), reader.GetInt64(4),
                reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), System.Globalization.CultureInfo.InvariantCulture)));
        }
        reader.Close();
        command.Parameters.Clear();
        command.CommandText = "SELECT publication_id FROM publications ORDER BY created_utc DESC, publication_id LIMIT 33";
        using var publications = command.ExecuteReader();
        var ids = new List<string>();
        while (publications.Read())
        {
            ct.ThrowIfCancellationRequested(); var id = publications.GetString(0);
            Wire.Require(Workspace.LibraryDigest(id), "Publicación no verificable."); ids.Add(id);
        }
        return new(total, rows, ids);
    }
}
