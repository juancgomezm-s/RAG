using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>A question whose right answer is known, to see whether the answers get better or worse.</summary>
/// <param name="Answerable">False when the documents do not have the answer: the right thing is not to answer.</param>
/// <param name="Documents">Documents that answer it. Any of them is enough.</param>
/// <param name="Texts">What a right answer says, all of it. Each one admits alternatives separated by a bar.</param>
public sealed record QualityQuestionContent(string Question, bool Answerable, List<string> Documents, List<string> Texts, string? Note = null, bool Active = true);

public sealed record QualityQuestion(string Id, int Revision, QualityQuestionContent Content, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, string UpdatedBy);

/// <summary>What happened with a question in a measurement. No text of the documents or of the answer is kept.</summary>
/// <param name="Outcome">"bien", "mal" or "sin-medir".</param>
/// <param name="Position">Place of the first right document among the ones found, from one.</param>
public sealed record QualityOutcome(string Question, int Revision, string Outcome, string Reason, int? Position, long Milliseconds, List<string> Found);

/// <param name="Task">"busqueda", "respuesta" or "revision".</param>
/// <param name="State">"Running", "Done", "Cancelled", "Failed" or "Interrupted" (the program closed before it ended).</param>
/// <param name="Publication">Publication of the library that was measured.</param>
/// <param name="Engine">How it searched and wrote, with its models.</param>
/// <param name="Version">Build of the program.</param>
public sealed record QualityRun(string Id, string Task, string State, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc, string StartedBy, bool Scheduled,
    string? Publication, string? Engine, string? Version, int Right, int Wrong, int Unmeasured, string? Message);

/// <summary>Something of the documents that a person should look at.</summary>
/// <param name="Key">The same matter has the same key in every review.</param>
/// <param name="Stamp">State of what was reviewed: a matter that was accepted comes back when it changes.</param>
public sealed record QualityFinding(string Key, string Kind, string? Document, string Detail, string Stamp, List<string> Others);

public sealed record QualityFindingView(QualityFinding Finding, DateTimeOffset FirstSeenUtc, bool New, DateTimeOffset? AcceptedUtc, string? AcceptedBy);

/// <param name="Day">From 1, Monday, to 7, Sunday.</param>
/// <param name="Hour">Hour of this computer, from 0 to 23.</param>
/// <param name="Questions">Whether it also measures the search with the questions.</param>
/// <param name="SavedUtc">Only the occurrences after this moment count.</param>
public sealed record QualitySchedule(bool Enabled, int Day, int Hour, bool Questions, DateTimeOffset SavedUtc)
{
    /// <summary>The last time that it had to run, and the next one.</summary>
    public (DateTimeOffset Last, DateTimeOffset Next) Around(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var today = local.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)local.DayOfWeek;
        var last = local.Date.AddDays(-((today - Day + 7) % 7)).AddHours(Hour);
        if (last > local) last = last.AddDays(-7);
        return (At(last), At(last.AddDays(7)));

        DateTimeOffset At(DateTime time)
        {
            // The hour that a time zone skips when its summer begins does not exist: the next one does.
            if (zone.IsInvalidTime(time)) time = time.AddHours(1);
            return new(time, zone.GetUtcOffset(time));
        }
    }

    public bool IsDue(DateTimeOffset now, DateTimeOffset? lastStarted, TimeZoneInfo zone) =>
        Enabled && Around(now, zone).Last is var last && last > SavedUtc && (lastStarted is null || last > lastStarted);
}

public enum QualityChange { Same, Better, Worse, New }

/// <summary>
/// Questions with a known answer, what each measurement gave, what the review of the documents found and when to repeat it.
/// One SQLite file per workspace, apart from the workspace: losing it loses the measurements, not the documents.
/// </summary>
public sealed class QualityStore
{
    public const string FileName = "quality.sqlite";
    private const string Format = "quality/1";
    public const int MaximumQuestions = 500, MaximumQuestion = 2048, MaximumDocuments = 10, MaximumTexts = 10, MaximumText = 300, MaximumNote = 1000, KeptRuns = 60;
    public const string Right = "bien", Wrong = "mal", Unmeasured = "sin-medir";
    private readonly string _path;
    private readonly TimeProvider _clock;

    public QualityStore(string stateDirectory, TimeProvider? clock = null)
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
        Wire.Require(!File.Exists(_path) || !File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint), "El banco de preguntas no puede ser un enlace.");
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
            command.CommandText = "PRAGMA busy_timeout=30000; PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL; PRAGMA temp_store=MEMORY;";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name='meta'";
            if ((long)command.ExecuteScalar()! == 0)
            {
                if (!write) { connection.Dispose(); return null; }
                Create(connection);
            }
            command.CommandText = "SELECT value FROM meta WHERE key='format'";
            Wire.Require(command.ExecuteScalar() as string == Format, "El banco de preguntas tiene un formato que esta versión no admite.");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static void Create(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        Run(connection, """
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            INSERT OR IGNORE INTO meta(key, value) VALUES('format', 'quality/1');
            CREATE TABLE IF NOT EXISTS questions(
                id TEXT PRIMARY KEY, revision INTEGER NOT NULL, question_key TEXT NOT NULL UNIQUE, content TEXT NOT NULL,
                created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL, updated_by TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS runs(
                seq INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, task TEXT NOT NULL, state TEXT NOT NULL, started_utc TEXT NOT NULL, finished_utc TEXT,
                started_by TEXT NOT NULL, scheduled INTEGER NOT NULL, publication TEXT, engine TEXT, version TEXT,
                right_count INTEGER NOT NULL DEFAULT 0, wrong_count INTEGER NOT NULL DEFAULT 0, unmeasured_count INTEGER NOT NULL DEFAULT 0, message TEXT);
            CREATE INDEX IF NOT EXISTS runs_task ON runs(task, seq);
            CREATE TABLE IF NOT EXISTS outcomes(
                run_seq INTEGER NOT NULL REFERENCES runs(seq) ON DELETE CASCADE, question_id TEXT NOT NULL, revision INTEGER NOT NULL,
                outcome TEXT NOT NULL, reason TEXT NOT NULL, position INTEGER, milliseconds INTEGER NOT NULL, found TEXT NOT NULL,
                PRIMARY KEY(run_seq, question_id)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS findings(
                key TEXT PRIMARY KEY, content TEXT NOT NULL, kind TEXT NOT NULL, stamp TEXT NOT NULL, present INTEGER NOT NULL,
                first_run TEXT NOT NULL, first_seen_utc TEXT NOT NULL, accepted_stamp TEXT, accepted_utc TEXT, accepted_by TEXT) WITHOUT ROWID;
            """);
        transaction.Commit();
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static int Run(SqliteConnection connection, string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, sql, values);
        return command.ExecuteNonQuery();
    }

    private static List<T> Read<T>(SqliteConnection connection, Func<SqliteDataReader, T> row, string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(row(reader));
        return result;
    }

    private static string Text(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Time(SqliteDataReader reader, int column) => DateTimeOffset.Parse(reader.GetString(column), CultureInfo.InvariantCulture);
    private static string? Optional(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    // ---------------------------------------------------------------- questions

    public List<QualityQuestion> Questions()
    {
        using var connection = Connect(write: false);
        return connection is null ? [] : Read(connection, Question, "SELECT id, revision, content, created_utc, updated_utc, updated_by FROM questions ORDER BY created_utc, id");
    }

    private static QualityQuestion Question(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetInt32(1), Wire.Decode<QualityQuestionContent>(reader.GetString(2)), Time(reader, 3), Time(reader, 4), reader.GetString(5));

    /// <summary>Saves a new question, or another version of one that starts from the revision that the person read.</summary>
    public QualityQuestion Save(string? id, int? expectedRevision, QualityQuestionContent content, string author)
    {
        content = Validate(content); Wire.Text(author, "quién guarda la pregunta");
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        var key = DocumentReviewText.Plain(content.Question); var now = _clock.GetUtcNow();
        var same = Read(connection, r => r.GetString(0), "SELECT id FROM questions WHERE question_key=$k", ("$k", key)).FirstOrDefault();
        Wire.Require(same is null || same == id, "Esa pregunta ya está en el banco.");
        QualityQuestion saved;
        if (id is null)
        {
            Wire.Require(Read(connection, r => r.GetInt32(0), "SELECT COUNT(*) FROM questions")[0] < MaximumQuestions, $"El banco admite {MaximumQuestions} preguntas.");
            saved = new(Guid.NewGuid().ToString("N"), 1, content, now, now, author);
            Run(connection, "INSERT INTO questions(id, revision, question_key, content, created_utc, updated_utc, updated_by) VALUES($id, 1, $k, $c, $at, $at, $by)",
                ("$id", saved.Id), ("$k", key), ("$c", Wire.Encode(content)), ("$at", Text(now)), ("$by", author));
        }
        else
        {
            var before = Current(connection, id, expectedRevision);
            // Pausing a question, or its note, does not change what is measured: its earlier results are still good.
            if (Wire.Encode(before.Content) == Wire.Encode(content)) return before;
            var measured = Wire.Encode(before.Content with { Note = null, Active = true }) != Wire.Encode(content with { Note = null, Active = true });
            saved = before with { Revision = before.Revision + (measured ? 1 : 0), Content = content, UpdatedUtc = now, UpdatedBy = author };
            Run(connection, "UPDATE questions SET revision=$r, question_key=$k, content=$c, updated_utc=$at, updated_by=$by WHERE id=$id",
                ("$id", id), ("$r", saved.Revision), ("$k", key), ("$c", Wire.Encode(content)), ("$at", Text(now)), ("$by", author));
        }
        transaction.Commit();
        return saved;
    }

    /// <summary>Deletes a question and what the measurements said of it.</summary>
    public void Delete(string id, int expectedRevision)
    {
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        Current(connection, id, expectedRevision);
        Run(connection, "DELETE FROM outcomes WHERE question_id=$id; DELETE FROM questions WHERE id=$id", ("$id", id));
        transaction.Commit();
    }

    private static QualityQuestion Current(SqliteConnection connection, string id, int? expectedRevision)
    {
        var current = Read(connection, Question, "SELECT id, revision, content, created_utc, updated_utc, updated_by FROM questions WHERE id=$id", ("$id", id)).FirstOrDefault()
            ?? throw new KeyNotFoundException("Esa pregunta ya no está en el banco.");
        Wire.Require(current.Revision == expectedRevision, "Otra persona cambió la pregunta. Vuelve a abrirla y aplica tu cambio.");
        return current;
    }

    private static QualityQuestionContent Validate(QualityQuestionContent content)
    {
        Wire.Require(content.Question is not null && content.Documents is not null && content.Texts is not null, "Falta la pregunta.");
        static List<string> Clean(List<string> values) => [.. values.Select(v => TeamMemoryText.Collapse(v ?? "")).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal)];
        var question = TeamMemoryText.Collapse(content.Question); var note = content.Note is null ? null : content.Note.Trim();
        Wire.Require(question.Length is > 0 and <= MaximumQuestion, $"Escribe una pregunta de entre 1 y {MaximumQuestion} caracteres.");
        var documents = Clean(content.Documents); var texts = Clean(content.Texts);
        Wire.Require(documents.Count <= MaximumDocuments && documents.All(Paths.SafeRelative), $"Indica hasta {MaximumDocuments} documentos por su nombre.");
        Wire.Require(texts.Count <= MaximumTexts && texts.All(t => t.Length <= MaximumText && DocumentReviewText.Alternatives(t).Count > 0),
            $"Indica hasta {MaximumTexts} textos de {MaximumText} caracteres, cada uno con letras o números.");
        Wire.Require(note is null || note.Length <= MaximumNote, $"La nota admite {MaximumNote} caracteres.");
        Wire.Require(content.Answerable ? documents.Count + texts.Count > 0 : documents.Count + texts.Count == 0,
            content.Answerable ? "Indica qué documento la responde o qué debe decir la respuesta." : "Si los documentos no tienen la respuesta, no indiques ni documento ni texto.");
        return new(question, content.Answerable, documents, texts, note is { Length: > 0 } ? note : null, content.Active);
    }

    // ---------------------------------------------------------------- measurements

    /// <summary>What the program was doing when it closed does not go on by itself.</summary>
    public void CloseInterrupted()
    {
        using var connection = Connect(write: false);
        if (connection is null) return;
        Run(connection, "UPDATE runs SET state='Interrupted', finished_utc=$at, message='RAG se cerró antes de terminar.' WHERE state='Running'", ("$at", Text(_clock.GetUtcNow())));
    }

    public QualityRun Begin(string task, string startedBy, bool scheduled, string? publication, string? engine, string? version)
    {
        var run = new QualityRun(Guid.NewGuid().ToString("N"), task, "Running", _clock.GetUtcNow(), null, startedBy, scheduled, publication, engine, version, 0, 0, 0, null);
        using var connection = Connect(write: true)!;
        Run(connection, "INSERT INTO runs(id, task, state, started_utc, started_by, scheduled, publication, engine, version) VALUES($id, $task, 'Running', $at, $by, $s, $p, $e, $v)",
            ("$id", run.Id), ("$task", task), ("$at", Text(run.StartedUtc)), ("$by", startedBy), ("$s", scheduled ? 1 : 0), ("$p", publication), ("$e", engine), ("$v", version));
        return run;
    }

    /// <summary>Closes a run. Only a complete measurement keeps its outcomes: half of the questions compare with nothing.</summary>
    public QualityRun Finish(QualityRun run, string state, string? message, IReadOnlyList<QualityOutcome>? outcomes = null)
    {
        outcomes ??= [];
        var done = run with
        {
            State = state, FinishedUtc = _clock.GetUtcNow(), Message = message, Right = outcomes.Count(o => o.Outcome == Right),
            Wrong = outcomes.Count(o => o.Outcome == Wrong), Unmeasured = outcomes.Count(o => o.Outcome == Unmeasured)
        };
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        Run(connection, "UPDATE runs SET state=$s, finished_utc=$at, message=$m, right_count=$r, wrong_count=$w, unmeasured_count=$u WHERE id=$id",
            ("$id", run.Id), ("$s", state), ("$at", Text(done.FinishedUtc!.Value)), ("$m", message), ("$r", done.Right), ("$w", done.Wrong), ("$u", done.Unmeasured));
        foreach (var o in outcomes)
            Run(connection, """
                INSERT INTO outcomes(run_seq, question_id, revision, outcome, reason, position, milliseconds, found)
                SELECT (SELECT seq FROM runs WHERE id=$id), $q, $r, $o, $why, $p, $ms, $f WHERE EXISTS(SELECT 1 FROM questions WHERE id=$q)
                """, ("$id", run.Id), ("$q", o.Question), ("$r", o.Revision), ("$o", o.Outcome), ("$why", o.Reason), ("$p", o.Position), ("$ms", o.Milliseconds), ("$f", Wire.Encode(o.Found)));
        Run(connection, "DELETE FROM runs WHERE task=$t AND seq NOT IN (SELECT seq FROM runs WHERE task=$t ORDER BY seq DESC LIMIT $n)", ("$t", run.Task), ("$n", KeptRuns));
        transaction.Commit();
        return done;
    }

    /// <summary>Runs from the last one.</summary>
    public List<QualityRun> Runs(string? task = null, string? state = null, int limit = KeptRuns)
    {
        using var connection = Connect(write: false);
        return connection is null ? [] : Read(connection, r => new QualityRun(r.GetString(0), r.GetString(1), r.GetString(2), Time(r, 3), r.IsDBNull(4) ? null : Time(r, 4), r.GetString(5),
                r.GetInt32(6) != 0, Optional(r, 7), Optional(r, 8), Optional(r, 9), r.GetInt32(10), r.GetInt32(11), r.GetInt32(12), Optional(r, 13)),
            """
            SELECT id, task, state, started_utc, finished_utc, started_by, scheduled, publication, engine, version, right_count, wrong_count, unmeasured_count, message
            FROM runs WHERE ($t IS NULL OR task=$t) AND ($s IS NULL OR state=$s) ORDER BY seq DESC LIMIT $n
            """, ("$t", task), ("$s", state), ("$n", limit));
    }

    public Dictionary<string, QualityOutcome> Outcomes(string runId)
    {
        using var connection = Connect(write: false);
        return connection is null ? [] : Read(connection, r => new QualityOutcome(r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.GetInt64(5),
                Wire.Decode<List<string>>(r.GetString(6))),
            "SELECT question_id, revision, outcome, reason, position, milliseconds, found FROM outcomes WHERE run_seq=(SELECT seq FROM runs WHERE id=$id)", ("$id", runId))
            .ToDictionary(o => o.Question, StringComparer.Ordinal);
    }

    /// <summary>A question compares only with itself: if what it expects changed, its earlier result says nothing.</summary>
    public static QualityChange Compare(QualityOutcome? before, QualityOutcome after) =>
        before is null || before.Revision != after.Revision || before.Outcome == Unmeasured || after.Outcome == Unmeasured ? QualityChange.New
            : before.Outcome == after.Outcome ? QualityChange.Same : after.Outcome == Right ? QualityChange.Better : QualityChange.Worse;

    // ---------------------------------------------------------------- findings

    /// <summary>Replaces the findings of the kinds that were reviewed. What could not be reviewed stays as it was.</summary>
    public void SaveFindings(string runId, IReadOnlyCollection<string> kinds, IReadOnlyList<QualityFinding> findings)
    {
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var kind in kinds) Run(connection, "UPDATE findings SET present=0 WHERE kind=$k", ("$k", kind));
        var now = Text(_clock.GetUtcNow());
        foreach (var finding in findings)
            Run(connection, """
                INSERT INTO findings(key, content, kind, stamp, present, first_run, first_seen_utc) VALUES($key, $c, $k, $s, 1, $run, $at)
                ON CONFLICT(key) DO UPDATE SET content=$c, kind=$k, present=1, first_run=CASE WHEN stamp=$s THEN first_run ELSE $run END,
                    first_seen_utc=CASE WHEN stamp=$s THEN first_seen_utc ELSE $at END, stamp=$s
                """, ("$key", finding.Key), ("$c", Wire.Encode(finding)), ("$k", finding.Kind), ("$s", finding.Stamp), ("$run", runId), ("$at", now));
        // What someone accepted is remembered: the same matter can be missing from one review and be back in the next.
        Run(connection, "DELETE FROM findings WHERE present=0 AND accepted_stamp IS NULL");
        transaction.Commit();
    }

    public List<QualityFindingView> Findings()
    {
        using var connection = Connect(write: false);
        if (connection is null) return [];
        var last = Read(connection, r => r.GetString(0), "SELECT id FROM runs WHERE task='revision' AND state='Done' ORDER BY seq DESC LIMIT 1").FirstOrDefault();
        return Read(connection, r => new QualityFindingView(Wire.Decode<QualityFinding>(r.GetString(0)), Time(r, 1), r.GetString(2) == last, r.IsDBNull(3) ? null : Time(r, 3), Optional(r, 4)),
            """
            SELECT content, first_seen_utc, first_run, CASE WHEN accepted_stamp=stamp THEN accepted_utc END, CASE WHEN accepted_stamp=stamp THEN accepted_by END
            FROM findings WHERE present=1 ORDER BY kind, first_seen_utc DESC, key
            """);
    }

    /// <summary>Findings that nobody has accepted yet.</summary>
    public int Waiting()
    {
        using var connection = Connect(write: false);
        return connection is null ? 0 : Read(connection, r => r.GetInt32(0), "SELECT COUNT(*) FROM findings WHERE present=1 AND (accepted_stamp IS NULL OR accepted_stamp<>stamp)")[0];
    }

    /// <summary>Accepts findings as they are, or takes it back. Those that changed since the person saw them are left: returns how many were saved.</summary>
    public int Accept(IReadOnlyList<(string Key, string Stamp)> findings, bool accepted, string author)
    {
        using var connection = Connect(write: true)!;
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = Text(_clock.GetUtcNow()); var saved = 0;
        foreach (var (key, stamp) in findings)
            saved += Run(connection, accepted ? "UPDATE findings SET accepted_stamp=stamp, accepted_utc=$at, accepted_by=$by WHERE key=$k AND stamp=$s AND present=1"
                : "UPDATE findings SET accepted_stamp=NULL, accepted_utc=NULL, accepted_by=NULL WHERE key=$k AND stamp=$s AND present=1", ("$k", key), ("$s", stamp), ("$at", now), ("$by", author));
        transaction.Commit();
        return saved;
    }

    // ---------------------------------------------------------------- schedule

    public QualitySchedule Schedule()
    {
        using var connection = Connect(write: false);
        var saved = connection is null ? null : Read(connection, r => r.GetString(0), "SELECT value FROM meta WHERE key='schedule'").FirstOrDefault();
        return saved is null ? new(false, 1, 7, true, DateTimeOffset.MinValue) : Wire.Decode<QualitySchedule>(saved);
    }

    public QualitySchedule SaveSchedule(bool enabled, int day, int hour, bool questions)
    {
        Wire.Require(day is >= 1 and <= 7 && hour is >= 0 and <= 23, "Elige un día de la semana y una hora.");
        var schedule = new QualitySchedule(enabled, day, hour, questions, _clock.GetUtcNow());
        using var connection = Connect(write: true)!;
        Run(connection, "INSERT INTO meta(key, value) VALUES('schedule', $v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$v", Wire.Encode(schedule)));
        return schedule;
    }

    /// <summary>When the last review began that ended, well or badly. One that the program cut short has to be repeated.</summary>
    public DateTimeOffset? LastReviewStarted()
    {
        using var connection = Connect(write: false);
        var last = connection is null ? null : Read(connection, r => r.GetString(0), "SELECT started_utc FROM runs WHERE task='revision' AND state IN ('Done','Failed','Cancelled') ORDER BY seq DESC LIMIT 1").FirstOrDefault();
        return last is null ? null : DateTimeOffset.Parse(last, CultureInfo.InvariantCulture);
    }
}
