using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>A change that nobody accepted yet: it is kept apart and does not count as something that the team knows.</summary>
/// <param name="Entry">The entry that it changes, as it is now; null for a new one.</param>
/// <param name="Revision">The revision that it starts from.</param>
/// <param name="Before">What that revision says.</param>
public sealed record TeamMemoryProposal(string Id, DateTimeOffset Utc, TeamMemoryAuthor Author, string? Reason, TeamMemoryEntry? Entry, int Revision,
    TeamMemoryContent? Before, TeamMemoryContent Content)
{
    /// <summary>The entry that it became, when the same request was already accepted.</summary>
    public TeamMemoryEntry? Saved { get; init; }
    /// <summary>Somebody changed the entry later: accepting it would hide that change.</summary>
    public bool Outdated => Entry is not null && Entry.Revision != Revision;
}

/// <summary>An entry that changed since a moment: "nueva", "cerrada", "reabierta" or "cambiada", with the fields that changed.</summary>
public sealed record TeamMemoryChanged(TeamMemoryEntry Entry, string What, List<string> Fields);

/// <summary>The last thing that somebody saved.</summary>
public sealed record TeamMemoryPresence(TeamMemoryAuthor Author, DateTimeOffset Utc, TeamMemoryEntry Entry);

/// <summary>What somebody needs to go on: their open tasks, what others changed and what the rest is doing.</summary>
/// <param name="Since">Change number from which the changes are listed.</param>
/// <param name="SinceUtc">Moment of that change; null when the client asked for the number.</param>
/// <param name="FromOwn">It is the last thing that they saved. Otherwise they never did, and the last days are shown.</param>
/// <param name="Waiting">Open tasks that nobody started and that are not theirs.</param>
public sealed record TeamMemoryResume(long Since, DateTimeOffset? SinceUtc, bool FromOwn, List<TeamMemoryEntry> Own, int OwnTotal, List<TeamMemoryChanged> Changes, int ChangesTotal,
    List<TeamMemoryEntry> Others, int OthersTotal, int Waiting, List<TeamMemoryPresence> Team, long LastChange);

public sealed partial class TeamMemoryStore
{
    public const int ProposalDays = 30, MaximumProposals = 200, ResumeDays = 7, PresenceDays = 30;
    private const string ProposalRequest = "propuesta-";
    /// <summary>Who signs what the server itself changes.</summary>
    public static readonly TeamMemoryAuthor Server = new("RAG", true);

    /// <summary>
    /// Tables added after the first published version of the file. That version ignores them, so going back to it still opens the
    /// memory. A reader does not change the file: if they are missing, it works with empty ones of its own.
    /// </summary>
    private static void Extend(SqliteConnection connection, bool write)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('revision_extras', 'proposals')";
        if ((long)command.ExecuteScalar()! == 2) return;
        var (temporary, owner) = write ? ("", " REFERENCES entries(seq) ON DELETE CASCADE") : ("TEMP ", "");
        command.CommandText = $"""
            CREATE {temporary}TABLE IF NOT EXISTS revision_extras(
                entry_seq INTEGER NOT NULL{owner}, revision INTEGER NOT NULL, progress TEXT, approver TEXT, approver_verified INTEGER, declared INTEGER,
                PRIMARY KEY(entry_seq, revision)) WITHOUT ROWID;
            CREATE {temporary}TABLE IF NOT EXISTS proposals(
                id TEXT PRIMARY KEY, utc TEXT NOT NULL, entry_seq INTEGER{owner}, revision INTEGER NOT NULL, author TEXT NOT NULL, verified INTEGER NOT NULL,
                agent TEXT, reason TEXT, content TEXT NOT NULL, progress TEXT) WITHOUT ROWID;
            """ + (write ? "CREATE INDEX IF NOT EXISTS revisions_author ON revisions(author, change);" : "");
        using var transaction = write ? connection.BeginTransaction(deferred: false) : null;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction?.Commit();
    }

    /// <summary>The database for a write that only makes sense if there is something.</summary>
    private SqliteConnection? Existing() => File.Exists(_path) ? Connect(write: true) : null;

    // ---------------------------------------------------------------- proposals

    private string Oldest(int days) => _clock.GetUtcNow().AddDays(-days).ToString("O");

    /// <summary>The same request of the same author is always the same proposal.</summary>
    private static string ProposalId(TeamMemoryAuthor author, string? request) => request is null ? Guid.NewGuid().ToString("N")
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(author.Name + "\n" + request)))[..32].ToLowerInvariant();

    /// <summary>The entry that a request became if it was proposed and accepted.</summary>
    public TeamMemoryEntry? Accepted(TeamMemoryAuthor author, string? request)
    {
        using var connection = request is null ? null : Connect(write: false);
        return connection is null ? null : Repeated(connection, ProposalRequest + ProposalId(author, request));
    }

    /// <summary>Keeps a new entry until somebody accepts it.</summary>
    public TeamMemoryProposal Propose(TeamMemoryContent content, TeamMemoryAuthor author, string? reason = null, string? request = null)
    {
        content = Validate(content); ValidateAuthor(author, reason, request);
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        var kept = Keep(connection, null, content, author, reason, request);
        transaction.Commit();
        return kept;
    }

    /// <summary>Keeps a change of an entry until somebody accepts it. It starts from the revision that the client read.</summary>
    public TeamMemoryProposal Propose(string id, int expectedRevision, TeamMemoryChange change, TeamMemoryAuthor author, string? reason = null, string? request = null)
    {
        ValidateAuthor(author, reason, request);
        using var connection = Existing() ?? throw new KeyNotFoundException("La entrada no existe en la memoria del equipo.");
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = Read(connection, id) ?? throw new KeyNotFoundException("La entrada no existe en la memoria del equipo.");
        if (Repeated(connection, ProposalRequest + ProposalId(author, request)) is { } saved && request is not null)
        {
            Wire.Require(saved.Id == id, "Ese identificador de solicitud ya se usó con otra entrada.");
            return new(ProposalId(author, request), saved.UpdatedUtc, author, reason, current, saved.Revision - 1, null, saved.Content) { Saved = saved };
        }
        var after = Next(connection, current, expectedRevision, change, reason);
        Wire.Require(!Same(after, current.Content), "No hay nada que cambiar: la entrada ya dice eso.");
        var kept = Keep(connection, current, after, author, reason, request);
        transaction.Commit();
        return kept;
    }

    private TeamMemoryProposal Keep(SqliteConnection connection, TeamMemoryEntry? entry, TeamMemoryContent content, TeamMemoryAuthor author, string? reason, string? request)
    {
        var id = ProposalId(author, request);
        if (request is not null && Repeated(connection, ProposalRequest + id) is { } saved)
        {
            Wire.Require(entry is null && saved.Revision == 1 && Same(saved.Content, content), "Ese identificador de solicitud ya se usó con otro contenido.");
            return new(id, saved.UpdatedUtc, author, reason, null, 0, null, content) { Saved = saved };
        }
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM proposals WHERE utc<$oldest"; command.Parameters.AddWithValue("$oldest", Oldest(ProposalDays));
        command.ExecuteNonQuery();
        if (ReadProposal(connection, id) is { } known)
        {
            Wire.Require(known.Entry?.Id == entry?.Id && known.Revision == (entry?.Revision ?? 0) && Same(known.Content, content), "Ese identificador de solicitud ya se usó con otra propuesta.");
            return known;
        }
        command.CommandText = "SELECT COUNT(*) FROM proposals";
        Wire.Require((long)command.ExecuteScalar()! < MaximumProposals, $"Hay {MaximumProposals} propuestas sin decidir. Apruébalas o descártalas en la pantalla Memoria del equipo antes de añadir más.");
        command.CommandText = """
            INSERT INTO proposals(id, utc, entry_seq, revision, author, verified, agent, reason, content, progress)
            VALUES($id, $at, $seq, $r, $author, $verified, $agent, $reason, $content, $progress)
            """;
        var now = _clock.GetUtcNow();
        foreach (var (name, value) in new (string, object?)[] { ("$id", id), ("$at", now.ToString("O")), ("$seq", entry is null ? null : Sequence(connection, entry.Id)), ("$r", entry?.Revision ?? 0),
            ("$author", author.Name), ("$verified", author.Verified ? 1 : 0), ("$agent", author.Agent), ("$reason", reason), ("$content", Wire.Encode(content)), ("$progress", content.Progress) })
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
        return new(id, now, author, reason, entry, entry?.Revision ?? 0, entry?.Content, content);
    }

    private List<TeamMemoryProposal> ReadProposals(SqliteConnection connection, string filter, string? id = null)
    {
        var rows = new List<(TeamMemoryProposal Proposal, string? Entry)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT p.id, p.utc, p.author, p.verified, p.agent, p.reason, p.revision, p.content, p.progress, e.id FROM proposals p LEFT JOIN entries e ON e.seq=p.entry_seq WHERE p.utc>=$oldest " + filter;
            command.Parameters.AddWithValue("$oldest", Oldest(ProposalDays));
            if (id is not null) command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add((new(reader.GetString(0), Date(reader.GetString(1)), Author(reader, 2), reader.IsDBNull(5) ? null : reader.GetString(5), null, reader.GetInt32(6), null, Content(reader, 7, 8)),
                    reader.IsDBNull(9) ? null : reader.GetString(9)));
        }
        return rows.Select(row => row.Entry is null ? row.Proposal
            : row.Proposal with { Entry = Read(connection, row.Entry), Before = ReadRevision(connection, row.Entry, row.Proposal.Revision)?.Content }).ToList();
    }

    private TeamMemoryProposal? ReadProposal(SqliteConnection connection, string id) => ReadProposals(connection, "AND p.id=$id", id).SingleOrDefault();

    /// <summary>What is waiting for a decision, from the oldest.</summary>
    public List<TeamMemoryProposal> Proposals()
    {
        using var connection = Connect(write: false);
        using var snapshot = connection?.BeginTransaction(deferred: true);
        return connection is null ? [] : ReadProposals(connection, "ORDER BY p.utc, p.id");
    }

    public TeamMemoryProposal? Proposal(string id)
    {
        using var connection = Connect(write: false);
        return connection is null ? null : ReadProposal(connection, id);
    }

    private const string NoProposal = "Esa propuesta no existe: ya se decidió o venció.";

    /// <summary>
    /// Saves a proposal, signed by whoever made it and with who accepted it. If the entry changed since then nothing is saved.
    /// Accepting it again returns what was saved.
    /// </summary>
    public TeamMemoryEntry Accept(string id, TeamMemoryApproval approval)
    {
        _ = Text(approval.Name, "autor", 1, 200);
        using var connection = Existing() ?? throw new KeyNotFoundException(NoProposal);
        using var transaction = connection.BeginTransaction(deferred: false);
        if (Repeated(connection, ProposalRequest + id) is { } saved) return saved;
        var proposal = ReadProposal(connection, id) ?? throw new KeyNotFoundException(NoProposal);
        if (proposal is { Outdated: true, Entry: { } changed })
            throw new TeamMemoryConflictException(changed, proposal.Revision, proposal.Before is null ? [] : Differences(proposal.Before, changed.Content));
        var entry = proposal.Entry?.Id ?? Guid.NewGuid().ToString("N");
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM proposals WHERE id=$id";
            command.Parameters.AddWithValue("$id", id); command.ExecuteNonQuery();
            if (proposal.Entry is null)
            {
                command.CommandText = "INSERT INTO entries(id, revision, change, project, project_key, kind, status, closed, level, scope_key, updated_utc) VALUES($entry, 0, 0, '', '', '', '', 0, '', '', '')";
                command.Parameters.AddWithValue("$entry", entry); command.ExecuteNonQuery();
            }
        }
        Save(connection, Sequence(connection, entry), proposal.Revision + 1, NextChange(connection), _clock.GetUtcNow(), proposal.Content, proposal.Author, proposal.Reason, ProposalRequest + id, approval);
        var result = Read(connection, entry)!;
        transaction.Commit();
        return result;
    }

    /// <summary>Removes a proposal and its text without saving it.</summary>
    public bool Discard(string id)
    {
        using var connection = Existing();
        if (connection is null) return false;
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM proposals WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery() == 1;
    }

    // ---------------------------------------------------------------- the same thing twice

    private static List<string> Words(string text) => DocumentLexicalSearch.Terms(text).Where(term => !Empty.Contains(term)).Select(term => Start(Normal(term))).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>"redondea" and "redondeo" are the same word here; "30" and "45" are not.</summary>
    private static bool Alike(string a, string b)
    {
        if (a == b) return true;
        var common = 0;
        while (common < a.Length && common < b.Length && a[common] == b[common]) common++;
        return common >= Math.Max(4, Math.Max(a.Length, b.Length) - 2);
    }

    /// <summary>Whether two titles seem to say the same.</summary>
    public static bool SameSubject(string a, string b) => SameSubject(Words(a), Words(b));

    private static bool SameSubject(List<string> a, List<string> b)
    {
        // A number that differs makes them two things: "the limit is 30" does not repeat "the limit is 45".
        static bool Number(string word) => word.All(char.IsAsciiDigit);
        if (!a.Where(Number).ToHashSet().SetEquals(b.Where(Number)) || a.Count == 0 || b.Count == 0) return false;
        var shared = a.Count(x => b.Any(y => Alike(x, y)));
        return shared == a.Count && shared == b.Count || shared >= 2 && 2.0 * shared / (a.Count + b.Count) >= 0.6;
    }

    /// <summary>
    /// Entries of the same project that seem to say already what a new one says, for whoever is about to repeat it. Findings and
    /// decisions that were discarded or replaced also count: somebody already went through that.
    /// </summary>
    public List<TeamMemoryEntry> Similar(TeamMemoryContent content, int limit = 3)
    {
        using var connection = content.Kind == "correccion" ? null : Connect(write: false);
        var words = Words(content.Title);
        if (connection is null || words.Count == 0) return [];
        using var snapshot = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT e.id FROM entries_fts JOIN entries e ON e.seq=entries_fts.rowid WHERE entries_fts MATCH $q AND e.project_key=$p AND e.kind<>'correccion'
                AND (e.closed=0 OR e.kind IN ('hallazgo', 'decision')) ORDER BY bm25(entries_fts, 4.0, 1.0, 2.0), e.seq LIMIT {RelatedCandidates}
            """;
        command.Parameters.AddWithValue("$q", string.Join(" OR ", words.Take(32).Select(word => Match(word.Length > 6 ? word[..^2] : word))));
        command.Parameters.AddWithValue("$p", Normal(content.Project));
        return Entries(connection, command).Where(entry =>
        {
            if (SameSubject(words, Words(entry.Content.Title))) return true;
            // The title can also be a sentence of a longer note of the same kind.
            var all = Words(entry.Content.Title + "\n" + entry.Content.Body);
            return entry.Content.Kind == content.Kind && words.Count >= 4 && words.All(x => all.Any(y => Alike(x, y)));
        }).OrderBy(entry => IsClosed(entry.Content.Kind, entry.Content.Status)).Take(limit).ToList();
    }

    // ---------------------------------------------------------------- going on

    /// <summary>Tasks that somebody is doing and proposals without a decision, to announce them.</summary>
    public (int InProgress, int Proposals) Waiting()
    {
        using var connection = Connect(write: false);
        if (connection is null) return (0, 0);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM entries WHERE kind='tarea' AND status='en-curso'), (SELECT COUNT(*) FROM proposals WHERE utc>=$oldest)";
        command.Parameters.AddWithValue("$oldest", Oldest(ProposalDays));
        using var reader = command.ExecuteReader(); reader.Read();
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    /// <summary>
    /// Where somebody was and what happened since then. <paramref name="name"/> and <paramref name="agent"/> say who asks: with a name,
    /// what they did with any tool is theirs, but the changes are counted from the last time they used this one.
    /// </summary>
    public TeamMemoryResume Resume(string? name, string? agent, string? project = null, long? since = null, int limit = 10)
    {
        project = Optional(project, "proyecto", MaximumProject); name = Optional(name, "autor", 200); agent = Optional(agent, "agente", 80);
        Wire.Require(since is null or >= 0, "El cambio de partida no puede ser negativo.");
        using var connection = Connect(write: false);
        if (connection is null) return new(0, null, false, [], 0, [], 0, [], 0, 0, [], 0);
        using var snapshot = connection.BeginTransaction(deferred: true);
        SqliteCommand Command(string text)
        {
            var command = connection.CreateCommand(); command.CommandText = text.Replace("{project}", project is null ? "" : " AND e.project_key=$p");
            if (project is not null) command.Parameters.AddWithValue("$p", Normal(project));
            return command;
        }
        bool Mine(string author, string? tool) => name is not null ? author == name : agent is not null && string.Equals(tool, agent, StringComparison.OrdinalIgnoreCase);

        long last;
        using (var command = Command("SELECT CAST(value AS INTEGER) FROM meta WHERE key='change'")) last = (long)command.ExecuteScalar()!;

        // From when: what the client asked for, the last thing they saved or, if they never did, the last days.
        DateTimeOffset? moment = null; var own = false; var from = since ?? 0;
        if (since is null)
        {
            (long Change, DateTimeOffset Utc)? Last(string? author, string? tool)
            {
                if (author is null && tool is null) return null;
                using var command = Command("SELECT r.change, r.utc FROM revisions r JOIN entries e ON e.seq=r.entry_seq WHERE 1=1"
                    + (author is null ? "" : " AND r.author=$a") + (tool is null ? "" : " AND r.agent=$t COLLATE NOCASE") + "{project} ORDER BY r.change DESC LIMIT 1");
                if (author is not null) command.Parameters.AddWithValue("$a", author);
                if (tool is not null) command.Parameters.AddWithValue("$t", tool);
                using var reader = command.ExecuteReader();
                return reader.Read() ? (reader.GetInt64(0), Date(reader.GetString(1))) : null;
            }
            if ((Last(name, agent) ?? (name is not null && agent is not null ? Last(name, null) : null)) is { } found) (from, moment, own) = (found.Change, found.Utc, true);
            else
            {
                moment = _clock.GetUtcNow().AddDays(-ResumeDays);
                using var command = Command("SELECT COALESCE(MAX(change), 0) FROM revisions WHERE utc<$from"); command.Parameters.AddWithValue("$from", Oldest(ResumeDays));
                from = (long)command.ExecuteScalar()!;
            }
        }

        // Tasks: theirs if they touched them last, or if they left them for later and nobody started them.
        var tasks = new List<(string Id, bool Started, bool Mine)>();
        using (var command = Command("""
            SELECT e.id, e.status='en-curso', l.author, l.agent, f.author, f.agent FROM entries e JOIN revisions l ON l.entry_seq=e.seq AND l.revision=e.revision
                JOIN revisions f ON f.entry_seq=e.seq AND f.revision=1 WHERE e.kind='tarea' AND e.closed=0{project} ORDER BY e.status='en-curso' DESC, e.change DESC
            """))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                string? Tool(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
                var started = reader.GetInt64(1) != 0;
                tasks.Add((reader.GetString(0), started, Mine(reader.GetString(2), Tool(3)) || !started && Mine(reader.GetString(4), Tool(5))));
            }
        List<TeamMemoryEntry> Load(IEnumerable<string> ids) => ids.Take(limit).Select(id => Read(connection, id)!).ToList();
        var mine = tasks.Where(x => x.Mine).Select(x => x.Id).ToList(); var others = tasks.Where(x => x is { Mine: false, Started: true }).Select(x => x.Id).ToList();

        int total; List<TeamMemoryEntry> touched;
        using (var command = Command("SELECT COUNT(*) FROM entries e WHERE e.change>$c{project}")) { command.Parameters.AddWithValue("$c", from); total = (int)(long)command.ExecuteScalar()!; }
        using (var command = Command("SELECT e.id FROM entries e WHERE e.change>$c{project} ORDER BY e.change DESC LIMIT $n"))
        { command.Parameters.AddWithValue("$c", from); command.Parameters.AddWithValue("$n", 2 * limit); touched = Entries(connection, command); }
        var changes = touched.Select(entry =>
        {
            using var command = RevisionCommand(connection, entry.Id, "AND r.change<=$c ORDER BY r.revision DESC LIMIT 1"); command.Parameters.AddWithValue("$c", from);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return new TeamMemoryChanged(entry, "nueva", []);
            var before = Revision(reader).Content;
            var (was, now) = (IsClosed(before.Kind, before.Status), IsClosed(entry.Content.Kind, entry.Content.Status));
            return new(entry, was == now ? "cambiada" : now ? "cerrada" : "reabierta", Differences(before, entry.Content));
        }).ToList();

        var team = new List<(TeamMemoryAuthor Author, DateTimeOffset Utc, string Entry)>();
        // With MAX, SQLite takes the other columns from the row that has it.
        using (var command = Command("""
            SELECT r.author, r.verified, r.agent, r.utc, e.id, MAX(r.change) FROM revisions r JOIN entries e ON e.seq=r.entry_seq
                WHERE r.utc>=$from AND NOT (r.author=$server AND r.verified=1 AND r.agent IS NULL){project} GROUP BY r.author, r.verified, r.agent ORDER BY MAX(r.change) DESC LIMIT 50
            """))
        {
            command.Parameters.AddWithValue("$from", Oldest(PresenceDays)); command.Parameters.AddWithValue("$server", Server.Name);
            using var reader = command.ExecuteReader();
            while (reader.Read()) if (Author(reader, 0) is var author && !Mine(author.Name, author.Agent)) team.Add((author, Date(reader.GetString(3)), reader.GetString(4)));
        }
        return new(from, moment, own, Load(mine), mine.Count, changes, total, Load(others), others.Count, tasks.Count(x => x is { Mine: false, Started: false }),
            team.Take(limit).Select(x => new TeamMemoryPresence(x.Author, x.Utc, Read(connection, x.Entry)!)).ToList(), last);
    }
}
