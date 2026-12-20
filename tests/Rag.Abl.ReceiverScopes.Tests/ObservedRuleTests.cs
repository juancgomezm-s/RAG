using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Rag.Core;

static class ObservedRuleTests
{
    internal static void Run(string root,string native,string replay)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        string Sha(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
        bool Rejected(Action action){try{action();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or System.Text.Json.JsonException or OperationCanceledException){return true;}}
        var config=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"launch.json")))!;
        var state=config["analysis"]!.GetValue<string>();var snapshot=config["snapshotId"]!.GetValue<string>();var generation=config["generation"]!.GetValue<long>();
        var packet=Path.Combine(native,"runtime-callback-linked.json");var w=new Workspace(state);var dossierId=config["dossierId"]!.GetValue<string>();
        var before=File.ReadAllBytes(Path.Combine(state,"workspace.json"));var staticSeal=Wire.Hash(Wire.Encode(w.ReadRuleIngestion(dossierId)));
        Check("RED-no-conditioned-registry-before-explicit-import",w.ObservedRules(dossierId).Count==0);
        (int Exit,string Out) Cli(params string[] arguments){var psi=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};psi.ArgumentList.Add(Path.GetFullPath("artifacts/bin/Rag.Cli/Release/net10.0/Rag.Cli.dll"));foreach(var arg in arguments)psi.ArgumentList.Add(arg);using var p=Process.Start(psi)!;var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();if(!p.WaitForExit(30000)){p.Kill(true);throw new Exception("Own CLI deadline");}Task.WaitAll(output,error);File.WriteAllText(Path.Combine(root,"cli-last-stderr.txt"),error.Result);return(p.ExitCode,output.Result);}
        var imported=Cli("rules","observed-import","--state",state,"--snapshot",snapshot,"--generation",generation.ToString(),"--packet",packet);
        Check("CLI-import-without-question-name-or-expected-values",imported.Exit==0);var admission=Wire.Decode<ObservedRuleAdmission>(imported.Out);
        File.WriteAllText(Path.Combine(root,"registered-before-question.json"),Wire.Encode(admission));
        Check("persisted-before-any-query-partial-single-conditioned-form",admission.State=="Partial"&&admission.Candidates is [{State:"CandidatoCondicionado",ConceptState:"Desconocido",Activations.Count:6}]&&admission.CreatedRevision>w.ReadRuleIngestion(dossierId).CreatedRevision);
        var c=admission.Candidates.Single();
        Check("condition-effect-scope-have-four-physical-source-citations",c.Condition.Citations.Count==1&&c.Effect.Citations.Count==2&&c.Scope.Citations.Count==1&&c.Validity.State=="Desconocido"&&c.Condition.Summary!.Contains("ttOline.OrderNum = ttOrder.OrderNum",StringComparison.Ordinal)&&c.Effect.Summary!.Contains("ttOline.ExtendedPrice",StringComparison.Ordinal));
        Check("activations-do-not-imply-absent-or-third-repeat",c.Activations.Count(x=>x.SessionId=="normal")==1&&c.Activations.Count(x=>x.SessionId=="instances")==2&&!c.Activations.Any(x=>x.SessionId is "absent" or "noinit"));
        Check("no-oracle-total-or-machine-path-in-candidate",!Wire.Encode(admission).Contains("4402.02",StringComparison.Ordinal)&&!Wire.Encode(admission).Contains(native,StringComparison.Ordinal)&&!Wire.Encode(admission).Contains(w.GetSnapshot(snapshot).Root,StringComparison.Ordinal));
        var stored=File.ReadAllBytes(Path.Combine(state,"workspace.json"));var again=w.RegisterObservedRuleCandidates(snapshot,generation,packet);
        Check("repeat-is-idempotent-no-new-evidence-or-revision",Wire.Encode(again)==Wire.Encode(admission)&&Sha(stored)==Sha(File.ReadAllBytes(Path.Combine(state,"workspace.json"))));
        Check("restart-revalidates-identical-candidate",Wire.Encode(new Workspace(state).ReadObservedRules(admission.Id,packet))==Wire.Encode(admission));
        var forbidden=Cli("rules","observed-import","--state",state,"--snapshot",snapshot,"--generation",generation.ToString(),"--packet",packet,"--question","synthetic forbidden input");
        Check("CLI-question-input-rejected-without-mutation",forbidden.Exit!=0&&Sha(stored)==Sha(File.ReadAllBytes(Path.Combine(state,"workspace.json"))));
        Check("static-dossier-seal-not-rewritten",Wire.Hash(Wire.Encode(w.ReadRuleIngestion(dossierId)))==staticSeal);
        var unregistered=w.AddEvidence(snapshot,c.Condition.Citations[0].UnitPath,new(c.Condition.Citations[0].ByteOffset,c.Condition.Citations[0].ByteLength,null),Support.Extraido,"Own unregistered negative");
        Check("unregistered-local-evidence-still-rejected",Rejected(()=>{var snap=w.GetSnapshot(snapshot);_=w.ReadAblEvidence(snap.SourceId,snap.Root,snapshot,unregistered.Id);}));
        new WorkspaceStore(state).Update(s=>{s.Evidence[unregistered.Id]=s.Evidence[unregistered.Id] with{Origin=ObservedRuleContract.Version};return true;});
        Check("origin-label-without-exact-registered-citation-rejected",Rejected(()=>{var snap=w.GetSnapshot(snapshot);_=w.ReadAblEvidence(snap.SourceId,snap.Root,snapshot,unregistered.Id);}));
        foreach(var citation in ObservedRuleContract.Citations(c)){
            var snap=w.GetSnapshot(snapshot);var quote=w.ReadAblEvidenceBatch(snap.SourceId,snap.Root,snapshot,[citation.EvidenceId]).Single();
            Check("standard-evidence-route-"+citation.ByteOffset,quote.Text==citation.Text&&quote.RangeSha256==citation.RangeSha256);
        }
        var mini="PROCEDURE combine:\nDEFINE INPUT PARAMETER DATASET FOR dsTrial.\nDEFINE VARIABLE amount AS DECIMAL NO-UNDO.\nFOR EACH lineRow WHERE lineRow.ParentKey = headRow.Id:\namount = amount + lineRow.StoredValue.\nEND.\nheadRow.Result = amount.\nEND PROCEDURE.\n";
        var f=AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini),"own.p");var renamed=AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini.Replace("combine","collect").Replace("lineRow","entryRow").Replace("headRow","groupRow").Replace("StoredValue","OtherValue")),"renamed.p");
        Check("shared-product-extractor-renames-subjects-and-operand",f is {Value:"lineRow.StoredValue",Destination:"headRow.Result"}&&renamed is {Value:"entryRow.OtherValue",Destination:"groupRow.Result"}&&f.Body.Citation.RangeSha256!=renamed.Body.Citation.RangeSha256);
        Check("operand-change-does-not-reuse-first-field",AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini.Replace("StoredValue","SecondValue")),"own.p") is {Value:"lineRow.SecondValue"});
        Check("dynamic-expression-and-incomplete-body-abstain",AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini.Replace("lineRow.StoredValue","lineRow.Qty * lineRow.Price")),"own.p") is null&&AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini.Replace("END PROCEDURE.","")),"own.p") is null);
        Check("foreign-buffer-and-ambiguous-forms-abstain",AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini.Replace("amount + lineRow.StoredValue","amount + otherRow.StoredValue")),"own.p") is null&&AblAccumulatorSource.Read(Encoding.ASCII.GetBytes(mini+mini.Replace("combine","another")),"own.p") is null);
        Workspace Fresh(string name){var folder=Path.Combine(root,"cases",name);new WorkspaceStore(folder).Update(_=>true);File.WriteAllBytes(Path.Combine(folder,"workspace.json"),before);return new(folder);}
        var cancelled=Fresh("cancelled");using(var ct=new CancellationTokenSource()){cancelled.ObservedRulesBeforePublish=ct.Cancel;Check("cancelled-at-publication-no-admission",Rejected(()=>cancelled.RegisterObservedRuleCandidates(snapshot,generation,packet,ct.Token))&&cancelled.ObservedRules(dossierId).Count==0);}
        var stale=Fresh("stale");stale.ObservedRulesBeforePublish=()=>{var snap=stale.GetSnapshot(snapshot);stale.Scan(snap.Root,snap.SourceId,snap.Profile with{Name="Own changed profile"},[".p",".i",".df"]);};
        Check("profile-changed-before-publish-rejected",Rejected(()=>stale.RegisterObservedRuleCandidates(snapshot,generation,packet)));
        string Clone(string name,Action<string,JsonObject>? change=null){var dir=Path.Combine(root,"synthetic-captures",name);Directory.CreateDirectory(dir);var hashes=JsonNode.Parse(File.ReadAllText(Path.Combine(native,"hashes.json")))!.AsArray();foreach(var h in hashes){var relative=h!["file"]!.GetValue<string>();var dest=Path.Combine(dir,relative);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(Path.Combine(native,relative),dest);if(relative.Replace('\\','/').StartsWith("capture/markers-",StringComparison.Ordinal))File.WriteAllText(dest,File.ReadAllText(dest).Replace(native,dir,StringComparison.Ordinal));}
            var r=JsonNode.Parse(File.ReadAllText(Path.Combine(native,"receipt.json")))!;r["root"]=dir;foreach(var process in r["processes"]!.AsArray()){var args=process!["arguments"]!.AsArray();for(int i=0;i<args.Count;i++)args[i]=args[i]!.GetValue<string>().Replace(native,dir,StringComparison.Ordinal);}File.WriteAllText(Path.Combine(dir,"receipt.json"),r.ToJsonString());
            var p=JsonNode.Parse(File.ReadAllText(packet))!.AsObject();change?.Invoke(dir,p);foreach(var h in hashes)h!["sha256"]=Sha(File.ReadAllBytes(Path.Combine(dir,h["file"]!.GetValue<string>())));File.WriteAllText(Path.Combine(dir,"hashes.json"),hashes.ToJsonString());p["receipt"]!["sha256"]=Sha(File.ReadAllBytes(Path.Combine(dir,"receipt.json")));p["hashes"]!["sha256"]=Sha(File.ReadAllBytes(Path.Combine(dir,"hashes.json")));foreach(var session in p["sessions"]!.AsArray())foreach(var key in new[]{"trace","markers"})session![key]!["sha256"]=Sha(File.ReadAllBytes(Path.Combine(dir,session[key]!["file"]!.GetValue<string>())));
            foreach(var session in p["sessions"]!.AsArray())session!["executionId"]=AblQueryObservations.ExecutionKey(File.ReadAllBytes(Path.Combine(dir,session["trace"]!["file"]!.GetValue<string>())));
            var file=Path.Combine(dir,"packet.json");File.WriteAllText(file,p.ToJsonString());return file;}
        var cloned=Clone("valid-derivative");var cloneWorkspace=Fresh("valid-derivative");var cloneAdmission=cloneWorkspace.RegisterObservedRuleCandidates(snapshot,generation,cloned);
        Check("synthetic-rebased-positive-control-not-new-native-run",cloneAdmission.Candidates is [{Activations.Count:6}]);
        var ownedTrace=Path.Combine(Path.GetDirectoryName(cloned)!,"capture/normal.trace.log");File.AppendAllText(ownedTrace,"\nsynthetic tamper\n");
        Check("saved-candidate-not-returned-with-corrupt-evidence",Rejected(()=>cloneWorkspace.ReadObservedRules(cloneAdmission.Id,cloned)));
        var late=Clone("changed-at-publication");var lateWorkspace=Fresh("changed-at-publication");
        lateWorkspace.ObservedRulesBeforePublish=()=>File.AppendAllText(Path.Combine(Path.GetDirectoryName(late)!,"capture/normal.trace.log"),"\nsynthetic late change\n");
        Check("evidence-changed-after-validation-rejected-before-publication",Rejected(()=>lateWorkspace.RegisterObservedRuleCandidates(snapshot,generation,late))&&lateWorkspace.ObservedRules(dossierId).Count==0);
        var corrupt=Fresh("resealed-state");var good=corrupt.RegisterObservedRuleCandidates(snapshot,generation,packet);var corruptPath=Path.Combine(root,"cases","resealed-state");
        Check("resealed-summary-not-matching-source-rejected",Rejected(()=>new WorkspaceStore(corruptPath).Update(s=>{var bad=good with{Candidates=[good.Candidates[0] with{Condition=good.Candidates[0].Condition with{Summary="Own synthetic unsupported summary"}}]};s.ObservedRuleAdmissions![good.Id]=bad with{SealSha256=ObservedRuleContract.Content(bad)};return true;})));
        new WorkspaceStore(corruptPath).Update(s=>{var row=good.Candidates[0];var bad=good with{Candidates=[row with{Activations=row.Activations.Select((a,n)=>n==0?a with{ParentTraceLine=a.ParentTraceLine+1}:a).ToList()}]};s.ObservedRuleAdmissions![good.Id]=bad with{SealSha256=ObservedRuleContract.Content(bad)};return true;});
        Check("resealed-activation-rejected-by-fresh-admission-not-label",Rejected(()=>corrupt.ReadObservedRules(good.Id,packet)));
        var incomplete=Clone("incomplete",(dir,p)=>{var file=Path.Combine(dir,"capture/normal.trace.log");File.WriteAllText(file,string.Join('\n',File.ReadAllLines(file).Where(l=>!l.Contains("RAGCB|enter|",StringComparison.Ordinal))));});var no=Fresh("incomplete");
        Check("incomplete-capture-no-partial-admission",Rejected(()=>no.RegisterObservedRuleCandidates(snapshot,generation,incomplete))&&no.ObservedRules(dossierId).Count==0);
        var absent=Clone("absent-only",(_,p)=>p["sessions"]=new JsonArray(p["sessions"]!.AsArray().Single(s=>s!["id"]!.GetValue<string>()=="absent")!.DeepClone()));
        var absence=Fresh("absent-only").RegisterObservedRuleCandidates(snapshot,generation,absent);
        Check("absent-observation-partial-not-global-no-rules",absence is {State:"Partial",Candidates.Count:0}&&absence.Reasons.Contains("NoObservedActivationInCapturedScope"));
        File.WriteAllText(Path.Combine(replay,"conditioned-admission.json"),Wire.Encode(new{id=admission.Id}));
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,acceptedF2=false,staticStages=4,conditionalCandidates=admission.Candidates.Count,activations=c.Activations.Count,newAvmRuns=0,modelCalls=0,heldOut=false}));
    }
}
