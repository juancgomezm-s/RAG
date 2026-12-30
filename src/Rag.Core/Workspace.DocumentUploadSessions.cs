using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>A file the person chose: its path inside the chosen folder, its size and its date.</summary>
public sealed record LibraryUploadEntry(string Path, long Bytes, DateTimeOffset LastModified);

/// <summary>
/// One file of an upload. State: Waiting (bytes are missing), Ready (whole and readable), Rejected, Stored (already in the
/// document folder), Duplicate (its content was there), Conflict (another version is in that path) or Kept (the person
/// chose to keep the version of the folder).
/// </summary>
public sealed record LibraryUploadItem(int Number, string Path, long Bytes, long Received, string State, string? Reason, string? Target);

public sealed record LibraryUploadSession(string Id, string State, string Owner, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc,
    int Files, long Bytes, long Received, Dictionary<string, int> States);

public sealed record LibraryUploadDeclaration(LibraryUploadSession Session, List<LibraryUploadItem> Files);
public sealed record LibraryUploadPage(LibraryUploadSession Session, int Total, List<LibraryUploadItem> Files);

/// <summary>The upload cannot continue now because another operation holds the file or the library.</summary>
public sealed class LibraryUploadBusyException(string message) : IOException(message);

/// <summary>
/// Bloque 3: uploads that survive a reload, a restart or a crash. A session is a folder inside .rag-state of the document
/// folder, on the same volume, so storing a finished file is a rename. It has one SQLite file with the state of each
/// file and one partial file for each one in transit. Bytes are flushed before the database says they arrived; after an
/// interruption the partial file is cut to what the database confirms.
/// </summary>
public sealed partial class Workspace
{
    public const int UploadDeclarationLimit = 1000;
    public const int UploadChunkBytes = 8 * 1024 * 1024;
    private const int UploadOpenSessions = 20;
    private const long UploadDiskReserve = 1024L * 1024 * 1024;
    private const string UploadFormat = "library-upload/1";
    private static readonly TimeSpan UploadHistory = TimeSpan.FromDays(7);

    /// <summary>Free bytes of a volume; tests replace it to check a full disk.</summary>
    internal Func<string, long> UploadFreeSpace { get; set; } = static path => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    /// <summary>Tests stop the process at a named point.</summary>
    internal Action<string>? UploadCheckpoint { get; set; }

    // ---------------------------------------------------------------- sessions

    public LibraryUploadSession CreateLibraryUpload(string id, string authorizedRoot, string owner)
    {
        Wire.Require(owner is { Length: >= 1 and <= 256 }, "Falta quién carga los documentos.");
        var library = UploadLibrary(id, authorizedRoot);
        var folder = UploadRoot(library.Root);
        Directory.CreateDirectory(folder);
        Paths.NoLinks(folder);
        PurgeFinishedUploads(folder);
        Wire.Require(UploadFolders(folder).Count(x => ReadUploadHeader(x) is { State: "Open" } header && header.Library == id) < UploadOpenSessions,
            $"Hay {UploadOpenSessions} cargas sin terminar. Termina o descarta alguna antes de empezar otra.");
        var session = Guid.NewGuid().ToString("N");
        var target = Path.Combine(folder, session);
        Directory.CreateDirectory(target);
        using (var connection = OpenUpload(target, create: true))
        using (var transaction = connection.BeginTransaction())
        {
            Execute(connection, transaction, """
                CREATE TABLE session(id TEXT NOT NULL, format TEXT NOT NULL, library TEXT NOT NULL, owner TEXT NOT NULL,
                    created INTEGER NOT NULL, updated INTEGER NOT NULL, state TEXT NOT NULL);
                CREATE TABLE files(number INTEGER PRIMARY KEY, path TEXT NOT NULL, path_key TEXT NOT NULL UNIQUE, bytes INTEGER NOT NULL,
                    modified INTEGER NOT NULL, received INTEGER NOT NULL, state TEXT NOT NULL, reason TEXT, sha256 TEXT, target TEXT);
                CREATE INDEX files_state ON files(state, number);
                """);
            var now = Now.ToUnixTimeMilliseconds();
            Execute(connection, transaction, "INSERT INTO session VALUES($id,$format,$library,$owner,$now,$now,'Open')",
                ("$id", session), ("$format", UploadFormat), ("$library", id), ("$owner", owner), ("$now", now));
            transaction.Commit();
        }
        return UploadSummary(target);
    }

    /// <summary>Unfinished uploads of this person, newest first; a null owner lists those of everyone.</summary>
    public List<LibraryUploadSession> ListLibraryUploads(string id, string authorizedRoot, string? owner)
    {
        var library = UploadLibrary(id, authorizedRoot, requireActive: false);
        var folder = UploadRoot(library.Root);
        if (!Directory.Exists(folder)) return [];
        Paths.NoLinks(folder);
        return UploadFolders(folder).Where(path => ReadUploadHeader(path) is { State: "Open" } header && header.Library == id && (owner is null || header.Owner == owner))
            .Select(UploadSummary).OrderByDescending(session => session.UpdatedUtc).ToList();
    }

    /// <summary>State of one upload; a null owner (administration) reads any.</summary>
    public LibraryUploadSession ReadLibraryUpload(string id, string authorizedRoot, string session, string? owner) =>
        UploadSummary(RequireUpload(id, authorizedRoot, session, owner, open: false).Folder);

    /// <summary>Files of an upload in the given states, or all.</summary>
    public LibraryUploadPage ListLibraryUploadFiles(string id, string authorizedRoot, string session, string? owner, IReadOnlyCollection<string>? states,
        int offset, int limit)
    {
        Wire.Require(offset >= 0 && limit is >= 1 and <= UploadDeclarationLimit && (states is null || states.Count <= 8 && states.All(UploadState)), "Página de carga inválida.");
        var (folder, _) = RequireUpload(id, authorizedRoot, session, owner, open: false);
        var summary = UploadSummary(folder);
        using var connection = OpenUpload(folder);
        var filter = states is { Count: > 0 } ? " WHERE state IN (" + string.Join(',', states.Select(s => "'" + s + "'")) + ")" : "";
        var total = Convert.ToInt32(Scalar(connection, null, "SELECT COUNT(*) FROM files" + filter), CultureInfo.InvariantCulture);
        var files = ReadUploadRows(connection, null, filter + " ORDER BY number LIMIT $limit OFFSET $offset", ("$limit", limit), ("$offset", offset));
        return new(summary, total, files.Select(row => row.Item).ToList());
    }

    /// <summary>Deletes the partial files of an upload. What was already stored in the document folder stays there.</summary>
    public void DiscardLibraryUpload(string id, string authorizedRoot, string session, string? owner)
    {
        var (folder, _) = RequireUpload(id, authorizedRoot, session, owner);
        using (HoldUploadCommit(folder))
        using (var connection = OpenUpload(folder))
            Execute(connection, null, "UPDATE session SET state='Discarded', updated=$now", ("$now", Now.ToUnixTimeMilliseconds()));
        // A part that is still being received keeps its file open: the next session removes what is left here.
        DeleteUploadFolder(folder);
    }

    // ---------------------------------------------------------------- files

    /// <summary>
    /// Adds files to the upload, or finds them again after an interruption: the same path, size and date return what is
    /// already received. A file that changed since then starts over.
    /// </summary>
    public LibraryUploadDeclaration DeclareLibraryUploadFiles(string id, string authorizedRoot, string session, string? owner,
        IReadOnlyList<LibraryUploadEntry> entries, bool allowPdf, CancellationToken cancellation = default)
    {
        Wire.Require(entries is { Count: >= 1 and <= UploadDeclarationLimit } && entries.All(entry => entry is { Path: not null, Bytes: >= 0 }),
            $"Declara entre 1 y {UploadDeclarationLimit} archivos por petición.");
        var (folder, library) = RequireUpload(id, authorizedRoot, session, owner);
        var numbers = new List<int>();
        var restart = new List<int>();
        using (var connection = OpenUpload(folder))
        using (var transaction = connection.BeginTransaction())
        {
            var next = Convert.ToInt32(Scalar(connection, transaction, "SELECT COALESCE(MAX(number),0) FROM files"), CultureInfo.InvariantCulture) + 1;
            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                var path = UploadPath(entry.Path);
                var modified = entry.LastModified.ToUnixTimeMilliseconds();
                var reason = UploadRejection(library, path, entry.Bytes, allowPdf);
                var key = path.ToUpperInvariant();
                var known = ReadUploadRows(connection, transaction, " WHERE path_key=$key", ("$key", key)).SingleOrDefault();
                if (known is null)
                {
                    Execute(connection, transaction, "INSERT INTO files VALUES($n,$path,$key,$bytes,$modified,0,$state,$reason,NULL,NULL)",
                        ("$n", next), ("$path", path), ("$key", key), ("$bytes", entry.Bytes), ("$modified", modified),
                        ("$state", reason is null ? "Waiting" : "Rejected"), ("$reason", reason));
                    numbers.Add(next++);
                    continue;
                }
                numbers.Add(known.Item.Number);
                var same = known.Item.Bytes == entry.Bytes && known.Modified == modified;
                // A file refused before sending anything is judged again, because the installation may admit it now.
                if (same && !(known.Item is { State: "Rejected", Received: 0 })) continue;
                Execute(connection, transaction, """
                    UPDATE files SET path=$path, bytes=$bytes, modified=$modified, received=0, state=$state, reason=$reason, sha256=NULL, target=NULL WHERE number=$n
                    """, ("$path", path), ("$bytes", entry.Bytes), ("$modified", modified), ("$state", reason is null ? "Waiting" : "Rejected"),
                    ("$reason", reason), ("$n", known.Item.Number));
                restart.Add(known.Item.Number);
            }
            RequireUploadRoom(connection, transaction, library, cancellation);
            TouchUpload(connection, transaction);
            transaction.Commit();
        }
        foreach (var number in restart) DeletePart(folder, number);
        using (var connection = OpenUpload(folder))
        {
            var rows = numbers.Distinct().Chunk(200).SelectMany(chunk => ReadUploadRows(connection, null, $" WHERE number IN ({string.Join(',', chunk)})"))
                .ToDictionary(row => row.Item.Number, row => row.Item);
            return new(UploadSummary(folder), numbers.Select(number => rows[number]).ToList());
        }
    }

    /// <summary>
    /// Receives the bytes of one file from <paramref name="offset"/>. When the offset is not the next expected byte nothing
    /// is written and the answer says where to continue. The last bytes check the format of the whole file.
    /// </summary>
    public async Task<LibraryUploadItem> ReceiveLibraryUploadAsync(string id, string authorizedRoot, string session, string? owner, int number,
        long offset, long length, Stream content, string? sha256 = null, CancellationToken cancellation = default)
    {
        Wire.Require(offset >= 0 && length is >= 1 and <= UploadChunkBytes && (sha256 is null || LibraryDigest(sha256)), "Fragmento de carga inválido.");
        var (folder, library) = RequireUpload(id, authorizedRoot, session, owner);
        using var connection = OpenUpload(folder);
        if (UploadRow(connection, number) is { Item.State: not "Waiting" } finished) return finished.Item;
        FileStream part;
        try
        {
            part = new FileStream(PartPath(folder, number), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException) { throw new LibraryUploadBusyException("Ese archivo se está recibiendo en otra petición."); }
        UploadRowData row;
        string whole;
        await using (part.ConfigureAwait(false))
        {
            // Read again now that this request is the only one with the partial file.
            row = UploadRow(connection, number);
            if (row.Item.State != "Waiting") return row.Item;
            if (part.Length < row.Item.Received)
            {
                Execute(connection, null, "UPDATE files SET received=0 WHERE number=$n", ("$n", number));
                row = UploadRow(connection, number);
            }
            if (row.Item.Received != offset) return row.Item;
            Wire.Require(length <= row.Item.Bytes - offset, "El fragmento sale del tamaño declarado del archivo.");
            part.SetLength(offset);
            part.Position = offset;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[128 * 1024];
                long written = 0;
                int read;
                while (written < length && (read = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - written)), cancellation).ConfigureAwait(false)) != 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await part.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                    written += read;
                }
                if (written != length || sha256 is not null && Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256)
                {
                    part.SetLength(offset);
                    throw new InvalidOperationException(written != length ? "El fragmento llegó incompleto. Vuelve a enviarlo."
                        : "El fragmento llegó dañado. Vuelve a enviarlo.");
                }
            }
            part.Flush(flushToDisk: true);
            UploadCheckpoint?.Invoke("AfterBytes");
            if (offset + length < row.Item.Bytes)
            {
                using var transaction = connection.BeginTransaction();
                Execute(connection, transaction, "UPDATE files SET received=$r WHERE number=$n", ("$r", offset + length), ("$n", number));
                TouchUpload(connection, transaction);
                transaction.Commit();
                return row.Item with { Received = offset + length };
            }
            part.Position = 0;
            whole = DocumentLargeExtraction.HashStream(part, cancellation);
        }
        UploadCheckpoint?.Invoke("BeforeCheck");
        var reason = UploadContentRejection(library, row.Item.Path, PartPath(folder, number), cancellation);
        if (reason is null) File.SetLastWriteTimeUtc(PartPath(folder, number), UploadDate(row.Modified));
        using (var transaction = connection.BeginTransaction())
        {
            Execute(connection, transaction, "UPDATE files SET received=bytes, state=$state, reason=$reason, sha256=$sha WHERE number=$n",
                ("$state", reason is null ? "Ready" : "Rejected"), ("$reason", reason), ("$sha", whole), ("$n", number));
            TouchUpload(connection, transaction);
            transaction.Commit();
        }
        if (reason is not null) DeletePart(folder, number);
        return UploadRow(connection, number).Item;
    }

    // ---------------------------------------------------------------- commit

    /// <summary>
    /// Moves the received files to the document folder. Equal content is not stored twice; another version of the same path
    /// waits for a decision: "replace" keeps the previous file in .rag-state/replaced, "keep" leaves the folder as it is and
    /// "both" stores the new one with another name. It can be repeated after an interruption, and with a
    /// <paramref name="slice"/> it returns after that time with the rest still in Ready.
    /// </summary>
    public LibraryUploadSession CommitLibraryUpload(string id, string authorizedRoot, string session, string? owner, string? conflicts = null,
        IReadOnlyCollection<int>? numbers = null, TimeSpan? slice = null, CancellationToken cancellation = default)
    {
        Wire.Require(conflicts is null or "replace" or "keep" or "both", "Decisión de conflicto desconocida.");
        var (folder, library) = RequireUpload(id, authorizedRoot, session, owner, open: false);
        // The answer of an earlier request was lost: it had already finished.
        if (ReadUploadHeader(folder)?.State == "Done") return UploadSummary(folder);
        using var producer = HoldDocumentLibraryPublish(id);
        FileStream synchronization;
        try { synchronization = OpenLibraryLock("sync", create: true); }
        catch (IOException) { throw new LibraryUploadBusyException("La biblioteca se está actualizando. Termina la carga cuando acabe; los archivos recibidos se conservan."); }
        using (synchronization)
        using (HoldUploadCommit(folder))
        using (var connection = OpenUpload(folder))
        {
            Paths.NoLinks(library.Root);
            // A saved publication resumes only over the folder it planned.
            if (_store.Read(state => MaintenanceLibrary(state, id, authorizedRoot)).ProductPublish is { State: not ("Done" or "Cancelled" or "Conflict") })
                throw new LibraryUploadBusyException("Hay una publicación sin terminar: reanúdala o cancélala. Los archivos recibidos se conservan.");
            var selected = numbers?.ToHashSet();
            var source = UploadSource.Read(library.Root, cancellation);
            // A conflict whose other version is gone is no longer one.
            var rows = ReadUploadRows(connection, null, " WHERE state IN ('Ready','Conflict') ORDER BY number")
                .Where(row => row.Item.State == "Ready" || row.Item.Target is { } other && !source.Has(other)
                    || conflicts is not null && (selected is null || selected.Contains(row.Item.Number))).ToList();
            var pending = new List<(int Number, string State, string? Reason, string? Target)>();
            var clock = Stopwatch.StartNew();
            try
            {
                foreach (var row in rows)
                {
                    if (clock.Elapsed > slice) break;
                    cancellation.ThrowIfCancellationRequested();
                    var decision = row.Item.State == "Conflict" ? conflicts : null;
                    var result = StoreUploadedFile(library, folder, session, row, source, decision, cancellation);
                    pending.Add((row.Item.Number, result.State, result.Reason, result.Target));
                    UploadCheckpoint?.Invoke("AfterMove");
                    if (pending.Count == 200) Save();
                }
            }
            finally { Save(); }
            var open = Convert.ToInt32(Scalar(connection, null, "SELECT COUNT(*) FROM files WHERE state IN ('Waiting','Ready','Conflict')"), CultureInfo.InvariantCulture);
            if (open == 0) Execute(connection, null, "UPDATE session SET state='Done', updated=$now", ("$now", Now.ToUnixTimeMilliseconds()));

            void Save()
            {
                if (pending.Count == 0) return;
                using var transaction = connection.BeginTransaction();
                foreach (var (number, state, reason, target) in pending)
                    Execute(connection, transaction, "UPDATE files SET state=$state, reason=$reason, target=$target, received=CASE WHEN $state='Waiting' THEN 0 ELSE received END WHERE number=$n",
                        ("$state", state), ("$reason", reason), ("$target", target), ("$n", number));
                TouchUpload(connection, transaction);
                transaction.Commit();
                pending.Clear();
            }
        }
        return UploadSummary(folder);
    }

    private (string State, string? Reason, string? Target) StoreUploadedFile(DocumentLibraryState library, string folder, string session,
        UploadRowData row, UploadSource source, string? decision, CancellationToken cancellation)
    {
        var part = PartPath(folder, row.Item.Number);
        var path = source.Existing(row.Item.Path);
        var destination = Path.Combine(library.Root, path);
        if (!File.Exists(part))
        {
            // The process stopped after moving this file and before noting it.
            var moved = row.Item.Target is { } noted ? noted : path;
            return source.Has(moved) && source.Digest(moved, cancellation) == row.Sha256 ? ("Stored", null, moved)
                : ("Waiting", "Falta el archivo recibido. Vuelve a enviarlo.", null);
        }
        if (source.Has(path) && source.Size(path) == row.Item.Bytes && source.Digest(path, cancellation) == row.Sha256)
        {
            File.Delete(part);
            return ("Duplicate", "Ya estaba en la carpeta, sin cambios.", path);
        }
        if (!source.Has(path) && source.Same(row.Item.Bytes, row.Sha256!, cancellation) is { } equal)
        {
            File.Delete(part);
            return ("Duplicate", $"Mismo contenido que {equal}.", equal);
        }
        // Uploads of earlier versions put loose files in an inbox: a newer version of one of them belongs in its place.
        var current = source.Has(path) ? path : source.InboxVersion(path);
        if (current is not null)
        {
            if (decision is null) return ("Conflict", $"Ya hay otra versión en {current}.", current);
            if (decision == "keep") { File.Delete(part); return ("Kept", "Se conserva la versión de la carpeta.", current); }
            if (decision == "replace")
            {
                var retired = Path.Combine(library.Root, ".rag-state", "replaced", session, current);
                Directory.CreateDirectory(Path.GetDirectoryName(retired)!);
                Paths.NoLinks(Path.GetDirectoryName(retired)!);
                destination = Path.Combine(library.Root, current);
                InventoryScanner.ForgetDigest(destination);
                File.Move(destination, retired, overwrite: true);
                UploadCheckpoint?.Invoke("AfterRetire");
                try { File.Move(part, destination, overwrite: false); }
                catch { File.Move(retired, destination, overwrite: false); throw; }
                source.Remove(current);
                source.Add(current, row.Item.Bytes, row.Sha256!);
                return ("Stored", "Sustituye a la versión anterior.", current);
            }
            path = source.FreeName(path);
            destination = Path.Combine(library.Root, path);
        }
        else if (source.Count >= LibraryCapacity(library))
            return ("Ready", $"La biblioteca está llena: admite {LibraryCapacity(library)} documentos.", null);
        Wire.Require(Paths.Within(destination, library.Root), "El archivo sale de la carpeta documental.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Paths.NoLinks(Path.GetDirectoryName(destination)!);
        UploadCheckpoint?.Invoke("BeforeMove");
        File.Move(part, destination, overwrite: false);
        source.Add(path, row.Item.Bytes, row.Sha256!);
        return ("Stored", null, path);
    }

    // ---------------------------------------------------------------- checks

    private DocumentLibraryState UploadLibrary(string id, string authorizedRoot, bool requireActive = true)
    {
        var library = _store.Read(state => MaintenanceLibrary(state, id, authorizedRoot));
        Wire.Require(!requireActive || library.Maintenance is { Active: true }, "Registra y activa la fuente antes de cargar documentos.");
        Paths.NoLinks(library.Root);
        Wire.Require(Directory.Exists(library.Root), "La carpeta documental no está disponible.");
        return library;
    }

    /// <summary>Folders whose files are never published, such as repositories and build output.</summary>
    public static IReadOnlyCollection<string> LibraryExcludedFolders => InventoryScanner.ExcludedDirectories;

    /// <summary>Largest file this library admits for the format of a path.</summary>
    public long DocumentLibraryFileLimit(string libraryId, string path, bool indexedWhenNew = false)
    {
        var library = _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId));
        return library is null ? indexedWhenNew ? DocumentLargeExtraction.FileLimit(path) : LibraryMaximumBytes : UploadFileLimit(library, path);
    }

    private static long UploadFileLimit(DocumentLibraryState library, string path) =>
        IsIndexedLibrary(library) ? DocumentLargeExtraction.FileLimit(path) : LibraryMaximumBytes;

    private static string UploadPath(string path)
    {
        path = path.Replace('\\', '/').Trim('/');
        try { return path.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return path; }
    }

    /// <summary>Why a file cannot be uploaded, from its name and size only; null when it can.</summary>
    private static string? UploadRejection(DocumentLibraryState library, string path, long bytes, bool allowPdf)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (!LibraryExtensions.Contains(extension)) return "Formato no admitido.";
        if (name.StartsWith("~$", StringComparison.Ordinal)) return "Es un archivo temporal de Office.";
        if (path.Split('/')[..^1].FirstOrDefault(InventoryScanner.ExcludedDirectories.Contains) is { } excluded)
            return $"Está en la carpeta {excluded}, que no se publica.";
        if (path.Length > 240) return "La ruta supera 240 caracteres.";
        if (!ValidDocumentPath(path) || !path.Split('/').All(ValidUploadName)) return "El nombre o la ruta tiene caracteres o nombres que Windows no admite.";
        if (bytes == 0) return "El archivo está vacío.";
        var limit = UploadFileLimit(library, path);
        if (bytes > limit) return $"Pesa más de {limit / 1048576} MiB, el máximo de su formato en esta biblioteca.";
        return extension == ".pdf" && !allowPdf ? "Los PDF necesitan Docling, que no está configurado." : null;
    }

    /// <summary>Why the content of a received file cannot be published; null when it can. A PDF is read when it is published.</summary>
    private static string? UploadContentRejection(DocumentLibraryState library, string path, string part, CancellationToken cancellation)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (DocumentPdfExtraction.IsPdf(name))
        {
            Span<byte> header = stackalloc byte[5];
            using var stream = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            return stream.ReadAtLeast(header, 5, throwOnEndOfStream: false) == 5 && header.SequenceEqual("%PDF-"u8) ? null : "El archivo no es un PDF.";
        }
        try
        {
            if (IsIndexedLibrary(library)) DocumentLargeExtraction.Inspect(part, name, cancellation,
                DocumentTextExtraction.SegmenterFor(name, new FileInfo(part).Length));
            else ValidateUploadFile("inbox", new(name, "es", File.ReadAllBytes(part)), allowPdf: false, cancellation);
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { return ex.Message; }
    }

    /// <summary>The library has room for these files and the disk for their bytes twice: here and in the protected copy.</summary>
    private void RequireUploadRoom(SqliteConnection connection, SqliteTransaction transaction, DocumentLibraryState library, CancellationToken cancellation)
    {
        long files = 0, missing = 0, total = 0;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT COUNT(*), COALESCE(SUM(bytes-received),0), COALESCE(SUM(bytes),0) FROM files WHERE state IN ('Waiting','Ready','Conflict')";
            using var reader = command.ExecuteReader();
            if (reader.Read()) (files, missing, total) = (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
        }
        if (files == 0) return;
        var capacity = LibraryCapacity(library);
        // Files that replace or repeat others do not need a place, so only a selection that can never fit is refused here.
        Wire.Require(files <= capacity, $"La biblioteca admite {capacity} documentos y la carga tiene {files}.");
        var shared = string.Equals(Path.GetPathRoot(library.Root), Path.GetPathRoot(_store.DirectoryPath), StringComparison.OrdinalIgnoreCase);
        Check(library.Root, missing + (shared ? total : 0));
        if (!shared) Check(_store.DirectoryPath, total);

        void Check(string path, long needed)
        {
            var free = UploadFreeSpace(path);
            Wire.Require(free - UploadDiskReserve >= needed, string.Create(CultureInfo.GetCultureInfo("es-MX"),
                $"No hay espacio en {Path.GetPathRoot(path)}: la carga necesita {(needed + UploadDiskReserve) / 1073741824.0:0.0} GiB libres y hay {free / 1073741824.0:0.0}."));
        }
    }

    // ---------------------------------------------------------------- storage

    private sealed record UploadHeader(string Library, string Owner, string State, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);
    private sealed record UploadRowData(LibraryUploadItem Item, long Modified, string? Sha256);

    private static bool UploadState(string state) => state is "Waiting" or "Ready" or "Rejected" or "Stored" or "Duplicate" or "Conflict" or "Kept";
    private static string UploadRoot(string root) => Path.Combine(root, ".rag-state", "uploads");
    private static string PartPath(string folder, int number) => Path.Combine(folder, number.ToString(CultureInfo.InvariantCulture) + ".part");
    private static DateTime UploadDate(long milliseconds) =>
        DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(milliseconds, 0, 4102444800000)).UtcDateTime; // 1970 to 2100

    private static IEnumerable<string> UploadFolders(string folder) =>
        Directory.EnumerateDirectories(folder).Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _));

    private (string Folder, DocumentLibraryState Library) RequireUpload(string id, string authorizedRoot, string session, string? owner, bool open = true)
    {
        var library = UploadLibrary(id, authorizedRoot);
        if (!Guid.TryParseExact(session, "N", out _)) throw new KeyNotFoundException("La carga no existe.");
        var folder = Path.Combine(UploadRoot(library.Root), session);
        Paths.NoLinks(folder);
        var header = Directory.Exists(folder) ? ReadUploadHeader(folder) : null;
        if (header is null or { State: "Discarded" } || header.Library != id || owner is not null && header.Owner != owner)
            throw new KeyNotFoundException("La carga no existe.");
        Wire.Require(!open || header.State == "Open", "Esta carga ya terminó.");
        return (folder, library);
    }

    private static UploadHeader? ReadUploadHeader(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "session.db"))) return null;
        try
        {
            using var connection = OpenUpload(folder);
            using var command = Command(connection, null, "SELECT id,format,library,owner,state,created,updated FROM session");
            using var reader = command.ExecuteReader();
            return !reader.Read() || reader.GetString(1) != UploadFormat || reader.GetString(0) != Path.GetFileName(folder) ? null
                : new(reader.GetString(2), reader.GetString(3), reader.GetString(4), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)));
        }
        catch (SqliteException) { return null; } // Interrupted while it was created or deleted.
    }

    private static LibraryUploadSession UploadSummary(string folder)
    {
        var header = ReadUploadHeader(folder) ?? throw new KeyNotFoundException("La carga no existe.");
        using var connection = OpenUpload(folder);
        using var command = Command(connection, null, "SELECT state, COUNT(*), SUM(bytes), SUM(received) FROM files GROUP BY state");
        using var reader = command.ExecuteReader();
        var states = new Dictionary<string, int>(StringComparer.Ordinal);
        long bytes = 0, received = 0; var files = 0;
        while (reader.Read())
        {
            states[reader.GetString(0)] = reader.GetInt32(1);
            files += reader.GetInt32(1);
            if (reader.GetString(0) == "Rejected") continue;
            bytes += reader.GetInt64(2); received += reader.GetInt64(3);
        }
        return new(Path.GetFileName(folder), header.State, header.Owner, header.CreatedUtc, header.UpdatedUtc, files, bytes, received, states);
    }

    private static SqliteConnection OpenUpload(string folder, bool create = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "session.db"), Pooling = false, DefaultTimeout = 30,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            connection.Open();
            // A lost last note only makes the browser send that piece again, so the journal does not wait for the disk.
            Execute(connection, null, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static UploadRowData UploadRow(SqliteConnection connection, int number) =>
        ReadUploadRows(connection, null, " WHERE number=$n", ("$n", number)).SingleOrDefault() ?? throw new KeyNotFoundException("El archivo no pertenece a la carga.");

    private static List<UploadRowData> ReadUploadRows(SqliteConnection connection, SqliteTransaction? transaction, string filter, params (string, object?)[] values)
    {
        using var command = Command(connection, transaction, "SELECT number,path,bytes,received,state,reason,target,modified,sha256 FROM files" + filter, values);
        using var reader = command.ExecuteReader();
        var rows = new List<UploadRowData>();
        while (reader.Read())
            rows.Add(new(new(reader.GetInt32(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)), reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] values)
    {
        using var command = Command(connection, transaction, sql, values);
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = Command(connection, transaction, sql);
        return command.ExecuteScalar();
    }

    private void TouchUpload(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, "UPDATE session SET updated=$now", ("$now", Now.ToUnixTimeMilliseconds()));

    private static FileStream HoldUploadCommit(string folder)
    {
        try { return new(Path.Combine(folder, "commit.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { throw new LibraryUploadBusyException("La carga ya se está terminando en otra petición."); }
    }

    private static void DeletePart(string folder, int number)
    {
        try { File.Delete(PartPath(folder, number)); }
        catch (IOException) { throw new LibraryUploadBusyException("Ese archivo se está recibiendo en otra petición."); }
    }

    private static void DeleteUploadFolder(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Removes finished sessions after a week, which only hold a list of files. An unfinished one is never removed here.</summary>
    private void PurgeFinishedUploads(string folder)
    {
        foreach (var path in UploadFolders(folder).ToList())
            if (ReadUploadHeader(path) is { State: not "Open" } header
                && (header.State == "Discarded" || Now - header.UpdatedUtc > UploadHistory)) DeleteUploadFolder(path);
    }

    /// <summary>Paths, sizes and digests of the document folder, kept up to date while a session is stored.</summary>
    private sealed class UploadSource
    {
        private readonly string _root;
        private readonly Dictionary<string, (string Path, long Bytes)> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<long, HashSet<string>> _sizes = [];
        private readonly Dictionary<string, List<string>> _inbox = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _digests = new(StringComparer.OrdinalIgnoreCase);

        private UploadSource(string root) => _root = root;
        internal int Count => _files.Count;

        internal static UploadSource Read(string root, CancellationToken cancellation)
        {
            var source = new UploadSource(root);
            var pending = new Stack<string>([root]);
            while (pending.TryPop(out var directory))
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    var relative = Paths.Relative(root, entry.FullName);
                    if (entry is FileInfo file)
                    {
                        if (LibraryExtensions.Contains(file.Extension.ToLowerInvariant())) source.Add(relative, file.Length, null);
                    }
                    else if (!InventoryScanner.ExcludedDirectories.Contains(entry.Name))
                    {
                        source._folders[relative] = relative;
                        pending.Push(entry.FullName);
                    }
                }
            return source;
        }

        /// <summary>The path as the folder already writes it: Windows does not tell capital letters apart, identifiers do.</summary>
        internal string Existing(string path)
        {
            if (_files.TryGetValue(path, out var file)) return file.Path;
            for (var cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
                if (_folders.TryGetValue(path[..cut], out var folder)) return folder + path[cut..];
            return path;
        }

        internal bool Has(string path) => _files.ContainsKey(path);

        internal string Digest(string path, CancellationToken cancellation)
        {
            if (_digests.TryGetValue(path, out var known)) return known;
            var file = new FileInfo(Path.Combine(_root, path));
            var digest = InventoryScanner.KnownDigest(file) ?? DocumentLargeExtraction.HashFile(file.FullName, cancellation);
            InventoryScanner.RememberDigest(file, digest);
            return _digests[path] = digest;
        }

        internal long Size(string path) => _files[path].Bytes;

        /// <summary>The first file with this content, if any.</summary>
        internal string? Same(long bytes, string sha256, CancellationToken cancellation) =>
            _sizes.GetValueOrDefault(bytes)?.Order(StringComparer.Ordinal).FirstOrDefault(candidate => Digest(candidate, cancellation) == sha256);

        internal string? InboxVersion(string path) => !path.Contains('/') && _inbox.GetValueOrDefault(path) is [var only] ? only : null;

        internal string FreeName(string path)
        {
            var extension = Path.GetExtension(path);
            for (var number = 2; ; number++)
            {
                var candidate = $"{path[..^extension.Length]} ({number}){extension}";
                if (!Has(candidate) && !File.Exists(Path.Combine(_root, candidate))) return candidate;
            }
        }

        internal void Add(string path, long bytes, string? sha256)
        {
            _files[path] = (path, bytes);
            if (!_sizes.TryGetValue(bytes, out var same)) _sizes[bytes] = same = new(StringComparer.OrdinalIgnoreCase);
            same.Add(path);
            if (sha256 is not null) _digests[path] = sha256; else _digests.Remove(path);
            for (var cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1)) _folders.TryAdd(path[..cut], path[..cut]);
            if (path.StartsWith("inbox-", StringComparison.Ordinal) && path.Split('/') is [_, var name])
                (_inbox.TryGetValue(name, out var versions) ? versions : _inbox[name] = []).Add(path);
        }

        internal void Remove(string path)
        {
            if (!_files.Remove(path, out var file)) return;
            _sizes[file.Bytes].Remove(path);
            _digests.Remove(path);
            if (path.StartsWith("inbox-", StringComparison.Ordinal) && path.Split('/') is [_, var name]) _inbox.GetValueOrDefault(name)?.Remove(path);
        }
    }
}
