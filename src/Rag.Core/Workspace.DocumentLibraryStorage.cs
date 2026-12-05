using System.Text.Json;

namespace Rag.Core;

public sealed partial class Workspace
{
    internal const string ExternalLibraryStorage = "external-index/1";
    internal const int ExternalLibraryDocumentLimit = 32;
    internal const int ExternalLibraryIndexByteLimit = 8 * 1024 * 1024;
    private const long ExternalLibraryStoredIndexByteLimit = 64L * 1024 * 1024;
    private const int ExternalLibraryStoredIndexLimit = 128;
    private const string LibraryHybridVersion = "document-hybrid-library/2";

    internal static int LibraryCapacity(DocumentLibraryState? library)
    {
        Wire.Require(library?.Storage is null or ExternalLibraryStorage or LibraryIndexStorage or LibraryGenerationStorage or LibraryAdmittedGenerationStorage, "Formato de almacenamiento documental no admitido.");
        return library?.Storage switch { ExternalLibraryStorage => ExternalLibraryDocumentLimit, LibraryIndexStorage or LibraryGenerationStorage or LibraryAdmittedGenerationStorage => LibraryIndexedMaximumDocuments, _ => LibraryMaximumDocuments };
    }

    public int DocumentLibraryDocumentLimit(string id) => _store.Read(state => LibraryCapacity(state.DocumentLibraries?.GetValueOrDefault(id)));

    // Explicit creation only: there is no implicit migration or change of an existing legacy library.
    public void CreateExternalIndexDocumentLibrary(string id, string root)
    {
        Wire.Require(ValidLibraryId(id), "Identificador de biblioteca inválido.");
        root = Paths.Full(root); Paths.Separate(root, _store.DirectoryPath); Paths.NoLinks(root);
        Wire.Require(Directory.Exists(root), "La carpeta autorizada debe existir.");
        var existing = _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(id));
        if (existing is not null)
        {
            // An explicit, verified migration supersedes the old creation flag.
            // Reopening is read-only: never convert an arbitrary SQLite library.
            Wire.Require(existing.Root == root && (existing.Storage == ExternalLibraryStorage || ReopensMigratedExternalLibrary(existing)),
                "El modo external-v1 solo crea bibliotecas nuevas; no migra una biblioteca existente.");
            return;
        }
        _store.Read(state =>
        {
            Wire.Require(state.Revision <= 1 && (state.DocumentLibraries?.Count ?? 0) == 0 && state.Snapshots.Count == 0
                && state.Tasks.Count == 0 && state.Evidence.Count == 0,
                "El almacenamiento externo requiere un estado nuevo y vacío; no modifica el formato de un estado existente.");
            return true;
        });
        using var sync = OpenLibraryLock("sync", create: true);
        _store.Update(state =>
        {
            state.DocumentLibraries ??= new(StringComparer.Ordinal);
            if (state.DocumentLibraries.TryGetValue(id, out var prior))
            {
                Wire.Require(prior.Root == root && prior.Storage == ExternalLibraryStorage,
                    "El modo external-v1 solo crea bibliotecas nuevas; no migra una biblioteca existente.");
                return false;
            }
            Wire.Require(state.Revision <= 1 && state.DocumentLibraries.Count == 0 && state.Snapshots.Count == 0
                && state.Tasks.Count == 0 && state.Evidence.Count == 0,
                "El almacenamiento externo requiere un estado nuevo y vacío; no modifica el formato de un estado existente.");
            state.DocumentLibraries.Add(id, new(id, root, null, null, [], null) { Storage = ExternalLibraryStorage });
            return true;
        }, changed => changed);
    }

    private string LibraryIndexPath(string libraryId, string sha) => Path.Combine(LibraryStorage, "indexes", libraryId, sha + ".json");

    private LibraryIndexFile WriteLibraryIndex(string libraryId, DocumentHybridIndex index, CancellationToken cancellation)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(index, Wire.Json);
        Wire.Require(bytes.Length is > 0 and <= ExternalLibraryIndexByteLimit && index.Version == LibraryHybridVersion,
            "El índice externo supera 8 MiB o tiene un formato incompatible.");
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)); var target = LibraryIndexPath(libraryId, sha); var folder = Path.GetDirectoryName(target)!;
        Paths.NoLinks(folder); Directory.CreateDirectory(folder);
        var reference = new LibraryIndexFile(sha, bytes.LongLength, index.Sha256, libraryId);
        if (File.Exists(target)) { ReadLibraryIndexFile(reference); return reference; }
        var saved = Directory.EnumerateFiles(folder).Select(p => new FileInfo(p)).ToList();
        Wire.Require(saved.All(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint)) && saved.Count < ExternalLibraryStoredIndexLimit
            && saved.Sum(f => f.Length) + bytes.Length <= ExternalLibraryStoredIndexByteLimit,
            "La biblioteca alcanzó la cuota de índices (128 archivos o 64 MiB). Se conserva la publicación anterior; no se eliminan versiones automáticamente.");
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, target); // Immutable, same-volume publication; never overwrite a sealed index.
            ReadLibraryIndexFile(reference);
            return reference;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private DocumentHybridIndex ReadLibraryIndexFile(LibraryIndexFile reference)
    {
        Wire.Require(ValidLibraryId(reference.LibraryId) && LibraryDigest(reference.Sha256) && LibraryDigest(reference.IndexSha256)
            && reference.Bytes is > 0 and <= ExternalLibraryIndexByteLimit, "Referencia de índice externo inválida.");
        var path = LibraryIndexPath(reference.LibraryId, reference.Sha256); Paths.NoLinks(Path.GetDirectoryName(path)!);
        var file = new FileInfo(path);
        Wire.Require(file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length == reference.Bytes,
            "Índice externo ausente o incompleto; no se sustituye la publicación.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[checked((int)reference.Bytes)]; stream.ReadExactly(bytes);
        Wire.Require(stream.ReadByte() == -1 && Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) == reference.Sha256, "Huella del índice externo incompatible.");
        var index = JsonSerializer.Deserialize<DocumentHybridIndex>(bytes, Wire.Json);
        Wire.Require(index is not null && index.Version == LibraryHybridVersion && index.Sha256 == reference.IndexSha256,
            "Formato o identidad del índice externo incompatible.");
        return index;
    }

    private DocumentHybridIndex? ReadLibraryIndex(LibraryPublication? publication)
    {
        if (publication?.IndexFile is not { } reference) return publication?.Index;
        Wire.Require(publication.Index is null, "La publicación contiene dos índices incompatibles.");
        var index = ReadLibraryIndexFile(reference);
        var completed = publication.Manifest.Completed.Where(x => x.SegmentIds.Count > 0).ToList();
        Wire.Require(index.Spec.Space == publication.Manifest.Space
            && index.Spec.CorpusResultIds.SequenceEqual(completed.Select(x => x.ResultId).Order(StringComparer.Ordinal))
            && index.Spec.Vectors.Select(x => x.SegmentId).Order(StringComparer.Ordinal)
                .SequenceEqual(completed.SelectMany(x => x.SegmentIds).Order(StringComparer.Ordinal)), "Índice externo ajeno a la publicación.");
        return index;
    }

    private DocumentHybridIndex BuildLibraryHybridIndex(DocumentHybridIndexSpec spec, bool external, CancellationToken cancellation)
        => _store.Read(state =>
        {
            var input = ValidateHybridInput(state, spec, cancellation, external ? ExternalLibraryDocumentLimit : LibraryMaximumDocuments);
            if (external) Wire.Require(input.Segments.Values.Sum(s => (long)System.Text.Encoding.UTF8.GetByteCount(s.Segment.Text)) <= LibraryMaxTotalDerivedBytes,
                "La biblioteca supera 1 MiB de texto derivado; se conserva la publicación anterior.");
            var version = external ? LibraryHybridVersion : HybridVersion;
            return new DocumentHybridIndex(version, HybridDigest(input.Spec, version), input.Spec);
        });
}
