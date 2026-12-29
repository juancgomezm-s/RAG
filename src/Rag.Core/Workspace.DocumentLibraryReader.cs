namespace Rag.Core;

public sealed partial class Workspace
{
    /// <summary>
    /// Checks the existing storage selected by a read-only library reader. Never creates
    /// staging, locks or an index. Each subsequent read still revalidates selection/access.
    /// </summary>
    public void ValidateDocumentLibraryReader(string libraryId, CancellationToken cancellation = default)
    {
        Wire.Require(_store.IsReadOnly && ValidLibraryId(libraryId), "Se requiere un lector de biblioteca de solo lectura.");
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: cancellation);
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        var publication = RequireLibraryPublication(library);
        if (IsIndexedLibrary(library))
        {
            // Uses the same path, format and generation-admission checks as normal reads.
            // No writable-store cache, creation mode or maintenance bypass for this preflight.
            using var index = LibraryIndexStore.OpenReadOnly(LibraryIndexPath(library), pooling: false);
            var versions = ManifestVersions(publication.Manifest).Count();
            // A publication whose documents have no readable text has no entry in the index.
            if (versions == 0 && publication.Manifest.Completed.Count > 0) return;
            var stored = index.ReadPublication(publication.Manifest.Id);
            Wire.Require(stored is not null && stored.Space == publication.Manifest.Space
                && stored.Versions == versions
                && stored.Segments == publication.Manifest.Completed.Sum(CheckpointSegments),
                "El índice no acredita la publicación seleccionada.");
        }
        else
        {
            // Legacy/external-v1 keep their extraction evidence in this existing workspace.
            // OpenReadOnly validates its lock, envelope and checksum; never manufactures it.
            _ = LibraryWorkspace()._store.Read(_ => true);
        }
    }
}
