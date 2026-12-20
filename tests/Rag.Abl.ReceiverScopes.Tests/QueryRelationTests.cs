using System.Text.Json.Nodes;
using Rag.Core;
using Rag.Web;
static class QueryRelationTests
{
    internal static async Task Prepare(string root)
    {
        SourceMeaningTests.Prepare(root); // Source candidates frozen first, no questions/oracle supplied.
        var cases=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"cases.json")))!.AsArray();
        foreach(var row in cases){var name=row!["name"]!.GetValue<string>();var folder=Path.Combine(root,name);var analysis=row["state"]!.GetValue<string>();var snap=new Workspace(analysis).GetSnapshot(row["snapshot"]!.GetValue<string>());
            var state=Path.Combine(folder,"web-state");var catalog=new ManagedCodeSources(state,Path.Combine(folder,"repository"),null,null,"own",analysis);
            if(name!="positive")catalog.Change(new("own","source","Synthetic source labels",true,snap.Profile,0,Guid.NewGuid()),default);
            var docs=Path.Combine(folder,"documents");Directory.CreateDirectory(docs);File.WriteAllText(Path.Combine(docs,"guide.md"),"# Engranaje\nEl engranaje transmite movimiento entre ruedas.\n\n# Manual\nEl manual muestra el importe de la compra en una sección informativa.\n");
            var w=new Workspace(state);using var vectors=new Vectors();await w.SyncDocumentLibraryAsync("qa",docs,vectors);
            var administration=w.GetDocumentLibraryAdministration("qa")!;foreach(var doc in administration.Documents.Where(d=>!d.Allowed))w.SetPublishedDocumentLibraryAccess("qa",administration.Library.PublishedId!,doc.Document.ResourceId,false,true);
            File.WriteAllText(Path.Combine(folder,"provider.json"),Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1","own-unused","fixture",2,VerifyModel:false)));
            File.WriteAllText(Path.Combine(folder,"launch.json"),Wire.Encode(new{state,scope=Path.Combine(folder,"repository"),analysis,snapshotId=snap.Id,generation=row["generation"]!.GetValue<long>(),profileId=row["profile"]!.GetValue<string>(),dossierId=row["dossier"]!.GetValue<string>(),sourceMeaning=true,queryRelations=true,queryCase=name}));
        }
        File.WriteAllText(Path.Combine(root,"query-protocol.json"),Wire.Encode(new{heldOut=false,candidatesFrozenBeforeQuestions=true,positive="¿De dónde se obtiene el importe de la compra?",secondary="¿Cómo se calcula el impuesto sobre el importe de la compra?",none="¿De dónde se obtiene el riesgo del contrato?",document="¿Qué es el engranaje?",documentMention="¿Qué dice el manual sobre el importe de la compra?",model=false}));
    }
    internal static async Task Check(string root)
    {
        var checks=new List<object>();var outputs=new List<object>();void Check(string n,bool p){checks.Add(new{name=n,pass=p});File.WriteAllText(Path.Combine(root,"query-checks.json"),Wire.Encode(checks));if(!p)throw new Exception(n);}
        var cases=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"cases.json")))!.AsArray();
        var q=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"query-protocol.json")))!;var positive=q["positive"]!.GetValue<string>();
        foreach(var name in new[]{"positive","conflict","none","missing-schema"}){
            var row=cases.Single(c=>c!["name"]!.GetValue<string>()==name)!;var folder=Path.Combine(root,name);var state=Path.Combine(folder,"web-state");var analysis=row["state"]!.GetValue<string>();var catalog=new ManagedCodeSources(state,Path.Combine(folder,"repository"),null,null,"own",analysis);var allowed=true;
            var bridge=new CodeRelationQueries(catalog,_=>allowed);var work=new LocalWorkbench(state,null,Path.Combine(folder,"provider.json"),null,"qa",false,null,null,null);work.UseCodeRelations(bridge);
            var before=Wire.Hash(File.ReadAllText(Path.Combine(analysis,"workspace.json")));var answer=await work.ProductSearchAsync(positive,default);outputs.Add(new{name,question=positive,answer});
            if(name=="positive"){
                Check("standard-search-paragraph-with-source-label",answer.Status=="ProposedRelation"&&answer.Answer!.Contains("importe de la compra")&&answer.Answer.Contains("lineRow.StoredAmount")&&!answer.Answer.Contains('\n')&&answer.Citations.Count==5&&answer.Citations.All(c=>c.Code is not null));
                var store=new QuerySessionStore(Path.Combine(folder,"sessions")){EvidenceVisibility=work.QueryCitationVisibility};var session=store.Create("own-reader","Own relation");var request="own-relation-turn-0001";store.BeginTurn(session.Id,"own-reader",false,new(request,positive,null));var turn=store.FinishTurn(session.Id,request,"Completed",answer,null);
                Check("history-code-pins-not-document-permission",turn.Answer==answer.Answer&&!turn.Withheld&&turn.Citations.All(c=>bridge.Verify(c.Code!,c,default)));
                Check("full-source-citation-opens",work.QueryCodeCitation(turn.Citations[0],default).Text!.Contains(turn.Citations[0].Text));
                var secondary=await work.ProductSearchAsync(q["secondary"]!.GetValue<string>(),default);outputs.Add(new{name="secondary",answer=secondary});Check("secondary-rule-no-affirmative-or-citations",secondary.Mode=="code-relation"&&secondary.Answer is null&&secondary.Citations.Count==0);
                var document=await work.ProductSearchAsync(q["document"]!.GetValue<string>(),default);Check("document-retrieval-preserved",document.Mode!="code-relation"&&document.Citations.Any(c=>c.Text.Contains("transmite movimiento")));
                var mention=await work.ProductSearchAsync(q["documentMention"]!.GetValue<string>(),default);Check("document-mention-not-hijacked-by-code-label",mention.Mode!="code-relation"&&mention.Citations.Any(c=>c.Text.Contains("sección informativa")));
                allowed=false;var denied=store.Get(session.Id,"own-reader",false)!.Turns.Single();Check("same-session-revocation-withholds-answer-and-all-code-metadata",denied.Withheld&&denied.Answer is null&&denied.Citations.All(c=>c.Code is null&&c.Text==""));
                Check("document-only-authority-cannot-read-code",bridge.Search(positive,default) is null&&!bridge.Verify(turn.Citations[0].Code!,turn.Citations[0],default));allowed=true;
                var reopened=new QuerySessionStore(Path.Combine(folder,"sessions")){EvidenceVisibility=work.QueryCitationVisibility};Check("restart-revalidates-pinned-answer",!reopened.Get(session.Id,"own-reader",false)!.Turns.Single().Withheld);
                var original=File.ReadAllText(Path.Combine(folder,"repository","source","entry.p"));File.AppendAllText(Path.Combine(folder,"repository","source","entry.p"),"\n/* changed */");
                Check("changed-source-withholds-saved-answer",reopened.Get(session.Id,"own-reader",false)!.Turns.Single().Withheld);File.WriteAllText(Path.Combine(folder,"repository","source","entry.p"),original,System.Text.Encoding.Latin1);
                Check("forged-answer-pin-closed",!bridge.Verify(turn.Citations[0].Code! with{AnswerSha256=new string('0',64)},turn.Citations[0],default));
            }else if(name=="conflict")Check("incompatible-proposals-no-answer",answer.Mode=="code-relation"&&answer.Answer is null&&answer.Citations.Count==0&&answer.Message.Contains("incompatibles"));
            else Check(name+"-no-code-evidence-not-zero",answer.Answer is null&&answer.Citations.All(c=>c.Code is null));
            Check(name+"-readonly-analysis",before==Wire.Hash(File.ReadAllText(Path.Combine(analysis,"workspace.json"))));
        }
        File.WriteAllText(Path.Combine(root,"query-outputs.json"),Wire.Encode(outputs));File.WriteAllText(Path.Combine(root,"query-result.json"),Wire.Encode(new{passed=checks.Count,modelCalls=0,newAvmRuns=0,acceptedF2=false}));
    }
    sealed class Vectors:IDocumentEmbeddings
    {public DocumentVectorSpace Space=>new("own-unused","fixture",2);public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken ct)=>Task.FromResult(texts.Select(_=>new double[]{1,0}).ToList());public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> t,CancellationToken ct)=>EmbedDocumentsAsync(t,ct);public void Dispose(){} }
    internal static void Guards(string root)
    {
        var folder=Path.Combine(root,"tax-es");var row=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"cases.json")))!.AsArray().Single(c=>c!["name"]!.GetValue<string>()=="tax-es")!;
        var state=Path.Combine(folder,"web-state");var catalog=new ManagedCodeSources(state,Path.Combine(folder,"repository"),null,null,"own",row["state"]!.GetValue<string>());
        var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"query-guards.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        const string question="¿Cómo se calcula el importe del impuesto?";var calls=0;
        var interrupted=new CodeRelationQueries(catalog,_=>++calls<3);var closed=interrupted.Search(question,default)!;
        Check("revocation-after-selection-before-delivery",closed.Answer is null&&closed.Citations.Count==0&&closed.Mode=="code-relation");
        var bridge=new CodeRelationQueries(catalog,_=>true);var result=bridge.Search(question,default)!;Check("literal-tax-label-remains-supported",result.Status=="ProposedRelation");
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();bool cancelled=false;try{bridge.Search(question,cancellation.Token);}catch(OperationCanceledException){cancelled=true;}Check("cancellation-propagates",cancelled);
        var work=new LocalWorkbench(state,null,Path.Combine(folder,"provider.json"),null,"qa",false,null,null,null);work.UseCodeRelations(bridge);
        var store=new QuerySessionStore(Path.Combine(folder,"sessions")){EvidenceVisibility=work.QueryCitationVisibility};var s=store.Create("reader","Pinned tax relation");store.BeginTurn(s.Id,"reader",false,new("profile-guard-00001",question,null));var turn=store.FinishTurn(s.Id,"profile-guard-00001","Completed",result,null);
        var pin=turn.Citations[0].Code!;Check("wrong-profile-pin-refused",!bridge.Verify(pin with{ProfileId=new string('0',64)},turn.Citations[0],default));
        Check("wrong-package-pin-refused",!bridge.Verify(pin with{PackageId=new string('0',64)},turn.Citations[0],default));
        var profile=new Workspace(row["state"]!.GetValue<string>()).GetSnapshot(row["snapshot"]!.GetValue<string>()).Profile;
        catalog.Change(new("own","source","Own changed-profile fixture",true,profile with{EncodingName="utf-8"},1,Guid.NewGuid()),default);
        Check("effective-profile-change-withholds-history",store.Get(s.Id,"reader",false)!.Turns.Single().Withheld);
        var stale=bridge.Search(question,default)!;Check("stale-known-concept-never-affirmative-fallback",stale.Mode=="code-relation"&&stale.Answer is null&&stale.Citations.Count==0);
    }
}
