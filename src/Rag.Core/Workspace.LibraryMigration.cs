using System.Security.Cryptography;
using System.Text;
namespace Rag.Core;

public sealed record LibraryIndexMigrationReceipt(Guid Id,string BackupSha256,string BeforeSha256,string AfterSha256,
    string State,DateTimeOffset AtUtc);
public sealed record LibraryIndexMigrationPreview(string Library,string Origin,string Destination,string Publication,
    int Documents,int Visible,int AudienceRestricted,string? PreviewId,bool CanApply,List<string> Blockers,bool Rollback,long StateRevision);
public sealed record LibraryIndexMigrationResult(string Library,string State,Guid Operation,string BackupSha256,bool BackupVerified);
internal sealed record LibraryMigrationVersion(LibraryDocument Document,LibraryVersionBundle Bundle,byte[] Original);
internal sealed record LibraryMigrationFigure(string Key,PdfFigureReport Report);
internal sealed record LibraryMigrationExternalIndex(LibraryIndexFile Reference,byte[] Bytes);
internal sealed record LibraryMigrationBackup(string Version,DocumentLibraryState Library,List<LibraryMigrationVersion> Versions,List<LibraryMigrationFigure> Figures)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryMigrationExternalIndex? ExternalIndex {get;init;}
}

public sealed partial class Workspace
{
    private const int MigrationBackupLimit=64*1024*1024;
    internal Action<string>? LibraryMigrationCheckpoint {get;set;}
    private static string MigrationFingerprint(DocumentLibraryState l)=>Wire.Hash(Wire.Encode(l with{IndexMigration=null}));
    private string MigrationBackupPath(Guid id)=>Path.Combine(LibraryStorage,"migrations",id.ToString("N")+".json");
    private void CheckMigrationBackupBudget(long additional)
    {
        var folder=Path.Combine(LibraryStorage,"migrations");Paths.NoLinks(folder);if(!Directory.Exists(folder))return;
        var files=Directory.GetFiles(folder);Wire.Require(files.Length<128,"El historial local de respaldos requiere revisión del operador.");
        long total=additional;foreach(var f in files){Paths.NoLinks(f);total=checked(total+new FileInfo(f).Length);}
        Wire.Require(total<=512L*1024*1024,"La cuota local de respaldos requiere revisión del operador.");
    }
    internal static void ValidateLibraryMigration(DocumentLibraryState l)
    {
        if(l.IndexMigration is not {} r)return;
        Wire.Require(r.Id!=Guid.Empty&&LibraryDigest(r.BackupSha256)&&LibraryDigest(r.BeforeSha256)&&LibraryDigest(r.AfterSha256)
            &&r.State is "Converted" or "RolledBack"&&(r.State!="Converted"||IsIndexedLibrary(l)),"Comprobante de migración inválido.");
    }
    public object DocumentLibraryMigrationStatus(string id)=>_store.Read(s=>
    {
        var l=RequireLibrary(s,id);var r=l.IndexMigration;
        return new{library=id,storage=l.Storage??"legacy",capacity=LibraryCapacity(l),publication=l.Published?.Manifest.Id,
            documents=l.Published?.Manifest.Documents.Count??0,receipt=r,
            rollbackAvailable=r is{State:"Converted"}&&MigrationFingerprint(l)==r.AfterSha256&&l.Pending is null&&l.ProductPublish is null};
    });
    private static List<string> MigrationBlockers(DocumentLibraryState l,bool rollback)
    {
        var blockers=new List<string>();
        if(l.Pending is not null)blockers.Add("Hay una sincronización pendiente; termínala antes de cambiar el almacenamiento.");
        if(l.ProductPublish is not null)blockers.Add("Hay un comprobante o trabajo de publicación; esta reversión/migración exige un estado sin trabajos posteriores.");
        if(!rollback&&IsIndexedLibrary(l))blockers.Add("La biblioteca ya usa SQLite.");
        if(!rollback&&l.Storage is not null&&l.Storage!=ExternalLibraryStorage&&!IsIndexedLibrary(l))blockers.Add("Formato de origen no admitido para esta migración.");
        if(rollback&&(l.IndexMigration is not{State:"Converted"}||MigrationFingerprint(l)!=l.IndexMigration.AfterSha256))
            blockers.Add("La biblioteca cambió después de migrar. No se puede deshacer acceso, contenido o publicaciones posteriores.");
        return blockers;
    }
    private LibraryMigrationBackup CaptureMigrationBackup(DocumentLibraryState l,CancellationToken ct)
    {
        var versions=new List<LibraryMigrationVersion>();long estimated=Encoding.UTF8.GetByteCount(Wire.Encode(l));
        LibraryMigrationExternalIndex? external=null;
        if(l.Storage==ExternalLibraryStorage&&l.Published is {} publication)
        {
            Wire.Require(publication.IndexFile is not null&&publication.IndexFile.LibraryId==l.Id,"Falta la referencia del índice externo publicado.");
            var index=ReadLibraryIndex(publication)!;
            LibraryWorkspace()._store.Read(s=>{RequireHybridIndex(s,index,ct);return true;});
            var reference=publication.IndexFile;
            var bytes=File.ReadAllBytes(LibraryIndexPath(l.Id,reference.Sha256));
            Wire.Require(bytes.LongLength==reference.Bytes&&Convert.ToHexStringLower(SHA256.HashData(bytes))==reference.Sha256,"El índice externo cambió durante la vista previa.");
            estimated=checked(estimated+(bytes.LongLength+2)/3*4+2048);
            Wire.Require(estimated<=MigrationBackupLimit,"Indice externo fuera del presupuesto del respaldo.");
            external=new(reference,bytes);
        }
        foreach(var step in l.Published?.Manifest.Completed??[])
        {
            ct.ThrowIfCancellationRequested();
            var b=LibraryWorkspace().ReadLibraryVersionBundle(step.Document.VersionId,step.ResultId);
            Wire.Require(b.Result.Resources.Single().Segments.Select(x=>x.Id).SequenceEqual(step.SegmentIds),"La extracción guardada no coincide con la publicación.");
            var original=Path.Combine(LibraryVersionRoot(step.Document),Path.GetFileName(step.Document.Path));Paths.NoLinks(original);
            Wire.Require(new FileInfo(original).Length==step.Document.Bytes&&step.Document.Bytes<=LibraryMaximumBytes,"Original de publicación no disponible.");
            var bytes=File.ReadAllBytes(original);Wire.Require(Convert.ToHexStringLower(SHA256.HashData(bytes))==step.Document.Sha256,"Original de publicación cambiado.");
            estimated=checked(estimated+Encoding.UTF8.GetByteCount(Wire.Encode(b))+(bytes.LongLength+2)/3*4+2048);
            Wire.Require(estimated<=MigrationBackupLimit,"Respaldo por biblioteca fuera de presupuesto.");
            versions.Add(new(step.Document,b,bytes));
        }
        var figures=new List<LibraryMigrationFigure>();var visual=new PdfFigureEvidenceStore(Path.Combine(_store.DirectoryPath,"pdf-figure-evidence"));
        foreach(var v in versions.Where(v=>DocumentPdfExtraction.IsPdf(v.Document.Path)))
            foreach(var key in new[]{PdfFigureEvidenceStore.Key(l.Published!.Manifest.Id,v.Document.Sha256,v.Document.VersionId),PdfFigureEvidenceStore.LayoutKey(l.Published!.Manifest.Id,v.Document.Sha256,v.Document.VersionId)})
            {
                var file=Path.Combine(_store.DirectoryPath,"pdf-figure-evidence",key+".json");Paths.NoLinks(file);
                if(File.Exists(file)){estimated=checked(estimated+new FileInfo(file).Length+2048);Wire.Require(estimated<=MigrationBackupLimit,"Figuras del respaldo fuera de presupuesto.");}
                if(visual.Load(key,v.Document.Sha256) is {} report)figures.Add(new(key,report));
            }
        var backup=new LibraryMigrationBackup(l.Storage==ExternalLibraryStorage?"library-index-migration/2":"library-index-migration/1",l,versions,figures){ExternalIndex=external};
        VerifyMigrationExternalIndex(backup);return backup;
    }
    private LibraryMigrationBackup ReadMigrationBackup(LibraryIndexMigrationReceipt receipt)
    {
        var file=MigrationBackupPath(receipt.Id);Paths.NoLinks(file);
        Wire.Require(new FileInfo(file).Length is >0 and <=MigrationBackupLimit,"Respaldo local no disponible o fuera de presupuesto.");
        var bytes=File.ReadAllBytes(file);Wire.Require(Convert.ToHexStringLower(SHA256.HashData(bytes))==receipt.BackupSha256,"El respaldo local no supera la verificación de huella.");
        var backup=Wire.Decode<LibraryMigrationBackup>(new UTF8Encoding(false,true).GetString(bytes));
        Wire.Require((backup.Version=="library-index-migration/1"&&backup.Library.Storage is null&&backup.ExternalIndex is null
            ||backup.Version=="library-index-migration/2"&&backup.Library.Storage==ExternalLibraryStorage)
            &&MigrationFingerprint(backup.Library)==receipt.BeforeSha256,"Respaldo ajeno al comprobante.");
        VerifyMigrationExternalIndex(backup);
        foreach(var v in backup.Versions){LibraryIndexStore.ValidateBundle(v.Bundle);Wire.Require(Convert.ToHexStringLower(SHA256.HashData(v.Original))==v.Document.Sha256,"Original de respaldo inválido.");}
        Wire.Require(backup.Figures.Count<=2*LibraryCapacity(backup.Library),"Figuras de respaldo fuera de presupuesto.");
        foreach(var f in backup.Figures){PdfFigureEvidenceStore.Validate(f.Report,f.Report.SourceSha256);
            Wire.Require(backup.Versions.Any(v=>v.Document.VersionId==f.Report.ContentVersionId&&v.Document.Sha256==f.Report.SourceSha256)
                &&f.Report.PublicationId==backup.Library.Published?.Manifest.Id,"Figura de otra publicación o versión.");}
        return backup;
    }
    private bool ReopensMigratedExternalLibrary(DocumentLibraryState library)
    {
        if(!IsIndexedLibrary(library)||library.IndexMigration is not{State:"Converted"} receipt)return false;
        var backup=ReadMigrationBackup(receipt);
        return backup.Version=="library-index-migration/2"&&backup.Library.Storage==ExternalLibraryStorage
            &&backup.Library.Id==library.Id&&backup.Library.Root==library.Root;
    }
    private static string MigrationPreviewKey(DocumentLibraryState l,string dependencies,bool rollback,long revision)=>Wire.Id("library-index-migration-preview/1",l.Id,Wire.Encode(l),dependencies,rollback.ToString(),revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public LibraryIndexMigrationPreview PreviewDocumentLibraryMigration(string id,bool rollback=false,CancellationToken ct=default)
    {
        using var producer=HoldDocumentLibraryPublish(id);using var sync=OpenLibraryLock("sync",create:true);using var access=OpenLibraryLock("access");
        var selection=_store.Read(s=>(Library:RequireLibrary(s,id),s.Revision));var l=selection.Library;var blockers=MigrationBlockers(l,rollback);var dependency="";var destination=rollback?"formato de origen pendiente de verificar":"sqlite-index/1";
        try
        {
            if(blockers.Count==0){var backup=rollback?ReadMigrationBackup(l.IndexMigration!):CaptureMigrationBackup(l,ct);
                var bytes=Encoding.UTF8.GetBytes(Wire.Encode(backup));Wire.Require(bytes.Length<=MigrationBackupLimit,"Respaldo por biblioteca supera 64 MiB; requiere operación local fuera de esta pantalla.");
                if(!rollback)CheckMigrationBackupBudget(bytes.Length);
                dependency=Wire.Hash(Wire.Encode(backup));
                if(rollback){VerifyRetainedMigrationDependencies(backup,ct);destination=backup.Library.Storage??"legacy";}}
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {blockers.Add("No se pudo verificar el respaldo, el índice de origen, los originales o las extracciones retenidas. Requiere revisión local; no se modificó la biblioteca.");}
        return new(id,l.Storage??"legacy",destination,l.Published?.Manifest.Id??"sin publicación",
            l.Published?.Manifest.Documents.Count??0,VisibleLibraryDocuments(l).Count(),l.ReadAudiences?.Count??0,
            blockers.Count==0?MigrationPreviewKey(l,dependency,rollback,selection.Revision):null,blockers.Count==0,blockers,rollback,selection.Revision);
    }
    private void VerifyRetainedMigrationDependencies(LibraryMigrationBackup b,CancellationToken ct)
    {
        if(b.ExternalIndex is {} external)
        {
            var index=ReadLibraryIndex(b.Library.Published)!;
            LibraryWorkspace()._store.Read(s=>{RequireHybridIndex(s,index,ct);return true;});
            var retained=File.ReadAllBytes(LibraryIndexPath(b.Library.Id,external.Reference.Sha256));
            Wire.Require(retained.AsSpan().SequenceEqual(external.Bytes),"El índice externo retenido cambió; se requiere recuperación local.");
        }
        foreach(var v in b.Versions)
        {
            ct.ThrowIfCancellationRequested();
            var retained=LibraryWorkspace().ReadLibraryVersionBundle(v.Document.VersionId,v.Bundle.Result.Id);
            Wire.Require(Wire.Encode(retained)==Wire.Encode(v.Bundle),"La extracción legada retenida cambió; se requiere recuperación local.");
            var original=Path.Combine(LibraryVersionRoot(v.Document),Path.GetFileName(v.Document.Path));Paths.NoLinks(original);
            Wire.Require(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(original)))==v.Document.Sha256,"Original retenido no coincide con el respaldo.");
        }
        var visual=new PdfFigureEvidenceStore(Path.Combine(_store.DirectoryPath,"pdf-figure-evidence"));
        foreach(var f in b.Figures)Wire.Require(visual.Load(f.Key,f.Report.SourceSha256) is {} retained&&Wire.Encode(retained)==Wire.Encode(f.Report),"El expediente visual retenido cambió; se requiere recuperación local.");
    }
    private static void VerifyMigrationExternalIndex(LibraryMigrationBackup backup)
    {
        var reference=backup.Library.Published?.IndexFile;
        if(backup.Library.Storage!=ExternalLibraryStorage||backup.Library.Published is null)
        {Wire.Require(backup.ExternalIndex is null,"Indice externo de otra biblioteca o formato.");return;}
        Wire.Require(reference is not null&&backup.ExternalIndex is {}&&reference.LibraryId==backup.Library.Id
            &&Wire.Encode(reference)==Wire.Encode(backup.ExternalIndex.Reference),"Indice externo de respaldo sin referencia exacta.");
        var bytes=backup.ExternalIndex.Bytes;
        Wire.Require(reference.Bytes is >0 and <=ExternalLibraryIndexByteLimit&&bytes.LongLength==reference.Bytes
            &&Convert.ToHexStringLower(SHA256.HashData(bytes))==reference.Sha256,"Indice externo de respaldo dañado.");
        var index=Wire.Decode<DocumentHybridIndex>(new UTF8Encoding(false,true).GetString(bytes));var publication=backup.Library.Published;
        var completed=publication.Manifest.Completed.Where(s=>s.SegmentIds.Count>0).ToList();
        Wire.Require(publication.Index is null&&index.Version==LibraryHybridVersion&&index.Sha256==reference.IndexSha256
            &&index.Sha256==HybridDigest(index.Spec,index.Version)&&index.Spec.Space==publication.Manifest.Space
            &&index.Spec.CorpusResultIds.SequenceEqual(completed.Select(s=>s.ResultId).Order(StringComparer.Ordinal))
            &&index.Spec.Vectors.Select(v=>v.SegmentId).Order(StringComparer.Ordinal).SequenceEqual(completed.SelectMany(s=>s.SegmentIds).Order(StringComparer.Ordinal)),"Indice externo de respaldo ajeno a la publicación.");
    }
    public LibraryIndexMigrationResult ApplyDocumentLibraryMigration(string id,string expectedPreview,bool confirm,bool rollback=false,CancellationToken ct=default)
    {
        Wire.Require(confirm&&LibraryDigest(expectedPreview),"Confirma explícitamente la vista previa de esta biblioteca.");
        using var producer=HoldDocumentLibraryPublish(id);using var sync=OpenLibraryLock("sync",create:true);using var access=OpenLibraryLock("access");
        var selection=_store.Read(s=>(Library:RequireLibrary(s,id),s.Revision));var l=selection.Library;Wire.Require(MigrationBlockers(l,rollback).Count==0,"La biblioteca ya no admite esta operación. Revisa una nueva vista previa.");
        var backup=rollback?ReadMigrationBackup(l.IndexMigration!):CaptureMigrationBackup(l,ct);
        var text=Wire.Encode(backup);var bytes=Encoding.UTF8.GetBytes(text);Wire.Require(bytes.Length<=MigrationBackupLimit,"Respaldo fuera de presupuesto.");
        Wire.Require(expectedPreview==MigrationPreviewKey(l,Wire.Hash(text),rollback,selection.Revision),"La vista previa quedó obsoleta. No se modificó la biblioteca.");
        if(rollback)
        {
            VerifyRetainedMigrationDependencies(backup,ct);ct.ThrowIfCancellationRequested();
            var r=l.IndexMigration!;
            _store.Update(s=>{Wire.Require(s.Revision==selection.Revision&&Wire.Encode(RequireLibrary(s,id))==Wire.Encode(l),"El estado cambió durante la reversión.");return s.DocumentLibraries![id]=backup.Library with{IndexMigration=r with{State="RolledBack",AtUtc=_clock.GetUtcNow()}};});
            return new(id,"RolledBack",r.Id,r.BackupSha256,true);
        }
        var operation=Guid.NewGuid();var file=MigrationBackupPath(operation);Paths.NoLinks(Path.GetDirectoryName(file)!);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        CheckMigrationBackupBudget(bytes.Length);
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bytes);output.Flush(true);}
        var receipt=new LibraryIndexMigrationReceipt(operation,Convert.ToHexStringLower(SHA256.HashData(bytes)),MigrationFingerprint(backup.Library),new string('0',64),"Converted",_clock.GetUtcNow());
        _=ReadMigrationBackup(receipt);LibraryMigrationCheckpoint?.Invoke("BackupVerified");ct.ThrowIfCancellationRequested();
        MigrateLibraryToIndexLocked(l,ct,receipt,selection.Revision);
        LibraryMigrationCheckpoint?.Invoke("AfterSeal");
        var final=_store.Read(s=>RequireLibrary(s,id));return new(id,"Converted",operation,final.IndexMigration!.BackupSha256,true);
    }
}
