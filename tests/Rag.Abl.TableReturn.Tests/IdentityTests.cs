using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;

internal static class IdentityTests
{
    internal static void Run(string[] args)
    {
        var root=Path.GetFullPath(args[0]); var native=Path.GetFullPath(args[1]);
        if(Directory.Exists(root))throw new Exception("Fresh output required"); Directory.CreateDirectory(root);
        var checks=new List<object>();
        void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
        string Sha(string file)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        using var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"receipt.json")));
        Check("native-11.7-no-database-owned-processes-closed",receipt.RootElement.GetProperty("status").GetString()=="Passed"&&receipt.RootElement.GetProperty("databaseConnections").GetInt32()==0&&receipt.RootElement.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
        using var hashes=JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"hashes.json")));
        Check("native-artifacts-intact",hashes.RootElement.EnumerateArray().All(h=>Sha(Path.Combine(native,h.GetProperty("file").GetString()!))==h.GetProperty("sha256").GetString()));
        string Read(string variant,string file)=>File.ReadAllText(Path.Combine(native,variant,"source",file));
        var caller=Read("shared","caller.p");var callee=Read("shared","callee.p");var shape=Read("shared","shape.i");
        Check("native-only-formal-BY-VALUE-changes",caller==Read("forced-copy","caller.p")&&shape==Read("forced-copy","shape.i")&&callee.Replace("TABLE FOR ttNominal.","TABLE FOR ttNominal BY-VALUE.",StringComparison.Ordinal)==Read("forced-copy","callee.p"));
        var sharedRows=File.ReadAllLines(Path.Combine(native,"shared/capture/result.txt"));var copyRows=File.ReadAllLines(Path.Combine(native,"forced-copy/capture/result.txt"));
        Check("equal-final-rows-are-not-instance-proof",sharedRows.Where(x=>x.StartsWith("ROW",StringComparison.Ordinal)).SequenceEqual(copyRows.Where(x=>x.StartsWith("ROW",StringComparison.Ordinal)))&&sharedRows.Contains("SAME-INSTANCE-DURING-CALL=yes")&&copyRows.Contains("SAME-INSTANCE-DURING-CALL=no"));
        (Workspace W,AblDataMap Map,DataLineageResult L) Analyze(string name,string c,string f,string? include=null,bool pin=true,List<string>? propath=null,Dictionary<string,string>? extra=null){
            var dir=Path.Combine(root,name);var src=Path.Combine(dir,"source");Directory.CreateDirectory(src);
            foreach(var file in new Dictionary<string,string>{{"caller.p",c},{"callee.p",f},{"shape.i",include??shape},{"schema.df","ADD DATABASE \"unused\"\nADD TABLE \"Marker\"\nADD FIELD \"Id\" OF \"Marker\" AS integer\n EXTENT 0\n.\n"}}.Concat(extra??new())){var path=Path.Combine(src,file.Key);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,file.Value,new UTF8Encoding(false));}
            var w=new Workspace(Path.Combine(dir,"state"));w.Scan(src,"probe",new AnalysisProfile{Name="Own no-database nominal identity",LanguageVersion="11.7",EncodingName="iso-8859-1",SchemaVersion=pin?Sha(Path.Combine(src,"schema.df")):null,ProPath=propath??["."],Defines=new()},[".p",".i",".df"]);
            var run=w.RunData("probe",["schema.df"],maxTasks:1000);Check(name+"-data-complete",run.MapState=="Resuelta");w.RunModules("probe",maxTasks:1000);var map=w.DataMaps().Single().Result;var modules=w.ModuleMaps().Single().Result;
            var tp=w.PrepareSchemaTypes(map.Id,modules.ValueMapId,new("identity"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,modules.Id,new("identity"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;
            File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,l}));return(w,map,l);
        }
        var positive=Analyze("shared",caller,callee);var negative=Analyze("forced-copy",caller,Read("forced-copy","callee.p"));
        if(args.Contains("--baseline")){File.WriteAllText(Path.Combine(root,"baseline.json"),Wire.Encode(new{adapter=positive.Map.AdapterVersion,positive=positive.L.Report,negative=negative.L.Report}));return;}
        bool Shared(DataLineageResult l)=>l.Report.Edges.Any(e=>e.Kind=="TableLocalSharedInstanceCandidate");
        bool Copy(DataLineageResult l)=>l.Report.Edges.Any(e=>e.Kind=="TableFormalValueCopyCandidate");
        bool Pending(DataLineageResult l)=>!Shared(l)&&!Copy(l)&&l.Report.Nodes.Any(n=>n.Kind=="TableReturnCheck"&&n.Label.EndsWith("Pending",StringComparison.Ordinal));
        Check("local-literal-BY-REFERENCE-has-shared-contract",Shared(positive.L)&&!Copy(positive.L));
        Check("formal-BY-VALUE-overrides-same-call",Copy(negative.L)&&!Shared(negative.L));
        Check("both-are-static-not-native-observations",new[]{positive.L,negative.L}.All(l=>l.Report.Edges.Where(e=>e.Kind is "TableLocalSharedInstanceCandidate" or "TableFormalValueCopyCandidate").All(e=>e.Uncertainties.Contains("NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF")&&e.Uncertainties.Contains("LOCAL_LITERAL_INVOCATION_SYNTAX_ONLY"))));
        Check("no-physical-row-read-write",new[]{positive.Map,negative.Map}.All(m=>m.Graph.Bindings.All(b=>b.CandidateIds.Count==0)));
        var ev=positive.L.Report.Nodes.Where(n=>n.Kind=="TableInstanceActual").SelectMany(n=>n.EvidenceIds).Distinct().ToList();
        var quotes=positive.W.ReadAblEvidenceBatch("probe",Path.Combine(root,"shared/source"),positive.Map.SnapshotId,ev);
        Check("original-call-formal-actual-and-physical-include-citations",quotes.Count==ev.Count&&quotes.Any(q=>q.Text?.Contains("INPUT-OUTPUT TABLE ttNominal BY-REFERENCE")==true)&&quotes.Any(q=>q.Text?.Contains("DEFINE INPUT-OUTPUT PARAMETER TABLE FOR ttNominal")==true)&&quotes.Any(q=>q.Evidence.UnitPath=="shape.i"));
        Check("restart-preserves-exact-contract",Wire.Encode(new Workspace(Path.Combine(root,"shared/state")).DataLineageResults().Single().Result)==Wire.Encode(positive.L));
        foreach(var c in new[]{
            ("remote",caller.Replace("RUN callee.p (","RUN callee.p ON SERVER remoteHandle (",StringComparison.Ordinal),callee),
            ("dynamic",caller.Replace("RUN callee.p (","RUN VALUE(target) (",StringComparison.Ordinal),callee),
            ("bind",caller.Replace("BY-REFERENCE","BIND",StringComparison.Ordinal),callee),
            ("table-handle",caller.Replace("TABLE ttNominal BY-REFERENCE","TABLE-HANDLE originalHandle BY-REFERENCE",StringComparison.Ordinal),callee),
            ("wrong-mode",caller.Replace("INPUT-OUTPUT TABLE","OUTPUT TABLE",StringComparison.Ordinal),callee),
            ("missing-target",caller.Replace("RUN callee.p","RUN absent.p",StringComparison.Ordinal),callee),
            ("formal-reference-invalid",caller,callee.Replace("TABLE FOR ttNominal.","TABLE FOR ttNominal BY-REFERENCE.",StringComparison.Ordinal)),
            ("quoted-formal-option",caller,callee.Replace("TABLE FOR ttNominal.","TABLE FOR ttNominal 'BY-VALUE'.",StringComparison.Ordinal)),
            ("quoted-actual-option",caller.Replace("BY-REFERENCE","'BY-REFERENCE'",StringComparison.Ordinal),callee)}){
            var bad=Analyze(c.Item1,c.Item2,c.Item3);Check(c.Item1+"-no-guessed-instance-or-copy",!Shared(bad.L)&&!Copy(bad.L));
        }
        var noCatalog=Analyze("unpinned",caller,callee,pin:false);Check("unpinned-profile-Pending",Pending(noCatalog.L));
        var distinct=Analyze("distinct-declaration",caller,callee.Replace("{shape.i}","{other.i}",StringComparison.Ordinal),extra:new(){["other.i"]=shape});Check("independent-equal-shapes-not-instance-proof",Pending(distinct.L));
        var files=new Dictionary<string,string>{{"one/shape.i",shape},{"two/shape.i",shape.Replace("Caption AS CHARACTER","Caption AS INTEGER",StringComparison.Ordinal)}};
        var explicitCallee=callee.Replace("{shape.i}","{one/shape.i}",StringComparison.Ordinal);
        var ab=Analyze("propath-ab",caller,explicitCallee,propath:["one","two","."],extra:files);
        var ba=Analyze("propath-ba",caller,explicitCallee,propath:["two","one","."],extra:files);
        Check("include-homonyms-follow-profile-and-occurrence",Shared(ab.L)&&Pending(ba.L)&&ab.Map.ProfileId!=ba.Map.ProfileId);
        var old=Wire.Encode(ab.L);ab.W.Scan(Path.Combine(root,"propath-ab/source"),"probe",ab.W.GetSnapshot(ab.Map.SnapshotId).Profile with{ProPath=["two","one","."]},[".p",".i",".df"]);
        Check("stale-profile-not-current-history-unchanged",ab.W.DataLineageResults().Count==0&&Wire.Encode(ab.W.DataLineageResults(all:true).Single(r=>r.Result.Id==ab.L.Id).Result)==old);
        if(args.Length>2&&!args[2].StartsWith("--",StringComparison.Ordinal)){
            var prior=Path.GetFullPath(args[2]);using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(prior,"shared/report.json")));var saved=Wire.Decode<DataLineageResult>(doc.RootElement.GetProperty("l").GetRawText());
            Check("historical-v11-v4-not-reinterpreted",saved.Version=="data-lineage/4"&&Wire.Encode(new Workspace(Path.Combine(prior,"shared/state")).DataLineageResults(all:true).Single(r=>r.Result.Id==saved.Id).Result)==Wire.Encode(saved));
        }
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,nativeReferenceSeparate=true,acceptsF2=false}));
    }
}
