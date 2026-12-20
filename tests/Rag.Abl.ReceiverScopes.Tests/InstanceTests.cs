using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Rag.Core;

static class InstanceTests
{
    static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static AblQueryArtifact Artifact(string root,string path)=>new(path,Sha(File.ReadAllBytes(Path.Combine(root,path))));
    internal static void Run(string root,string native,string replay,bool schema=false,bool callbacks=false)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        var launch=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"launch.json")))!;
        var w=new Workspace(launch["analysis"]!.GetValue<string>());var snapshot=w.GetSnapshot(launch["snapshotId"]!.GetValue<string>());var generation=launch["generation"]!.GetValue<long>();
        var stateFile=Path.Combine(launch["analysis"]!.GetValue<string>(),"workspace.json");var before=Sha(File.ReadAllBytes(stateFile));
        var sources=new List<AblInstrumentedSource>();foreach(var entry in snapshot.Entries.Where(e=>!e.IsDirectory&&e.Sha256 is not null)){
            var original=Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(snapshot.Root,entry.Path))).Replace("\r","").Split('\n');
            var executed=Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(native,"source",entry.Path))).Replace("\r","").Split('\n');
            var mapping=new List<int>();int pos=0;foreach(var sourceLine in original){while(pos<executed.Length&&executed[pos]!=sourceLine)pos++;if(pos>=executed.Length)throw new Exception("Not insertion-only derivative "+entry.Path);mapping.Add(++pos);}
            sources.Add(new(entry.Path,Artifact(native,"source/"+entry.Path),mapping));
        }
        const string caller="OrderEntity.p",target="OrderSource.p";
        var originalLines=File.ReadAllLines(Path.Combine(snapshot.Root,caller));var executedLines=File.ReadAllLines(Path.Combine(native,"source",caller));
        var line=Array.FindIndex(originalLines,l=>l.TrimStart().StartsWith("RUN fetchOrder IN hSourceProc (",StringComparison.Ordinal))+1;
        var debug=File.ReadAllLines(Path.Combine(native,"capture",caller+".debug"));
        int Debug(string text)=>int.Parse(Regex.Match(debug.Single(l=>Regex.Replace(l,@"^\s*\d+   ","")==text),@"\d+").Value);
        var site=new AblInstanceSite(caller,target,"fetchOrder","hSourceProc",line,sources.Single(s=>s.Path==caller).OriginalLines[line-1],Debug(originalLines[line-1]),
            Debug(originalLines.Single(l=>l.TrimStart().StartsWith("RUN OrderSource.p PERSISTENT SET",StringComparison.Ordinal))),Artifact(native,"capture/"+caller+".debug"),Artifact(native,"capture/"+caller+".pre"));
        var receipt=JsonNode.Parse(File.ReadAllText(Path.Combine(native,"receipt.json")))!;
        var sessions=new List<AblInstanceSession>();foreach(var process in receipt["processes"]!.AsArray().Where(x=>x!["label"]!.GetValue<string>() is not ("copy" or "compile")&&!x!["label"]!.GetValue<string>().StartsWith("schema",StringComparison.Ordinal))){
            var id=process!["label"]!.GetValue<string>();var trace=Artifact(native,"capture/"+id+".trace.log");var bytes=File.ReadAllBytes(Path.Combine(native,trace.File));var first=Encoding.UTF8.GetString(bytes).Split('\n')[0];
            sessions.Add(new(id,process["pid"]!.GetValue<int>(),int.Parse(Regex.Match(first,@"T-(\d+)").Groups[1].Value),AblQueryObservations.ExecutionKey(bytes),trace,Artifact(native,"capture/markers-"+id+".txt")));
        }
        var dossier=w.ReadRuleIngestion(launch["dossierId"]!.GetValue<string>());
        var nativeCallbackCount=callbacks?sessions.Sum(s=>File.ReadAllLines(Path.Combine(native,s.Trace.File)).Count(l=>Regex.IsMatch(l,@"4GLTRACE\s+Run postOlineFill PERSIST \[fetchOrder - OrderSource.p @ -1\]$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))):0;
        var packet=new AblInstancePacket(callbacks?AblInstanceObservations.CallbackVersion:schema?AblInstanceObservations.SchemaVersion:AblInstanceObservations.Version,snapshot.Id,generation,snapshot.Profile.Fingerprint,Artifact(native,"receipt.json"),Artifact(native,"hashes.json"),sources,site,sessions)
            {DossierId=dossier.Id,DossierSealSha256=Wire.Hash(Wire.Encode(dossier))};
        var file=Path.Combine(native,callbacks?"runtime-callback-linked.json":schema?"runtime-schema-linked.json":"runtime-instance-linked.json");if(File.Exists(file)&&File.ReadAllText(file)!=Wire.Encode(packet))throw new Exception("Different packet already exists");if(!File.Exists(file))File.WriteAllText(file,Wire.Encode(packet));
        AblRuntimeReport Read(string path,string? id="normal")=>AblRuntimeObservations.Read(path,snapshot,generation,id,w);
        var all=new List<AblRuntimeReport>();foreach(var session in sessions){var report=Read(file,session.Id);all.Add(report);File.WriteAllText(Path.Combine(root,session.Id+".json"),Wire.Encode(report));
            Check(session.Id+"-product-import",report.Runs.Count==1&&report.Runs[0].Id==session.Id);}
        var normal=all.Single(r=>r.SelectedRunId=="normal").Runs.Single();
        Check("server-links-exact-sealed-dossier-with-system-gates",all.All(r=>r.Dossier is {StaticCompletedStages:4,LaboratoryDispatches:8,LaboratoryDatasetReferences:8} && r.Dossier.DossierId==dossier.Id&&r.Dossier.DossierSealSha256==Wire.Hash(Wire.Encode(dossier))));
        Check("red-old-runtime-cannot-consume-instance-probes",!new Regex(@"4GLTRACE\s+Run\s+[^\s]+(?:\s+""[^""\r\n]*"")?\s+\[").IsMatch(File.ReadAllLines(Path.Combine(native,"capture/normal.trace.log")).Single(l=>l.Contains("Run fetchOrder in OrderSource.p"))));
        Check("ordered-eight-proof-stages",normal.Calls is [{Instance.Stages.Count:8,ReturnObserved:true}] && normal.Calls[0].OriginalCallerLine==site.OriginalLine);
        Check("same-receiver-creation-in-normal",normal.Calls[0].Instance!.OwnerInstance==normal.Calls[0].Instance!.CreationOwnerInstance);
        var two=all.Single(r=>r.SelectedRunId=="instances").Runs.Single().Calls;
        Check("two-instances-and-repeat-not-file-equality",two.Count==3&&two[0].Instance!.ReceiverInstance==two[2].Instance!.ReceiverInstance&&two[0].Instance!.ReceiverInstance!=two[1].Instance!.ReceiverInstance);
        var changed=all.Single(r=>r.SelectedRunId=="reassign").Runs.Single().Calls.Single().Instance!;
        Check("reassignment-not-original-creator",changed.OwnerInstance!=changed.CreationOwnerInstance);
        Check("noinit-not-zero-or-observed",all.Single(r=>r.SelectedRunId=="noinit").Runs.Single() is {Calls.Count:0,State:"NoObservedDispatch"});
        Check("identity-not-reused-across-processes",normal.Calls[0].Instance!.ReceiverInstance!=all.Single(r=>r.SelectedRunId=="second").Runs.Single().Calls[0].Instance!.ReceiverInstance);
        Check("dataset-gate-not-promoted",all.SelectMany(r=>r.Runs).SelectMany(r=>r.Calls).All(c=>c.Instance!.DatasetObservation.Contains("pending",StringComparison.Ordinal)));
        Check("dataset-reference-subset-linked",all.SelectMany(r=>r.Runs).SelectMany(r=>r.Calls).All(c=>c.Instance!.Dataset is {State:"ObservedReferenceSubset",Position:2} d && d.CallerInstance==d.CalleeInstance&&d.SchemaState.StartsWith("Unknown",StringComparison.Ordinal)));
        Check("copy-boundary-not-inferred-from-rows",all.Single(r=>r.SelectedRunId=="copyrequest").Runs.Single().Calls.Single().Instance!.Dataset is {OuterBoundary:"DifferentObservedOuterInstance; explicit BY-VALUE formal",Citations.Count:3});
        var originals=packet.Sources.ToDictionary(s=>s.Path,s=>File.ReadAllLines(Path.Combine(snapshot.Root,s.Path)));
        var contents=packet.Sources.ToDictionary(s=>s.Path,s=>File.ReadAllBytes(Path.Combine(snapshot.Root,s.Path)));
        void NoDataset(string name,Func<string,string> alter,string unit=target){var changedOriginals=originals.ToDictionary(x=>x.Key,x=>x.Key==unit?x.Value.Select(alter).ToArray():x.Value);Check(name,AblObservedDatasets.Bind(site,"dsOrder",changedOriginals,contents,"same",null,false) is null);}
        NoDataset("dataset-formal-by-value-not-reference-subset",s=>s.Contains("INPUT-OUTPUT PARAMETER DATASET",StringComparison.Ordinal)?s.Replace("dsOrder.","dsOrder BY-VALUE.",StringComparison.Ordinal):s);
        NoDataset("dataset-formal-other-name-unknown",s=>s.Contains("INPUT-OUTPUT PARAMETER DATASET",StringComparison.Ordinal)?s.Replace("dsOrder.","otherData.",StringComparison.Ordinal):s);
        NoDataset("dataset-scalar-type-mismatch-unknown",s=>s.Contains("PARAMETER piOrderNum",StringComparison.Ordinal)?s.Replace("INTEGER","CHARACTER",StringComparison.Ordinal):s);
        NoDataset("dataset-actual-mode-mismatch-unknown",s=>s.Contains("INPUT-OUTPUT DATASET",StringComparison.Ordinal)?s.Replace("INPUT-OUTPUT","INPUT",StringComparison.Ordinal):s,caller);
        NoDataset("dataset-actual-copy-not-reference-subset",s=>s.Replace("DATASET dsOrder BY-REFERENCE)","DATASET dsOrder)",StringComparison.Ordinal),caller);
        var commented=originals.ToDictionary(x=>x.Key,x=>x.Value.ToArray());var header=Array.FindIndex(commented[target],s=>s=="PROCEDURE fetchOrder:");var closing=Array.FindIndex(commented[target],s=>s=="END PROCEDURE. /* fetchOrder */");
        commented[target][header-1]="/*";commented[target][closing+1]="*/";
        Check("dataset-formal-in-comment-not-active",AblObservedDatasets.Bind(site,"dsOrder",commented,contents,"same",null,false) is null);
        commented[target][header-1]="&IF DEFINED(UNKNOWN) &THEN";commented[target][closing+1]="&ENDIF";
        Check("dataset-conditional-context-unknown",AblObservedDatasets.Bind(site,"dsOrder",commented,contents,"same",null,false) is null);
        Check("dataset-native-formal-missing-unknown",!AblObservedDatasets.NativeFormalMatches(Encoding.Latin1.GetBytes("/*\n"+normal.Calls[0].Instance!.Dataset!.Citations[1].Quote+"\n*/"),normal.Calls[0].Instance!.Dataset!));
        Check("catalog-without-call-identities",Read(file,null).Runs.All(r=>r.Calls.Count==0));
        Check("no-machine-path-or-row-output",!Wire.Encode(all).Contains(native)&&!Wire.Encode(all).Contains("4402.02"));
        foreach(var report in all)foreach(var call in report.Runs.Single().Calls)foreach(var stage in call.Instance!.Stages){var raw=File.ReadAllBytes(Path.Combine(native,sessions.Single(s=>s.Id==report.SelectedRunId).Trace.File));Check("range-"+report.SelectedRunId+"-"+stage.TraceLine,Sha(raw.AsSpan((int)stage.Utf8Offset,stage.Utf8Length).ToArray())==stage.Sha256);}
        void Reject(string name,Func<AblInstancePacket,AblInstancePacket> change){var path=Path.Combine(native,"reject-instance.json");if(File.Exists(path))throw new Exception("Unexpected prior rejection fixture");try{File.WriteAllText(path,Wire.Encode(change(packet)));bool rejected=false;try{_=Read(path);}catch(Exception error)when(error is InvalidOperationException or System.Text.Json.JsonException){rejected=true;}Check(name,rejected);}finally{File.Move(path,Path.Combine(root,name+".json"));}}
        Reject("foreign-profile",p=>p with{ProfileId=new string('0',64)});Reject("foreign-generation",p=>p with{Generation=p.Generation+1});Reject("foreign-snapshot",p=>p with{SnapshotId=new string('0',64)});
        Reject("foreign-dossier",p=>p with{DossierId=new string('a',64)});Reject("missing-dossier",p=>p with{DossierId=null});Reject("changed-dossier-seal",p=>p with{DossierSealSha256=new string('0',64)});
        Reject("mixed-pid",p=>p with{Sessions=p.Sessions.Select(s=>s.Id=="normal"?s with{ProcessId=s.ProcessId+1}:s).ToList()});
        Reject("mixed-thread",p=>p with{Sessions=p.Sessions.Select(s=>s.Id=="normal"?s with{ThreadId=s.ThreadId+1}:s).ToList()});
        Reject("foreign-execution",p=>p with{Sessions=p.Sessions.Select(s=>s.Id=="normal"?s with{ExecutionId=new string('a',64)}:s).ToList()});
        Reject("trace-tamper",p=>p with{Sessions=p.Sessions.Select(s=>s.Id=="normal"?s with{Trace=s.Trace with{Sha256=new string('0',64)}}:s).ToList()});
        Reject("cross-capture",p=>p with{Sessions=p.Sessions.Select(s=>s.Id=="normal"?s with{Trace=p.Sessions.Single(t=>t.Id=="second").Trace}:s).ToList()});
        Reject("missing-original-anchor",p=>p with{Site=p.Site with{OriginalLine=1}});Reject("wrong-expanded-line",p=>p with{Site=p.Site with{NativeLine=p.Site.NativeLine+1}});
        Reject("projection-changed",p=>p with{Sources=p.Sources.Select(s=>s.Path==caller?s with{OriginalLines=s.OriginalLines.Select(n=>n+1).ToList()}:s).ToList()});
        Reject("path-escape",p=>p with{Receipt=p.Receipt with{File="../receipt.json"}});Reject("wrong-receipt",p=>p with{Receipt=p.Hashes});
        // Adversarial derivatives are explicitly synthetic integrity tests, never native captures.
        void TraceCase(string name,Func<string,string> transform,bool reject=true,bool changeRows=false,Action<string>? artifacts=null){
            var dir=Path.Combine(root,"synthetic-tamper",name);Directory.CreateDirectory(dir);
            var hashes=JsonNode.Parse(File.ReadAllText(Path.Combine(native,"hashes.json")))!.AsArray();
            foreach(var h in hashes){var relative=h!["file"]!.GetValue<string>();var dest=Path.Combine(dir,relative);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(Path.Combine(native,relative),dest);
                if(relative.Replace('\\','/').StartsWith("capture/markers-",StringComparison.Ordinal)){var text=File.ReadAllText(dest).Replace(native,dir,StringComparison.Ordinal);if(changeRows)text=text.Replace("TOTAL=4402.02","TOTAL=untrusted-not-a-number",StringComparison.Ordinal).Replace("ROWS=6","ROWS=unknown",StringComparison.Ordinal);File.WriteAllText(dest,text);}}
            var trace=Path.Combine(dir,"capture/normal.trace.log");File.WriteAllText(trace,transform(File.ReadAllText(trace)),new UTF8Encoding(false));
            var proof=Wire.Decode<JsonNode>(File.ReadAllText(Path.Combine(native,"receipt.json")));proof["root"]=dir;
            foreach(var process in proof["processes"]!.AsArray()) {var argv=process!["arguments"]!.AsArray();for(int i=0;i<argv.Count;i++)argv[i]=argv[i]!.GetValue<string>().Replace(native,dir,StringComparison.Ordinal);}
            File.WriteAllText(Path.Combine(dir,"receipt.json"),Wire.Encode(proof));
            artifacts?.Invoke(dir);
            foreach(var h in hashes){var relative=h!["file"]!.GetValue<string>();h["sha256"]=Artifact(dir,relative).Sha256;}File.WriteAllText(Path.Combine(dir,"hashes.json"),hashes.ToJsonString());
            var altered=packet with{Receipt=Artifact(dir,"receipt.json"),Hashes=Artifact(dir,"hashes.json"),Sessions=packet.Sessions.Select(s=>s with{Trace=Artifact(dir,s.Trace.File),Markers=Artifact(dir,s.Markers.File),ExecutionId=AblQueryObservations.ExecutionKey(File.ReadAllBytes(Path.Combine(dir,s.Trace.File)))}).ToList()};
            var manifest=Path.Combine(dir,"packet.json");File.WriteAllText(manifest,Wire.Encode(altered));bool rejected=false;AblRuntimeReport? report=null;try{report=Read(manifest);}catch(InvalidOperationException){rejected=true;}
            Check(name,reject?rejected:!rejected&&report!.Runs.Single().Calls.Count==1);
        }
        TraceCase("incomplete-after",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("RAGOBS|after|",StringComparison.Ordinal))));
        TraceCase("incomplete-enter",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("RAGOBS|enter|",StringComparison.Ordinal))));
        TraceCase("missing-all-probes-is-not-success",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("RAGOBS|",StringComparison.Ordinal))));
        TraceCase("native-return-missing",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("Return from fetchOrder \"dsOrder\" [OrderSource.p]",StringComparison.Ordinal))));
        TraceCase("creation-context-missing",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("Run OrderSource.p PERSIST",StringComparison.Ordinal))));
        TraceCase("creation-probe-missing",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("RAGOBS|created|",StringComparison.Ordinal))));
        TraceCase("entry-foreign-instance",t=>Regex.Replace(t,@"(RAGOBS\|enter\|\d+\|)\d+", "${1}999999"));
        TraceCase("entry-foreign-dataset",t=>Regex.Replace(t,@"(RAGOBS\|enter\|\d+\|\d+\|)\d+", "${1}999999"));
        TraceCase("stage-order-inverted",t=>{var lines=t.Split('\n');int a=Array.FindIndex(lines,l=>l.Contains("RAGOBS|before|",StringComparison.Ordinal)),b=Array.FindIndex(lines,l=>l.Contains("RAGOBS|enter|",StringComparison.Ordinal));(lines[a],lines[b])=(lines[b],lines[a]);return string.Join('\n',lines);});
        TraceCase("pid-in-one-event",t=>Regex.Replace(t,@"P-\d+(.*RAGOBS\s+RAGOBS\|enter)","P-999999$1"));
        TraceCase("native-call-anchor-mismatch",t=>t.Replace("[fetchOrder - OrderEntity.p @ "+site.NativeLine+"]","[fetchOrder - OrderEntity.p @ "+(site.NativeLine+1)+"]",StringComparison.Ordinal));
        TraceCase("unknown-probe-after-success-is-incomplete",t=>{var probe=t.Split('\n').Single(l=>l.Contains("RAGOBS|after|",StringComparison.Ordinal));return t.Replace(probe,probe+"\n"+Regex.Replace(probe,@"RAGOBS\|after\|.*$","?"),StringComparison.Ordinal);});
        TraceCase("totals-and-rows-are-not-identity-input",t=>t,false,true);
        if(!schema){
            var legacy=JsonNode.Parse(Wire.Encode(normal.Calls.Single().Instance))!.AsObject();
            Check("v1-wire-contract-has-no-unrequested-schema-or-callback-members",!legacy.ContainsKey("callbacks")&&!legacy["dataset"]!.AsObject().ContainsKey("schema"));
        }
        if(schema){
            var definitions=all.SelectMany(r=>r.Runs).SelectMany(r=>r.Calls).Select(c=>c.Instance!.Dataset!.Schema!).ToList();
            Check("all-eight-bound-to-native-signature-and-pinned-declarations",definitions.Count==8&&definitions.All(d=>d.State=="CompatibleNativeCompiledSchema"&&d.Declarations.Count==2&&d.Stages.Count==3));
            Check("all-maps-bound-to-current-buffer-not-table-name-alone",definitions.All(d=>d.SourceMaps.Count==3&&d.SourceMaps.Select(m=>m.BufferInstance).Distinct().Count()==3));
            Check("default-ExtendedPrice-with-unknown-attached-pairlist",definitions.All(d=>d.SourceMaps.Single(m=>m.Buffer=="ttOline") is {AttachedPairlistState:"Unknown; default complete map remains usable"} m&&m.Pairs.Any(p=>p.Field=="ExtendedPrice"&&p.SourceTable=="OrderLine"&&p.SourceField=="ExtendedPrice"&&p.Mapping=="CompleteMapDefault")));
            Check("explicit-customer-name-map",definitions.All(d=>d.SourceMaps.Single(m=>m.Buffer=="ttOrder").Pairs.Any(p=>p.Field=="CustName"&&p.SourceTable=="Customer"&&p.SourceField=="Name"&&p.Mapping=="ExplicitPairlist")));
            Check("distractor-item-buffer-not-ExtendedPrice",definitions.All(d=>!d.SourceMaps.Single(m=>m.Buffer=="ttItem").Pairs.Any(p=>p.Field=="ExtendedPrice")));
            var control=File.ReadAllBytes(Path.Combine(native,"capture/control-integer.xsd"));
            Check("native-same-shape-compares-compatible",AblDatasetSchemaObservations.Compatible(control,control));
            Check("native-same-names-different-type-incompatible",!AblDatasetSchemaObservations.Compatible(control,File.ReadAllBytes(Path.Combine(native,"capture/control-character.xsd"))));
            Check("native-same-names-different-extent-incompatible",!AblDatasetSchemaObservations.Compatible(control,File.ReadAllBytes(Path.Combine(native,"capture/control-extent.xsd"))));
            Reject("v2-cannot-downgrade-into-v1",p=>p with{Version=AblInstanceObservations.Version});
            TraceCase("shape-event-missing",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("RAGSHAPE|callee|",StringComparison.Ordinal))));
            TraceCase("shape-foreign-owner",t=>Regex.Replace(t,@"(RAGSHAPE\|callee\|)\d+","${1}99999"));
            TraceCase("shape-capture-crossed-session",t=>t,artifacts:dir=>{var f=Directory.GetFiles(Path.Combine(dir,"capture"),"shape-normal-callee-*.txt").Single();File.WriteAllText(f,File.ReadAllText(f).Replace("SESSION|normal","SESSION|second",StringComparison.Ordinal));});
            TraceCase("distractor-buffer-map-rejected",t=>t,artifacts:dir=>{var f=Directory.GetFiles(Path.Combine(dir,"capture"),"shape-normal-callee-*.txt").Single();var ls=File.ReadAllLines(f);int a=Array.FindIndex(ls,l=>l.StartsWith("MAP|2|",StringComparison.Ordinal)),b=Array.FindIndex(ls,l=>l.StartsWith("MAP|3|",StringComparison.Ordinal));ls[a]="MAP|2|"+ls[b][6..];File.WriteAllLines(f,ls);});
            TraceCase("foreign-schema-rejected-even-after-repin",t=>t,artifacts:dir=>{var f=Directory.GetFiles(Path.Combine(dir,"capture"),"shape-normal-callee-*.xsd").Single();File.Copy(Path.Combine(dir,"capture/control-character.xsd"),f,true);});
        }
        if(callbacks){
            Check("observed-accumulators-match-independent-native-entries-not-registration",nativeCallbackCount>0&&all.All(r=>r.Dossier!.ObservedAccumulators==nativeCallbackCount)&&all.SelectMany(r=>r.Runs).SelectMany(r=>r.Calls).Sum(c=>c.Instance!.Callbacks!.Count)==nativeCallbackCount);
            Check("repeated-parent-not-assumed-callback-execution",all.Single(r=>r.SelectedRunId=="instances").Runs.Single().Calls[2].Instance!.Callbacks is {Count:0});
            var cb=normal.Calls.Single().Instance!.Callbacks!.Single();
            Check("six-terms-with-source-body-no-invented-invocation-line",cb.Terms==6&&cb.NativeCallerLine==-1&&cb.OriginalInvocationLine is null&&cb.Body.Quote.Contains("dTotal = dTotal + ttOline.ExtendedPrice",StringComparison.Ordinal));
            var explanation=cb.Explanation!;
            Check("explanation-has-four-source-bound-claims-not-oracle-values",explanation is {State:"ObservedOnly; not a general rule",Claims.Count:4}&&explanation.Claims.Select(c=>c.Kind).SequenceEqual(new[]{"ParentSelection","DirectFieldAddition","TemporaryEffect","EffectiveMap"})&&!Wire.Encode(explanation).Contains("4402.02",StringComparison.Ordinal));
            Check("selection-citation-is-the-parent-equality-clause",explanation.Claims[0].Source.Line==37&&explanation.Claims[0].Source.Quote=="FOR EACH ttOline WHERE ttOline.OrderNum = ttOrder.OrderNum:"&&explanation.Claims[0].Text.Contains("6 términos",StringComparison.Ordinal));
            Check("operand-and-effect-citations-use-original-distinct-lines",explanation.Claims[1].Source is {Line:38,Quote:"dTotal = dTotal + ttOline.ExtendedPrice."}&&explanation.Claims[2].Source is {Line:40,Quote:"ttOrder.OrderTotal = dTotal."});
            Check("explanation-source-ranges-and-native-parent-stages-verified",explanation.Claims.All(c=>c.Source.SourceSha256==cb.Body.SourceSha256&&c.Source.RangeSha256==Sha(Encoding.Latin1.GetBytes(c.Source.Quote))&&c.Stages.Count>0)&&explanation.Claims.Take(3).All(c=>c.Stages.All(s=>s.TraceLine>=cb.NativeEntryTraceLine&&s.TraceLine<=cb.NativeReturnTraceLine)));
            Check("explanation-map-is-explicitly-distinct-from-reads",explanation.Claims[3].MapPairs is [{SourceTable:"OrderLine",SourceField:"ExtendedPrice"}]&&explanation.Boundary.Contains("no prueba lectura física",StringComparison.Ordinal));
            Check("frozen-oracle-commitment-not-input",cb.TotalCommitment==Wire.Hash("4402.02")&&all.Single(r=>r.SelectedRunId=="second").Runs.Single().Calls.Single().Instance!.Callbacks!.Single().TotalCommitment==Wire.Hash("2812.98"));
            Check("absent-order-no-callback-not-zero-proof",all.Single(r=>r.SelectedRunId=="absent").Runs.Single().Calls.Single().Instance!.Callbacks is {Count:0});
            Check("no-explanation-inferred-for-absent-or-uninvoked-repeat",!Wire.Encode(all.Single(r=>r.SelectedRunId=="absent").Runs.Single().Calls).Contains("ParentSelection",StringComparison.Ordinal)&&all.Single(r=>r.SelectedRunId=="instances").Runs.Single().Calls[2].Instance!.Callbacks is {Count:0});
            TraceCase("callback-term-from-other-parent",t=>t.Replace("RAGCB|term|1003|1002|1|1|1|","RAGCB|term|1003|1002|1|2|1|",StringComparison.Ordinal));
            TraceCase("callback-effect-tamper",t=>t.Replace("RAGCB|effect|1003|1002|1|4402.02","RAGCB|effect|1003|1002|1|4402.03",StringComparison.Ordinal));
            TraceCase("callback-missing-entry",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("RAGCB|enter|",StringComparison.Ordinal))));
            TraceCase("callback-native-parent-wrong",t=>t.Replace("Run postOlineFill PERSIST [fetchOrder - OrderSource.p @ -1]","Run postOlineFill PERSIST [otherRoutine - OrderSource.p @ -1]",StringComparison.Ordinal));
            TraceCase("callback-return-missing",t=>string.Join('\n',t.Split('\n').Where(l=>!l.Contains("Return from postOlineFill [OrderSource.p]",StringComparison.Ordinal))));
        }
        Check("static-state-and-dossier-unchanged",Sha(File.ReadAllBytes(stateFile))==before);
        File.WriteAllText(Path.Combine(replay,"runtime-packet.json"),Wire.Encode(new{file}));
        var discovery=JsonNode.Parse(File.ReadAllText(Path.Combine(replay,"discovery.json")))!;
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,productCalls=all.SelectMany(r=>r.Runs).Sum(r=>r.Calls.Count),stagesPerCall=8,staticStages=discovery["checkpoint"]!["completedStages"]!.GetValue<int>(),datasetContract="ObservedReferenceSubset; static shape/compatibility Pending",acceptsF2=false}));
    }
}
