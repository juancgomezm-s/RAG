using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Rag.Core;

static class FileAdmissionSuite
{
    static readonly List<object> Checks=[];static string Output="";
    static string Selected(string root){var w=new Workspace(Path.Combine(root,"state"));return Paths.Full(Path.Combine(root,"state/document-library/index/one.generations",MigrationFixture.Library(w).IndexGeneration+".sqlite"));}
    static void Check(string name,bool pass){Checks.Add(new{name,pass});File.WriteAllText(Path.Combine(Output,"checks.json"),Wire.Encode(Checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
    static bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is IOException or InvalidOperationException or OperationCanceledException){return true;}}
    static void Signal(string root,string mode){var temp=Path.Combine(root,mode+"-ready.tmp");File.WriteAllText(temp,Wire.Encode(new{pid=Environment.ProcessId}));File.Move(temp,Path.Combine(root,mode+"-ready.json"));}
    static void Hold(string root,string mode){using var done=new ManualResetEventSlim();using var watch=new FileSystemWatcher(root,mode+"-release"){EnableRaisingEvents=true};watch.Created+=(_,_)=>done.Set();if(!File.Exists(Path.Combine(root,mode+"-release"))&&!done.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException("Own fixture deadline");}
    static async Task Ready(string root,string mode){var done=new TaskCompletionSource();using var watch=new FileSystemWatcher(root,mode+"-ready.json"){EnableRaisingEvents=true};watch.Created+=(_,_)=>done.TrySetResult();watch.Renamed+=(_,_)=>done.TrySetResult();if(File.Exists(Path.Combine(root,mode+"-ready.json")))done.TrySetResult();await done.Task.WaitAsync(TimeSpan.FromSeconds(15));}
    static Process Spawn(string root,string mode){var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};foreach(var a in new[]{Assembly.GetExecutingAssembly().Location,"file-admission-child",root,mode})start.ArgumentList.Add(a);var p=Process.Start(start)!;_ = p.StandardOutput.ReadToEndAsync();_ = p.StandardError.ReadToEndAsync();return p;}
    static async Task Stop(Process p,string mode){if(!p.HasExited){p.Kill();await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}File.AppendAllText(Path.Combine(Output,"processes.jsonl"),JsonSerializer.Serialize(new{pid=p.Id,mode,closed=p.HasExited,exitCode=p.ExitCode})+"\n");}
    internal static void Child(string root,string mode)
    {
        if(!File.Exists(Path.Combine(root,"synthetic-compaction.fixture")))throw new Exception("Own fixture required");
        bool accepted=false;string[] issues=[];
        var file=Paths.Full(File.ReadAllText(Path.Combine(root,"own-selected-path.txt")));Wire.Require(Paths.Within(file,root),"Own fixture path required");
        var count=0;using var observation=LibraryGenerationAdmission.ObserveFileRead(path=>{if(!mode.StartsWith("hold-",StringComparison.Ordinal)||path!=file)return;if(++count!=(mode=="hold-copy"?2:1))return;Signal(root,mode);Hold(root,mode);});
        try
        {
            if(mode=="inspect"){var result=LocalWorkspaceBackup.Inspect(Path.Combine(root,"state"));accepted=result.Ready;issues=result.Issues.Select(i=>i.Code).ToArray();}
            else if(mode is "hash" or "hold-hash")accepted=LibraryIndexStore.GenerationFileSha(file).Length==64;
            else if(mode=="hold-copy")accepted=LocalWorkspaceBackup.Create(Path.Combine(root,"state"),Path.Combine(root,"own-backup.zip"),true).PackageSha256.Length==64;
            else throw new Exception("Unknown own fixture mode");
        }
        catch(Exception e)when(e is IOException or InvalidOperationException){ }
        File.WriteAllText(Path.Combine(root,mode+"-result.json"),Wire.Encode(new{pid=Environment.ProcessId,accepted,issues}));
    }
    static async Task<bool> Probe(string root,string mode)
    {
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};foreach(var a in new[]{Assembly.GetExecutingAssembly().Location,"file-admission-child",root,mode})start.ArgumentList.Add(a);
        using var p=Process.Start(start)!;var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        try{await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));File.WriteAllText(Path.Combine(root,mode+"-process.log"),(await stdout)+(await stderr));Wire.Require(p.ExitCode==0,"Own fixture child did not complete");return JsonDocument.Parse(File.ReadAllText(Path.Combine(root,mode+"-result.json"))).RootElement.GetProperty("accepted").GetBoolean();}
        finally{if(!p.HasExited){p.Kill();await p.WaitForExitAsync();}File.AppendAllText(Path.Combine(Output,"processes.jsonl"),JsonSerializer.Serialize(new{pid=p.Id,mode,closed=p.HasExited,exitCode=p.ExitCode})+"\n");}
    }
    internal static async Task Run(string output,bool baseline)
    {
        if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);Output=output;
        var root=Path.Combine(output,"donor");var w=await GenerationSuite.Seed(root);var plan=w.PlanDocumentLibraryGeneration("one");w.ApplyDocumentLibraryGeneration("one",plan.PlanId!,true);
        File.WriteAllText(Path.Combine(root,"synthetic-compaction.fixture"),"Own synthetic file admission fixture");
        Workspace.ReleaseLibraryIndexes();Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var selected=Selected(root);File.WriteAllText(Path.Combine(root,"own-selected-path.txt"),selected);var close=LibraryGenerationAdmission.CloseAdmission(selected);
        try
        {
            if(baseline){Check("baseline-second-process-generation-hash-bypasses-closed-generation",await Probe(root,"hash"));Check("baseline-second-process-backup-inspection-bypasses-closed-generation",await Probe(root,"inspect"));}
            else
            {
                Check("closed-generation-denies-second-process-backup-inspection",!await Probe(root,"inspect"));Check("closed-generation-denies-second-process-file-hash",!await Probe(root,"hash"));
                foreach(var suffix in new[]{"-wal","-shm","-journal",".before.sqlite"})
                {bool closed=false;try{using var input=LibraryGenerationAdmission.OpenFamilyRead(selected+suffix);}catch(InvalidOperationException e){closed=e.Message.Contains("cerrada",StringComparison.Ordinal);}Check("closed-family-denies-before-open-"+suffix,closed);}
            }
        }finally{LibraryGenerationAdmission.Reopen(selected,close.Operation);}
        if(!baseline)
        {
            var otherRoot=Path.Combine(output,"other");var other=await GenerationSuite.Seed(otherRoot);File.WriteAllText(Path.Combine(otherRoot,"synthetic-compaction.fixture"),"Own synthetic fixture");var op=other.PlanDocumentLibraryGeneration("one");other.ApplyDocumentLibraryGeneration("one",op.PlanId!,true);File.WriteAllText(Path.Combine(otherRoot,"own-selected-path.txt"),Selected(otherRoot));Workspace.ReleaseLibraryIndexes();Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach(var mode in new[]{"hold-hash","hold-copy"})
            {
                using var child=Spawn(root,mode);LibraryGenerationAdmission.Closure? barrier=null;
                try
                {
                    await Ready(root,mode);barrier=LibraryGenerationAdmission.CloseAdmission(selected);
                    Check(mode+"-real-stream-prevents-drain",Reject(()=>LibraryGenerationAdmission.TryDrain(selected,barrier.Operation).Dispose()));
                    Check(mode+"-new-hash-and-backup-admission-fail-without-affecting-other-index",!await Probe(root,"hash")&&!await Probe(root,"inspect")&&await Probe(otherRoot,"hash"));
                    File.WriteAllText(Path.Combine(root,mode+"-release"),"own fixture");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    Check(mode+"-exits-without-leaked-tenure",child.ExitCode==0);
                    if(mode=="hold-hash")Check("already-admitted-file-reader-completes-after-closure",JsonDocument.Parse(File.ReadAllText(Path.Combine(root,mode+"-result.json"))).RootElement.GetProperty("accepted").GetBoolean());
                    using(var held=LibraryGenerationAdmission.TryDrain(selected,barrier.Operation))Check(mode+"-finished-stream-can-drain",true);
                    if(mode=="hold-copy")Check("copy-interrupted-by-closure-never-publishes-partial-backup",!File.Exists(Path.Combine(root,"own-backup.zip"))&&!JsonDocument.Parse(File.ReadAllText(Path.Combine(root,mode+"-result.json"))).RootElement.GetProperty("accepted").GetBoolean());
                }
                finally{await Stop(child,mode);if(barrier is not null)LibraryGenerationAdmission.Reopen(selected,barrier.Operation);}
            }
            // Reuse a fresh deterministic barrier name for a process killed with a file open.
            File.Delete(Path.Combine(root,"hold-hash-ready.json"));File.Delete(Path.Combine(root,"hold-hash-release"));
            using(var killed=Spawn(root,"hold-hash"))
            {
                LibraryGenerationAdmission.Closure? barrier=null;
                try{await Ready(root,"hold-hash");barrier=LibraryGenerationAdmission.CloseAdmission(selected);await Stop(killed,"killed-hash");using(var held=LibraryGenerationAdmission.TryDrain(selected,barrier.Operation))Check("process-death-releases-file-tenure-but-keeps-durable-closure",!await Probe(root,"hash"));}
                finally{await Stop(killed,"killed-hash-final");if(barrier is not null)LibraryGenerationAdmission.Reopen(selected,barrier.Operation);}
            }
            using(var ct=new CancellationTokenSource())using(var observed=LibraryGenerationAdmission.ObserveFileRead(_=>ct.Cancel()))
            {Check("cancelled-real-backup-inspection-unwinds-file-stream",Reject(()=>LocalWorkspaceBackup.Inspect(Path.Combine(root,"state"),ct.Token)));}
            close=LibraryGenerationAdmission.CloseAdmission(selected);using(var held=LibraryGenerationAdmission.TryDrain(selected,close.Operation))Check("cancellation-leaves-no-tenure",true);LibraryGenerationAdmission.Reopen(selected,close.Operation);
            using(var observed=LibraryGenerationAdmission.ObserveFileRead(_=>throw new InvalidOperationException("Own injected exception")))Check("opening-hook-exception-releases-file-handle-and-tenure",Reject(()=>LibraryIndexStore.GenerationFileSha(selected)));
            close=LibraryGenerationAdmission.CloseAdmission(selected);using(var held=LibraryGenerationAdmission.TryDrain(selected,close.Operation))Check("exception-leaves-no-tenure",true);LibraryGenerationAdmission.Reopen(selected,close.Operation);
            await using(var stream=LibraryGenerationAdmission.OpenFamilyRead(selected))
            {close=LibraryGenerationAdmission.CloseAdmission(selected);Check("async-file-lifetime-prevents-drain",Reject(()=>LibraryGenerationAdmission.TryDrain(selected,close.Operation).Dispose()));await stream.DisposeAsync();using(var held=LibraryGenerationAdmission.TryDrain(selected,close.Operation))Check("async-file-dispose-releases-tenure",true);LibraryGenerationAdmission.Reopen(selected,close.Operation);}
            var backup=LocalWorkspaceBackup.Create(Path.Combine(root,"state"),Path.Combine(root,"own-complete.zip"),true);Check("reopened-offline-backup-completes-and-verifies",LocalWorkspaceBackup.Verify(backup.PackagePath).Valid);
            var refView=w.ReviewDocumentLibraryGenerationReferences("one");var history=refView.References.First(r=>r.Kind=="HistoricalPublication");string evidence;
            using(var index=LibraryIndexStore.OpenReadOnly(selected,pooling:false))evidence=index.ReadVersions([history.ContentVersion])[history.ContentVersion].Result.Resources.Single().Segments.Single().EvidenceId;
            Check("historical-citation-survives-file-coordination",w.ResolveDocumentLibraryCitation("one",evidence,default,history.Publication).Segment.Text.Contains("ZX30"));
            w.SetDocumentLibraryAccess("one","record.txt",false);Check("revocation-still-denies-history-after-reopen",Reject(()=>w.ResolveDocumentLibraryCitation("one",evidence,default,history.Publication)));
            var rollback=w.PlanDocumentLibraryGeneration("one");var receipt=MigrationFixture.Library(w).IndexCompaction!;w.RollbackDocumentLibraryGeneration("one",receipt.Operation,rollback.RollbackPlanId!,true);
            Check("rollback-preserves-current-revocation-and-previous-index",MigrationFixture.Library(w).IndexGeneration is null&&Reject(()=>w.ResolveDocumentLibraryCitation("one",evidence,default,history.Publication)));
        }
        File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,baseline,interprocess=true}));Workspace.ReleaseLibraryIndexes();
    }
}
