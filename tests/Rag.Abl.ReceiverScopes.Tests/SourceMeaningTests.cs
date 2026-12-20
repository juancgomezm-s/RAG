using System.Text;
using System.Text.Json.Nodes;
using Rag.Core;
using Rag.Web;
static class SourceMeaningTests
{
    const string Label="importe de la compra";
    static string Unit(string label=Label,string operand="StoredAmount",string target="x9")=>
        "DEFINE TEMP-TABLE headRow NO-UNDO FIELD Id AS INTEGER FIELD "+target+" AS DECIMAL"+(label==""?"":" LABEL \""+label+"\"")+".\nDEFINE TEMP-TABLE lineRow NO-UNDO FIELD ParentId AS INTEGER FIELD "+operand+" AS DECIMAL.\nDEFINE DATASET dsOwn FOR headRow, lineRow.\nRUN calculate(INPUT DATASET dsOwn).\nPROCEDURE calculate:\nDEFINE INPUT PARAMETER DATASET FOR dsOwn.\nDEFINE VARIABLE total AS DECIMAL NO-UNDO.\nFOR EACH lineRow WHERE lineRow.ParentId = headRow.Id:\ntotal = total + lineRow."+operand+".\nEND.\nheadRow."+target+" = total.\nEND PROCEDURE.\n";
    internal static void Prepare(string root)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var records=new List<object>();
        foreach(var name in new[]{"positive","none","renamed","conflict","duplicate","missing-schema","tax-es","tax-en"}){
            var folder=Path.Combine(root,name);var repository=Path.Combine(folder,"repository");var source=Path.Combine(repository,"source");Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source,"entry.p"),name=="none"?Unit(""):name=="renamed"?Unit("saldo de la reserva","StoredDeposit","z7"):name=="conflict"?"RUN \"left.p\".\nRUN \"right.p\".\n":Unit(),Encoding.Latin1);
            if(name=="duplicate")File.WriteAllText(Path.Combine(source,"entry.p"),Unit().Replace("LABEL \""+Label+"\".","LABEL \""+Label+"\" FIELD otherValue AS DECIMAL LABEL \""+Label+"\"."),Encoding.Latin1);
            if(name=="missing-schema")File.WriteAllText(Path.Combine(source,"entry.p"),Unit().Replace("DEFINE DATASET dsOwn FOR headRow, lineRow.\n",""),Encoding.Latin1);
            if(name=="tax-es")File.WriteAllText(Path.Combine(source,"entry.p"),Unit("importe del impuesto","StoredTax","t3"),Encoding.Latin1);
            if(name=="tax-en")File.WriteAllText(Path.Combine(source,"entry.p"),Unit("Tax Total","StoredTax","t3"),Encoding.Latin1);
            if(name=="conflict"){File.WriteAllText(Path.Combine(source,"left.p"),Unit(),Encoding.Latin1);File.WriteAllText(Path.Combine(source,"right.p"),Unit(Label,"StoredRefund"),Encoding.Latin1);}
            var schema="ADD DATABASE \"own\"\nADD TABLE \"Unused\"\nADD FIELD \"Id\" OF \"Unused\" AS integer\n EXTENT 0\n.\n";File.WriteAllText(Path.Combine(source,"schema.df"),schema,Encoding.Latin1);
            var state=Path.Combine(folder,"analysis");var w=new Workspace(state);var s=w.Scan(source,"own",new AnalysisProfile{Name="Own source labels",LanguageVersion="11.7",EncodingName="iso-8859-1",SchemaVersion=Wire.Hash(schema),ProPath=["."],Defines=new()},[".p",".df"]).Snapshot;
            var d=w.AnalyzeRuleIngestion(s.Id,new DiscoveryRecipe{Key="source-labels",RootPath="entry.p",SchemaPaths=["schema.df"],Direction="outgoing",MaxTasksPerStage=1000});
            var before=w.SourceMeaning(d.Id);File.WriteAllText(Path.Combine(folder,"before.json"),Wire.Encode(before));
            var plan=w.PrepareSourceMeaning(d.Id);if(plan is not null)w.RunHypothesis(plan.Id);
            var view=w.SourceMeaning(d.Id);File.WriteAllText(Path.Combine(folder,"frozen.json"),Wire.Encode(new{view,sha256=Wire.Hash(Wire.Encode(view)),questionSupplied=false,heldOut=false}));
            records.Add(new{name,state,dossier=d.Id,package=view.Packages.FirstOrDefault()?.Id,snapshot=s.Id,profile=d.ProfileId,generation=d.Generation});
            if(name=="positive"){
                var catalog=Path.Combine(folder,"web-state");new ManagedCodeSources(catalog,repository,null,null,"own",state).Change(new("own","source","Own source meaning fixture",true,s.Profile,0,Guid.NewGuid()),default);
                File.WriteAllText(Path.Combine(root,"launch.json"),Wire.Encode(new{state=catalog,scope=repository,analysis=state,snapshotId=s.Id,generation=d.Generation,profileId=d.ProfileId,dossierId=d.Id,sourceMeaning=true}));
            }
        }
        File.WriteAllText(Path.Combine(root,"cases.json"),Wire.Encode(records));
    }
    internal static void Check(string root)
    {
        var q=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"questions.json")))!;var rows=JsonNode.Parse(File.ReadAllText(Path.Combine(root,"cases.json")))!.AsArray();var checks=new List<object>();
        void Check(string n,bool p){checks.Add(new{name=n,pass=p});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!p)throw new Exception(n);}
        bool Rejected(Action a){try{a();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or OperationCanceledException){return true;}}
        foreach(var row in rows){var name=row!["name"]!.GetValue<string>();var w=new Workspace(row["state"]!.GetValue<string>());var d=row["dossier"]!.GetValue<string>();var package=row["package"]?.GetValue<string>();var question=q[name]!.GetValue<string>();
            var frozen=JsonNode.Parse(File.ReadAllText(Path.Combine(root,name,"frozen.json")))!;var old=Wire.Decode<SourceMeaningView>(frozen["view"]!.ToJsonString());
            Check(name+"-frozen-candidates-unchanged-before-question",Wire.Hash(Wire.Encode(w.SourceMeaning(d)))==frozen["sha256"]!.GetValue<string>());
            var stateFile=Path.Combine(row["state"]!.GetValue<string>(),"workspace.json");var before=File.ReadAllBytes(stateFile);var value=w.SourceMeaning(d,package,question);var answer=value.Answer!;
            File.WriteAllText(Path.Combine(root,name,"answer.json"),Wire.Encode(new{question,value,modelCalls=0,heldOut=false}));
            Check(name+"-readonly-query",before.SequenceEqual(File.ReadAllBytes(stateFile)));
            if(name is "none" or "missing-schema"){Check(name+"-abstains-for-missing-evidence-not-identifier",answer.State=="Unknown"&&answer.Reason=="NoSourceMeaningEvidence"&&answer.Citations.Count==0);if(name=="none"){var snap=w.GetSnapshot(value.SnapshotId);File.AppendAllText(Path.Combine(snap.Root,"entry.p"),"\n/* own changed source */\n");Check("changed-source-not-returned-from-cached-meaning",Rejected(()=>w.SourceMeaning(d,package,question)));}continue;}
            Check(name+"-labels-remain-proposed-not-approved",value.Packages.All(p=>p.Model.Candidates.All(c=>c.Support=="Inferido"&&c.Fields.Single(f=>f.Kind=="Validity").State=="Unknown")));
            if(name=="conflict"){Check("conflicting-source-labels-do-not-select-authority",answer.State=="Conflict"&&answer.Candidates.Count==2&&answer.Citations.Any(c=>c.Text!.Contains("StoredRefund"))&&answer.Citations.Any(c=>c.Text!.Contains("StoredAmount")));continue;}
            if(name=="duplicate"){Check("unclassified-field-with-same-label-blocks-single-relation",answer.State=="Conflict"&&answer.Candidates.Count==1&&value.Reasons.Contains("AmbiguousSourceLabels"));continue;}
            var expectedLabel=name switch{"positive"=>Label,"tax-es"=>"importe del impuesto","tax-en"=>"Tax Total",_=>"saldo de la reserva"};
            Check(name+"-business-object-has-source-backed-relation",answer.State=="Partial"&&answer.Reason=="ProposedSourceLabelRelation"&&answer.Citations.Any(c=>c.Text!.Contains("LABEL"))&&answer.Candidates.Single().Aliases.Single()==expectedLabel);
            Check(name+"-original-clause-citations-open",answer.Citations.All(c=>w.ReadAblEvidence("own",w.GetSnapshot(value.SnapshotId).Root,value.SnapshotId,c.EvidenceId).Text==c.Text));
            Check(name+"-opaque-technical-name-did-not-supply-semantic-alias",ObservedHypothesisProjection.Name(name=="positive"?"headRow.x9":name.StartsWith("tax-",StringComparison.Ordinal)?"headRow.t3":"headRow.z7") is null);
            Check(name+"-absent-meaning-clears-citations",w.SourceMeaning(d,package,"¿Cómo se calcula el riesgo del contrato?").Answer is {State:"Unknown",Citations.Count:0});
            Check(name+"-unsupported-question-does-not-invent-answer",w.SourceMeaning(d,package,"¿Es legal esta compra?").Answer is {State:"Unknown",Citations.Count:0});
            Check(name+"-foreign-package-rejected",Rejected(()=>w.SourceMeaning(d,new string('0',64),question)));
            Check(name+"-restart-keeps-answer",Wire.Encode(new Workspace(row["state"]!.GetValue<string>()).SourceMeaning(d,package,question))==Wire.Encode(value));
            using var ct=new CancellationTokenSource();ct.Cancel();Check(name+"-cancelled-read-does-not-return-meaning",Rejected(()=>w.SourceMeaning(d,package,question,ct.Token)));
            if(name=="renamed"){
                var actual=w.HypothesisPackages().Single(x=>x.Result.Id==package).Result;var original=actual.Model.Candidates.Single();
                var evil=new HypothesisProposal("unbacked",original.Concept,["beneficio inventado"],"Own unbacked manual proposal",original.Fields.Select(f=>new HypothesisAspect(f.Key,f.Kind,f.Kind=="Effect"?"Se inventa un beneficio sin cláusula":f.Proposal,f.SourceEvidenceIds)).ToList(),[]);
                var ep=w.PrepareHypothesis(actual.ExploreResultId,new([evil]));var er=w.RunHypothesis(ep.Id);var foreign=w.HypothesisPackages().Single(x=>x.Result.PlanId==ep.Id).Result;
                Check("manual-alias-or-effect-not-authority-without-canonical-source-binding",er.ResultId is not null&&Rejected(()=>w.SourceMeaning(d,foreign.Id,"¿Cómo se obtiene el beneficio inventado?")));
                var snap=w.GetSnapshot(value.SnapshotId);w.Scan(snap.Root,"own",snap.Profile with{Name="Changed source profile"},[".p",".df"]);
                Check("stale-profile-does-not-reuse-source-meaning",Rejected(()=>w.SourceMeaning(d,package,question)));
            }
        }
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,modelCalls=0,newAvmRuns=0,heldOut=false,acceptedF2=false}));
    }
}
