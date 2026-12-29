using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>Where an entry applies: "proyecto" (no key), "tema", "componente" or "archivo" (a key each).</summary>
public sealed record TeamMemoryScope(string Level, string? Key);

/// <summary>
/// What supports an entry: "documento" (resultId/citationId of a library citation), "codigo" (path with optional lines),
/// "enlace" (http or https address) or "prueba" (a command or check and its result). Code can quote its text: with it the
/// server can tell whether the file still says so.
/// </summary>
public sealed record TeamMemoryEvidence(string Type, string Reference, string? Revision = null, string? Note = null, string? Quote = null)
{
    // What the server found when it checked the evidence. Clients neither send it nor receive it.
    /// <summary>Path of the cited document.</summary>
    public string? Document { get; init; }
    /// <summary>Digest of the cited passage: finds it again when the document is published with other changes.</summary>
    public string? Passage { get; init; }
    /// <summary>Registered code source whose file had the quoted text.</summary>
    public string? Source { get; init; }
    /// <summary>Of the document of a correction: the words around the wrong datum. The same words can be right in another place.</summary>
    public TeamMemoryPlace? Place { get; init; }
}

/// <summary>Up to three words before and after a datum, without case or punctuation.</summary>
public sealed record TeamMemoryPlace(string Before, string After);

/// <summary>What a text says today of a corrected datum: in the place that was pointed at, and anywhere else.</summary>
public readonly record struct TeamMemoryDatum(bool Says, bool SaysElsewhere, bool ShouldSay, bool ShouldSayElsewhere)
{
    /// <summary>The place already has the right words; if it was written again, the wrong ones are nowhere and the right ones are somewhere.</summary>
    public bool Corrected => !Says && (ShouldSay || ShouldSayElsewhere && !SaysElsewhere);

    public static TeamMemoryDatum operator |(TeamMemoryDatum a, TeamMemoryDatum b) =>
        new(a.Says || b.Says, a.SaysElsewhere || b.SaysElsewhere, a.ShouldSay || b.ShouldSay, a.ShouldSayElsewhere || b.ShouldSayElsewhere);
}

/// <summary>Content of one revision of an entry. It is replaced as a whole: every revision can be read by itself.</summary>
/// <param name="Certainty">Of a finding: "comprobada" (its evidence shows it) or "hipotesis".</param>
/// <param name="Says">Of a correction: the words of the document that are wrong.</param>
/// <param name="ShouldSay">Of a correction: the right words.</param>
public sealed record TeamMemoryContent(string Project, string Kind, string Title, string Body, string Status, TeamMemoryScope Scope,
    List<TeamMemoryEvidence> Evidence, string? Certainty = null, string? Says = null, string? ShouldSay = null)
{
    /// <summary>Path of the document that a correction corrects.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? CorrectedDocument => Kind == "correccion" ? Evidence.FirstOrDefault(e => e.Type == "documento")?.Document : null;
    /// <summary>Of a task: what was done last and what comes next, for whoever goes on. Kept apart from the content so an earlier version can still read the entry.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Progress { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public TeamMemoryPlace? CorrectedPlace => Kind == "correccion" ? Evidence.FirstOrDefault(e => e.Type == "documento")?.Place : null;
}

/// <summary>Who writes. In an instance without accounts the name is only what the client declares.</summary>
public sealed record TeamMemoryAuthor(string Name, bool Verified, string? Agent = null);

/// <summary>Who accepted a proposal. Declared: an agent says that a person accepted it; nobody checked.</summary>
public sealed record TeamMemoryApproval(string Name, bool Verified, bool Declared);

public sealed record TeamMemoryEntry(string Id, int Revision, long Change, TeamMemoryContent Content, DateTimeOffset CreatedUtc,
    TeamMemoryAuthor CreatedBy, DateTimeOffset UpdatedUtc, TeamMemoryAuthor UpdatedBy, TeamMemoryApproval? Approval = null);

public sealed record TeamMemoryRevision(int Revision, long Change, DateTimeOffset Utc, TeamMemoryAuthor Author, string? Reason, TeamMemoryContent Content, TeamMemoryApproval? Approval = null);

public sealed record TeamMemoryProject(string Name, int Entries, int Open, DateTimeOffset UpdatedUtc);

/// <summary>Fields to change; what is null stays as it is in the revision that the client read.</summary>
/// <param name="BackTo">An earlier revision whose content comes back whole, as a new revision. It goes without other fields.</param>
public sealed record TeamMemoryChange(string? Title = null, string? Body = null, string? Status = null, TeamMemoryScope? Scope = null,
    List<TeamMemoryEvidence>? Evidence = null, string? Certainty = null, string? Says = null, string? ShouldSay = null, string? Progress = null, int? BackTo = null);

public sealed record TeamMemoryQuery(string? Project = null, string? Text = null, TeamMemoryScope? Scope = null, IReadOnlyList<string>? Kinds = null,
    IReadOnlyList<string>? Statuses = null, bool IncludeClosed = false, long? SinceChange = null, int Limit = 20, int MaxCharacters = 12000);

/// <summary>An entry that answers a query. When its body did not fit in the requested size, the client asks for it by ID.</summary>
public sealed record TeamMemoryHit(TeamMemoryEntry Entry, string Relation, bool BodyOmitted);

/// <summary>An open entry that has to do with a question or with the documents that answer it.</summary>
/// <param name="Coverage">Share of the useful words of the question that the entry has.</param>
public sealed record TeamMemoryRelated(TeamMemoryEntry Entry, int Matched, double Coverage, bool SameDocument);

public sealed record TeamMemoryResult(List<TeamMemoryHit> Hits, int Total, int ClosedNotShown, long LastChange);

/// <summary>Another writer changed the entry after the revision that the client read. Nothing was saved.</summary>
public sealed class TeamMemoryConflictException(TeamMemoryEntry current, int expected, List<string> changed)
    : Exception($"La entrada ya va por la revisión {current.Revision} y tu cambio parte de la {expected}. No se guardó nada: vuelve a leerla y aplica tu cambio sobre la versión actual.")
{
    public TeamMemoryEntry Current { get; } = current;
    public int Expected { get; } = expected;
    /// <summary>Fields that changed between the revision that the client read and the current one.</summary>
    public List<string> Changed { get; } = changed;
}

/// <summary>
/// Bloque 5: what a team, people and agents, learns about a project: findings, tasks and decisions with their evidence.
/// One SQLite file per workspace. Every write adds a revision and names the one it starts from, so two writers never
/// overwrite each other; the history is kept until an administrator erases an entry.
/// </summary>
public sealed partial class TeamMemoryStore
{
    public const string FileName = "team-memory.sqlite";
    private const string Format = "team-memory/1";
    public const int MaximumTitle = 200, MaximumBody = 16000, MaximumEvidence = 20, MaximumKey = 260, MaximumProject = 80, MaximumResults = 50, MaximumQuote = 600, MaximumDatum = 500, MaximumProgress = 1500;
    public static readonly IReadOnlyList<string> Levels = ["proyecto", "tema", "componente", "archivo"];
    public static readonly IReadOnlyList<string> EvidenceTypes = ["documento", "codigo", "enlace", "prueba"];
    /// <summary>States of each kind; the first is that of a new entry and the ones after the bar close it.</summary>
    private static readonly Dictionary<string, (string[] Open, string[] Closed)> States = new(StringComparer.Ordinal)
    {
        ["hallazgo"] = (["vigente"], ["descartado"]),
        ["tarea"] = (["pendiente", "en-curso"], ["hecha", "descartada"]),
        ["decision"] = (["vigente"], ["reemplazada"]),
        // What a document says wrong, shown next to the passage until the published document says it right.
        ["correccion"] = (["pendiente"], ["aplicada", "descartada"])
    };
    public static readonly IReadOnlyList<string> Certainties = ["comprobada", "hipotesis"];
    public static IReadOnlyList<string> Kinds { get; } = [.. States.Keys];
    public static IReadOnlyList<string> StatusesOf(string kind) => States.TryGetValue(kind, out var states) ? [.. states.Open, .. states.Closed] : [];
    public static bool IsClosed(string kind, string status) => States.TryGetValue(kind, out var states) && states.Closed.Contains(status, StringComparer.Ordinal);

    private readonly string _path;
    private readonly TimeProvider _clock;

    public TeamMemoryStore(string stateDirectory, TimeProvider? clock = null)
    {
        _path = Path.Combine(Paths.Full(stateDirectory), FileName);
        _clock = clock ?? TimeProvider.System;
    }

    // ---------------------------------------------------------------- database

    /// <summary>Null when nothing was ever saved and this call does not write.</summary>
    private SqliteConnection? Connect(bool write)
    {
        if (!write && !File.Exists(_path)) return null;
        Paths.NoLinks(Path.GetDirectoryName(_path)!);
        Wire.Require(!File.Exists(_path) || !File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint), "La memoria del equipo no puede ser un enlace.");
        if (write) Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            // A reader may have to undo the write that a power cut left half done, and a read-only connection cannot.
            DataSource = _path, Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout=30000; PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL; PRAGMA temp_store=MEMORY;" + (write ? " PRAGMA secure_delete=ON;" : "");
            command.ExecuteNonQuery();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name='meta'";
            if ((long)command.ExecuteScalar()! == 0)
            {
                if (!write) { connection.Dispose(); return null; }
                Create(connection);
            }
            command.CommandText = "SELECT value FROM meta WHERE key='format'";
            Wire.Require(command.ExecuteScalar() as string == Format, "La memoria del equipo tiene un formato que esta versión no admite.");
            Extend(connection, write);
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static void Create(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            INSERT OR IGNORE INTO meta(key, value) VALUES('format', 'team-memory/1'), ('change', '0');
            CREATE TABLE IF NOT EXISTS entries(
                seq INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, revision INTEGER NOT NULL, change INTEGER NOT NULL,
                project TEXT NOT NULL, project_key TEXT NOT NULL, kind TEXT NOT NULL, status TEXT NOT NULL, closed INTEGER NOT NULL,
                level TEXT NOT NULL, scope_key TEXT NOT NULL, updated_utc TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS entries_project ON entries(project_key, level, scope_key);
            CREATE INDEX IF NOT EXISTS entries_change ON entries(change);
            CREATE TABLE IF NOT EXISTS revisions(
                entry_seq INTEGER NOT NULL REFERENCES entries(seq) ON DELETE CASCADE, revision INTEGER NOT NULL, change INTEGER NOT NULL,
                utc TEXT NOT NULL, author TEXT NOT NULL, verified INTEGER NOT NULL, agent TEXT, reason TEXT, content TEXT NOT NULL, request TEXT UNIQUE,
                PRIMARY KEY(entry_seq, revision)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS entry_documents(
                entry_seq INTEGER NOT NULL REFERENCES entries(seq) ON DELETE CASCADE, document TEXT NOT NULL, PRIMARY KEY(document, entry_seq)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS entry_documents_entry ON entry_documents(entry_seq);
            CREATE VIRTUAL TABLE IF NOT EXISTS entries_fts USING fts5(title, body, scope, tokenize="unicode61 remove_diacritics 2");
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    // ---------------------------------------------------------------- write

    /// <summary>Saves a new entry. Repeating the same request returns the entry that it created.</summary>
    public TeamMemoryEntry Add(TeamMemoryContent content, TeamMemoryAuthor author, string? reason = null, string? request = null)
    {
        content = Validate(content); ValidateAuthor(author, reason, request);
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        if (Repeated(connection, request) is { } repeated)
        {
            Wire.Require(repeated.Revision == 1 && Same(repeated.Content, content), "Ese identificador de solicitud ya se usó con otro contenido.");
            return repeated;
        }
        var id = Guid.NewGuid().ToString("N"); var change = NextChange(connection); var now = _clock.GetUtcNow();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO entries(id, revision, change, project, project_key, kind, status, closed, level, scope_key, updated_utc)
                VALUES($id, 0, 0, '', '', '', '', 0, '', '', '') RETURNING seq
                """;
            command.Parameters.AddWithValue("$id", id);
            Save(connection, (long)command.ExecuteScalar()!, 1, change, now, content, author, reason, request);
        }
        transaction.Commit();
        return new(id, 1, change, content, now, author, now, author);
    }

    /// <summary>Changes the given fields of an entry, starting from the revision that the client read.</summary>
    public TeamMemoryEntry Update(string id, int expectedRevision, TeamMemoryChange change, TeamMemoryAuthor author, string? reason = null, string? request = null)
    {
        ValidateAuthor(author, reason, request);
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = Read(connection, id) ?? throw new KeyNotFoundException("La entrada no existe en la memoria del equipo.");
        if (Repeated(connection, request) is { } repeated)
        {
            Wire.Require(repeated.Id == id, "Ese identificador de solicitud ya se usó con otra entrada.");
            return repeated;
        }
        var after = Next(connection, current, expectedRevision, change, reason);
        if (Same(after, current.Content)) return current;
        var number = NextChange(connection); var now = _clock.GetUtcNow();
        Save(connection, Sequence(connection, id), current.Revision + 1, number, now, after, author, reason, request);
        transaction.Commit();
        return current with { Revision = current.Revision + 1, Change = number, Content = after, UpdatedUtc = now, UpdatedBy = author, Approval = null };
    }

    /// <summary>What an entry would say after a change. The revision that the client read has to be the current one.</summary>
    private static TeamMemoryContent Next(SqliteConnection connection, TeamMemoryEntry current, int expected, TeamMemoryChange change, string? reason)
    {
        if (expected != current.Revision)
        {
            Wire.Require(expected >= 1 && expected < current.Revision, $"La entrada va por la revisión {current.Revision}; no existe la {expected}.");
            throw new TeamMemoryConflictException(current, expected, Differences(ReadRevision(connection, current.Id, expected)!.Content, current.Content));
        }
        if (change.BackTo is { } back)
        {
            Wire.Require(back >= 1 && back < current.Revision, $"Solo se puede volver a una revisión anterior a la {current.Revision}, que es la actual.");
            Wire.Require(!string.IsNullOrWhiteSpace(reason), "Explica en «motivo» por qué vuelves a esa versión.");
            return ReadRevision(connection, current.Id, back)!.Content;
        }
        var before = current.Content;
        var after = Validate(before with
        {
            Title = change.Title ?? before.Title, Body = change.Body ?? before.Body, Status = change.Status ?? before.Status,
            Scope = change.Scope ?? before.Scope, Evidence = change.Evidence ?? before.Evidence, Certainty = change.Certainty ?? before.Certainty,
            Says = change.Says ?? before.Says, ShouldSay = change.ShouldSay ?? before.ShouldSay, Progress = change.Progress ?? before.Progress
        });
        if (before.Certainty == "comprobada" && after.Certainty != "comprobada")
        {
            Wire.Require(after.Title == before.Title && after.Body == before.Body,
                "Una hipótesis no sustituye a un hallazgo comprobado. Anótala como otra entrada, o cambia este con la evidencia que lo demuestra.");
            Wire.Require(!string.IsNullOrWhiteSpace(reason), "Explica en «motivo» por qué este hallazgo deja de estar comprobado.");
        }
        return after;
    }

    /// <summary>The progress of a task is not part of the encoded content.</summary>
    private static bool Same(TeamMemoryContent a, TeamMemoryContent b) => a.Progress == b.Progress && Wire.Encode(a) == Wire.Encode(b);

    /// <summary>Erases an entry with its whole history. Only for content that should not have been saved.</summary>
    public void Erase(string id, int expectedRevision)
    {
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = Read(connection, id) ?? throw new KeyNotFoundException("La entrada no existe en la memoria del equipo.");
        if (current.Revision != expectedRevision) throw new TeamMemoryConflictException(current, expectedRevision, []);
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM entries_fts WHERE rowid=$seq; DELETE FROM entries WHERE seq=$seq;
            INSERT INTO entries_fts(entries_fts) VALUES('rebuild');
            """;
        command.Parameters.AddWithValue("$seq", Sequence(connection, id));
        command.ExecuteNonQuery();
        NextChange(connection);
        transaction.Commit();
    }

    private static long NextChange(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE meta SET value=CAST(value AS INTEGER)+1 WHERE key='change' RETURNING CAST(value AS INTEGER)";
        return (long)command.ExecuteScalar()!;
    }

    private static void Save(SqliteConnection connection, long seq, int revision, long change, DateTimeOffset now, TeamMemoryContent content,
        TeamMemoryAuthor author, string? reason, string? request, TeamMemoryApproval? approval = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE entries SET revision=$r, change=$c, project=$project, project_key=$projectKey, kind=$kind, status=$status, closed=$closed,
                level=$level, scope_key=$scope, updated_utc=$at WHERE seq=$seq;
            INSERT INTO revisions(entry_seq, revision, change, utc, author, verified, agent, reason, content, request)
                VALUES($seq, $r, $c, $at, $author, $verified, $agent, $reason, $content, $request);
            DELETE FROM entries_fts WHERE rowid=$seq;
            INSERT INTO entries_fts(rowid, title, body, scope) VALUES($seq, $title, $body, $key);
            DELETE FROM entry_documents WHERE entry_seq=$seq;
            """;
        void Set(string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        Set("$seq", seq); Set("$r", revision); Set("$c", change); Set("$at", now.ToString("O")); Set("$project", content.Project);
        Set("$projectKey", Normal(content.Project)); Set("$kind", content.Kind); Set("$status", content.Status);
        Set("$closed", IsClosed(content.Kind, content.Status) ? 1 : 0); Set("$level", content.Scope.Level); Set("$scope", Normal(content.Scope.Key ?? ""));
        Set("$author", author.Name); Set("$verified", author.Verified ? 1 : 0); Set("$agent", author.Agent); Set("$reason", reason);
        Set("$content", Wire.Encode(content)); Set("$request", request); Set("$title", content.Title); Set("$body", content.Progress is null ? content.Body : content.Body + "\n" + content.Progress); Set("$key", content.Scope.Key ?? "");
        command.ExecuteNonQuery();
        if (content.Progress is not null || approval is not null)
        {
            using var extras = connection.CreateCommand();
            extras.CommandText = "INSERT INTO revision_extras(entry_seq, revision, progress, approver, approver_verified, declared) VALUES($seq, $r, $progress, $by, $verified, $declared)";
            foreach (var (name, value) in new (string, object?)[] { ("$seq", seq), ("$r", revision), ("$progress", content.Progress), ("$by", approval?.Name), ("$verified", approval?.Verified), ("$declared", approval?.Declared) })
                extras.Parameters.AddWithValue(name, value ?? DBNull.Value);
            extras.ExecuteNonQuery();
        }
        foreach (var document in content.Evidence.Select(e => e.Document).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            using var link = connection.CreateCommand();
            link.CommandText = "INSERT INTO entry_documents(entry_seq, document) VALUES($seq, $document)";
            link.Parameters.AddWithValue("$seq", seq); link.Parameters.AddWithValue("$document", document);
            link.ExecuteNonQuery();
        }
    }

    /// <summary>Whether a write with this identifier was already saved.</summary>
    public bool Saved(string? request)
    {
        using var connection = request is null ? null : Connect(write: false);
        return connection is not null && Repeated(connection, request) is not null;
    }

    private static long Sequence(SqliteConnection connection, string id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT seq FROM entries WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        return (long)command.ExecuteScalar()!;
    }

    private static TeamMemoryEntry? Repeated(SqliteConnection connection, string? request)
    {
        if (request is null) return null;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT e.id, r.revision FROM revisions r JOIN entries e ON e.seq=r.entry_seq WHERE r.request=$r";
        command.Parameters.AddWithValue("$r", request);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var (id, number) = (reader.GetString(0), reader.GetInt32(1));
        var entry = Read(connection, id)!; var revision = ReadRevision(connection, id, number)!;
        return entry with { Revision = number, Change = revision.Change, Content = revision.Content, UpdatedUtc = revision.Utc, UpdatedBy = revision.Author, Approval = revision.Approval };
    }

    private static List<string> Differences(TeamMemoryContent before, TeamMemoryContent after)
    {
        var result = new List<string>();
        if (before.Title != after.Title) result.Add("titulo");
        if (before.Body != after.Body) result.Add("cuerpo");
        if (before.Status != after.Status) result.Add("estado");
        if (before.Scope != after.Scope) result.Add("alcance");
        if (!before.Evidence.SequenceEqual(after.Evidence)) result.Add("evidencias");
        if (before.Certainty != after.Certainty) result.Add("certeza");
        if (before.Says != after.Says) result.Add("dice");
        if (before.ShouldSay != after.ShouldSay) result.Add("debeDecir");
        if (before.Progress != after.Progress) result.Add("quedo");
        return result;
    }

    // ---------------------------------------------------------------- read

    private const string EntryColumns = """
        SELECT e.id, e.revision, e.change, l.content, f.utc, f.author, f.verified, f.agent, l.utc, l.author, l.verified, l.agent,
            x.progress, x.approver, x.approver_verified, x.declared
        FROM entries e JOIN revisions f ON f.entry_seq=e.seq AND f.revision=1 JOIN revisions l ON l.entry_seq=e.seq AND l.revision=e.revision
            LEFT JOIN revision_extras x ON x.entry_seq=e.seq AND x.revision=e.revision
        """;

    private static DateTimeOffset Date(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
    private static TeamMemoryAuthor Author(SqliteDataReader reader, int column) =>
        new(reader.GetString(column), reader.GetInt64(column + 1) != 0, reader.IsDBNull(column + 2) ? null : reader.GetString(column + 2));

    private static TeamMemoryEntry Entry(SqliteDataReader reader) => new(reader.GetString(0), reader.GetInt32(1), reader.GetInt64(2),
        Content(reader, 3, 12), Date(reader.GetString(4)), Author(reader, 5), Date(reader.GetString(8)), Author(reader, 9), Approval(reader, 13));

    private static TeamMemoryContent Content(SqliteDataReader reader, int column, int progress) =>
        Wire.Decode<TeamMemoryContent>(reader.GetString(column)) with { Progress = reader.IsDBNull(progress) ? null : reader.GetString(progress) };
    private static TeamMemoryApproval? Approval(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : new(reader.GetString(column), reader.GetInt64(column + 1) != 0, reader.GetInt64(column + 2) != 0);

    private static TeamMemoryEntry? Read(SqliteConnection connection, string id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = EntryColumns + " WHERE e.id=$id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Entry(reader) : null;
    }

    public TeamMemoryEntry? Read(string id)
    {
        using var connection = Connect(write: false);
        return connection is null ? null : Read(connection, id);
    }

    private static TeamMemoryRevision Revision(SqliteDataReader reader) => new(reader.GetInt32(0), reader.GetInt64(1), Date(reader.GetString(2)),
        Author(reader, 3), reader.IsDBNull(6) ? null : reader.GetString(6), Content(reader, 7, 8), Approval(reader, 9));

    private static SqliteCommand RevisionCommand(SqliteConnection connection, string id, string filter)
    {
        var command = connection.CreateCommand();
        command.CommandText = "SELECT r.revision, r.change, r.utc, r.author, r.verified, r.agent, r.reason, r.content, x.progress, x.approver, x.approver_verified, x.declared FROM revisions r JOIN entries e ON e.seq=r.entry_seq "
            + "LEFT JOIN revision_extras x ON x.entry_seq=r.entry_seq AND x.revision=r.revision WHERE e.id=$id " + filter;
        command.Parameters.AddWithValue("$id", id);
        return command;
    }

    private static TeamMemoryRevision? ReadRevision(SqliteConnection connection, string id, int revision)
    {
        using var command = RevisionCommand(connection, id, "AND r.revision=$r");
        command.Parameters.AddWithValue("$r", revision);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Revision(reader) : null;
    }

    /// <summary>Every revision of an entry, from the newest.</summary>
    public List<TeamMemoryRevision> History(string id)
    {
        using var connection = Connect(write: false);
        if (connection is null) return [];
        using var command = RevisionCommand(connection, id, "ORDER BY r.revision DESC");
        using var reader = command.ExecuteReader();
        var result = new List<TeamMemoryRevision>();
        while (reader.Read()) result.Add(Revision(reader));
        return result;
    }

    public List<TeamMemoryProject> Projects()
    {
        using var connection = Connect(write: false);
        if (connection is null) return [];
        using var command = connection.CreateCommand();
        // The name as it was written last.
        command.CommandText = """
            SELECT project, COUNT(*), SUM(closed=0), MAX(updated_utc) FROM entries GROUP BY project_key ORDER BY MAX(updated_utc) DESC
            """;
        using var reader = command.ExecuteReader();
        var result = new List<TeamMemoryProject>();
        while (reader.Read()) result.Add(new(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), Date(reader.GetString(3))));
        return result;
    }

    private sealed record Candidate(long Seq, string Id, long Change, int Closeness, string Relation, bool Closed);

    /// <summary>
    /// Entries relevant to a text and to the place where the client works. An entry of the same file comes before one of its
    /// component and this before one of the whole project; without text nor scope, the most recent ones come first. What
    /// changed since a number comes in order of change, closed entries included, so a client can continue from the last one.
    /// </summary>
    public TeamMemoryResult Search(TeamMemoryQuery query)
    {
        query = Validate(query);
        // A question about the whole project is only a question: every entry of the project applies to it.
        if (query is { Text: not null, Scope.Level: "proyecto" }) query = query with { Scope = null };
        using var connection = Connect(write: false);
        using var snapshot = connection?.BeginTransaction(deferred: true);
        if (connection is null) return new([], 0, 0, 0);
        long last;
        using (var command = connection.CreateCommand()) { command.CommandText = "SELECT CAST(value AS INTEGER) FROM meta WHERE key='change'"; last = (long)command.ExecuteScalar()!; }

        var textRank = query.Text is null ? null : TextRanks(connection, query);
        var candidates = new List<Candidate>(); var closedNotShown = 0;
        using (var command = connection.CreateCommand())
        {
            var filter = new StringBuilder(" WHERE 1=1");
            if (query.Project is { } project) { filter.Append(" AND e.project_key=$p"); command.Parameters.AddWithValue("$p", Normal(project)); }
            if (query.SinceChange is { } since) { filter.Append(" AND e.change>$c"); command.Parameters.AddWithValue("$c", since); }
            Values(command, filter, "e.kind", "$k", query.Kinds); Values(command, filter, "e.status", "$s", query.Statuses);
            command.CommandText = "SELECT e.seq, e.id, e.change, e.level, e.scope_key, e.closed FROM entries e" + filter;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var seq = reader.GetInt64(0);
                var (closeness, relation) = Closeness(query.Scope, reader.GetString(3), reader.GetString(4));
                var matches = textRank?.ContainsKey(seq) == true;
                // With text, what applies to the exact place also counts although it uses other words.
                if (query.Text is not null ? !matches && closeness < 3 : query.Scope is not null && closeness == 0) continue;
                var closed = reader.GetInt64(5) != 0;
                if (closed && !query.IncludeClosed && query.Statuses is null && query.SinceChange is null) { closedNotShown++; continue; }
                candidates.Add(new(seq, reader.GetString(1), reader.GetInt64(2), closeness, matches && closeness == 0 ? "texto" : relation, closed));
            }
        }
        // Reciprocal ranks, as in the document search: neither signal hides the other.
        var byScope = query.Scope is null ? [] : candidates.Where(x => x.Closeness > 0).GroupBy(x => x.Closeness).OrderByDescending(g => g.Key)
            .SelectMany((group, i) => group.Select(x => (x.Seq, Rank: i * 5 + 1))).ToDictionary(x => x.Seq, x => x.Rank);
        double Score(Candidate x) => (textRank?.TryGetValue(x.Seq, out var t) == true ? 1.0 / (60 + t) : 0) + (byScope.TryGetValue(x.Seq, out var s) ? 1.0 / (60 + s) : 0);
        var ordered = (query.SinceChange is not null
            ? candidates.OrderBy(x => x.Change)
            : candidates.OrderByDescending(Score).ThenBy(x => x.Closed).ThenByDescending(x => x.Change)).ToList();
        var hits = new List<TeamMemoryHit>(); var characters = 0;
        foreach (var item in ordered.Take(query.Limit))
        {
            var entry = Read(connection, item.Id)!; var length = entry.Content.Body.Length;
            var fits = characters + length <= query.MaxCharacters;
            if (fits) characters += length;
            hits.Add(new(entry, item.Relation, !fits));
        }
        // The number from which the client can ask again without missing the changes that did not fit.
        if (query.SinceChange is not null && candidates.Count > hits.Count) last = hits[^1].Entry.Change;
        return new(hits, candidates.Count, closedNotShown, last);
    }

    private static List<TeamMemoryEntry> Entries(SqliteConnection connection, SqliteCommand ids)
    {
        var found = new List<string>();
        using (var reader = ids.ExecuteReader()) while (reader.Read()) found.Add(reader.GetString(0));
        return found.Select(id => Read(connection, id)!).ToList();
    }

    private static string Listed(SqliteCommand command, IReadOnlyCollection<string> values)
    {
        foreach (var (value, i) in values.Select((value, i) => (value, i))) command.Parameters.AddWithValue("$d" + i, value);
        return string.Join(',', values.Select((_, i) => "$d" + i));
    }

    /// <summary>Corrections still pending, of the given documents or of all of them, from the oldest.</summary>
    public List<TeamMemoryEntry> PendingCorrections(IReadOnlyCollection<string>? documents = null, int limit = 500)
    {
        using var connection = documents is { Count: 0 } ? null : Connect(write: false);
        if (connection is null) return [];
        using var snapshot = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT e.id FROM entries e WHERE e.kind='correccion' AND e.closed=0"
            + (documents is null ? "" : $" AND e.seq IN (SELECT entry_seq FROM entry_documents WHERE document IN ({Listed(command, documents)}))") + " ORDER BY e.change LIMIT $limit";
        command.Parameters.AddWithValue("$limit", limit);
        return Entries(connection, command);
    }

    /// <summary>Open entries, from the one that has gone longest without changes, and how many there are.</summary>
    public (List<TeamMemoryEntry> Entries, int Total) Open(string? project, int limit)
    {
        using var connection = Connect(write: false);
        if (connection is null) return ([], 0);
        using var snapshot = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        var filter = " FROM entries e WHERE e.closed=0" + (project is null ? "" : " AND e.project_key=$p");
        if (project is not null) command.Parameters.AddWithValue("$p", Normal(project));
        command.CommandText = "SELECT COUNT(*)" + filter;
        var total = (int)(long)command.ExecuteScalar()!;
        command.CommandText = "SELECT e.id" + filter + " ORDER BY e.change LIMIT $limit";
        command.Parameters.AddWithValue("$limit", limit);
        return (Entries(connection, command), total);
    }

    private const int RelatedCandidates = 60;

    /// <summary>
    /// What the team wrote about a question, for whoever did not ask the memory: open entries that share most of its words,
    /// or some of them and a document of the answer. A note that only shares a word would be noise in every answer.
    /// </summary>
    public List<TeamMemoryRelated> Related(string text, IReadOnlyCollection<string> documents)
    {
        using var connection = Connect(write: false);
        if (connection is null) return [];
        var terms = DocumentLexicalSearch.Terms(text).Where(term => !Empty.Contains(term) && !Asking.Contains(Normal(term))).Select(term => Start(Normal(term)))
            .Distinct(StringComparer.Ordinal).Take(32).ToList();
        using var snapshot = connection.BeginTransaction(deferred: true);
        var linked = new HashSet<string>(StringComparer.Ordinal); var entries = new List<TeamMemoryEntry>();
        if (documents.Count > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT e.id FROM entries e WHERE e.closed=0 AND e.kind<>'correccion' AND e.seq IN
                    (SELECT entry_seq FROM entry_documents WHERE document IN ({Listed(command, documents)})) ORDER BY e.change DESC LIMIT {RelatedCandidates}
                """;
            entries.AddRange(Entries(connection, command)); linked.UnionWith(entries.Select(e => e.Id));
        }
        if (terms.Count > 0)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT e.id FROM entries_fts JOIN entries e ON e.seq=entries_fts.rowid WHERE entries_fts MATCH $q AND e.closed=0 AND e.kind<>'correccion'
                ORDER BY bm25(entries_fts, 4.0, 1.0, 2.0), e.seq LIMIT {RelatedCandidates}
                """;
            command.Parameters.AddWithValue("$q", string.Join(" OR ", terms.Select(Match)));
            entries.AddRange(Entries(connection, command).Where(e => !linked.Contains(e.Id)));
        }
        return entries.Select(entry =>
        {
            var words = DocumentLexicalSearch.Terms(string.Join(' ', entry.Content.Title, entry.Content.Body, entry.Content.Progress, entry.Content.Scope.Key)).Select(Normal).ToList();
            var matched = terms.Count(term => words.Any(word => term.Length >= 4 ? word.StartsWith(term, StringComparison.Ordinal) : word == term));
            return new TeamMemoryRelated(entry, matched, terms.Count == 0 ? 0 : (double)matched / terms.Count, linked.Contains(entry.Id));
        }).Where(x => x.SameDocument && x.Matched > 0 || x.Matched >= 2 && x.Coverage >= 0.5 || terms.Count == 1 && x.Matched == 1)
            .OrderByDescending(x => x.Coverage + (x.SameDocument ? 0.5 : 0) + (x.Entry.Content.Certainty == "hipotesis" ? 0 : 0.1)).ThenByDescending(x => x.Entry.Change).ToList();
    }

    private static void Values(SqliteCommand command, StringBuilder filter, string column, string prefix, IReadOnlyList<string>? values)
    {
        if (values is null) return;
        filter.Append(" AND ").Append(column).Append(" IN (").AppendJoin(',', values.Select((_, i) => prefix + i)).Append(')');
        for (var i = 0; i < values.Count; i++) command.Parameters.AddWithValue(prefix + i, values[i]);
    }

    // Words that appear in almost any sentence and would match every entry.
    private static readonly HashSet<string> Empty = new(["a", "al", "como", "con", "cual", "cuando", "de", "del", "donde", "el", "ella", "en", "es", "esta", "este", "esto",
        "ha", "hay", "la", "las", "le", "lo", "los", "me", "mi", "muy", "no", "nos", "o", "para", "pero", "por", "que", "qué", "se", "si", "sin", "sobre", "son", "su", "sus",
        "un", "una", "uno", "y", "ya", "the", "of", "to", "and", "in", "is", "for"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Words that ask, without accents: a note that answers does not have them.</summary>
    private static readonly HashSet<string> Asking = new(["cuanto", "cuanta", "cuantos", "cuantas", "cual", "cuales", "quien", "quienes", "que", "como", "donde", "cuando", "debo", "debe", "deben",
        "puedo", "puede", "pueden", "tengo", "tiene", "tienen", "hago", "hace", "hacer", "hacen", "necesito", "quiero", "sirve", "significa", "existe", "algo", "what", "how", "when", "where", "which",
        "who", "does", "can"], StringComparer.Ordinal);

    /// <summary>Four letters or more also find the words that start with them.</summary>
    private static string Match(string start) => $"\"{start}\"" + (start.Length >= 4 ? "*" : "");

    /// <summary>The start that a plural, a singular and an infinitive share: "informes" and "informe", "redondear" and "redondeo".</summary>
    private static string Start(string term)
    {
        if (term.Length >= 6 && term.EndsWith("es", StringComparison.Ordinal)) return term[..^2];
        if (term.Length >= 5 && term.EndsWith('s')) return term[..^1];
        return term.Length >= 7 && term[^1] == 'r' && term[^2] is 'a' or 'e' or 'i' ? term[..^2] : term;
    }

    private static Dictionary<long, int> TextRanks(SqliteConnection connection, TeamMemoryQuery query)
    {
        var terms = DocumentLexicalSearch.Terms(query.Text!);
        var useful = terms.Where(term => !Empty.Contains(term)).ToList();
        if (useful.Count == 0) useful = terms;
        if (useful.Count == 0) return [];
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT rowid FROM entries_fts WHERE entries_fts MATCH $q ORDER BY bm25(entries_fts, 4.0, 1.0, 2.0), rowid";
        command.Parameters.AddWithValue("$q", string.Join(" OR ", useful.Take(32).Select(Start).Distinct().Select(Match)));
        using var reader = command.ExecuteReader();
        var result = new Dictionary<long, int>();
        while (reader.Read()) result.Add(reader.GetInt64(0), result.Count + 1);
        return result;
    }

    /// <summary>3 the same place, 2 its component or a file of it, 1 the whole project, 0 unrelated.</summary>
    private static (int, string) Closeness(TeamMemoryScope? asked, string level, string key)
    {
        if (asked is null) return (0, "proyecto");
        if (level == "proyecto") return (asked.Level == "proyecto" ? 3 : 1, "proyecto");
        if (asked.Level == "proyecto") return (1, level);
        var wanted = Normal(asked.Key ?? "");
        if (level == asked.Level && key == wanted) return (3, level);
        static bool Contains(string component, string file) => ("/" + file + "/").Contains("/" + component + "/", StringComparison.Ordinal);
        return asked.Level == "archivo" && level == "componente" && Contains(key, wanted) || asked.Level == "componente" && level == "archivo" && Contains(wanted, key)
            ? (2, level) : (0, level);
    }

    // ---------------------------------------------------------------- validation

    /// <summary>Same key for paths written with either separator and for names that differ in case or in accents.</summary>
    private static string Normal(string value)
    {
        var text = value.Trim().Replace('\\', '/').Trim('/').Normalize(NormalizationForm.FormD);
        return string.Concat(text.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----|\brag_[A-Za-z0-9_-]{40,}|\bgh[pousr]_[A-Za-z0-9]{30,}|\bgithub_pat_[A-Za-z0-9_]{30,}|\bsk-[A-Za-z0-9_-]{24,}|\bAKIA[0-9A-Z]{16}\b|\bBearer [A-Za-z0-9._~+/-]{24,}",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex Secret();

    private static string Text(string? value, string name, int minimum, int maximum, bool lines = false)
    {
        var text = value?.Trim().Replace("\r\n", "\n") ?? "";
        Wire.Require(text.Length >= minimum && text.Length <= maximum, minimum == 0 ? $"«{name}» supera {maximum} caracteres." : $"«{name}» debe tener entre {minimum} y {maximum} caracteres.");
        Wire.Require(!text.Any(c => char.IsControl(c) && !(lines && c is '\n' or '\t')), $"«{name}» contiene caracteres de control.");
        Wire.Require(!Secret().IsMatch(text), $"«{name}» parece contener una credencial. Quítala: la memoria la leen todas las personas y agentes de la instancia.");
        return text;
    }

    private static string? Optional(string? value, string name, int maximum) => string.IsNullOrWhiteSpace(value) ? null : Text(value, name, 1, maximum);

    public static TeamMemoryScope Validate(TeamMemoryScope? scope)
    {
        scope ??= new("proyecto", null);
        Wire.Require(Levels.Contains(scope.Level, StringComparer.Ordinal), "El alcance debe ser proyecto, tema, componente o archivo.");
        if (scope.Level == "proyecto")
        {
            Wire.Require(string.IsNullOrWhiteSpace(scope.Key), "El alcance de proyecto no lleva clave.");
            return new("proyecto", null);
        }
        var key = Text(scope.Key, "clave del alcance", 1, MaximumKey);
        if (scope.Level == "archivo")
        {
            key = key.Replace('\\', '/');
            Wire.Require(Paths.SafeRelative(key), "Indica el archivo con su ruta dentro del proyecto, por ejemplo src/Pagos/Cierre.cs.");
        }
        return new(scope.Level, key);
    }

    private static TeamMemoryContent Validate(TeamMemoryContent content)
    {
        Wire.Require(States.TryGetValue(content.Kind ?? "", out var states), "El tipo debe ser hallazgo, tarea, decision o correccion.");
        var status = string.IsNullOrWhiteSpace(content.Status) ? states.Open[0] : content.Status;
        Wire.Require(states.Open.Contains(status) || states.Closed.Contains(status), $"Estado de {content.Kind} no admitido: usa {string.Join(", ", StatusesOf(content.Kind!))}.");
        var evidence = (content.Evidence ?? []).Select(Validate).Distinct().ToList();
        Wire.Require(evidence.Count <= MaximumEvidence, $"Una entrada admite {MaximumEvidence} evidencias.");
        var correction = content.Kind == "correccion"; var certainty = Optional(content.Certainty, "certeza", 20);
        if (content.Kind == "hallazgo")
        {
            certainty ??= "hipotesis";
            Wire.Require(Certainties.Contains(certainty, StringComparer.Ordinal), "La certeza de un hallazgo es comprobada o hipotesis.");
            Wire.Require(certainty != "comprobada" || evidence.Any(e => e.Type != "codigo" || e.Quote is not null),
                "Un hallazgo comprobado necesita algo que lo demuestre: un documento, una prueba, un enlace o código con el texto citado. Sin eso, guárdalo como hipotesis.");
        }
        else Wire.Require(certainty is null, "Solo un hallazgo lleva certeza.");
        Wire.Require(correction || string.IsNullOrWhiteSpace(content.Says) && string.IsNullOrWhiteSpace(content.ShouldSay), "«dice» y «debeDecir» son de una entrada de tipo correccion.");
        string? says = null, should = null;
        if (correction)
        {
            says = Text(TeamMemoryText.Collapse(content.Says ?? ""), "dice", 2, MaximumDatum); should = Text(TeamMemoryText.Collapse(content.ShouldSay ?? ""), "debeDecir", 1, MaximumDatum);
            Wire.Require(says != should, "«dice» y «debeDecir» son iguales.");
            Wire.Require(evidence.Any(e => e.Type == "documento"), "Una corrección cita el pasaje del documento que está mal, como evidencia de tipo documento.");
            Wire.Require(!string.IsNullOrWhiteSpace(content.Body), "Explica en «cuerpo» cómo se sabe el dato correcto.");
        }
        var progress = string.IsNullOrWhiteSpace(content.Progress) ? null : Text(content.Progress, "quedo", 1, MaximumProgress, lines: true);
        Wire.Require(progress is null || content.Kind == "tarea", "«quedo» es de una tarea: qué se hizo y cuál es el siguiente paso.");
        return new(Text(content.Project, "proyecto", 1, MaximumProject), content.Kind!,
            Text(correction && string.IsNullOrWhiteSpace(content.Title) ? "Corrección de un dato de un documento" : content.Title, "titulo", 3, MaximumTitle),
            Text(content.Body, "cuerpo", 0, MaximumBody, lines: true), status, Validate(content.Scope), evidence, certainty, says, should) { Progress = progress };
    }

    private static TeamMemoryEvidence Validate(TeamMemoryEvidence evidence)
    {
        Wire.Require(evidence is not null && EvidenceTypes.Contains(evidence.Type, StringComparer.Ordinal), "La evidencia debe ser documento, codigo, enlace o prueba.");
        var reference = Text(evidence!.Reference, "referencia de la evidencia", 1, 500);
        if (evidence.Type == "enlace")
            Wire.Require(Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0, "El enlace debe ser una dirección http o https sin credenciales.");
        if (evidence.Type == "documento")
            Wire.Require(DocumentCitation(reference) is not null, "La evidencia documental se indica como resultId/citationId, tal como la devuelve la búsqueda.");
        var quote = string.IsNullOrWhiteSpace(evidence.Quote) ? null : Text(TeamMemoryText.Collapse(evidence.Quote), "texto de la evidencia", 3, MaximumQuote);
        Wire.Require(quote is null || evidence.Type == "codigo", "Solo la evidencia de código lleva «texto».");
        return evidence with { Reference = reference, Revision = Optional(evidence.Revision, "revision de la evidencia", 100), Note = Optional(evidence.Note, "nota de la evidencia", 500), Quote = quote };
    }

    /// <summary>The two identifiers of a document evidence, or null when the reference is not one.</summary>
    public static (string ResultId, string CitationId)? DocumentCitation(string reference)
    {
        var parts = reference.Split('/');
        return parts.Length == 2 && parts.All(part => part.Length is >= 8 and <= 128 && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) ? (parts[0], parts[1]) : null;
    }

    private static void ValidateAuthor(TeamMemoryAuthor author, string? reason, string? request)
    {
        _ = Text(author.Name, "autor", 1, 200); _ = Optional(author.Agent, "agente", 80); _ = Optional(reason, "motivo", 500);
        Wire.Require(request is null || request.Length is >= 8 and <= 100 && request.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'),
            "El identificador de solicitud admite entre 8 y 100 letras, dígitos, guiones o guiones bajos.");
        Wire.Require(request?.StartsWith(ProposalRequest, StringComparison.Ordinal) != true, $"El identificador de solicitud no puede empezar por «{ProposalRequest}».");
    }

    private static TeamMemoryQuery Validate(TeamMemoryQuery query)
    {
        Wire.Require(query.Limit is >= 1 and <= MaximumResults, $"El máximo de entradas está entre 1 y {MaximumResults}.");
        Wire.Require(query.MaxCharacters is >= 1000 and <= 100000, "El tamaño máximo está entre 1.000 y 100.000 caracteres.");
        Wire.Require(query.SinceChange is null or >= 0, "El cambio de partida no puede ser negativo.");
        Wire.Require(query.Kinds is null || query.Kinds.Count is >= 1 and <= 4 && query.Kinds.All(States.ContainsKey), "Los tipos son hallazgo, tarea, decision y correccion.");
        Wire.Require(query.Statuses is null || query.Statuses.Count is >= 1 and <= 8 && query.Statuses.All(s => States.Values.Any(x => x.Open.Contains(s) || x.Closed.Contains(s))), "Estado desconocido.");
        return query with
        {
            Project = Optional(query.Project, "proyecto", MaximumProject), Text = Optional(query.Text?.Replace('\n', ' ').Replace('\r', ' '), "consulta", 2048),
            Scope = query.Scope is null ? null : Validate(query.Scope)
        };
    }
}

/// <summary>Finds quoted words in the current text. Spaces and line breaks do not count: an extraction or a formatter moves them.</summary>
public static class TeamMemoryText
{
    /// <summary>Text of a source file: UTF-8 or, if it is not valid, Windows-1252. Null for anything else.</summary>
    public static string? Decode(byte[] bytes)
    {
        if (Array.IndexOf(bytes, (byte)0) >= 0) return null;
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { }
        try { return StrictWindows1252Encoding.Instance.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    public static string Collapse(string text)
    {
        var result = new StringBuilder(text.Length); var gap = false;
        foreach (var c in text.Normalize(NormalizationForm.FormC))
        {
            if (char.IsWhiteSpace(c)) { gap = result.Length > 0; continue; }
            if (gap) { result.Append(' '); gap = false; }
            result.Append(c);
        }
        return result.ToString();
    }

    /// <summary>The place of some whole words: "5 días" is not in "15 días".</summary>
    private static int Find(string text, string words, int from = 0)
    {
        for (var at = text.IndexOf(words, from, StringComparison.Ordinal); at >= 0; at = text.IndexOf(words, at + 1, StringComparison.Ordinal))
        {
            var end = at + words.Length;
            if ((at == 0 || !char.IsLetterOrDigit(words[0]) || !char.IsLetterOrDigit(text[at - 1]))
                && (end == text.Length || !char.IsLetterOrDigit(words[^1]) || !char.IsLetterOrDigit(text[end]))) return at;
        }
        return -1;
    }

    /// <summary>
    /// Where some whole words are. The places that are part of <paramref name="longer"/> do not count: with "30 días" and
    /// "30 días hábiles", the second does not say the first.
    /// </summary>
    private static List<int> FindAll(string text, string words, string longer)
    {
        var found = new List<int>(); var inside = Find(longer, words);
        for (var at = Find(text, words); at >= 0; at = Find(text, words, at + 1))
            if (inside < 0 || at < inside || at - inside + longer.Length > text.Length || string.CompareOrdinal(text, at - inside, longer, 0, longer.Length) != 0) found.Add(at);
        return found;
    }

    private const int PlaceWords = 3;

    private static string Around(string text, int at, int step, int count)
    {
        var words = new List<string>(count);
        while (words.Count < count)
        {
            while (at >= 0 && at < text.Length && !char.IsLetterOrDigit(text[at])) at += step;
            if (at < 0 || at >= text.Length) break;
            var start = at;
            while (at >= 0 && at < text.Length && char.IsLetterOrDigit(text[at])) at += step;
            words.Add(step > 0 ? text[start..at] : text[(at + 1)..(start + 1)]);
        }
        if (step < 0) words.Reverse();
        return string.Join(' ', words).ToLowerInvariant();
    }

    private static bool Same(string text, int at, int length, TeamMemoryPlace place)
    {
        static int Count(string words) => words.Length == 0 ? 0 : words.Count(c => c == ' ') + 1;
        return Around(text, at - 1, -1, Count(place.Before)) == place.Before && Around(text, at + length, 1, Count(place.After)) == place.After;
    }

    /// <summary>The different places of a passage that say the wrong words. More than one is not enough to know which is wrong.</summary>
    public static List<TeamMemoryPlace> Places(string text, string says, string shouldSay)
    {
        text = Collapse(text);
        return FindAll(text, says, shouldSay).Select(at => new TeamMemoryPlace(Around(text, at - 1, -1, PlaceWords), Around(text, at + says.Length, 1, PlaceWords))).Distinct().ToList();
    }

    /// <summary>Whether a text still says what a correction corrects, and whether it already says the right thing. Without a place, any is good.</summary>
    public static TeamMemoryDatum Compare(string text, string says, string shouldSay, TeamMemoryPlace? place = null)
    {
        text = Collapse(text);
        var wrong = FindAll(text, says, shouldSay).ToLookup(at => place is null || Same(text, at, says.Length, place));
        var right = FindAll(text, shouldSay, says).ToLookup(at => place is null || Same(text, at, shouldSay.Length, place));
        return new(wrong[true].Any(), wrong[false].Any(), right[true].Any(), right[false].Any());
    }

    /// <summary>First and last line where a file has the quoted text; of several places, the closest to a line.</summary>
    public static (int From, int To)? Lines(string file, string quote, int near = 0)
    {
        var text = new StringBuilder(file.Length); var lines = new List<int>(file.Length); var line = 1; var gap = false;
        foreach (var c in file.Normalize(NormalizationForm.FormC))
        {
            if (char.IsWhiteSpace(c)) { gap = text.Length > 0; if (c == '\n') line++; continue; }
            if (gap) { text.Append(' '); lines.Add(line); gap = false; }
            text.Append(c); lines.Add(line);
        }
        var all = text.ToString(); quote = Collapse(quote); (int From, int To)? best = null;
        if (quote.Length == 0) return null;
        for (var at = all.IndexOf(quote, StringComparison.Ordinal); at >= 0; at = all.IndexOf(quote, at + 1, StringComparison.Ordinal))
        {
            (int From, int To) place = (lines[at], lines[at + quote.Length - 1]);
            if (best is null || Math.Abs(place.From - near) < Math.Abs(best.Value.From - near)) best = place;
        }
        return best;
    }
}
