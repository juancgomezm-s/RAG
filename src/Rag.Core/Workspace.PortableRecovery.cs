namespace Rag.Core;

public sealed partial class Workspace
{
    // Offline integrity check includes denied resources without changing their access state.
    // It validates internal bundles, not an authorization to return their contents to a reader.
    internal void VerifyPortablePublishedLibraries(CancellationToken token)
    {
        foreach(var library in _store.Read(s=>(s.DocumentLibraries??[]).Values.ToList()))
        {
            Wire.Require(library.Published is not null&&library.Pending is null,"Biblioteca incompleta.");
            var publication=library.Published;
            Wire.Require(publication.Manifest.Id==LibraryManifestId(library.Id,publication.Manifest.Space,
                publication.Manifest.Documents,publication.Manifest.IngestionBudget),"Identidad de publicación inválida.");
            using var index=IsIndexedLibrary(library)?LibraryIndexStore.OpenReadOnly(LibraryIndexPath(library.Id)):null;
            var bundles=index?.ReadVersions(publication.Manifest.Documents.Select(d=>d.VersionId),token);
            foreach(var step in publication.Manifest.Completed)
            {
                token.ThrowIfCancellationRequested();
                var b=bundles is null?LibraryWorkspace().ReadLibraryVersionBundle(step.Document.VersionId,step.ResultId):bundles[step.Document.VersionId];
                LibraryIndexStore.ValidateBundle(b);
                Wire.Require(b.Result.Id==step.ResultId&&b.Snapshot.Id==b.Snapshot.CalculateId()
                    &&b.Result.Resources.Single().SourceSha256==step.Document.Sha256
                    &&b.Result.Resources.Single().Segments.Count==CheckpointSegments(step),"Expediente documental incompatible.");
                ReadLibraryBytes(library.Root,step.Document,step.Document.Path,token);
                ReadLibraryBytes(LibraryVersionRoot(step.Document),step.Document,Path.GetFileName(step.Document.Path),token);
            }
        }
    }
}
