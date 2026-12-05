using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;

static class AdmissionSuite
{
    static readonly List<object> Checks = []; static string Output = "";
    static void Check(string name, bool pass) { Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
    static bool Reject(Action a) { try { a(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException or JsonException) { return true; } }
    static string Selected(string root) { var l = MigrationFixture.Library(new Workspace(Path.Combine(root,"state"))); return Path.Combine(root, "state/document-library/index/one.generations", l.IndexGeneration + ".sqlite"); }
    // Independent fixture oracle checks immutability even while product admission is closed.
    static string OracleHash(string file){using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));}
    static string DataFiles(string path) => Wire.Hash(Wire.Encode(Directory.GetFiles(Path.GetDirectoryName(path)!,Path.GetFileName(path)+"*").Order(StringComparer.Ordinal).Select(f=>new{file=Path.GetFileName(f),sha=OracleHash(f)}).ToList()));
    static SqliteConnection Connect(LibraryIndexStore index) => (SqliteConnection)typeof(LibraryIndexStore).GetMethod("Connect", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(index, null)!;
    static void Fragment(string path) { using var db = LibraryIndexStore.OpenRetentionWritable(path); using var c = Connect(db); using var q = c.CreateCommand(); q.CommandText = "CREATE TABLE own_scratch(value BLOB); INSERT INTO own_scratch VALUES(zeroblob(2097152)); DROP TABLE own_scratch;"; q.ExecuteNonQuery(); }
    static Process Spawn(string root, string mode)
    { var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var x in new[] { Assembly.GetExecutingAssembly().Location, "admission-child", root, mode }) start.ArgumentList.Add(x); var p = Process.Start(start)!; _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync(); return p; }
    static async Task Ready(string root, string mode)
    {
        var name = mode + "-ready.json"; var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = new FileSystemWatcher(root, name) { EnableRaisingEvents = true }; watch.Created += (_,_) => done.TrySetResult(); watch.Renamed += (_,_) => done.TrySetResult();
        if (File.Exists(Path.Combine(root,name))) done.TrySetResult(); await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
    static void WaitRelease(string root,string mode)
    {
        var flag = mode + "-release"; using var done = new ManualResetEventSlim(); using var watch = new FileSystemWatcher(root, flag) { EnableRaisingEvents = true }; watch.Created += (_,_) => done.Set();
        if (!File.Exists(Path.Combine(root,flag)) && !done.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Own fixture barrier timed out");
    }
    static void Signal(string root,string mode,object value)
    { var temp = Path.Combine(root,mode+"-ready.tmp"); File.WriteAllText(temp,Wire.Encode(value)); File.Move(temp,Path.Combine(root,mode+"-ready.json")); }
    internal static void Child(string root,string mode)
    {
        var file = Selected(root);
        var observed = false;
        using var observation = LibraryGenerationAdmission.ObserveAdmission(() => { if(mode!="admitting" || observed)return;observed=true;Signal(root,"admission-window",new{pid=Environment.ProcessId});WaitRelease(root,"admission-window"); });
        if (mode=="probe")
        {
            var accepted = !Reject(()=>Wire.Require(new Workspace(Path.Combine(root,"state")).SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical)).Search?.Hits.Count == 1,"Own fixture hit missing"));
            File.WriteAllText(Path.Combine(root,"probe-result.json"),Wire.Encode(new{pid=Environment.ProcessId,accepted})); return;
        }
        if (mode=="barrier")
        {
            var closed=LibraryGenerationAdmission.CloseAdmission(file); using var held=LibraryGenerationAdmission.TryDrain(file,closed.Operation);
            Signal(root,mode,new{pid=Environment.ProcessId,closed.Operation}); WaitRelease(root,mode); return;
        }
        using var index=LibraryIndexStore.OpenReadOnly(file); using var connection=Connect(index); using var tx=connection.BeginTransaction(deferred:true); using var q=connection.CreateCommand(); q.Transaction=tx; q.CommandText="SELECT text FROM segments ORDER BY seq LIMIT 1";
        var value=(string)q.ExecuteScalar()!; Signal(root,mode,new{pid=Environment.ProcessId,hash=Wire.Hash(value)}); WaitRelease(root,mode);
        File.WriteAllText(Path.Combine(root,mode+"-result.json"),Wire.Encode(new{same=(string)q.ExecuteScalar()! == value}));
    }
    internal static void Control(string root,string action)
    {
        if(!File.Exists(Path.Combine(root,"synthetic-compaction.fixture")))throw new Exception("Own fixture required"); var file=Selected(root);
        var marker=Path.Combine(root,"own-admission-operation.txt");
        if(action=="close"){var closed=LibraryGenerationAdmission.CloseAdmission(file);using var held=LibraryGenerationAdmission.TryDrain(file,closed.Operation);File.WriteAllText(marker,closed.Operation);}
        else if(action=="reopen")LibraryGenerationAdmission.Reopen(file,File.ReadAllText(marker));
        else throw new Exception("Unknown own fixture action");
    }
    static async Task<Workspace> Seed(string root)
    { var c=await GenerationSuite.Seed(root);var p=c.PlanDocumentLibraryGeneration("one");c.ApplyDocumentLibraryGeneration("one",p.PlanId!,true);Wire.Require(c.SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical)).Search?.Hits.Count==1,"Own fixture must boot through normal reader path");return c; }
    static async Task<bool> Probe(string root)
    { using var p=Spawn(root,"probe");try{await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));return p.ExitCode==0&&JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"probe-result.json"))).RootElement.GetProperty("accepted").GetBoolean();}finally{if(!p.HasExited){p.Kill();await p.WaitForExitAsync();}} }
    static async Task<bool> ProductClient(string root,string evidence,bool mcp)
    {
        var component=mcp?"Rag.Mcp.LocalReadOnly":"Rag.Cli";var binary=Path.Combine(Directory.GetCurrentDirectory(),"artifacts/bin",component,"Release/net10.0",component+".dll");
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add(binary);
        foreach(var a in mcp?new[]{"--scope","personal-local","--state",Path.Combine(root,"state"),"--library","one"}:new[]{"documents","library","cite","--state",Path.Combine(root,"state"),"--library","one","--evidence",evidence})start.ArgumentList.Add(a);
        using var p=Process.Start(start)!;var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();
        try{
            if(mcp){var meta=new Dictionary<string,object>{{"io.modelcontextprotocol/protocolVersion",Rag.Mcp.LocalReadOnly.McpProtocolServer.ProtocolVersion},{"io.modelcontextprotocol/clientCapabilities",new{}}};
                await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="tools/list",@params=new{_meta=meta}}));
                await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=2,method="tools/call",@params=new{_meta=meta,name="open_citation",arguments=new{evidenceId=evidence}}}));}
            p.StandardInput.Close();await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));var text=await output;_ = await error;
            File.AppendAllText(Path.Combine(Output,"product-clients.jsonl"),JsonSerializer.Serialize(new{component,pid=p.Id,exitCode=p.ExitCode,positive=p.ExitCode==0&&text.Contains("ZX45")})+"\n");
            if(p.ExitCode!=0)return false;if(!mcp)return text.Contains("ZX45");
            var replies=text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>JsonDocument.Parse(line).RootElement.Clone()).ToArray();
            return replies.Length==2&&replies[0].GetProperty("result").GetProperty("tools").GetArrayLength()==3&&!replies[1].GetProperty("result").GetProperty("isError").GetBoolean()&&text.Contains("ZX45");
        }finally{if(!p.HasExited){p.Kill();await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}}
    }
    internal static async Task Run(string output)
    {
        if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);Output=output;
        var compatibilityRoot=Path.Combine(output,"old-confirmation");var compatibility=await GenerationSuite.Seed(compatibilityRoot);var original=MigrationFixture.Library(compatibility);var revision=MigrationFixture.Store(compatibility).Read(s=>s.Revision);
        using(var index=LibraryIndexStore.OpenReadOnly(Path.Combine(compatibilityRoot,"state/document-library/index/one.sqlite"),pooling:false))
        {
            var snapshot=index.GenerationSnapshot();var oldPlan=Wire.Id("library-index-generation-plan/1",Wire.Encode(original),revision.ToString(System.Globalization.CultureInfo.InvariantCulture),snapshot.Digest,snapshot.Match);var currentPlan=compatibility.PlanDocumentLibraryGeneration("one");
            Check("confirmation-for-prior-format-cannot-activate-new-protocol",Reject(()=>compatibility.ApplyDocumentLibraryGeneration("one",oldPlan,true))&&MigrationFixture.Library(compatibility).IndexGeneration is null&&!Directory.Exists(Path.Combine(compatibilityRoot,"state/document-library/generation-admission")));
            Check("new-plan-version-explicitly-binds-new-format",currentPlan.Version=="library-index-generation-plan/2"&&currentPlan.PlanId!=oldPlan);
        }
        var root=Path.Combine(output,"readers");var core=await Seed(root);var file=Selected(root);
        Check("new-format-is-explicit-and-old-format-not-auto-upgraded",MigrationFixture.Library(core).Storage=="sqlite-index-generation/2"&&File.Exists(Path.Combine(root,"state/document-library/index/one.sqlite")));
        Check("fresh-independent-reader-is-admitted",await Probe(root));
        using var child=Spawn(root,"reader");try
        {
            await Ready(root,"reader");Check("second-independent-reader-is-admitted-concurrently",await Probe(root));var bytesBefore=DataFiles(file);var closed=LibraryGenerationAdmission.CloseAdmission(file);
            Check("closing-admission-does-not-write-index-WAL-or-SHM",DataFiles(file)==bytesBefore);
            Check("prior-reader-prevents-drain-without-being-cancelled",Reject(()=>LibraryGenerationAdmission.TryDrain(file,closed.Operation).Dispose())&&!child.HasExited);
            Check("later-process-cannot-enter-closed-admission",!await Probe(root));
            var normalized=Paths.Full(file);var alias=normalized.Replace("\\document-library\\index\\","\\DOCUMENT-LIBRARY\\INDEX\\",StringComparison.Ordinal);Check("Windows-parent-case-alias-does-not-omit-admission",alias!=normalized&&Reject(()=>LibraryIndexStore.OpenReadOnly(alias).Dispose()));
            Check("reopen-rejects-active-reader",Reject(()=>LibraryGenerationAdmission.Reopen(file,closed.Operation)));
            File.WriteAllText(Path.Combine(root,"reader-release"),"own fixture");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Check("prior-reader-keeps-exact-value-after-closure",JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"reader-result.json"))).RootElement.GetProperty("same").GetBoolean());
            using(var drained=LibraryGenerationAdmission.TryDrain(file,closed.Operation))
            {Check("last-reader-exit-allows-exclusive-tenure",true);Check("reopen-cannot-race-with-held-barrier",Reject(()=>LibraryGenerationAdmission.Reopen(file,closed.Operation)));}
            Check("restart-still-observes-durable-closed-admission",!await Probe(root));
            Check("stale-reopen-operation-is-rejected",Reject(()=>LibraryGenerationAdmission.Reopen(file,Guid.NewGuid().ToString("N"))));
            bytesBefore=DataFiles(file);LibraryGenerationAdmission.Reopen(file,closed.Operation);Check("reopening-admission-does-not-write-generation-files",DataFiles(file)==bytesBefore);Check("explicit-reopen-restores-new-reader",await Probe(root));
            var nextClosure=LibraryGenerationAdmission.CloseAdmission(file);Check("old-close-token-is-rejected-after-reopen-close-ABA",Reject(()=>LibraryGenerationAdmission.Reopen(file,closed.Operation)));LibraryGenerationAdmission.Reopen(file,nextClosure.Operation);
        }finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}}
        using(var store=LibraryIndexStore.OpenReadOnly(file,pooling:true))
        {
            using(var c=Connect(store))Check("coordinated-connections-do-not-use-native-pooling",!new SqliteConnectionStringBuilder(c.ConnectionString).Pooling);
            using(var stream=Connect(store))using(var command=stream.CreateCommand())
            {
                command.CommandText="SELECT text FROM segments";using var reader=command.ExecuteReader();reader.Read();var close=LibraryGenerationAdmission.CloseAdmission(file);
                Check("live-data-reader-keeps-barrier-blocked",Reject(()=>LibraryGenerationAdmission.TryDrain(file,close.Operation).Dispose()));stream.Close();
                using(var held=LibraryGenerationAdmission.TryDrain(file,close.Operation))Check("closing-unpooled-connection-closes-reader-before-releasing-tenure",reader.IsClosed);
                LibraryGenerationAdmission.Reopen(file,close.Operation);
                await stream.OpenAsync();await stream.DisposeAsync();close=LibraryGenerationAdmission.CloseAdmission(file);using(var held=LibraryGenerationAdmission.TryDrain(file,close.Operation))Check("async-reopen-and-dispose-also-release-tenure",true);LibraryGenerationAdmission.Reopen(file,close.Operation);
            }
            var closed=LibraryGenerationAdmission.CloseAdmission(file);
            using(var drained=LibraryGenerationAdmission.TryDrain(file,closed.Operation))Check("disposed-connection-releases-tenure-even-with-store-cached",true);
            LibraryGenerationAdmission.Reopen(file,closed.Operation);
            try{using var c=Connect(store);using var q=c.CreateCommand();q.CommandText="SELECT missing_synthetic_column FROM segments";q.ExecuteScalar();}catch(SqliteException){}
            closed=LibraryGenerationAdmission.CloseAdmission(file);using(var drained=LibraryGenerationAdmission.TryDrain(file,closed.Operation))Check("exception-unwinds-connection-and-tenure",true);LibraryGenerationAdmission.Reopen(file,closed.Operation);
            try{using var c=Connect(store);using var cancellation=new CancellationTokenSource();cancellation.Cancel();cancellation.Token.ThrowIfCancellationRequested();}catch(OperationCanceledException){}
            closed=LibraryGenerationAdmission.CloseAdmission(file);using(var drained=LibraryGenerationAdmission.TryDrain(file,closed.Operation))Check("cancellation-unwinds-connection-and-tenure",true);LibraryGenerationAdmission.Reopen(file,closed.Operation);
        }
        using(LibraryGenerationAdmission.ObserveAdmission(()=>throw new OperationCanceledException()))
        {try{using var index=LibraryIndexStore.OpenReadOnly(file);throw new Exception("Cancellation was ignored");}catch(OperationCanceledException){}}
        var cancelled=LibraryGenerationAdmission.CloseAdmission(file);using(var held=LibraryGenerationAdmission.TryDrain(file,cancelled.Operation))Check("cancellation-in-admission-window-releases-gate-without-leaking-tenure",true);LibraryGenerationAdmission.Reopen(file,cancelled.Operation);
        var control=Path.Combine(root,"state/document-library/generation-admission/one",MigrationFixture.Library(core).IndexGeneration!);var binding=Path.Combine(control,"binding.json");File.Move(binding,binding+".held");
        try{Check("missing-binding-does-not-fall-back-through-cached-core",Reject(()=>core.SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical))));Check("missing-binding-does-not-bypass-lowest-connection-layer",Reject(()=>LibraryIndexStore.OpenReadOnly(file).Dispose()));}finally{File.Move(binding+".held",binding);}
        var malformed=LibraryGenerationAdmission.CloseAdmission(file);var closedFile=Path.Combine(control,"closed.json");var closedBytes=File.ReadAllBytes(closedFile);File.WriteAllText(closedFile,"{");
        try{Check("torn-close-marker-never-implies-open-or-drained",Reject(()=>core.SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical)))&&Reject(()=>LibraryGenerationAdmission.TryDrain(file,malformed.Operation).Dispose()));}finally{File.WriteAllBytes(closedFile,closedBytes);}LibraryGenerationAdmission.Reopen(file,malformed.Operation);
        var snapshotRead=false;MigrationFixture.Store(core).BeforeStateReplace=_=>{using var index=LibraryIndexStore.OpenReadOnly(file);snapshotRead=index.RetentionState().Publications.Count>0;};
        MigrationFixture.Store(core).Update(s=>s.Revision);MigrationFixture.Store(core).BeforeStateReplace=null;Check("admission-reads-valid-snapshot-during-state-save-without-nested-lock",snapshotRead&&await Probe(root));
        foreach(var mode in new[]{"reader","barrier"})
        {
            var killed=Path.Combine(output,"killed-"+mode);await Seed(killed);using var p=Spawn(killed,mode);
            try{await Ready(killed,mode);var path=Selected(killed);var closed=LibraryGenerationAdmission.CloseAdmission(path);p.Kill();await p.WaitForExitAsync();
                using(var drained=LibraryGenerationAdmission.TryDrain(path,closed.Operation))Check(mode+"-process-death-releases-kernel-tenure",true);
                Check(mode+"-process-death-does-not-reopen-admission",!await Probe(killed));LibraryGenerationAdmission.Reopen(path,closed.Operation);Check(mode+"-fresh-process-recovers-explicitly",await Probe(killed));
            }finally{if(!p.HasExited){p.Kill();await p.WaitForExitAsync();}}
        }
        var raceRoot=Path.Combine(output,"admission-window");await Seed(raceRoot);using(var racing=Spawn(raceRoot,"admitting"))
        {
            try{await Ready(raceRoot,"admission-window");var path=Selected(raceRoot);Check("selection-to-tenure-window-excludes-closing-barrier",Reject(()=>LibraryGenerationAdmission.CloseAdmission(path)));
                File.WriteAllText(Path.Combine(raceRoot,"admission-window-release"),"own fixture");await Ready(raceRoot,"admitting");var closed=LibraryGenerationAdmission.CloseAdmission(path);
                Check("reader-crossing-window-is-counted-before-barrier-drain",Reject(()=>LibraryGenerationAdmission.TryDrain(path,closed.Operation).Dispose()));
                File.WriteAllText(Path.Combine(raceRoot,"admitting-release"),"own fixture");await racing.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));using(var held=LibraryGenerationAdmission.TryDrain(path,closed.Operation))Check("serialized-admission-can-drain-after-reader-completes",true);LibraryGenerationAdmission.Reopen(path,closed.Operation);
            }finally{if(!racing.HasExited){racing.Kill();await racing.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}}
        }
        var staleRoot=Path.Combine(output,"stale");var stale=await Seed(staleRoot);var oldFile=Selected(staleRoot);using var oldStore=LibraryIndexStore.OpenReadOnly(oldFile);using var oldConnection=Connect(oldStore);using var oldTx=oldConnection.BeginTransaction(deferred:true);using var oldCommand=oldConnection.CreateCommand();oldCommand.Transaction=oldTx;oldCommand.CommandText="SELECT text FROM segments ORDER BY seq LIMIT 1";var pinned=(string)oldCommand.ExecuteScalar()!;
        Fragment(oldFile);var next=stale.PlanDocumentLibraryGeneration("one");stale.ApplyDocumentLibraryGeneration("one",next.PlanId!,true);
        Check("already-admitted-reader-stays-on-exact-old-generation",(string)oldCommand.ExecuteScalar()! == pinned);
        Check("cached-stale-selection-is-not-read-or-silently-redirected",Reject(()=>oldStore.ReadPublication(MigrationFixture.Library(stale).Published!.Manifest.Id)));
        var closeOld=LibraryGenerationAdmission.CloseAdmission(oldFile);Check("unselected-previous-reader-still-blocks-its-barrier",Reject(()=>LibraryGenerationAdmission.TryDrain(oldFile,closeOld.Operation).Dispose()));oldCommand.Dispose();oldTx.Dispose();oldConnection.Dispose();
        using(var drained=LibraryGenerationAdmission.TryDrain(oldFile,closeOld.Operation))Check("old-generation-drains-only-after-last-real-connection-closes",true);
        LibraryGenerationAdmission.Reopen(oldFile,closeOld.Operation);Check("fresh-reader-uses-new-selected-generation",await Probe(staleRoot));
        var rollback=stale.PlanDocumentLibraryGeneration("one");var active=MigrationFixture.Library(stale).IndexCompaction!;stale.RollbackDocumentLibraryGeneration("one",active.Operation,rollback.RollbackPlanId!,true);
        Check("maintenance-rollback-to-retained-generation-preserves-coordinated-format",Selected(staleRoot)==oldFile&&MigrationFixture.Library(stale).Storage=="sqlite-index-generation/2"&&await Probe(staleRoot));
        var afterRollback=LibraryGenerationAdmission.CloseAdmission(oldFile);using(var held=LibraryGenerationAdmission.TryDrain(oldFile,afterRollback.Operation))Check("rolled-back-selection-still-requires-admission",!await Probe(staleRoot));LibraryGenerationAdmission.Reopen(oldFile,afterRollback.Operation);
        Check("uncoordinated-original-cannot-claim-a-barrier",Reject(()=>LibraryGenerationAdmission.CloseAdmission(Path.Combine(root,"state/document-library/index/one.sqlite"))));
        Check("UNC-barrier-is-rejected-before-network-file-access",Reject(()=>LibraryGenerationAdmission.CloseAdmission(@"\\fixture.invalid\share\state\document-library\index\one.generations\0123456789abcdef0123456789abcdef.sqlite")));
        var routeRoot=Path.Combine(output,"product-routes");Directory.CreateDirectory(Path.Combine(routeRoot,"input-one"));File.WriteAllText(Path.Combine(routeRoot,"input-one/record.txt"),"FICTICIO ruta de producto ZX45.");
        var routes=new Workspace(Path.Combine(routeRoot,"state"));await routes.SyncDocumentLibraryAsync("one",Path.Combine(routeRoot,"input-one"),new MigrationFixture.Constant());routes.MigrateDocumentLibraryToIndex("one");CompactionSuite.Fragment(routeRoot);var routePlan=routes.PlanDocumentLibraryGeneration("one");routes.ApplyDocumentLibraryGeneration("one",routePlan.PlanId!,true);
        var evidence=routes.SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
        Check("CLI-real-process-opens-current-citation",await ProductClient(routeRoot,evidence,false));Check("MCP-real-stdio-process-lists-tools-and-opens-citation",await ProductClient(routeRoot,evidence,true));
        var routeClosed=LibraryGenerationAdmission.CloseAdmission(Selected(routeRoot));
        Check("CLI-real-process-rejects-closed-generation",!await ProductClient(routeRoot,evidence,false));Check("MCP-real-stdio-process-rejects-closed-generation",!await ProductClient(routeRoot,evidence,true));
        LibraryGenerationAdmission.Reopen(Selected(routeRoot),routeClosed.Operation);routes.SetDocumentLibraryAccess("one","record.txt",false);
        Check("CLI-real-process-keeps-revocation-after-reopen",!await ProductClient(routeRoot,evidence,false));Check("MCP-real-stdio-process-keeps-revocation-after-reopen",!await ProductClient(routeRoot,evidence,true));
        var directEvidence=core.SearchDocumentLibraryLexical("one",new("ZX45",DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
        Check("direct-index-MCP-reads-admitted-generation-without-creating-staging",!Directory.Exists(Path.Combine(root,"state/document-library/state"))&&await ProductClient(root,directEvidence,true)&&!Directory.Exists(Path.Combine(root,"state/document-library/state")));
        File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,synthetic=true,interprocess=true,retirementSupported=false,globalExclusion=false}));Workspace.ReleaseLibraryIndexes();
    }
}
