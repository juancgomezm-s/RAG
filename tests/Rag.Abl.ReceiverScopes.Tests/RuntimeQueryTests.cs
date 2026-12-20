using System.Text.Json.Nodes;
using Rag.Core;
using Rag.Web;
static class RuntimeQueryTests
{
    internal static async Task Prepare(string root,string native)
    {
        var replay=Path.Combine(root,"replay");var launch=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"launch.json")))!;
        var state=launch["analysis"]!.GetValue<string>();var w=new Workspace(state);var snapshot=w.GetSnapshot(launch["snapshotId"]!.GetValue<string>());
        var ids=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"conditioned-hypothesis.json")))!;var package=ids["packageId"]!.GetValue<string>();var admission=ids["admissionId"]!.GetValue<string>();
        var frozen=w.ObservedHypotheses(admission).Single(p=>p.Id==package);File.WriteAllText(Path.Combine(root,"frozen-before-query.json"),Wire.Encode(new{frozen,sha256=Wire.Hash(Wire.Encode(frozen)),oracleSupplied=false,heldOut=false}));
        var packet=Path.Combine(native,"runtime-callback-linked.json");var packetHash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(packet)));
        foreach(var name in new[]{"red","normal","absent","ambiguous","guards"}){
            var folder=Path.Combine(root,name);Directory.CreateDirectory(folder);var webState=Path.Combine(folder,"web-state");var scope=launch["scope"]!.GetValue<string>();
            new ManagedCodeSources(webState,scope,null,null,"own",state).Change(new("own","assembled","Public source laboratory",true,snapshot.Profile,0,Guid.NewGuid()),default);
            var docs=Path.Combine(folder,"documents");Directory.CreateDirectory(docs);File.WriteAllText(Path.Combine(docs,"control.md"),"El cobre conduce electricidad. Texto propio de control sin reglas de pedidos.\n");
            using var vectors=new Vectors();var workspace=new Workspace(webState);await workspace.SyncDocumentLibraryAsync("qa",docs,vectors);var admin=workspace.GetDocumentLibraryAdministration("qa")!;
            foreach(var d in admin.Documents.Where(d=>!d.Allowed))workspace.SetPublishedDocumentLibraryAccess("qa",admin.Library.PublishedId!,d.Document.ResourceId,false,true);
            var runs=name=="ambiguous"?new[]{"normal","absent"}:new[]{name=="absent"?"absent":"normal"};
            File.WriteAllText(Path.Combine(folder,"query-runtime.json"),Wire.Encode(new{version="query-runtime-relations/1",entries=new[]{new{id=Wire.Id("query-runtime/1",package,string.Join(',',runs)),sourceId="own",configuration=1,snapshotId=snapshot.Id,generation=launch["generation"]!.GetValue<long>(),profileId=snapshot.Profile.Fingerprint,dossierId=launch["dossierId"]!.GetValue<string>(),admissionId=admission,packageId=package,packetSha256=packetHash,runIds=runs}}}));
            File.WriteAllText(Path.Combine(folder,"runtime-packet.json"),Wire.Encode(new{file=packet,sha256=packetHash}));
            File.WriteAllText(Path.Combine(folder,"launch.json"),Wire.Encode(new{state=webState,scope,analysis=state,snapshotId=snapshot.Id,generation=launch["generation"]!.GetValue<long>(),profileId=snapshot.Profile.Fingerprint,dossierId=launch["dossierId"]!.GetValue<string>(),sourceMeaning=true,runtimeQuery=true,runtimeQueryCase=name}));
        }
        File.WriteAllText(Path.Combine(root,"query-protocol.json"),Wire.Encode(new{question="¿Cómo se calcula Order Total?",tax="How is tax calculated on the Order Total?",unbackedMeaning="¿Cómo se calcula el importe de la compra?",rawOrder="¿Cómo se calcula Order Total para el pedido 1?",heldOut=false,oracleInput=false}));
    }
    sealed class Vectors:IDocumentEmbeddings
    {public DocumentVectorSpace Space=>new("own-unused","fixture",2);public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> t,CancellationToken ct)=>Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> t,CancellationToken ct)=>EmbedDocumentsAsync(t,ct);public void Dispose(){} }
    internal static async Task Check(string root,string native)
    {
        var checks=new List<object>();var output=new List<object>();void Need(string n,bool p){checks.Add(new{name=n,pass=p});File.WriteAllText(Path.Combine(root,"query-checks.json"),Wire.Encode(checks));if(!p)throw new Exception(n);}
        var protocol=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"query-protocol.json")))!;var question=protocol["question"]!.GetValue<string>();var packet=Path.Combine(native,"runtime-callback-linked.json");
        var launch=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"replay","launch.json")))!;var state=launch["analysis"]!.GetValue<string>();var before=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
        foreach(var name in new[]{"normal","absent","ambiguous"}){
            var folder=Path.Combine(root,name);var web=Path.Combine(folder,"web-state");var file=Path.Combine(folder,"query-runtime.json");var catalog=new ManagedCodeSources(web,launch["scope"]!.GetValue<string>(),null,null,"own",state);var allowed=true;
            var runtime=QueryRuntimeRelations.Load(file,packet)!;var bridge=new CodeRelationQueries(catalog,_=>allowed,runtime);
            var provider=Path.Combine(folder,"provider.json");File.WriteAllText(provider,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1","own-unused","fixture",2,VerifyModel:false)));
            var work=new LocalWorkbench(web,null,provider,null,"qa",false,null,null,null);work.UseCodeRelations(bridge);
            var watch=System.Diagnostics.Stopwatch.StartNew();var result=await work.ProductSearchAsync(question,default);watch.Stop();output.Add(new{name,question,result,elapsedMs=watch.Elapsed.TotalMilliseconds});
            Need(name+"-runtime-context-server-pinned",result.Mode=="code-runtime"&&result.CodeContext?.Runtime is not null&&bridge.Verify(result.CodeContext,null,default));
            Need(name+"-no-raw-oracle-value-or-row-payload",!Wire.Encode(result).Contains("4402.02")&&!Wire.Encode(result).Contains("4891.12")&&!Wire.Encode(result).Contains("Qty * Price"));
            if(name=="normal")Need("normal-source-map-accumulation-and-effect-observed",result.Status=="ObservedRelation"&&result.Answer!.Contains("ttOline.ExtendedPrice")&&result.Answer.Contains("OrderLine.ExtendedPrice")&&result.Answer.Contains("tabla temporal")&&result.Citations.Count==4&&result.Citations.All(c=>c.Code?.Runtime is not null));
            if(name=="absent")Need("absent-no-callback-is-not-zero-and-no-positive-cites",result.Answer is null&&result.Citations.Count==0&&result.Message.Contains("ni siquiera cero"));
            if(name=="ambiguous")Need("ambiguous-only-proposed-source-never-first-capture",result.Status=="ProposedRelation"&&result.Answer!.Contains("varias ejecuciones")&&!result.Answer.Contains("términos")&&!result.Answer.Contains("En la única captura"));
            var history=new QuerySessionStore(Path.Combine(folder,"runtime-sessions-batch")){EvidenceVisibility=work.QueryCitationVisibility,CodeContextVisibility=work.QueryCodeContextVisible,RuntimeTurnVisibility=work.QueryRuntimeTurnVisible};var session=history.Create("runtime-reader","Own capture context");var req="runtime-contract-0001";history.BeginTurn(session.Id,"runtime-reader",false,new(req,question,null));var turn=history.FinishTurn(session.Id,req,"Completed",result,null);
            Need(name+"-session-retains-exact-context",!turn.Withheld&&turn.Answer==result.Answer&&turn.CodeContext==result.CodeContext);
            var reopened=new QuerySessionStore(Path.Combine(folder,"runtime-sessions-batch")){EvidenceVisibility=work.QueryCitationVisibility,CodeContextVisibility=work.QueryCodeContextVisible,RuntimeTurnVisibility=work.QueryRuntimeTurnVisible};Need(name+"-restart-revalidates-session",!reopened.Get(session.Id,"runtime-reader",false)!.Turns.Single().Withheld);
            allowed=false;var redacted=reopened.Get(session.Id,"runtime-reader",false)!.Turns.Single();Need(name+"-revoked-context-including-citeless-absence-hidden",redacted.Withheld&&redacted.CodeContext is null&&redacted.Answer is null&&redacted.Message==QuerySessionStore.WithheldNotice&&redacted.Citations.All(c=>c.Code is null));allowed=true;
            var original=File.ReadAllBytes(file);try{File.AppendAllText(file," ");Need(name+"-host-file-change-withholds-history",reopened.Get(session.Id,"runtime-reader",false)!.Turns.Single().Withheld);var stale=await work.ProductSearchAsync(question,default);Need(name+"-changed-host-file-not-an-affirmative-fallback",stale.Answer is null&&stale.Citations.Count==0&&stale.Mode=="code-runtime");}finally{File.WriteAllBytes(file,original);}
            Need(name+"-forged-projection-pin-rejected",!bridge.Verify(result.CodeContext! with{Runtime=result.CodeContext!.Runtime! with{ProjectionSha256=new string('0',64)}},null,default));
            var tax=await work.ProductSearchAsync(protocol["tax"]!.GetValue<string>(),default);Need(name+"-secondary-tax-rule-still-unknown",tax.Answer is null&&tax.Citations.Count==0&&tax.Mode=="code-runtime");
            var order=await work.ProductSearchAsync(protocol["rawOrder"]!.GetValue<string>(),default);Need(name+"-question-does-not-select-an-order-number",order.Answer is null&&order.Citations.Count==0);
            Need(name+"-unbacked-commercial-alias-not-invented",bridge.Search(protocol["unbackedMeaning"]!.GetValue<string>(),default) is null);
            var noOptIn=new CodeRelationQueries(catalog,_=>true);Need(name+"-runtime-not-implicitly-enabled-by-advanced-packet",noOptIn.Search(question,default)?.Status!="ObservedRelation");
            if(result.Citations.Count>0)Need(name+"-full-original-code-citation",work.QueryCodeCitation(new(result.Citations[0].ResultId,result.Citations[0].Id,result.Citations[0].UnitPath,null,result.Citations[0].Text){Code=result.Citations[0].Code,SourceSha256=result.Citations[0].SourceSha256,ContentVersionId=result.Citations[0].SnapshotId},default).Text==result.Citations[0].Text);
        }
        Need("native-replay-state-not-mutated-by-queries",before.SequenceEqual(File.ReadAllBytes(Path.Combine(state,"workspace.json")))) ;
        File.WriteAllText(Path.Combine(root,"query-outputs.json"),Wire.Encode(output));File.WriteAllText(Path.Combine(root,"query-result.json"),Wire.Encode(new{passed=checks.Count,newAvmRuns=0,modelCalls=0,acceptedF2=false,heldOut=false}));
    }
    internal static void Guards(string root,string native)
    {
        var folder=Path.Combine(root,"guards");Directory.CreateDirectory(folder);var launch=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"replay","launch.json")))!;
        var state=launch["analysis"]!.GetValue<string>();var snapshot=new Workspace(state).GetSnapshot(launch["snapshotId"]!.GetValue<string>());var catalog=new ManagedCodeSources(Path.Combine(folder,"web-state"),launch["scope"]!.GetValue<string>(),null,null,"own",state);
        catalog.Change(new("own","assembled","Own negative guard context",true,snapshot.Profile,0,Guid.NewGuid()),default);
        var file=Path.Combine(folder,"query-runtime.json");var bytes=File.ReadAllBytes(Path.Combine(root,"normal","query-runtime.json"));File.WriteAllBytes(file,bytes);var packet=Path.Combine(native,"runtime-callback-linked.json");
        var checks=new List<object>();void Need(string n,bool p){checks.Add(new{name=n,pass=p});File.WriteAllText(Path.Combine(root,"guard-checks.json"),Wire.Encode(checks));if(!p)throw new Exception(n);}
        bool Reject(Action a){try{a();return false;}catch(Exception e)when(CodeRelationQueries.Unavailable(e)||e is System.Text.Json.JsonException){return true;}}
        Need("query-opt-in-requires-explicit-packet",Reject(()=>QueryRuntimeRelations.Load(file,null)));
        var runtime=QueryRuntimeRelations.Load(file,packet)!;var bridge=new CodeRelationQueries(catalog,_=>true,runtime);var q="¿Cómo se calcula Order Total?";var result=bridge.Search(q,default)!;
        var turn=new QueryTurn("runtime-guard-turn",q,null,DateTimeOffset.UtcNow,"Completed",DateTimeOffset.UtcNow,result.Status,result.Message,result.Answer,
            result.Citations.Select(c=>new QueryTurnCitation(c.ResultId,c.Id,c.UnitPath,null,c.Text){Code=c.Code,SourceSha256=c.SourceSha256,ContentVersionId=c.SnapshotId}).ToList(),null){CodeContext=result.CodeContext};
        Need("whole-runtime-turn-checks-citations",bridge.VerifyRuntimeTurn(turn));
        Need("changed-question-cannot-borrow-runtime-proof",!bridge.VerifyRuntimeTurn(turn with{Question="How is tax calculated on the Order Total?"}));
        Need("duplicate-citations-not-a-complete-support-set",!bridge.VerifyRuntimeTurn(turn with{Citations=Enumerable.Repeat(turn.Citations[0],turn.Citations.Count).ToList()}));
        Need("rewritten-affirmation-not-a-verified-turn",!bridge.VerifyRuntimeTurn(turn with{Answer="A new business assertion."}));
        using(var ct=new CancellationTokenSource()){ct.Cancel();bool cancelled=false;try{bridge.Search(q,ct.Token);}catch(OperationCanceledException){cancelled=true;}Need("cancellation-not-an-affirmative-fallback",cancelled);}
        var duplicate=JsonNode.Parse(System.Text.Encoding.UTF8.GetString(bytes))!;duplicate["entries"]![0]!["runIds"]=new JsonArray("normal","normal");var invalid=Path.Combine(folder,"duplicate.json");File.WriteAllText(invalid,duplicate.ToJsonString());Need("duplicate-runtime-selection-rejected",Reject(()=>QueryRuntimeRelations.Load(invalid,packet)));
        var missing=Path.Combine(folder,"packet-without-evidence.json");File.WriteAllBytes(missing,File.ReadAllBytes(packet));var unbacked=new CodeRelationQueries(catalog,_=>true,QueryRuntimeRelations.Load(file,missing));var noProof=unbacked.Search(q,default)!;Need("same-packet-without-local-receipt-or-traces-fails-closed",noProof.Answer is null&&noProof.Citations.Count==0&&noProof.Mode=="code-runtime");
        File.AppendAllText(missing," ");Need("packet-bytes-changed-at-startup-rejected",Reject(()=>QueryRuntimeRelations.Load(file,missing)));
        catalog.Change(new("own","assembled","Changed profile",true,snapshot.Profile with{EncodingName="utf-8"},1,Guid.NewGuid()),default);Need("effective-configuration-change-invalidates-runtime-turn",!bridge.VerifyRuntimeTurn(turn));
    }
    internal static void Compatibility(string root,string native)
    {
        var launch=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"replay","launch.json")))!;var ids=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"replay","conditioned-hypothesis.json")))!;
        var w=new Workspace(launch["analysis"]!.GetValue<string>());var before=Wire.Hash(Wire.Encode(w.ReadRuleIngestion(launch["dossierId"]!.GetValue<string>())));var packet=Path.Combine(native,"runtime-callback-linked.json");var p=ids["packageId"]!.GetValue<string>();const string q="How is the Order Total calculated?";
        var context=w.ReadObservedHypothesisContext(p,packet,q);var legacy=w.RetrieveObservedHypothesis(p,packet,q);
        var checks=new[]{
            new{name="legacy-answer-identical-to-typed-context",pass=Wire.Encode(context.Answer)==Wire.Encode(legacy)},
            new{name="typed-context-does-not-rewrite-static-dossier",pass=before==Wire.Hash(Wire.Encode(w.ReadRuleIngestion(launch["dossierId"]!.GetValue<string>())))}
        };
        File.WriteAllText(Path.Combine(root,"compat-checks.json"),Wire.Encode(checks));if(checks.Any(c=>!c.pass))throw new Exception("Runtime API compatibility");
    }
}
