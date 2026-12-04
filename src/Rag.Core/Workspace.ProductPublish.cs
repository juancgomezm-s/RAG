namespace Rag.Core;

public sealed class DocumentPublishConflictException(string message):InvalidOperationException(message);
public sealed class DocumentPublishBusyException():IOException("Otro proceso está publicando esta biblioteca. Espera a que termine.");

// Stored inside the checksummed, atomically replaced workspace, never a client-side intent file.
public sealed record LibraryProductPdfProgress(string Path,string State,int Count,bool Reused);
public sealed record LibraryProductPublishJob(string Version,Guid Id,string PlanId,string SourceSha256,string ProfileId,
    bool MakeVisible,List<string> Added,List<string> Updated,List<string> Removed,List<string> Registration,
    long AccessRevision,long PreviousSequence,string? PreviousPublication,int MaintenanceRevision,
    string State,string Stage,DateTimeOffset StartedUtc)
{
    public string? TargetDocumentsSha256 {get;init;}
    public string? SelectedSpaceSha256 {get;init;}
    public string? PublicationId {get;init;}
    public long? SealedSequence {get;init;}
    public DateTimeOffset? FinishedUtc {get;init;}
    public string? ErrorCode {get;init;}
    public List<LibraryProductPdfProgress> PdfPreparation {get;init;}=[];
}

public sealed partial class Workspace
{
    private sealed record ProductPublishScope(string Directory,string Library,Guid Job);
    private static readonly AsyncLocal<ProductPublishScope?> ActiveProductPublish=new();
    internal Action<string>? ProductPublishCheckpoint {get;set;}
    public LibraryProductPublishJob? ReadDocumentLibraryPublishJob(string id)=>_store.Read(s=>s.DocumentLibraries?.GetValueOrDefault(id)?.ProductPublish);
    public long DocumentLibraryAccessRevision(string id)=>_store.Read(s=>s.DocumentLibraries?.GetValueOrDefault(id)?.AccessRevision??0);

    // One producer per library across processes. OS releases this existing-pattern lock on process exit.
    public IDisposable HoldDocumentLibraryPublish(string id)
    {
        Wire.Require(ValidLibraryId(id),"Biblioteca inválida.");
        try{return OpenLibraryLock("product-publish-"+id,create:true);}catch(IOException){throw new DocumentPublishBusyException();}
    }
    public bool DocumentLibraryPublishIsRunning(string id)
    {
        Wire.Require(ValidLibraryId(id),"Biblioteca inválida.");
        var file=Path.Combine(LibraryStorage,"product-publish-"+id+".lock");
        Paths.NoLinks(file);
        if(!File.Exists(file))return false;
        try {using var probe=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);return false;}
        catch(IOException){return true;}
    }
    public IDisposable UseDocumentLibraryPublishJob(string id,Guid job)
    {
        Wire.Require(ReadDocumentLibraryPublishJob(id)?.Id==job,"Trabajo ajeno a la biblioteca.");
        var prior=ActiveProductPublish.Value;ActiveProductPublish.Value=new(_store.DirectoryPath,id,job);
        return new ProductScopeRelease(()=>ActiveProductPublish.Value=prior);
    }
    private sealed class ProductScopeRelease(Action close):IDisposable{public void Dispose()=>close();}
    private static string ProductSourceFingerprint(IEnumerable<LibraryDocument> files)=>
        Wire.Id(Wire.Encode(files.Select(f=>new[]{f.Path,f.Sha256})));

    public LibraryProductPublishJob BeginDocumentLibraryPublish(string id,string source,string planId,string sourceSha256,
        string profileId,long accessRevision,bool makeVisible,List<string> added,List<string> updated,List<string> removed,
        CancellationToken token=default,Guid? wikipediaImport=null)
    {
        using var sync=OpenLibraryLock("sync",create:true);using var access=OpenLibraryLock("access");
        var library=_store.Read(s=>RequireLibrary(s,id));
        if(library.WikipediaImport is {State:"Ready"} wiki)
            Wire.Require(wikipediaImport==wiki.Id&&wiki.SourceSha256==sourceSha256&&wiki.AccessRevision==accessRevision&&wiki.MakeVisible==makeVisible,"Confirma el paquete de Wikipedia pendiente con su opción original.");
        Wire.Require(IsIndexedLibrary(library)&&library.Root==Paths.Full(source)&&library.Maintenance is {Active:true}
            &&library.AccessRevision==accessRevision,"Cambió la fuente o el acceso; revisa la publicación.");
        Wire.Require(library.ProductPublish is null or {State:"Done" or "Cancelled" or "Conflict"},
            "Hay un trabajo guardado. Reanúdalo o cancélalo antes de publicar otro.");
        Wire.Require(ProductSourceFingerprint(ReadMaintenanceSource(library,token))==sourceSha256,"La carpeta cambió desde la vista previa.");
        var known=library.Maintenance!.Documents.Values.Select(d=>d.Path).ToHashSet(StringComparer.Ordinal);
        var job=new LibraryProductPublishJob("library-product-publish/1",Guid.NewGuid(),planId,sourceSha256,profileId,makeVisible,
            added.ToList(),updated.ToList(),removed.ToList(),added.Where(p=>!known.Contains(p)).ToList(),accessRevision,
            library.PublicationSequence,library.Published?.Manifest.Id,library.Maintenance.Revision,"Running","Registering",Now);
        ValidateProductPublish(library with{ProductPublish=job});token.ThrowIfCancellationRequested();
        return _store.Update(s=>{
            var current=RequireLibrary(s,id);Wire.Require(Wire.Encode(current)==Wire.Encode(library),"Cambió la biblioteca antes de guardar el trabajo.");
            s.DocumentLibraries![id]=current with{ProductPublish=job,WikipediaImport=current.WikipediaImport is {State:"Ready"} w?w with{JobId=job.Id}:current.WikipediaImport};return job;
        });
    }

    private static LibraryProductPublishJob RequireProductJob(DocumentLibraryState library,Guid id)=>
        library.ProductPublish is {} job&&job.Id==id?job:throw new InvalidOperationException("El trabajo ya no corresponde a esta biblioteca.");
    private static void ProductUnsealedGuard(DocumentLibraryState library,LibraryProductPublishJob job)
    {
        ProductRequire(job.State=="Running"&&library.PublicationSequence==job.PreviousSequence
            &&library.Published?.Manifest.Id==job.PreviousPublication&&library.AccessRevision==job.AccessRevision
            &&library.Maintenance is {Active:true} m&&m.Revision==job.MaintenanceRevision,
            "Cambió la publicación, el mantenimiento o el acceso; el trabajo requiere revisión.");
    }
    public LibraryProductPublishJob ReadyDocumentLibraryPublish(string id,Guid jobId,CancellationToken token)
    {
        // Preparing the same job changes no published content or access. The producer lease
        // and final workspace guard protect it without excluding readers during source scans.
        using var sync=OpenLibraryLock("sync",create:true);
        var library=_store.Read(s=>RequireLibrary(s,id));var job=RequireProductJob(library,jobId);ProductUnsealedGuard(library,job);
        Wire.Require(job.Stage=="Registering"&&job.Registration.All(p=>library.Maintenance!.KnownPaths.ContainsKey(p)),"El lote no está registrado.");
        var files=ReadMaintenanceSource(library,token);Wire.Require(ProductSourceFingerprint(files)==job.SourceSha256,"Cambió la fuente del trabajo.");
        var documents=EligibleLibraryDocuments(library,ScanLibrary(id,library.Root,token,false,LibraryCapacity(library)));
        job=job with{Stage="Syncing",TargetDocumentsSha256=Wire.Id(Wire.Encode(documents))};
        ProductPublishCheckpoint?.Invoke("BeforeReadyCommit");token.ThrowIfCancellationRequested();
        return _store.Update(s=>{var current=RequireLibrary(s,id);ProductUnsealedGuard(current,RequireProductJob(current,jobId));s.DocumentLibraries![id]=current with{ProductPublish=job};return job;});
    }
    public LibraryProductPublishJob ResumeDocumentLibraryPublish(string id,Guid jobId,string profileId)
    {
        using var access=OpenLibraryLock("access");
        return _store.Update(s=>{
            var library=RequireLibrary(s,id);var job=RequireProductJob(library,jobId);
            Wire.Require(job.State is "Running" or "Failed" && job.ProfileId==profileId,"El trabajo está cerrado o cambió el perfil; no se reinterpreta.");
            if(job.Stage is "Registering" or "Syncing")ProductUnsealedGuard(library,job with{State="Running"});
            else RequireProductPublication(library,job);
            job=job with{State="Running",FinishedUtc=null,ErrorCode=null};s.DocumentLibraries![id]=library with{ProductPublish=job};return job;
        });
    }
    private static void RequireProductPublication(DocumentLibraryState library,LibraryProductPublishJob job)=>
        ProductRequire(job.PublicationId is not null&&job.PublicationId==library.Published?.Manifest.Id
            &&job.SealedSequence==library.PublicationSequence,"La publicación del trabajo fue desplazada; no se sustituye por otro corte.");

    // Called within the SAME state replacement as the publication seal, under the access lock.
    private DocumentLibraryState SealProductPublication(DocumentLibraryState prior,DocumentLibraryState next)
    {
        next=next with{PublicationSequence=checked(prior.PublicationSequence+1)};
        if(ActiveProductPublish.Value is {} operation&&operation.Directory==_store.DirectoryPath&&operation.Library==prior.Id)
            ProductRequire(prior.ProductPublish is {State:"Running",Stage:"Syncing"} own&&own.Id==operation.Job,"El trabajo fue cancelado o sustituido antes del sello.");
        if(prior.ProductPublish is not {State:"Running",Stage:"Syncing"} job)return AttachWikipediaPublication(prior,next);
        ProductRequire(ActiveProductPublish.Value==new ProductPublishScope(_store.DirectoryPath,prior.Id,job.Id),"Otra operación no puede finalizar este trabajo.");
        ProductUnsealedGuard(prior,job);
        ProductRequire(job.TargetDocumentsSha256==Wire.Id(Wire.Encode(next.Published!.Manifest.Documents)),"La publicación no corresponde al lote guardado.");
        ProductRequire(job.SelectedSpaceSha256==Wire.Id(Wire.Encode(next.Published.Manifest.Space)),"El espacio efectivo no corresponde al trabajo.");
        var revoked=next.Revoked.ToHashSet(StringComparer.Ordinal);
        if(job.MakeVisible){
            var added=job.Added.ToHashSet(StringComparer.Ordinal);var old=prior.Published?.Manifest.Documents.Select(d=>d.ResourceId).ToHashSet(StringComparer.Ordinal)??[];
            foreach(var document in next.Published.Manifest.Documents.Where(d=>added.Contains(d.Path)&&!old.Contains(d.ResourceId)))
                if(EligibleForLibraryRead(next,document))revoked.Remove(document.ResourceId);
        }
        return AttachWikipediaPublication(prior,next with{Revoked=revoked.Order(StringComparer.Ordinal).ToList(),ProductPublish=job with{Stage="PreparingFigures",PublicationId=next.Published!.Manifest.Id,SealedSequence=next.PublicationSequence}});
    }
    private void GuardProductSynchronization(DocumentLibraryState library)
    {
        if(library.WikipediaImport is {State:"Ready"} wiki)
            ProductRequire(library.ProductPublish is {State:"Running"} j&&j.Id==wiki.JobId&&ActiveProductPublish.Value==new ProductPublishScope(_store.DirectoryPath,library.Id,j.Id),"Hay un paquete de Wikipedia pendiente; confirma, reanuda o retira su trabajo.");
        if(library.ProductPublish is not {State:"Running"} job)return;
        ProductRequire(job.Stage=="Syncing"&&ActiveProductPublish.Value==new ProductPublishScope(_store.DirectoryPath,library.Id,job.Id),"Hay un trabajo de publicación guardado; utiliza su reanudación.");
        ProductUnsealedGuard(library,job);
    }
    private DocumentLibraryState BindProductPublishSpace(DocumentLibraryState library,DocumentVectorSpace space)
    {
        if(ActiveProductPublish.Value is not {} op||op.Directory!=_store.DirectoryPath||op.Library!=library.Id)return library;
        var job=RequireProductJob(library,op.Job);ProductUnsealedGuard(library,job);
        var digest=Wire.Id(Wire.Encode(space));ProductRequire(job.SelectedSpaceSha256 is null||job.SelectedSpaceSha256==digest,"Cambió el espacio efectivo de embeddings del trabajo.");
        return library with{ProductPublish=job with{SelectedSpaceSha256=digest}};
    }
    private void ProbeProductPublish(string id)
    {
        if(ActiveProductPublish.Value is not {} op||op.Directory!=_store.DirectoryPath||op.Library!=id)return;
        var job=ReadDocumentLibraryPublishJob(id);
        if(job?.Id==op.Job&&job.State=="Cancelled")throw new OperationCanceledException("Publicación cancelada.");
        ProductRequire(job?.Id==op.Job&&job.State=="Running","El trabajo de publicación cambió.");
    }
    public LibraryProductPublishJob CompleteDocumentLibraryPublish(string id,Guid jobId,List<LibraryProductPdfProgress> figures)
    {
        using var access=OpenLibraryLock("access");
        return _store.Update(s=>{var library=RequireLibrary(s,id);var job=RequireProductJob(library,jobId);RequireProductPublication(library,job);
            Wire.Require(job.State=="Running"&&job.Stage=="PreparingFigures","El trabajo no puede confirmarse.");
            job=job with{State="Done",Stage="Complete",FinishedUtc=Now,PdfPreparation=figures.ToList()};s.DocumentLibraries![id]=library with{ProductPublish=job};return job;});
    }
    public void StopDocumentLibraryPublish(string id,Guid jobId,string state)
    {
        Wire.Require(state is "Cancelled" or "Failed" or "Conflict","Estado de trabajo inválido.");using var access=OpenLibraryLock("access");
        _store.Update(s=>{var library=RequireLibrary(s,id);var job=RequireProductJob(library,jobId);if(job.State is "Done" or "Cancelled" or "Conflict")return false;
            s.DocumentLibraries![id]=library with{ProductPublish=job with{State=state,FinishedUtc=Now,ErrorCode=state}};return true;},changed=>changed);
    }
    internal static void ValidateProductPublish(DocumentLibraryState library)
    {
        Wire.Require(library.AccessRevision>=0&&library.PublicationSequence>=0,"Generación documental inválida.");
        if(library.ProductPublish is not {} j)return;
        var addedSet=j.Added?.ToHashSet(StringComparer.Ordinal)??[];
        static bool PathsValid(List<string>? p)=>p is {Count:<=LibraryIndexedMaximumDocuments}&&p.All(ValidDocumentPath)&&p.Distinct(StringComparer.Ordinal).Count()==p.Count;
        Wire.Require(IsIndexedLibrary(library)&&j.Version=="library-product-publish/1"&&j.Id!=Guid.Empty&&LibraryDigest(j.PlanId)&&LibraryDigest(j.SourceSha256)&&LibraryDigest(j.ProfileId)
            &&PathsValid(j.Added)&&PathsValid(j.Updated)&&PathsValid(j.Removed)&&PathsValid(j.Registration)&&j.Registration.All(addedSet.Contains)
            &&j.AccessRevision>=0&&j.AccessRevision<=library.AccessRevision&&j.PreviousSequence>=0&&j.PreviousSequence<=library.PublicationSequence
            &&(j.PreviousPublication is null||LibraryDigest(j.PreviousPublication))&&j.MaintenanceRevision>=1&&j.StartedUtc!=default
            &&j.State is "Running" or "Done" or "Cancelled" or "Failed" or "Conflict"
            &&j.Stage is "Registering" or "Syncing" or "PreparingFigures" or "Complete"
            &&(j.Stage=="Registering"||LibraryDigest(j.TargetDocumentsSha256??""))
            &&(j.SelectedSpaceSha256 is null||LibraryDigest(j.SelectedSpaceSha256))
            &&(j.Stage is "Registering" or "Syncing"?j.PublicationId is null&&j.SealedSequence is null:LibraryDigest(j.PublicationId??"")&&j.SealedSequence is >=0&&j.SealedSequence<=library.PublicationSequence)
            &&(j.State=="Done"?j.Stage=="Complete"&&j.FinishedUtc is not null:true)
            &&j.ErrorCode is null or "Failed" or "Conflict" or "Cancelled"
            &&j.PdfPreparation is {Count:<=8}&&j.PdfPreparation.All(p=>ValidDocumentPath(p.Path)&&p.State is "Complete" or "Partial" or "Empty" or "AccessRevoked" or "NoText" or "Failed"&&p.Count is >=0 and <=32)
            &&System.Text.Encoding.UTF8.GetByteCount(Wire.Encode(j))<=16*1024*1024,"Diario de publicación inválido o fuera de presupuesto.");
    }
    private static void ProductRequire(bool condition,string message){if(!condition)throw new DocumentPublishConflictException(message);}
}
