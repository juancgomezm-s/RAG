namespace Rag.Core;

public sealed partial class Workspace
{
    private const string ArchiveImportMarker = ".rag-archive.json";
    private sealed record ArchiveBatchManifest(string ArchiveSha256, int ExpectedRevision, List<LibraryArchiveImportReceipt> Documents);

    public List<LibraryArchiveImportReceipt> ImportDocumentArchive(string id, string authorizedRoot, Guid batch,
        int expectedRevision, byte[] bytes, string archiveSha256, IReadOnlyList<string> paths, string language,
        bool allowPdf, CancellationToken cancellation = default)
    {
        Wire.Require(batch != Guid.Empty && expectedRevision >= 1, "Indica un lote y una revisión de mantenimiento válidos.");
        var selected = DocumentArchivePreview.ExtractSelection(bytes, archiveSha256, paths, allowPdf, cancellation)
            .OrderBy(item => item.ArchivePath, StringComparer.Ordinal).ToList();
        archiveSha256 = archiveSha256.ToLowerInvariant();
        var folder = "inbox-zip-" + batch.ToString("N");
        var files = selected.Select(item => new LibraryUploadFile(item.Name, language, item.Bytes)).ToList();
        var receipts = files.Select((file, index) =>
        {
            var upload = ValidateUploadFile(folder, file, allowPdf, cancellation);
            return new LibraryArchiveImportReceipt(selected[index].ArchivePath, upload.Path, upload.Bytes, upload.Sha256,
                upload.Language, LibraryResourceId(id, upload.Path));
        }).ToList();
        var manifest = Wire.Encode(new ArchiveBatchManifest(archiveSha256, expectedRevision, receipts));
        var request = Wire.Hash(manifest);
        var operations = receipts.Select(item => ArchiveImportOperation(batch, item.Path)).ToArray();

        cancellation.ThrowIfCancellationRequested();
        using var synchronization = OpenLibraryLock("sync", create: true);
        using var access = OpenLibraryLock("access");
        var library = _store.Read(state => MaintenanceLibrary(state, id, authorizedRoot));
        var maintenance = library.Maintenance;
        Wire.Require(maintenance is not null, "Registra la fuente antes de incorporar documentos de un ZIP.");
        var target = Paths.Full(Path.Combine(library.Root, folder));
        Wire.Require(Paths.Within(target, library.Root) && Directory.Exists(library.Root), "La carpeta documental no está disponible.");
        Paths.NoLinks(target);
        var events = maintenance.History.Where(item => operations.Contains(item.OperationId)).ToList();
        if (events.Count > 0)
        {
            Wire.Require(events.Count == receipts.Count && events.All(item => item.Action == LibraryMaintenanceAction.Add
                && item.RequestSha256 == request && item.PreviewId == archiveSha256),
                "El identificador de lote ya corresponde a otra incorporación.");
            VerifyArchiveFolder(library.Root, target, manifest, receipts, cancellation);
            return receipts;
        }

        Wire.Require(maintenance.Active && maintenance.Revision == expectedRevision,
            "Cambió el mantenimiento. Recarga la fuente y revisa una nueva selección.");
        Wire.Require(receipts.Count <= IndexedMaintenanceHistoryWindow
            && maintenance.Revision + receipts.Count <= MaintenanceRevisionLimit(library)
            && maintenance.Documents.Count + receipts.Count <= Math.Max(64, LibraryCapacity(library)),
            "El lote excede la capacidad del historial o del catálogo.");
        var knownPaths = maintenance.KnownPaths.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Wire.Require(receipts.All(item => !knownPaths.Contains(item.Path) && !maintenance.Documents.ContainsKey(item.ResourceId)),
            "Una ruta del lote ya pertenece al catálogo documental.");

        if (Directory.Exists(target))
            VerifyArchiveFolder(library.Root, target, manifest, receipts, cancellation);
        else
        {
            Wire.Require(!File.Exists(target), "El destino del lote ya está ocupado.");
            var observed = ReadMaintenanceSource(library, cancellation);
            Wire.Require(observed.Count + receipts.Count <= LibraryCapacity(library), LibraryFolderLimitMessage(library));
            StoreUploadFolder(library.Root, target, files, ArchiveImportMarker, manifest, cancellation);
        }

        // Once the complete batch has been materialized, finish the catalog update even if the HTTP client disconnects.
        // A failed catalog write leaves the whole batch unregistered; the same confirmation can verify and resume it.
        VerifyArchiveFolder(library.Root, target, manifest, receipts, CancellationToken.None);
        _store.Update(state =>
        {
            var current = MaintenanceLibrary(state, id, authorizedRoot);
            var saved = current.Maintenance;
            Wire.Require(saved is { Active: true } && saved.Revision == expectedRevision,
                "Cambió el mantenimiento antes de guardar el lote.");
            var documents = new Dictionary<string, MaintainedDocument>(saved.Documents, StringComparer.Ordinal);
            var bindings = new Dictionary<string, string>(saved.KnownPaths, StringComparer.Ordinal);
            var history = saved.History.ToList();
            var revision = saved.Revision;
            var revoked = current.Revoked.ToHashSet(StringComparer.Ordinal);
            for (var index = 0; index < receipts.Count; index++)
            {
                var item = receipts[index];
                var document = new MaintainedDocument(item.ResourceId, item.Path, item.Path, false, false,
                    new(null, null, item.Language, null, null));
                documents.Add(item.ResourceId, document);
                bindings.Add(item.Path, item.ResourceId);
                revoked.Add(item.ResourceId);
                history.Add(new(++revision, operations[index], request, archiveSha256, Now, LibraryMaintenanceAction.Add,
                    saved.Title, true, null, document)
                {
                    Archive = new(archiveSha256, item.ArchivePath, item.Sha256)
                });
            }
            TrimMaintenanceHistory(current, history);
            state.DocumentLibraries![id] = current with
            {
                Maintenance = saved with { Revision = revision, Documents = documents, KnownPaths = bindings, History = history },
                Revoked = revoked.Order(StringComparer.Ordinal).ToList(),
                Pending = null,
                Blocked = null
            };
            return true;
        });
        return receipts;
    }

    private static Guid ArchiveImportOperation(Guid batch, string path) =>
        new(Convert.FromHexString(Wire.Id("library-zip-import/1", batch.ToString("N"), path)[..32]));

    private static void VerifyArchiveFolder(string root, string target, string manifest,
        List<LibraryArchiveImportReceipt> receipts, CancellationToken cancellation)
    {
        var marker = new FileInfo(Path.Combine(target, ArchiveImportMarker));
        Paths.NoLinks(marker.FullName);
        Wire.Require(marker.Exists && marker.Length <= 65536 && File.ReadAllText(marker.FullName) == manifest,
            "El identificador de lote ya corresponde a otra carga o su recibo cambió.");
        Wire.Require(Directory.EnumerateFileSystemEntries(target).Take(receipts.Count + 2).Count() == receipts.Count + 1,
            "La carpeta del lote ya no coincide con el recibo.");
        foreach (var item in receipts)
        {
            try { ReadLibraryBytes(root, new(item.ResourceId, "", item.Path, item.Bytes, item.Sha256), item.Path, cancellation); }
            catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        }
    }
}
