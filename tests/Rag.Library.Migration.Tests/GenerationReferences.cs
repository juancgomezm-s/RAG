using System.Reflection;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Rag.Core;

static class GenerationReferencesSuite
{
    static readonly List<object> Checks = []; static string Output = "";
    static void Check(string name,bool pass){Checks.Add(new{name,pass});File.WriteAllText(Path.Combine(Output,"checks.json"),Wire.Encode(Checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
    static bool Reject(Action action){try{action();return false;}catch(Exception e)when(e is IOException or InvalidOperationException){return true;}}
    static string Tree(string state)=>Wire.Hash(Wire.Encode(Directory.GetFiles(state,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f=>new{path=Path.GetRelativePath(state,f),sha=LibraryIndexStore.GenerationFileSha(f)}).ToList()));
    static string Selected(string root,Workspace w)=>Path.Combine(root,"state/document-library/index/one.generations",MigrationFixture.Library(w).IndexGeneration+".sqlite");
    static void Fragment(string path){using var store=LibraryIndexStore.OpenRetentionWritable(path);using var c=(SqliteConnection)typeof(LibraryIndexStore).GetMethod("Connect",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(store,null)!;using var q=c.CreateCommand();q.CommandText="CREATE TABLE own_scratch(value BLOB); INSERT INTO own_scratch VALUES(zeroblob(1048576)); DROP TABLE own_scratch;";q.ExecuteNonQuery();}
    internal static void Writer(string root,bool producer)
    {
        if(!File.Exists(Path.Combine(root,"own-reference-review.fixture")))throw new Exception("Own fixture required");
        bool blocked=false;
        try{if(producer)new Workspace(Path.Combine(root,"state")).SyncDocumentLibraryAsync("one",Path.Combine(root,"input-one"),new MigrationFixture.Constant()).GetAwaiter().GetResult();
            else { var path=Selected(root,new Workspace(Path.Combine(root,"state")));using var file=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete); }}catch(IOException){blocked=true;}
        File.WriteAllText(Path.Combine(root,"writer.json"),Wire.Encode(new{pid=Environment.ProcessId,blocked,producer}));
    }
    static async Task<bool> WriterBlocked(string root,bool producer=false)
    {
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true};foreach(var a in new[]{Assembly.GetExecutingAssembly().Location,"generation-reference-writer",root,producer?"producer":"main-file"})start.ArgumentList.Add(a);
        using var child=Process.Start(start)!;try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));return child.ExitCode==0&&System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"writer.json"))).RootElement.GetProperty("blocked").GetBoolean();}finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}File.AppendAllText(Path.Combine(root,"processes.jsonl"),System.Text.Json.JsonSerializer.Serialize(new{pid=child.Id,producer,closed=child.HasExited,exitCode=child.ExitCode})+"\n");}
    }
    internal static async Task Run(string output)
    {
        if(Directory.Exists(output))throw new Exception("Fresh fixture output required");Directory.CreateDirectory(output);Output=output;File.WriteAllText(Path.Combine(output,"own-reference-review.fixture"),"own synthetic fixture only");
        var w=await GenerationSuite.Seed(output);var state=Path.Combine(output,"state");
        var first=w.PlanDocumentLibraryGeneration("one");var r1=w.ApplyDocumentLibraryGeneration("one",first.PlanId!,true);
        Fragment(Selected(output,w));var second=w.PlanDocumentLibraryGeneration("one");var r2=w.ApplyDocumentLibraryGeneration("one",second.PlanId!,true);
        using(var held=LibraryIndexStore.OpenInspectionReadOnly(Selected(output,w)))
        {
            Check("inspection-pin-blocks-independent-main-file-writer",await WriterBlocked(output));
            using var connection=(SqliteConnection)typeof(LibraryIndexStore).GetMethod("Connect",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(held,null)!;
            held.Dispose();Check("live-inspection-connection-retains-file-pin-after-store-dispose",await WriterBlocked(output));
            connection.Close();connection.ConnectionString=connection.ConnectionString.Replace("immutable=1","immutable=0",StringComparison.Ordinal);
            Check("inspection-connection-cannot-reopen-on-unpinned-URI",Reject(()=>connection.Open()));
        }
        Check("inspection-exit-releases-native-pin",!await WriterBlocked(output));
        var unsupported=Path.Combine(output,"pending.sqlite");File.Copy(Selected(output,w),unsupported);File.WriteAllBytes(unsupported+"-wal",[1,2,3]);var walBefore=LibraryIndexStore.GenerationFileSha(unsupported+"-wal");
        Check("uncheckpointed-WAL-rejected-and-preserved",Reject(()=>LibraryIndexStore.OpenInspectionReadOnly(unsupported).Dispose())&&LibraryIndexStore.GenerationFileSha(unsupported+"-wal")==walBefore);
        bool concurrentChecked=false;w.LibraryReferenceInspectionCheckpoint=()=>{if(concurrentChecked)return;concurrentChecked=true;Check("managed-producer-in-another-process-excluded-during-review",WriterBlocked(output,true).GetAwaiter().GetResult());};
        var before=Tree(state);var review=w.ReviewDocumentLibraryGenerationReferences("one");w.LibraryReferenceInspectionCheckpoint=null;File.WriteAllText(Path.Combine(output,"review.json"),Wire.Encode(review));
        Check("review-is-readonly-including-existing-generation-files",Tree(state)==before);
        Check("two-generations-map-logical-history-and-duplicate-copies",review.References.Any(r=>r.Kind=="HistoricalPublication")&&review.References.Any(r=>r.PhysicalCopies.Count>=2)&&review.Generations.Any(g=>g.Generation==r1.Generation)&&review.Generations.Any(g=>g.Generation==r2.Generation));
        Check("duplicate-copies-do-not-prove-independent-originals",review.References.All(r=>!r.IndependentCopyProven&&r.Protected)&&review.ManagedDependencies.Count>0&&review.References.Where(r=>r.PhysicalCopies.Count>1).All(r=>r.ManagedDependencies.Count==1));
        Check("rollback-points-and-backups-remain-protected",review.RecoveryPoints.Count==2&&review.RecoveryPoints.All(r=>r.Protected)&&!review.CanRetire&&!review.HistoryRegistryComplete&&review.MovedBytes==0&&review.NetReclaimedBytes==0);
        Check("no-document-text-or-machine-path-in-inventory",!Wire.Encode(review).Contains("ZX30")&&!Wire.Encode(review).Contains(Path.GetFullPath(output))&&!Wire.Encode(review).Contains("record.txt"));
        var reread=Workspace.OpenReadOnly(state).ReviewDocumentLibraryGenerationReferences("one",review.ReviewId);
        Check("readonly-restart-revalidates-same-snapshot",reread.ReviewId==review.ReviewId&&Tree(state)==before);
        var historical=review.References.First(r=>r.Kind=="HistoricalPublication");
        using(var index=LibraryIndexStore.OpenReadOnly(Selected(output,w),pooling:false))
        {var evidence=index.ReadVersions([historical.ContentVersion])[historical.ContentVersion].Result.Resources.Single().Segments.Single().EvidenceId;Check("historical-citation-still-opens-after-review",w.ResolveDocumentLibraryCitation("one",evidence,default,historical.Publication).Segment.Text.Contains("ZX30"));
         w.SetDocumentLibraryAccess("one","record.txt",false);Check("revocation-denies-saved-history",Reject(()=>w.ResolveDocumentLibraryCitation("one",evidence,default,historical.Publication)));}
        Check("revocation-invalidates-review",Reject(()=>w.ReviewDocumentLibraryGenerationReferences("one",review.ReviewId)));
        var denied=w.ReviewDocumentLibraryGenerationReferences("one");Check("revoked-references-stay-protected-without-content",denied.References.Count>0&&denied.References.All(r=>r.CurrentAccess=="DeniedOrNotCurrent")&&!Wire.Encode(denied).Contains("ZX30"));
        w.SetDocumentLibraryAccess("one","record.txt",true);var plan=w.PlanDocumentLibraryGeneration("one");w.RollbackDocumentLibraryGeneration("one",r2.Operation,plan.RollbackPlanId!,true);
        var rollback=new Workspace(state).ReviewDocumentLibraryGenerationReferences("one");Check("rollback-retains-both-reference-families",rollback.References.Any(r=>r.PhysicalCopies.Count>1)&&rollback.RecoveryPoints.Count==2);
        var selected=Selected(output,w);var indexBytes=File.ReadAllBytes(selected);File.WriteAllText(selected,"FICTICIO índice corrupto, no SQL.");
        try{var broken=w.ReviewDocumentLibraryGenerationReferences("one");var bad=broken.Generations.Single(g=>g.Kind=="Index"&&g.Generation==r1.Generation);Check("corrupt-index-does-not-contribute-verified-physical-copies",!broken.InventoryComplete&&broken.References.All(r=>!r.PhysicalCopies.Contains(bad.Id))&&!broken.CanRetire);}finally{File.WriteAllBytes(selected,indexBytes);}
        var proofs=Path.Combine(state,"document-library/publication-proofs");var proof=Directory.GetFiles(proofs,"*.json").First();var saved=File.ReadAllBytes(proof);File.WriteAllText(proof,"{");
        try{var broken=w.ReviewDocumentLibraryGenerationReferences("one");Check("corrupt-proof-is-incomplete-and-protected",!broken.InventoryComplete&&broken.Generations.All(g=>!g.CanRetire));Check("corrupt-proof-invalidates-saved-review",Reject(()=>w.ReviewDocumentLibraryGenerationReferences("one",rollback.ReviewId)));}finally{File.WriteAllBytes(proof,saved);}
        var missing=Path.Combine(state,"document-library/originals");var original=Directory.GetFiles(missing,"*.txt",SearchOption.AllDirectories).First();File.Move(original,original+".held");
        try{var absent=w.ReviewDocumentLibraryGenerationReferences("one");Check("missing-original-does-not-become-independent-copy",!absent.InventoryComplete&&absent.References.Any(r=>r.Original=="UnverifiedProtected"));}finally{File.Move(original+".held",original);}
        for(var i=0;i<34;i++)File.WriteAllText(Path.Combine(proofs,"unclassified-"+i+".json"),"{}");var limited=w.ReviewDocumentLibraryGenerationReferences("one");Check("truncation-and-unclassified-never-authorize-retirement",!limited.InventoryComplete&&limited.Blockers.Any(b=>b.Contains("32"))&&limited.Generations.All(g=>!g.CanRetire));
        var retained=Path.Combine(state,"document-library/retention");Directory.CreateDirectory(retained);var unknownBackup=Path.Combine(retained,"unknown-private-name.sqlite");File.WriteAllText(unknownBackup,"FICTICIO sin recibo");
        var unknownReview=w.ReviewDocumentLibraryGenerationReferences("one");Check("unbound-managed-backup-is-protected-without-name-or-content",unknownReview.RecoveryPoints.Any(p=>p.Kind=="UnclassifiedManagedRecoveryPoint"&&p.Protected)&&!Wire.Encode(unknownReview).Contains("unknown-private-name")&&!Wire.Encode(unknownReview).Contains("sin recibo"));
        File.AppendAllText(unknownBackup,".");Check("unclassified-recovery-metadata-invalidates-review",Reject(()=>w.ReviewDocumentLibraryGenerationReferences("one",unknownReview.ReviewId)));
        var legacyRoot=Path.Combine(output,"legacy");var legacy=await MigrationFixture.Seed(legacyRoot);var notCovered=legacy.ReviewDocumentLibraryGenerationReferences("one");Check("legacy-is-protected-not-silently-treated-as-SQLite",!notCovered.InventoryComplete&&!notCovered.CanRetire);
        var migration=legacy.PreviewDocumentLibraryMigration("one");legacy.ApplyDocumentLibraryMigration("one",migration.PreviewId!,true);var migrated=legacy.ReviewDocumentLibraryGenerationReferences("one");Check("registered-migration-recovery-point-verified",migrated.RecoveryPoints.Any(r=>r.Kind=="MigrationRecoveryPoint"&&r.Status.StartsWith("RegisteredBackupVerified",StringComparison.Ordinal)));
        using(var cancellation=new CancellationTokenSource()){cancellation.Cancel();bool cancelled=false;try{w.ReviewDocumentLibraryGenerationReferences("one",ct:cancellation.Token);}catch(OperationCanceledException){cancelled=true;}Check("cancelled-review-does-not-move-files",cancelled&&File.Exists(original));}
        File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,synthetic=true,readOnlyReview=true,retirement=false}));Workspace.ReleaseLibraryIndexes();
    }
}
