using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Rag.Core;

static class RetirementBatchSuite
{
    static readonly List<object> Checks=[];static string Output="";
    static void Check(string name,bool pass){Checks.Add(new{name,pass});File.WriteAllText(Path.Combine(Output,"checks.json"),Wire.Encode(Checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
    static bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is IOException or InvalidOperationException or OperationCanceledException){return true;}}
    static T Cli<T>(params string[] args){using var output=new StringWriter();using var error=new StringWriter();var result=Rag.Cli.Program.Run(args,output,error);if(result!=0)throw new Exception("Own fixture CLI: "+error+output);return Wire.Decode<T>(output.ToString());}
    static async Task<(int Exit,string Text)> Previous(string root,string binary,bool mcp=false,bool inspect=false)
    {
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};start.ArgumentList.Add(binary);var state=Path.Combine(root,"state");
        var evidence=File.ReadAllText(Path.Combine(root,"own-evidence.txt"));
        foreach(var a in mcp?new[]{"--scope","personal-local","--state",state,"--library","one"}:inspect?new[]{"backup","inspect","--state",state}:new[]{"documents","library","cite","--state",state,"--library","one","--evidence",evidence})start.ArgumentList.Add(a);
        using var p=Process.Start(start)!;var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        try
        {
            if(mcp){var meta=new Dictionary<string,object>{{"io.modelcontextprotocol/protocolVersion",Rag.Mcp.LocalReadOnly.McpProtocolServer.ProtocolVersion},{"io.modelcontextprotocol/clientCapabilities",new{}}};await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="tools/call",@params=new{_meta=meta,name="open_citation",arguments=new{evidenceId=evidence}}}));}
            p.StandardInput.Close();await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));var text=(await stdout)+(await stderr);File.WriteAllText(Path.Combine(Output,"prior-client-"+p.Id+".log"),text);return(p.ExitCode,text);
        }
        finally{if(!p.HasExited){p.Kill();await p.WaitForExitAsync();}File.AppendAllText(Path.Combine(Output,"clients.jsonl"),JsonSerializer.Serialize(new{pid=p.Id,mcp,inspect,closed=p.HasExited,exitCode=p.ExitCode})+"\n");}
    }
    internal static void Stage(string root,string action)
    {
        if(!File.Exists(Path.Combine(root,"synthetic-compaction.fixture")))throw new Exception("Own fixture required");var state=Path.Combine(root,"state");var w=new Workspace(state);
        var output=Path.Combine(root,"own-batch-intent.json");
        if(action=="prepare"){var p=w.PlanDocumentLibraryRetirementBatch("one");var i=Cli<LibraryGenerationBatchIntent>("pilot","generation-batch-prepare","--state",state,"--library","one","--plan",p.Id,"--confirm-no-moves","true","--offline-confirmed","true");File.WriteAllText(output,Wire.Encode(i));}
        else if(action=="rollback"){var i=Wire.Decode<LibraryGenerationBatchIntent>(File.ReadAllText(output));Cli<JsonElement>("pilot","generation-batch-rollback","--state",state,"--library","one","--operation",i.Operation,"--receipt-sha256",i.ReceiptSha256,"--confirm-no-moves","true","--offline-confirmed","true");}
        else throw new Exception("Unknown own fixture stage");
    }
    internal static void Child(string root)
    {
        Stage(root,"prepare");var ready=Path.Combine(root,"batch-ready.json");File.WriteAllText(ready,Wire.Encode(new{pid=Environment.ProcessId}));using var done=new ManualResetEventSlim();if(!done.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException("Own fixture interrupted after durable intent");
    }
    internal static async Task Run(string output,string previous)
    {
        if(Directory.Exists(output))throw new Exception("Fresh fixture required");Directory.CreateDirectory(output);Output=output;var root=Path.Combine(output,"donor");var w=await GenerationSuite.Seed(root);File.WriteAllText(Path.Combine(root,"synthetic-compaction.fixture"),"Own synthetic fixture");
        var first=w.PlanDocumentLibraryGeneration("one");w.ApplyDocumentLibraryGeneration("one",first.PlanId!,true);var state=Path.Combine(root,"state");
        // Este control abre el espacio con binarios anteriores, que no leen el catálogo por filas.
        var single=w.PreviewDocumentLibraryCatalog("one",true);w.ApplyDocumentLibraryCatalog("one",single.PreviewId!,true,true);
        var evidence=w.SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;File.WriteAllText(Path.Combine(root,"own-evidence.txt"),evidence);
        Workspace.ReleaseLibraryIndexes();Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();var before=Wire.Encode(PilotContinuity.Fingerprint(state));var plan=w.PlanDocumentLibraryRetirementBatch("one");
        File.WriteAllText(Path.Combine(output,"plan.json"),Wire.Encode(plan));Check("planning-does-not-write-state-index-or-lock-content",before==Wire.Encode(PilotContinuity.Fingerprint(state)));
        Check("one-batch-protects-active-rollback-history-and-backup-no-fake-eligible",plan.CanPrepareCompatibilityIntent&&!plan.CanRetire&&plan.EligibleGenerations.Count==0&&plan.Families.All(f=>!f.Eligible&&f.ExclusionProof=="NotAccredited")&&plan.Families.Any(f=>f.Protections.Contains("ActiveGeneration"))&&plan.Families.Any(f=>f.Protections.Contains("LastRollbackAndBackup"))&&plan.References.Any(r=>r.Kind=="HistoricalPublication")&&plan.RecoveryPoints.Count>0);
        var oldCli=Path.Combine(previous,"cli/Rag.Cli.dll");var oldMcp=Path.Combine(previous,"mcp/Rag.Mcp.LocalReadOnly.dll");Check("previous-real-CLI-opens-before-fence",(await Previous(root,oldCli)).Text.Contains("ZX45"));Check("previous-real-MCP-opens-before-fence",(await Previous(root,oldMcp,true)).Text.Contains("ZX45"));
        Check("offline-and-explicit-compatibility-confirmation-required",Reject(()=>w.PrepareDocumentLibraryRetirementBatch("one",plan.Id,false,true))&&Reject(()=>w.PrepareDocumentLibraryRetirementBatch("one",plan.Id,true,false)));
        w.SetDocumentLibraryAccess("one","record.txt",false);Check("stale-plan-after-access-change-rejected",Reject(()=>w.PrepareDocumentLibraryRetirementBatch("one",plan.Id,true,true)));w.SetDocumentLibraryAccess("one","record.txt",true);
        var selected=Paths.Full(Path.Combine(state,"document-library/index/one.generations",MigrationFixture.Library(w).IndexGeneration+".sqlite"));var fresh=w.PlanDocumentLibraryRetirementBatch("one");var closure=LibraryGenerationAdmission.CloseAdmission(selected);
        try{var blocked=w.PlanDocumentLibraryRetirementBatch("one");Check("admission-conflict-does-not-prepare-or-call-generation-eligible",!blocked.CanPrepareCompatibilityIntent&&blocked.EligibleGenerations.Count==0&&Reject(()=>w.PrepareDocumentLibraryRetirementBatch("one",fresh.Id,true,true))&&MigrationFixture.Library(w).RetirementBatch is null);}finally{LibraryGenerationAdmission.Reopen(selected,closure.Operation);}
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in new[]{Assembly.GetExecutingAssembly().Location,"retirement-batch-child",root})start.ArgumentList.Add(a);
        using(var child=Process.Start(start)!)
        {
            _ = child.StandardOutput.ReadToEndAsync();_ = child.StandardError.ReadToEndAsync();
            try{var done=new TaskCompletionSource();using var watch=new FileSystemWatcher(root,"batch-ready.json"){EnableRaisingEvents=true};watch.Created+=(_,_)=>done.TrySetResult();if(File.Exists(Path.Combine(root,"batch-ready.json")))done.TrySetResult();await done.Task.WaitAsync(TimeSpan.FromSeconds(15));child.Kill();await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));Check("process-killed-after-durable-pre-move-intent",child.HasExited);}
            finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}File.AppendAllText(Path.Combine(Output,"clients.jsonl"),JsonSerializer.Serialize(new{pid=child.Id,interruptedProducer=true,closed=child.HasExited})+"\n");}
        }
        var stored=MigrationFixture.Library(new Workspace(state)).RetirementBatch!;var verified=Workspace.OpenReadOnly(state).VerifyDocumentLibraryRetirementBatch("one",stored.Operation,stored.ReceiptSha256);
        Check("fresh-process-state-retains-intent-and-revalidates-with-no-movements",verified.SnapshotUnchanged&&!verified.ConfirmationAllowed&&!stored.MovementSupported&&stored.Plan.RequiredClientProtocol==Workspace.GenerationBatchProtocol);
        var stateBeforeOld=Wire.Encode(PilotContinuity.Fingerprint(state));var cliDenied=await Previous(root,oldCli);var mcpDenied=await Previous(root,oldMcp,true);var backupDenied=await Previous(root,oldCli,inspect:true);
        Check("prior-real-CLI-and-MCP-reject-explicit-intent-contract",cliDenied.Exit!=0&&cliDenied.Text.Contains("retirementBatch")&&!cliDenied.Text.Contains("ZX45")&&!mcpDenied.Text.Contains("ZX45")&&(mcpDenied.Exit!=0||mcpDenied.Text.Contains("isError")));Check("prior-backup-cannot-seal-unknown-contract",backupDenied.Exit!=0&&!backupDenied.Text.Contains("\"ready\": true"));
        Check("unsupported-client-does-not-drop-or-rewrite-intent",stateBeforeOld==Wire.Encode(PilotContinuity.Fingerprint(state)));
        Check("unsupported-protocol-and-intent-version-cannot-enter-state",Reject(()=>MigrationFixture.Store(w).Update(s=>s.DocumentLibraries!["one"]=s.DocumentLibraries!["one"] with{RetirementBatch=stored with{Version="unknown/2"}}))&&Reject(()=>MigrationFixture.Store(w).Update(s=>s.DocumentLibraries!["one"]=s.DocumentLibraries!["one"] with{RetirementBatch=stored with{Plan=stored.Plan with{RequiredClientProtocol="unsupported/2"}}})));
        Check("current-client-keeps-authorized-citation",new Workspace(state).ResolveDocumentLibraryCitation("one",evidence).Segment.Text.Contains("ZX45"));
        w.SetDocumentLibraryAccess("one","record.txt",false);Check("revocation-stales-confirmation-and-denies-current-reader",Reject(()=>w.VerifyDocumentLibraryRetirementBatch("one",stored.Operation,stored.ReceiptSha256))&&Reject(()=>new Workspace(state).ResolveDocumentLibraryCitation("one",evidence)));
        Check("wrong-receipt-does-not-remove-fence",Reject(()=>w.RollbackDocumentLibraryRetirementBatch("one",stored.Operation,new string('f',64),true))&&MigrationFixture.Library(w).RetirementBatch is not null);
        w.RollbackDocumentLibraryRetirementBatch("one",stored.Operation,stored.ReceiptSha256,true);Check("reversal-only-removes-intent-preserving-current-revocation",MigrationFixture.Library(w).RetirementBatch is null&&Reject(()=>w.ResolveDocumentLibraryCitation("one",evidence))&&(await Previous(root,oldCli,inspect:true)).Exit==0);
        var undo=w.PlanDocumentLibraryGeneration("one");var receipt=MigrationFixture.Library(w).IndexCompaction!;w.RollbackDocumentLibraryGeneration("one",receipt.Operation,undo.RollbackPlanId!,true);Check("protected-generation-backup-and-rollback-still-work",MigrationFixture.Library(w).IndexGeneration is null&&Reject(()=>w.ResolveDocumentLibraryCitation("one",evidence)));
        File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,synthetic=true,oldClientsExecuted=true,retirement=false,scopeAccredited=false}));Workspace.ReleaseLibraryIndexes();
    }
}
