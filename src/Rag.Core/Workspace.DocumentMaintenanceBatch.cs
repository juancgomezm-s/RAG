namespace Rag.Core;

public sealed partial class Workspace
{
    /// <summary>Most documents one batch adds; it fits the replay window of an indexed library's history.</summary>
    public const int MaintenanceBatchMaximumDocuments = IndexedMaintenanceHistoryWindow;

    /// <summary>
    /// F7-H6: registers many new source files in one step. A single Add rescans the whole folder and rewrites the state,
    /// which is quadratic for tens of thousands of files; a batch reads its files once and writes once. Each file still gets its own
    /// history event and starts hidden from readers, exactly like a single Add. Retrying the same batch is a no-op.
    /// </summary>
    public LibraryMaintenanceView AddDocumentMaintenanceBatch(string id, string? authorizedRoot, int expectedRevision, Guid batch,
        IReadOnlyList<string> paths, CancellationToken cancellation = default, Guid? productJob = null)
    {
        Wire.Require(batch != Guid.Empty && expectedRevision >= 1 && paths is { Count: > 0 and <= MaintenanceBatchMaximumDocuments }
            && paths.All(ValidDocumentPath) && paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Count,
            "Indica un lote, una revisión y rutas de documento válidas y distintas.");
        var ordered = paths.Order(StringComparer.Ordinal).ToList();
        var request = Wire.Id("library-maintenance-batch-request/1", expectedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Wire.Encode(ordered));
        var operations = ordered.Select(path => MaintenanceBatchOperation(batch, path)).ToList();
        var operationSet = operations.ToHashSet();

        using var synchronization = OpenLibraryLock("sync", create: true);
        var library = _store.Read(state => MaintenanceLibrary(state, id, authorizedRoot));
        var maintenance = library.Maintenance;
        if(productJob is {} registrationJob){var job=RequireProductJob(library,registrationJob);ProductUnsealedGuard(library,job);
            Wire.Require(job.Stage=="Registering"&&paths.All(job.Registration.ToHashSet(StringComparer.Ordinal).Contains),"Lote ajeno al trabajo.");}
        Wire.Require(maintenance is not null, "Registra la fuente antes de incorporar documentos.");
        var replay = maintenance.History.Where(item => operationSet.Contains(item.OperationId)).ToList();
        if (replay.Count > 0)
        {
            Wire.Require(replay.Count == ordered.Count && replay.All(item => item.Action == LibraryMaintenanceAction.Add
                && item.RequestSha256 == request && item.PreviewId == request), "El identificador de lote ya corresponde a otra incorporación.");
            return new(id, true, maintenance, LibraryStatus(library));
        }
        Wire.Require(maintenance.Active && maintenance.Revision == expectedRevision,
            "Cambió el mantenimiento. Recarga la fuente y revisa una nueva selección.");
        Wire.Require(maintenance.Revision + ordered.Count <= MaintenanceRevisionLimit(library)
            && maintenance.Documents.Count + ordered.Count <= Math.Max(64, LibraryCapacity(library)),
            "El lote excede la capacidad del historial o del catálogo.");
        var known = maintenance.KnownPaths.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Wire.Require(ordered.All(path => !known.Contains(path)), "Una ruta del lote ya pertenece a un documento histórico.");
        ProductPublishCheckpoint?.Invoke("BeforeRegistrationScan");
        // Only the files of this batch are read: with one batch after another, reading the whole folder each time was quadratic.
        var listed = ReadMaintenanceSource(library, cancellation, ordered.ToHashSet(StringComparer.Ordinal)).ToDictionary(item => item.Path, StringComparer.Ordinal);
        var observed = ordered.Select(path => listed.GetValueOrDefault(path)).ToList();
        Wire.Require(observed.All(item => item is not null), "Un archivo del lote no está disponible en la fuente.");
        Wire.Require(observed.All(item => !maintenance.Documents.ContainsKey(item!.ResourceId)),
            "Una identidad del lote ya pertenece al catálogo documental.");
        cancellation.ThrowIfCancellationRequested();

        // This commit only adds hidden entries; the immutable publication and its existing
        // ACL are unchanged. The workspace transaction rechecks revision/job/access generation
        // and preserves concurrent revocations. Keep the producer lease without excluding readers.
        return _store.Update(state =>
        {
            var current = MaintenanceLibrary(state, id, authorizedRoot);
            var saved = current.Maintenance;
            Wire.Require(saved is { Active: true } && saved.Revision == expectedRevision,
                "Cambió el mantenimiento antes de guardar el lote.");
            var documents = new Dictionary<string, MaintainedDocument>(saved.Documents, StringComparer.Ordinal);
            var bindings = new Dictionary<string, string>(saved.KnownPaths, StringComparer.Ordinal);
            var history = saved.History.ToList();
            var revoked = current.Revoked.ToHashSet(StringComparer.Ordinal);
            var revision = saved.Revision;
            for (var index = 0; index < ordered.Count; index++)
            {
                var document = new MaintainedDocument(observed[index]!.ResourceId, ordered[index], ordered[index], false, false, null);
                documents.Add(document.ResourceId, document);
                bindings.Add(document.Path, document.ResourceId);
                revoked.Add(document.ResourceId);
                history.Add(new(++revision, operations[index], request, request, Now, LibraryMaintenanceAction.Add,
                    saved.Title, true, null, document));
            }
            TrimMaintenanceHistory(current, history);
            var next = saved with { Revision = revision, Documents = documents, KnownPaths = bindings, History = history };
            var updated = current with
            {
                Maintenance = next,
                Revoked = revoked.Order(StringComparer.Ordinal).ToList(),
                Pending = null,
                Blocked = null
            };
            if(productJob is {} owner){var job=RequireProductJob(current,owner);ProductUnsealedGuard(current,job);
                updated=updated with{ProductPublish=job with{MaintenanceRevision=revision}};}
            state.DocumentLibraries![id] = updated;
            return new LibraryMaintenanceView(id, true, next, LibraryStatus(updated));
        });
    }

    /// <summary>
    /// F7-H6: shows or hides many published documents in one state change (one write instead of one per document).
    /// Documents already in the requested state are left as they are; every ID must belong to the publication.
    /// </summary>
    public DocumentLibraryStatus SetPublishedDocumentLibraryAccessBatch(string libraryId, string publicationId,
        IReadOnlyCollection<string> resourceIds, bool allowed)
    {
        Wire.Require(LibraryDigest(publicationId) && resourceIds is { Count: > 0 } && resourceIds.All(LibraryDigest),
            "Identificador de biblioteca inválido.");
        using var access = OpenLibraryLock("access");
        var library = ChangeLibrary(libraryId, current =>
        {
            var publication = RequireLibraryPublication(current);
            Wire.Require(publication.Manifest.Id == publicationId, "Cambió la publicación. Actualiza la biblioteca e inténtalo de nuevo.");
            var documents = publication.Manifest.Documents.ToDictionary(x => x.ResourceId, StringComparer.Ordinal);
            var revoked = current.Revoked.ToHashSet(StringComparer.Ordinal);
            foreach (var resourceId in resourceIds)
            {
                Wire.Require(documents.TryGetValue(resourceId, out var document) && (!allowed || EligibleForLibraryRead(current, document)),
                    "Documento retirado o ajeno a la publicación.");
                if (allowed) revoked.Remove(resourceId);
                else revoked.Add(resourceId);
            }
            return current with { Revoked = revoked.Order(StringComparer.Ordinal).ToList(), AccessRevision = IsIndexedLibrary(current) ? checked(current.AccessRevision + 1) : current.AccessRevision };
        });
        return LibraryStatus(library);
    }

    private static Guid MaintenanceBatchOperation(Guid batch, string path) =>
        new(Convert.FromHexString(Wire.Id("library-maintenance-batch/1", batch.ToString("N"), path)[..32]));
}
