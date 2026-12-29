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
            using var index=IsIndexedLibrary(library)?LibraryIndexStore.OpenReadOnly(LibraryIndexPath(library)):null;
            foreach(var step in publication.Manifest.Completed)
            {
                token.ThrowIfCancellationRequested();
                var results=new List<string>();var segments=0;
                foreach(var version in CheckpointVersions(step))
                {
                    token.ThrowIfCancellationRequested();
                    var b=index is null?LibraryWorkspace().ReadLibraryVersionBundle(version,step.ResultId):index.ReadVersions([version],token)[version];
                    LibraryIndexStore.ValidateBundle(b);
                    Wire.Require(b.Snapshot.Id==b.Snapshot.CalculateId()&&b.Result.Resources.Single().SourceSha256==step.Document.Sha256,"Expediente documental incompatible.");
                    results.Add(b.Result.Id);segments+=b.Result.Resources.Single().Segments.Count;
                }
                Wire.Require(segments==CheckpointSegments(step)&&(step.Unreadable is not null
                    ||step.ResultId==(step.Parts is null?results.Single():PartsResultId(step.Document.VersionId,results))),"Expediente documental incompatible.");
                VerifyLibraryBytes(library.Root,step.Document,step.Document.Path,token);
                VerifyLibraryBytes(LibraryVersionRoot(step.Document),step.Document,Path.GetFileName(step.Document.Path),token);
            }
        }
    }
}
