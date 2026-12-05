using Rag.Core;

static partial class MigrationSuite
{
    static string ExternalFile(string root,LibraryIndexFile reference)=>Path.Combine(root,"state","document-library","indexes",reference.LibraryId,reference.Sha256+".json");
    static async Task ExternalCases(string output)
    {
        {
            var root=Path.Combine(output,"external-whitespace");var source=Path.Combine(root,"input-one");Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source,"visible.txt"),"FICTICIO control verificable.");File.WriteAllText(Path.Combine(source,"blank.txt")," \n");
            var c=new Workspace(Path.Combine(root,"state"));c.Initialize();c.CreateExternalIndexDocumentLibrary("one",source);await c.SyncDocumentLibraryAsync("one",source,new MigrationFixture.Constant());
            var before=MigrationFixture.Library(c);Check("external-whitespace-version-preserved-with-actual-segments",before.Published!.Manifest.Completed.Any(s=>s.Document.Path=="blank.txt"&&s.SegmentIds.Count>0));
            var p=c.PreviewDocumentLibraryMigration("one");Check("whitespace-preflight-is-compatible",p.CanApply);c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);
            Check("whitespace-document-not-dropped-on-conversion",MigrationFixture.Library(c).Published!.Manifest.Documents.Count==2);
            var u=c.PreviewDocumentLibraryMigration("one",true);c.ApplyDocumentLibraryMigration("one",u.PreviewId!,true,true);
            Check("whitespace-document-and-origin-restored",Wire.Encode(MigrationFixture.Library(c)with{IndexMigration=null})==Wire.Encode(before));
        }
        {
            var root=Path.Combine(output,"external-bytes");var c=await MigrationFixture.Seed(root);var before=MigrationFixture.Library(c);var reference=before.Published!.IndexFile!;
            var path=ExternalFile(root,reference);var bytes=File.ReadAllBytes(path);var p=c.PreviewDocumentLibraryMigration("one");
            Check("external-preview-exact-origin-and-destination",p.Origin=="external-index/1"&&p.Destination=="sqlite-index/1"&&p.CanApply);
            var result=c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);var file=Path.Combine(root,"state","document-library","migrations",result.Operation.ToString("N")+".json");
            var backup=Wire.Decode<LibraryMigrationBackup>(File.ReadAllText(file));
            Check("v2-backup-preserves-exact-external-reference-and-bytes",backup.Version=="library-index-migration/2"&&backup.ExternalIndex is {} ext&&Wire.Encode(ext.Reference)==Wire.Encode(reference)&&ext.Bytes.SequenceEqual(bytes));
            Check("external-index-is-not-rewritten-or-deleted",File.ReadAllBytes(path).SequenceEqual(bytes));
            var startupState=State(root);c.CreateExternalIndexDocumentLibrary("one",Path.Combine(root,"input-one"));Check("original-external-startup-option-replays-without-state-write",State(root)==startupState&&c.IsIndexedDocumentLibrary("one"));
            var other=Path.Combine(root,"other-source");Directory.CreateDirectory(other);Check("startup-option-cannot-retarget-migrated-library",Reject(()=>c.CreateExternalIndexDocumentLibrary("one",other))&&State(root)==startupState);
            File.Move(file,file+".kept");try{Check("startup-cannot-infer-migration-without-verified-receipt",Reject(()=>c.CreateExternalIndexDocumentLibrary("one",Path.Combine(root,"input-one")))&&State(root)==startupState);}finally{File.Move(file+".kept",file);}
            File.Move(path,path+".kept");try{
                var hash=State(root);var undo=c.PreviewDocumentLibraryMigration("one",true);
                Check("missing-external-index-blocks-reversal-without-state-change",!undo.CanApply&&undo.Blockers.Count>0&&State(root)==hash);
                Check("sqlite-still-queryable-while-old-dependency-missing",c.SearchDocumentLibraryLexical("one",new("control",DocumentHybridMode.Lexical)).Search?.Hits.Count>0);
            }finally{File.Move(path+".kept",path);}
            var restored=new Workspace(Path.Combine(root,"state"));var preview=restored.PreviewDocumentLibraryMigration("one",true);
            Check("rollback-preview-names-external-origin",preview.CanApply&&preview.Destination=="external-index/1");
            restored.ApplyDocumentLibraryMigration("one",preview.PreviewId!,true,true);
            Check("rollback-reopens-exact-32-document-origin-and-index",MigrationFixture.Library(restored).Storage=="external-index/1"&&restored.DocumentLibraryCapacity("one")==32&&File.ReadAllBytes(path).SequenceEqual(bytes));
        }
        foreach(var fault in new[]{"missing-index","corrupt-index","missing-original","missing-extraction"})
        {
            var root=Path.Combine(output,"external-"+fault);var c=await MigrationFixture.Seed(root);var l=MigrationFixture.Library(c);var reference=l.Published!.IndexFile!;var h=State(root);
            if(fault=="missing-index")File.Move(ExternalFile(root,reference),ExternalFile(root,reference)+".kept");
            if(fault=="corrupt-index")File.AppendAllText(ExternalFile(root,reference),"corrupt");
            if(fault=="missing-original"){
                var doc=l.Published.Manifest.Documents[0];var f=Directory.GetFiles(Path.Combine(root,"state","document-library"),Path.GetFileName(doc.Path),SearchOption.AllDirectories).Single();File.Move(f,f+".kept");
            }
            if(fault=="missing-extraction"){
                var file=Path.Combine(root,"state","document-library","state","workspace.json");File.Move(file,file+".kept");
            }
            var p=c.PreviewDocumentLibraryMigration("one");
            Check(fault+"-explicit-preflight-blocker-no-promotion",!p.CanApply&&p.PreviewId is null&&p.Blockers.Count>0&&State(root)==h&&!c.IsIndexedDocumentLibrary("one"));
        }
        {
            var root=Path.Combine(output,"external-ten");var source=Path.Combine(root,"input-one");Directory.CreateDirectory(source);
            for(var i=0;i<10;i++)File.WriteAllText(Path.Combine(source,$"doc-{i:00}.txt"),$"FICTICIO documento control numero {i}.");
            var c=new Workspace(Path.Combine(root,"state"));c.Initialize();c.CreateExternalIndexDocumentLibrary("one",source);await c.SyncDocumentLibraryAsync("one",source,new MigrationFixture.Constant());await c.SyncDocumentLibraryAsync("one",source,new MigrationFixture.Constant());
            var before=MigrationFixture.Library(c);var p=c.PreviewDocumentLibraryMigration("one");Check("external-more-than-eight-documents-not-trimmed-in-preview",p.CanApply&&p.Documents==10);
            c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);Check("external-all-ten-versions-survive-conversion",MigrationFixture.Library(c).Published!.Manifest.Documents.Count==10);
            var u=c.PreviewDocumentLibraryMigration("one",true);c.ApplyDocumentLibraryMigration("one",u.PreviewId!,true,true);Check("external-ten-document-manifest-restored-exactly",Wire.Encode(MigrationFixture.Library(c)with{IndexMigration=null})==Wire.Encode(before));
        }
    }
}
