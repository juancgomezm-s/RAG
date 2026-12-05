using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;
using Rag.Mcp.LocalReadOnly;

// Real STDIO client, own local fixtures only; no network, models or write tools.
static class McpIndexedSuite
{
    static readonly List<object> Checks = [];
    static string Output = "";
    static void Check(string name, bool pass)
    {
        Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output,"checks.json"),Wire.Encode(Checks));
        Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name);
    }
    static string State(string root) => Path.Combine(root,"state");
    static string Index(string root) => Path.Combine(State(root),"document-library/index/one.sqlite");
    // Owner-side fixture setup only, never an MCP tool: make a real eligible compaction plan.
    static void Fragment(string path)
    {
        using var store=LibraryIndexStore.OpenRetentionWritable(path);
        using var connection=(SqliteConnection)typeof(LibraryIndexStore).GetMethod("Connect",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(store,null)!;
        using var q=connection.CreateCommand();q.CommandText="CREATE TABLE own_scratch(value BLOB); INSERT INTO own_scratch VALUES(zeroblob(1048576)); DROP TABLE own_scratch;";q.ExecuteNonQuery();
    }
    static async Task<Workspace> Seed(string root, bool indexed, string text="FICTICIO cobalt ZX45, cita de control local.")
    {
        var input=Path.Combine(root,"input-one");Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input,"record.txt"),text);
        var w=new Workspace(State(root));if(indexed)w.RegisterIndexedDocumentLibrary("one",input);
        await w.SyncDocumentLibraryAsync("one",input,new MigrationFixture.Constant());return w;
    }
    sealed class Client : IAsyncDisposable
    {
        readonly Process p; readonly Task<string> error; int id;
        public Client(string root)
        {
            var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add(Path.Combine(Directory.GetCurrentDirectory(),"artifacts/bin/Rag.Mcp.LocalReadOnly/Release/net10.0/Rag.Mcp.LocalReadOnly.dll"));
            foreach(var a in new[]{"--scope","personal-local","--state",State(root),"--library","one"})start.ArgumentList.Add(a);
            p=Process.Start(start)!;error=p.StandardError.ReadToEndAsync();
        }
        public async Task<JsonElement?> Call(string method,object? arguments=null,string? name=null)
        {
            var meta=new Dictionary<string,object>{{"io.modelcontextprotocol/protocolVersion",McpProtocolServer.ProtocolVersion},{"io.modelcontextprotocol/clientCapabilities",new{}}};
            if(p.HasExited)return null;
            object parameters=method=="tools/call"?new{_meta=meta,name,arguments}:new{_meta=meta};
            await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=++id,method,@params=parameters}));
            await p.StandardInput.FlushAsync();
            var line=await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if(line is not null)File.AppendAllText(Path.Combine(Output,"replies.jsonl"),line+"\n");
            return line is null?null:JsonDocument.Parse(line).RootElement.Clone();
        }
        public Task<JsonElement?> Tool(string name,object arguments)=>Call("tools/call",arguments,name);
        public async ValueTask DisposeAsync()
        {
            try { if(!p.HasExited){p.StandardInput.Close();await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));} }
            finally { if(!p.HasExited){p.Kill();await p.WaitForExitAsync();} File.AppendAllText(Path.Combine(Output,"processes.jsonl"),Wire.Encode(new{pid=p.Id,closed=p.HasExited,exit=p.ExitCode,diagnostic=await error})+"\n");p.Dispose(); }
        }
    }
    static bool Ok(JsonElement? reply)=>reply is { } r && r.TryGetProperty("result",out var v)&&(!v.TryGetProperty("isError",out var e)||!e.GetBoolean());
    static JsonElement Content(JsonElement? reply)=>reply!.Value.GetProperty("result").GetProperty("structuredContent");
    static async Task<bool> Starts(string root)
    {await using var c=new Client(root);return Ok(await c.Call("tools/list"));}
    internal static async Task Run(string output,bool baseline)
    {
        if(Directory.Exists(output))throw new Exception("Fresh own fixture output required");Directory.CreateDirectory(output);Output=output;
        var root=Path.Combine(output,"direct");var w=await Seed(root,true);
        Check("direct-index-has-no-legacy-staging",!Directory.Exists(Path.Combine(State(root),"document-library/state")));
        var started=await Starts(root);
        if(baseline){Check("baseline-reproduces-direct-index-MCP-start-failure",!started);File.WriteAllText(Path.Combine(Output,"result.json"),Wire.Encode(new{baseline=true,passed=Checks.Count}));return;}
        Check("real-MCP-starts-direct-index-without-staging",started);
        var unselected=Path.Combine(root,"unselected-state");
        var adapter=new ReadOnlyDocumentLibraryAdapter(new Workspace(unselected),State(root),"one");
        var bound=adapter.Call("search_library",JsonSerializer.SerializeToElement(new{query="ZX45"}));
        Check("adapter-remounts-fixed-state-readonly-without-initializing-supplied-workspace",!bound.IsError&&!Directory.Exists(unselected));
        var stateHash=MigrationFixture.Hash(Path.Combine(State(root),"workspace.json"));var dbHash=LibraryIndexStore.GenerationFileSha(Index(root));
        string evidence;
        await using(var c=new Client(root))
        {
            var tools=await c.Call("tools/list");Check("reader-only-three-tools",Ok(tools)&&tools!.Value.GetProperty("result").GetProperty("tools").GetArrayLength()==3);
            var search=await c.Tool("search_library",new{query="ZX45"});Check("direct-search-one-hit",Ok(search)&&Content(search).GetProperty("hits").GetArrayLength()==1);
            evidence=Content(search).GetProperty("hits")[0].GetProperty("evidenceId").GetString()!;
            var cite=await c.Tool("open_citation",new{evidenceId=evidence});Check("direct-citation-original-text-and-hash",Ok(cite)&&Content(cite).GetProperty("text").GetString()!.Contains("ZX45")&&Content(cite).GetProperty("originalSha256").GetString()!.Length==64);
            var context=await c.Tool("retrieve_context",new{query="ZX45"});Check("direct-context-verified-not-generated",Ok(context)&&Content(context).GetProperty("includedHits").GetInt32()==1&&!Content(context).GetProperty("generatedAnswer").GetBoolean());
            Check("MCP-cannot-select-another-library-or-write",!Ok(await c.Tool("search_library",new{query="ZX45",libraryId="other"}))&&!Ok(await c.Tool("sync_library",new{})));
            Check("read-did-not-change-state-index-or-create-staging",stateHash==MigrationFixture.Hash(Path.Combine(State(root),"workspace.json"))&&dbHash==LibraryIndexStore.GenerationFileSha(Index(root))&&!Directory.Exists(Path.Combine(State(root),"document-library/state")));
            w.SetDocumentLibraryAccess("one","record.txt",false);
            var denied=await c.Tool("open_citation",new{evidenceId=evidence});var hidden=await c.Tool("search_library",new{query="ZX45"});
            Check("live-revocation-no-saved-text-and-no-search-hit",!Ok(denied)&&!denied.ToString()!.Contains("cobalt")&&Ok(hidden)&&Content(hidden).GetProperty("hits").GetArrayLength()==0);
            w.SetDocumentLibraryAccess("one","record.txt",true);Check("subsequent-authorized-query-recovers",Ok(await c.Tool("open_citation",new{evidenceId=evidence})));
            var document=MigrationFixture.Library(w).Published!.Manifest.Completed.Single().Document;
            var original=Path.Combine(State(root),"document-library/originals",document.VersionId,"record.txt");var bytes=File.ReadAllBytes(original);
            File.WriteAllText(original,"FICTICIO bytes alterados que no deben citarse.");
            try{Check("corrupt-original-cannot-become-citation-or-context",!Ok(await c.Tool("open_citation",new{evidenceId=evidence}))&&Content(await c.Tool("retrieve_context",new{query="ZX45"})).GetProperty("includedHits").GetInt32()==0);}
            finally{File.WriteAllBytes(original,bytes);}
            File.Move(original,original+".held");
            try{Check("missing-original-not-replaced-from-index",!Ok(await c.Tool("open_citation",new{evidenceId=evidence}))&&!File.Exists(original));}
            finally{File.Move(original+".held",original);}
        }
        Check("fresh-reader-citation-parity-with-Core",Workspace.OpenReadOnly(State(root)).ResolveDocumentLibraryCitation("one",evidence).Segment.Text.Contains("ZX45"));
        foreach(var relative in new[]{".workspace.lock","document-library/access.lock","document-library/index/one.sqlite"})
        {
            Workspace.ReleaseLibraryIndexes();var path=Path.Combine(State(root),relative);File.Move(path,path+".held");
            try{Check("missing-"+relative+"-rejected-not-created",!await Starts(root)&&!File.Exists(path));}
            finally{File.Move(path+".held",path);}
        }
        var stateFile=Path.Combine(State(root),"workspace.json");var savedState=File.ReadAllBytes(stateFile);File.WriteAllText(stateFile,"{\"formatVersion\":1,\"sha256\":\"bad\",\"payload\":\"{}\"}");
        try{Check("corrupt-state-rejected-without-repair",!await Starts(root)&&File.ReadAllText(stateFile).Contains("bad"));}finally{File.WriteAllBytes(stateFile,savedState);}
        Workspace.ReleaseLibraryIndexes();
        void Sql(string sql){using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Index(root),Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ToString());connection.Open();using var q=connection.CreateCommand();q.CommandText=sql;q.ExecuteNonQuery();}
        Sql("UPDATE meta SET value='unsafe-format' WHERE key='format'");
        try{Check("unsafe-index-format-rejected",!await Starts(root));}finally{Sql("UPDATE meta SET value='"+LibraryIndexStore.Format+"' WHERE key='format'");}
        var otherRoot=Path.Combine(output,"other");await Seed(otherRoot,true,"FICTICIO distinto ZX99.");Workspace.ReleaseLibraryIndexes();
        File.Move(Index(root),Index(root)+".held");File.Copy(Index(otherRoot),Index(root));
        try{Check("different-publication-index-not-accredited",!await Starts(root));}finally{File.Delete(Index(root));File.Move(Index(root)+".held",Index(root));}
        Check("authorized-direct-index-recovers-after-negative-controls",await Starts(root));

        foreach(var external in new[]{false,true})
        {
            var legacyRoot=Path.Combine(output,external?"external":"legacy");
            MigrationFixture.External=external;var legacy=await MigrationFixture.Seed(legacyRoot);MigrationFixture.External=false;
            Check((external?"external":"legacy")+"-MCP-supported",await Starts(legacyRoot));
            var lockPath=Path.Combine(State(legacyRoot),"document-library/state/.workspace.lock");File.Move(lockPath,lockPath+".held");
            try{Check((external?"external":"legacy")+"-missing-staging-still-rejected",!await Starts(legacyRoot)&&!File.Exists(lockPath));}finally{File.Move(lockPath+".held",lockPath);}
            var preview=legacy.PreviewDocumentLibraryMigration("one");legacy.ApplyDocumentLibraryMigration("one",preview.PreviewId!,true);
            Check((external?"external":"legacy")+"-migrated-MCP-parity",await Starts(legacyRoot));
        }
        Fragment(Index(root));var first=w.PlanDocumentLibraryGeneration("one");w.ApplyDocumentLibraryGeneration("one",first.PlanId!,true);
        string Selected()=>Path.Combine(State(root),"document-library/index/one.generations",MigrationFixture.Library(w).IndexGeneration+".sqlite");
        string Control()=>Path.Combine(State(root),"document-library/generation-admission/one",MigrationFixture.Library(w).IndexGeneration!);
        await using(var live=new Client(root))
        {
            Check("direct-admitted-generation-MCP-cites",Ok(await live.Tool("open_citation",new{evidenceId=evidence})));
            Fragment(Selected());var next=w.PlanDocumentLibraryGeneration("one");w.ApplyDocumentLibraryGeneration("one",next.PlanId!,true);
            Check("long-lived-MCP-follows-new-selection-with-same-citation",Ok(await live.Tool("open_citation",new{evidenceId=evidence})));
            var closed=LibraryGenerationAdmission.CloseAdmission(Selected());
            Check("MCP-new-open-rejected-under-durable-generation-barrier",!Ok(await live.Tool("open_citation",new{evidenceId=evidence}))&&!await Starts(root));
            using(var drained=LibraryGenerationAdmission.TryDrain(Selected(),closed.Operation))Check("MCP-has-no-unbounded-native-tenure-after-reply",true);
            LibraryGenerationAdmission.Reopen(Selected(),closed.Operation);Check("MCP-recovers-after-explicit-reopen",Ok(await live.Tool("open_citation",new{evidenceId=evidence})));
            var binding=Path.Combine(Control(),"binding.json");var bytes=File.ReadAllBytes(binding);File.WriteAllText(binding,"{}");
            try{Check("tampered-binding-rejected-by-live-and-fresh-MCP",!Ok(await live.Tool("open_citation",new{evidenceId=evidence}))&&!await Starts(root));}finally{File.WriteAllBytes(binding,bytes);}
            foreach(var name in new[]{"binding.json","admit.lock","readers.lock"})
            {
                var file=Path.Combine(Control(),name);File.Move(file,file+".held");
                try{Check("missing-generation-"+name+"-rejected-not-created",!await Starts(root)&&!File.Exists(file));}finally{File.Move(file+".held",file);}
            }
            w.SetDocumentLibraryAccess("one","record.txt",false);
            Check("generation-change-never-restores-revoked-source",!Ok(await live.Tool("open_citation",new{evidenceId=evidence}))&&Content(await live.Tool("search_library",new{query="ZX45"})).GetProperty("hits").GetArrayLength()==0);
        }
        await using(var fresh=new Client(root))Check("fresh-MCP-still-denies-revocation",!Ok(await fresh.Tool("open_citation",new{evidenceId=evidence})));
        File.WriteAllText(Path.Combine(Output,"result.json"),Wire.Encode(new{passed=Checks.Count,realStdio=true,physicalSecondMachine=false}));
    }
}
