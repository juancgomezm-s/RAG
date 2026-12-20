using System.Text;
using System.Text.Json.Nodes;
using Rag.Core;

static class ObservedHypothesisTests
{
    internal static void Run(string root,string native,string replay)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or OperationCanceledException){return true;}}
        var config=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"launch.json")))!;var state=config["analysis"]!.GetValue<string>();
        var w=new Workspace(state);var aId=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"conditioned-admission.json")))!["id"]!.GetValue<string>();
        var packet=Path.Combine(native,"runtime-callback-linked.json");var before=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
        Check("RED-no-hypothesis-before-explicit-proposal",w.ObservedHypotheses(aId).Count==0);
        var plan=w.PrepareObservedHypothesis(aId,packet);
        Check("proposal-with-no-question-label-or-reference-input",plan.SuggestedBy?.Version==ObservedHypothesisProjection.Version&&plan.Spec.Candidates is [{Concept:"OrderTotal"}]);
        var proposal=plan.Spec.Candidates.Single();
        Check("source-identifier-retained-and-only-lexical-alias-added",proposal.Aliases.SequenceEqual(new[]{"Order Total","ttOrder.OrderTotal"})&&proposal.Aspects.Single(x=>x.Kind=="Effect").Proposal!.Contains("ttOline.ExtendedPrice"));
        Check("exceptions-and-commercial-validity-not-invented",proposal.Aspects.Where(x=>x.Kind is "Validity" or "Exception").All(x=>x.Proposal is null&&x.EvidenceIds.Count==0));
        var report=w.RunHypothesis(plan.Id);Check("existing-hypothesis-materialization-completes",report.ResultId is not null&&report.Processed==1);
        var package=w.ObservedHypotheses(aId).Single();
        File.WriteAllText(Path.Combine(root,"frozen-candidates-before-question.json"),Wire.Encode(new{package,sha256=Wire.Hash(Wire.Encode(package)),heldOut=false}));
        Check("frozen-proposals-not-approved-rules",package.Model.Candidates.All(c=>c.Support=="Inferido"&&c.Fields.All(f=>f.State is "Proposed" or "Unknown")));
        // Formulated after the package is materialized; no source text-search is called.
        const string question="How is the Order Total calculated?";
        var answer=w.RetrieveObservedHypothesis(package.Id,packet,question);
        File.WriteAllText(Path.Combine(root,"business-question-after-freeze.json"),Wire.Encode(new{question,answer,modelCalls=0,sourceTextSearchCalls=0,semanticAcceptance=false}));
        Check("relation-query-resolves-alias-and-projects-stored-field-not-oracle",answer.State=="Partial"&&answer.Candidates.Count==1&&answer.Citations.Count==4&&!Wire.Encode(answer).Contains("4402.02"));
        Check("business-query-cites-selection-addition-destination",answer.Citations.Any(c=>c.Text!.Contains("WHERE ttOline.OrderNum = ttOrder.OrderNum"))&&answer.Citations.Any(c=>c.Text!.Contains("dTotal = dTotal + ttOline.ExtendedPrice"))&&answer.Citations.Any(c=>c.Text!.Contains("ttOrder.OrderTotal = dTotal")));
        Check("absent-concept-and-unsupported-meaning-abstain",w.RetrieveObservedHypothesis(package.Id,packet,"How is the Customer Discount calculated?").State=="Unknown"&&w.RetrieveObservedHypothesis(package.Id,packet,"Why is the Order Total legally taxable?").State=="Unknown");
        Check("ordinary-name-only-lookup-is-not-claimed-as-business-retrieval",w.RetrieveObservedHypothesis(package.Id,packet,"Order Total").State=="Unknown");
        Check("restart-preserves-exact-proposal-and-query",Wire.Encode(new Workspace(state).RetrieveObservedHypothesis(package.Id,packet,question))==Wire.Encode(answer));
        Check("repeated-preparation-returns-same-plan",w.PrepareObservedHypothesis(aId,packet).Id==plan.Id);
        Check("meaning-not-guessed-for-opaque-or-single-name",ObservedHypothesisProjection.Name("x.Result")==null&&ObservedHypothesisProjection.Name("x.X")==null&&ObservedHypothesisProjection.Name("x.ÉtatTotal")==null);
        Check("unseen-compound-identifiers-are-source-names-not-fixed-rule",ObservedHypothesisProjection.Name("invoice.InvoiceBalance")=="Invoice Balance"&&ObservedHypothesisProjection.Name("group.Stored_Charge")=="Stored Charge"&&ObservedHypothesisProjection.Name("row.XMLValue")=="XML Value");
        Check("query-does-not-resolve-prefix-or-neighbor-concept",!ObservedHypothesisProjection.Matches(package.Model.Candidates.Single(),"How is the Order calculated?")&&!ObservedHypothesisProjection.Matches(package.Model.Candidates.Single(),"How is the Totalizer calculated?"));
        using(var ct=new CancellationTokenSource()){ct.Cancel();Check("cancelled-read-does-not-return-proposal",Reject(()=>w.RetrieveObservedHypothesis(package.Id,packet,question,ct.Token)));}
        var tamper=Path.Combine(root,"tamper-state");new WorkspaceStore(tamper).Update(_=>true);File.WriteAllBytes(Path.Combine(tamper,"workspace.json"),File.ReadAllBytes(Path.Combine(state,"workspace.json")));
        Check("edited-semantic-proposal-rejected-by-reconstruction",Reject(()=>new WorkspaceStore(tamper).Update(s=>{var p=s.HypothesisPlans[plan.Id];s.HypothesisPlans[p.Id]=p with{Spec=new([p.Spec.Candidates.Single() with{Concept="Taxable revenue"}])};return true;})));
        var raw=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
        Check("manual-proposal-cannot-borrow-conditioned-evidence",Reject(()=>w.PrepareHypothesis(plan.ExploreResultId,plan.Spec)));
        Check("query-never-changes-workspace",raw.SequenceEqual(File.ReadAllBytes(Path.Combine(state,"workspace.json"))));
        File.WriteAllText(Path.Combine(replay,"conditioned-hypothesis.json"),Wire.Encode(new{packageId=package.Id,admissionId=aId}));
        // Own source-only contradiction test: two real clauses, same destination, different operands.
        var own=Path.Combine(root,"contradiction");var source=Path.Combine(own,"source");Directory.CreateDirectory(source);
        const string src="DEFINE TEMP-TABLE headRow FIELD ParentKey AS INTEGER FIELD InvoiceTotal AS DECIMAL.\nDEFINE TEMP-TABLE lineRow FIELD ParentKey AS INTEGER FIELD StoredCharge AS DECIMAL FIELD StoredTax AS DECIMAL.\nRUN charges.\nRUN taxes.\nPROCEDURE charges:\nFOR EACH lineRow WHERE lineRow.ParentKey = headRow.ParentKey:\nheadRow.InvoiceTotal = headRow.InvoiceTotal + lineRow.StoredCharge.\nEND.\nEND PROCEDURE.\nPROCEDURE taxes:\nFOR EACH lineRow WHERE lineRow.ParentKey = headRow.ParentKey:\nheadRow.InvoiceTotal = headRow.InvoiceTotal + lineRow.StoredTax.\nEND.\nEND PROCEDURE.\n";
        File.WriteAllText(Path.Combine(source,"own.p"),src,new UTF8Encoding(false));var cw=new Workspace(Path.Combine(own,"state"));
        const string schema="ADD DATABASE \"own\"\nADD TABLE \"UnusedPhysical\"\nADD FIELD \"Id\" OF \"UnusedPhysical\" AS integer\n EXTENT 0\n.\n";
        File.WriteAllText(Path.Combine(source,"schema.df"),schema,new UTF8Encoding(false));
        var snapshot=cw.Scan(source,"own",new AnalysisProfile{Name="Own clauses",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion=Wire.Hash(schema),ProPath=["."],Defines=new()},[".p",".df"]).Snapshot;
        var dossier=cw.AnalyzeRuleIngestion(snapshot.Id,new DiscoveryRecipe{Key="own-contradictions",RootPath="own.p",SchemaPaths=["schema.df"],Direction="outgoing",MaxTasksPerStage=1000});
        var resultId=dossier.Report!.ExploreResultId;var evidence=WorkspaceStore.OpenReadOnly(Path.Combine(own,"state")).Read(s=>{
            var r=s.ExploreResults[resultId];var allowed=HypothesisProjection.AllowedEvidence(s,r);
            return allowed.Select(id=>s.Evidence[id]).Where(e=>e.UnitPath=="own.p"&&e.Location.ByteLength>0).ToList();});
        HypothesisProposal P(string key,string operand){var line=$"headRow.InvoiceTotal = headRow.InvoiceTotal + lineRow.{operand}.";var e=evidence.Where(e=>e.Location.ByteOffset>=0&&e.Location.ByteOffset+e.Location.ByteLength<=Encoding.UTF8.GetByteCount(src)).First(e=>Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(src).AsSpan((int)e.Location.ByteOffset,(int)e.Location.ByteLength)).Contains(line));return new(key,"InvoiceTotal",["Invoice Total"],"Own source-backed conflicting definition",[new("condition","Condition",null,[]),new("effect","Effect",line,[e.Id]),new("scope","Scope","Own source-only counterexample; no runtime activation",[e.Id]),new("exception","Exception",null,[]),new("validity","Validity",null,[])],[]);}
        var cp=cw.PrepareHypothesis(resultId,new([P("charge","StoredCharge"),P("tax","StoredTax")]));var cr=cw.RunHypothesis(cp.Id);
        Check("own-conflicting-source-proposals-preserved-together",cr.ResultId is not null);
        var hp=cw.HypothesisPackages().Single(x=>x.Current).Result;
        var contrast=cw.PrepareHypothesisContrast(hp.Id,new("charge","tax","IncompatibleCandidates","Both write InvoiceTotal from different stored fields; no authority selected.","Own nonblind regression",hp.Model.Candidates.SelectMany(c=>c.Fields).SelectMany(f=>f.SourceEvidenceIds).Distinct().ToList()));
        cw.RunHypothesis(contrast.Id);var graph=cw.HypothesisGraph(hp.Id);
        Check("review-keeps-both-definitions-and-contradiction-without-overwriting",graph.Candidates.Count==2&&graph.Contrasts is [{State:"TechnicalReviewPending"}]&&graph.Candidates.All(c=>c.Fields.Single(f=>f.Kind=="Validity").State=="Unknown"));
        File.WriteAllText(Path.Combine(root,"contradiction.json"),Wire.Encode(graph));
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,heldOut=false,acceptedF2=false,modelCalls=0,sourceTextSearchCalls=0,scope="Source-named accumulation relation; business semantics pending"}));
    }
}
