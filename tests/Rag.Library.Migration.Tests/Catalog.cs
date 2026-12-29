using System.Diagnostics;
using System.Security.Cryptography;
using Rag.Core;

static class CatalogSuite
{
    private static void Check(string name,bool pass)
    { if(!pass) throw new InvalidOperationException(name); Console.WriteLine("PASS " + name); }
    internal static LibraryCatalogMigrationResult Migrate(Workspace core,bool rollback=false,string id="one",CancellationToken cancellation=default)
    { var preview=core.PreviewDocumentLibraryCatalog(id,rollback); return core.ApplyDocumentLibraryCatalog(id,preview.PreviewId!,true,rollback,cancellation); }
    internal static async Task Run(string root)
    {
        if(Directory.Exists(root)) throw new InvalidOperationException("Use a fresh fixture.");
        var input=Path.Combine(root,"source"); Directory.CreateDirectory(input);
        var state=Path.Combine(root,"state"); var core=new Workspace(state); var store=MigrationFixture.Store(core);
        for(int i=0;i<6;i++) File.WriteAllText(Path.Combine(input,$"doc-{i:00}.txt"),$"FICTICIO token{i:00} publicación anterior.");
        core.RegisterIndexedDocumentLibrary("one",input);
        using var embeddings=new MigrationFixture.Constant();
        var first=await core.SyncDocumentLibraryAsync("one",input,embeddings,maxDocuments:6);
        Check("indexed-publication",first.Outcome==LibrarySyncOutcome.Published);
        var hit=core.SearchDocumentLibraryLexical("one",new("token00",DocumentHybridMode.Lexical)).Search!.Hits.Single();
        var citation=core.ResolveDocumentLibraryCitation("one",hit.Citation.Id);
        var initial=MigrationFixture.Library(core); var denied=initial.Published!.Manifest.Documents.Single(x=>x.Path=="doc-01.txt");
        var restricted=initial.Published.Manifest.Documents.Single(x=>x.Path=="doc-02.txt");
        for(int i=6;i<10;i++) File.WriteAllText(Path.Combine(input,$"doc-{i:00}.txt"),$"FICTICIO token{i:00} publicación nueva.");
        var pending=await core.SyncDocumentLibraryAsync("one",input,embeddings,maxDocuments:2);
        Check("pending-and-prior-publication",pending.Outcome==LibrarySyncOutcome.Pending && pending.Library.PublishedId==first.Library.PublishedId);
        core.SetDocumentLibraryAccess("one",denied.Path,false);
        core.SetPublishedDocumentReadAudiences("one",first.Library.PublishedId!,restricted.ResourceId,[],["qa"]);
        // Una biblioteca nueva ya nace en el catálogo: se parte del manifiesto único de las anteriores.
        Migrate(core,rollback:true);
        var before=MigrationFixture.Library(core); var beforeBytes=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel(); try { Migrate(core,cancellation:cancel.Token); throw new Exception("expected cancel"); } catch(OperationCanceledException){}
        }
        Check("cancel-before-migration-preserves-envelope",beforeBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(state,"workspace.json"))));
        store.BeforeStateReplace=_=>throw new IOException("simulated crash before reference");
        try { Migrate(core); throw new Exception("expected failure"); } catch(IOException e) when(e.Message.StartsWith("simulated")){}
        finally { store.BeforeStateReplace=null; }
        Check("failed-migration-preserves-envelope",beforeBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(state,"workspace.json"))));
        var migration=Migrate(core);
        var reopened=new Workspace(state); var migrated=MigrationFixture.Library(reopened);
        Check("migration-preserves-identical-library-state",migration.State=="Converted" && Wire.Encode(before)==Wire.Encode(migrated));
        Check("already-migrated-is-blocked",!reopened.PreviewDocumentLibraryCatalog("one").CanApply);
        Check("exact-citation-after-migration",Wire.Encode(citation)==Wire.Encode(reopened.ResolveDocumentLibraryCitation("one",hit.Citation.Id)));
        using(DocumentReaderScope.Enter(new(new HashSet<string>())))
        {
            var expected=reopened.DocumentLibraryDocuments("one"); var a=reopened.ListDocumentLibraryPage("one",0,2); var b=reopened.ListDocumentLibraryPage("one",2,2);
            Check("reader-page-revocation-audiences-and-order",a.Total==4 && b.Total==4 && a.Documents.Concat(b.Documents).SequenceEqual(expected));
        }
        using(DocumentReaderScope.Enter(new(new HashSet<string>{"qa"})))
        using(DocumentQueryPrefilter.Enter(new(new HashSet<string>{restricted.ResourceId})))
            Check("prefilter-never-widens-audience",reopened.ListDocumentLibraryPage("one",0,10).Documents.Single().ResourceId==restricted.ResourceId);
        var admin=reopened.GetDocumentLibraryAdministration("one")!;
        var page=reopened.ListDocumentLibraryAdministrationPage("one",1,2,"DOC-")!;
        Check("administration-page-and-filter",page.Total==6 && page.All==6 && page.Documents.Select(x=>x.Document.ResourceId).SequenceEqual(admin.Documents.OrderBy(x=>x.Document.Path,StringComparer.Ordinal).Skip(1).Take(2).Select(x=>x.Document.ResourceId)) && !page.Documents[0].Allowed);
        var beforeWrite=MigrationFixture.Library(core);
        store.BeforeStateReplace=_=>{
            Check("admission-reader-sees-old-reference",new WorkspaceStore(state).ReadAdmissionSnapshot().DocumentLibraries!["one"].AccessRevision==beforeWrite.AccessRevision);
            throw new IOException("simulated catalog commit without pointer");
        };
        try { core.SetDocumentLibraryAccess("one",denied.Path,true); throw new Exception("expected failure"); } catch(IOException e) when(e.Message.StartsWith("simulated")){}
        finally { store.BeforeStateReplace=null; }
        Check("speculative-revision-not-visible",MigrationFixture.Library(new Workspace(state)).Revoked.Contains(denied.ResourceId));
        core.SetDocumentLibraryAccess("one",denied.Path,true);
        Check("retry-clears-speculative-revision",!MigrationFixture.Library(new Workspace(state)).Revoked.Contains(denied.ResourceId));
        async Task WriteWithRetry(string path)
        {
            for(var i=0;;i++)
            {
                try { new Workspace(state).SetDocumentLibraryAccess("one",path,false); return; }
                catch(IOException) when(i<25) { await Task.Delay(25); }
            }
        }
        await Task.WhenAll(Task.Run(()=>WriteWithRetry(denied.Path)),Task.Run(()=>WriteWithRetry(restricted.Path)));
        Check("two-writers-no-lost-revocation",MigrationFixture.Library(new Workspace(state)).Revoked.Contains(denied.ResourceId)&&MigrationFixture.Library(new Workspace(state)).Revoked.Contains(restricted.ResourceId));
        // Existing rules require no revoked paths before an unmanaged library admits new files.
        core.SetDocumentLibraryAccess("one",denied.Path,true);
        core.SetDocumentLibraryAccess("one",restricted.Path,true);
        var resumed=await new Workspace(state).SyncDocumentLibraryAsync("one",input,embeddings,maxDocuments:10);
        Check("pending-resumes-after-reopen",resumed.Outcome==LibrarySyncOutcome.Published && resumed.Library.PublishedDocuments==10);
        var start=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false };
        if(Path.GetFileNameWithoutExtension(Environment.ProcessPath!)=="dotnet") start.ArgumentList.Add(typeof(CatalogSuite).Assembly.Location);
        foreach(var arg in new[]{"catalog-restart",root,hit.Citation.Id,resumed.Library.PublishedId!}) start.ArgumentList.Add(arg);
        using(var child=Process.Start(start)!) { await child.WaitForExitAsync(); Check("restart-in-separate-process",child.ExitCode==0); }
        var cites=new Workspace(state).ResolveDocumentLibraryCitation("one",hit.Citation.Id);
        Check("citation-preserved-after-resume",cites.Segment.Text==citation.Segment.Text && cites.Document.ResourceId==citation.Document.ResourceId);
        core.SetDocumentLibraryAccess("one",denied.Path,false);
        Workspace.ReleaseLibraryIndexes();
        var inspection=LocalWorkspaceBackup.Inspect(state);
        Check("backup-inventory-validates-catalog",inspection.Ready);
        var package=Path.Combine(root,"backup.zip");
        var backup=LocalWorkspaceBackup.Create(state,package,true);
        Check("backup-archive-verifies-referenced-catalog",LocalWorkspaceBackup.Verify(backup.PackagePath).Valid);
        // Corruption must fail closed even for a scoped page.
        var db=Path.Combine(state,WorkspaceCatalog.FileName);
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+db+";Pooling=False"))
        {connection.Open();using var cmd=connection.CreateCommand();cmd.CommandText="UPDATE entries SET json='corrupt' WHERE kind='r' AND to_rev IS NULL";cmd.ExecuteNonQuery();}
        WorkspaceCatalog.ReleaseCache(); // como un proceso nuevo: el vivo sirve su copia ya verificada
        try { reopened.ListDocumentLibraryPage("one",0,10); throw new Exception("corruption not refused"); } catch(InvalidOperationException e) when(e.Message.Contains("no coincide")){}
        Check("corrupt-acl-row-denied",true);
        var json=Path.Combine(state,"workspace.json"); var envelope=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json))!;
        var payload=System.Text.Json.Nodes.JsonNode.Parse((string)envelope["payload"]!)!;
        payload["documentCatalog"]=System.Text.Json.Nodes.JsonNode.Parse("{\"id\":\"00000000000000000000000000000001\",\"revision\":1,\"sha256\":\"\",\"rows\":0}");
        var text=payload.ToJsonString(); envelope["payload"]=text; envelope["sha256"]=Wire.Hash(text); File.WriteAllText(json,envelope.ToJsonString()); var foreign=File.ReadAllBytes(json);
        try { new Workspace(state).GetDocumentLibraryStatus("one"); throw new Exception("foreign catalog not refused"); } catch(InvalidDataException e) when(e.Message.Contains("document-catalog/1")){}
        Check("other-catalog-format-is-refused-intact-with-its-remedy",foreign.SequenceEqual(File.ReadAllBytes(json)));
    }

    internal static void Restart(string root,string evidence,string publication)
    {
        var core=new Workspace(Path.Combine(root,"state"));
        Check("fresh-process-catalog-publication",core.GetDocumentLibraryStatus("one").PublishedId==publication && core.ResolveDocumentLibraryCitation("one",evidence).Segment.Text.Contains("token00"));
    }

    internal static void BenchSeed(string root,int count)
    {
        if(Directory.Exists(root)) throw new InvalidOperationException("Use fresh benchmark fixture.");
        var input=Path.Combine(root,"source"); Directory.CreateDirectory(input);
        var store=new WorkspaceStore(Path.Combine(root,"state"));
        var docs=Enumerable.Range(0,count).Select(i=>{
            var path=$"synthetic/document-{i:000000}.txt"; var resource=Workspace.LibraryResourceId("sample",path);var sha=Wire.Hash("fixture-"+i);
            return new LibraryDocument(resource,Workspace.LibraryVersionId(resource,sha),path,32,sha);
        }).ToList();
        var steps=docs.Select(d=>new LibraryCheckpoint(d,Wire.Hash(d.VersionId),[]) { SegmentCount=0 }).ToList();
        var space=new DocumentVectorSpace("synthetic","v1",2);
        var manifest=new LibrarySync(Workspace.LibraryManifestId("sample",space,docs),space,docs,steps);
        store.Update(s=>{s.DocumentLibraries=new(StringComparer.Ordinal){["sample"]=new("sample",input,null,new(manifest,null,DateTimeOffset.UnixEpoch),[],null){Storage=Workspace.LibraryIndexStorage}}; return true;});
        Migrate(new Workspace(Path.Combine(root,"state")),rollback:true,id:"sample");
        Console.WriteLine(Wire.Encode(new{count,workspaceBytes=new FileInfo(Path.Combine(root,"state","workspace.json")).Length,manifest=manifest.Id,syntheticManifestOnly=true}));
    }
    internal static void BenchRead(string root)
    {
        var workspace=new Workspace(Path.Combine(root,"state")); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var allocated=GC.GetTotalAllocatedBytes(true); var timer=Stopwatch.StartNew();
        var page=workspace.ListDocumentLibraryAdministrationPage("sample",500,100)!;
        timer.Stop(); var bytes=GC.GetTotalAllocatedBytes(true)-allocated; using var p=Process.GetCurrentProcess(); p.Refresh();
        Console.WriteLine(Wire.Encode(new{page.Total,page.All,count=page.Documents.Count,first=page.Documents.First().Document.ResourceId,last=page.Documents.Last().Document.ResourceId,elapsedMs=timer.Elapsed.TotalMilliseconds,allocatedBytes=bytes,peakWorkingSetBytes=p.PeakWorkingSet64,workspaceBytes=new FileInfo(Path.Combine(root,"state","workspace.json")).Length,syntheticManifestOnly=true}));
    }
}
