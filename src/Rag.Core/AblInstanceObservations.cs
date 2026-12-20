using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

public sealed record AblInstrumentedSource(string Path, AblQueryArtifact Executed, List<int> OriginalLines);
public sealed record AblInstanceSite(string Caller, string Target, string Routine, string Receiver,
    int OriginalLine, int ExecutedLine, int NativeLine, int CreationNativeLine,
    AblQueryArtifact DebugListing, AblQueryArtifact Preprocess);
public sealed record AblInstanceSession(string Id, int ProcessId, int ThreadId, string ExecutionId,
    AblQueryArtifact Trace, AblQueryArtifact Markers);
public sealed record AblInstancePacket(string Version, string SnapshotId, long Generation, string ProfileId,
    AblQueryArtifact Receipt, AblQueryArtifact Hashes, List<AblInstrumentedSource> Sources,
    AblInstanceSite Site, List<AblInstanceSession> Sessions)
{
    public string? DossierId {get;init;}
    public string? DossierSealSha256 {get;init;}
}
public sealed record AblRuntimeDossierLink(string DossierId, string DossierSealSha256, string ReportSha256,
    string CheckpointId, int StaticCompletedStages, int LaboratoryDispatches, int LaboratoryDatasetReferences,
    string SemanticState)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? CompatibleNativeSchemas {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? EffectiveBufferMaps {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ObservedAccumulators {get;init;}
}
public sealed record AblInstanceStage(string Kind, int TraceLine, long Utf8Offset, int Utf8Length, string Sha256);
public sealed record AblInstanceProof(string ExecutionId, string OwnerInstance, string ReceiverInstance,
    string CreationOwnerInstance, string ReceiverDeclarationId, string DatasetInstance, string DatasetObservation,
    List<AblInstanceStage> Stages)
{
    public AblObservedDataset? Dataset {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblObservedCallback>? Callbacks {get;init;}
}

// Separate from zero-database v1/v2 and the older external-RUN laboratory contract.
// Integrity of a host-selected, instrumented laboratory capture is not signed provenance.
public static class AblInstanceObservations
{
    public const string Version = "abl-instance-laboratory/1";
    public const string SchemaVersion = "abl-instance-laboratory/2";
    public const string CallbackVersion = "abl-instance-laboratory/3";
    public const string Scope = "Ejecución instrumentada de laboratorio OpenEdge 11.7, -RO -1 según recibo local. " +
        "Identidades efímeras sólo dentro de esta ejecución; no prueban identidad estática, orden general, reglas, lecturas, escrituras ni callbacks. " +
        "La proyección conserva las líneas originales y declara el derivado ejecutado con instrumentación y controles adicionales; no afirma equivalencia de programas. " +
        "Huellas no autentican al custodio. Sin aceptación F2 ni equivalencia PASOE/TAS. DATASET y mapas de fuentes siguen siendo gates separados.";
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly Regex Prefix = Rx(@"^\[[^\]\r\n]+\] P-(?<pid>\d+) T-(?<tid>\d+) \d+ 4GL (?<body>.+)$");
    static readonly Regex Probe = Rx(@"^RAGOBS\s+RAGOBS\|(?<phase>created|before|enter|after)\|(?<owner>\d+)\|(?<receiver>\d+)(?:\|(?<dataset>\d+))?$");
    static Regex Rx(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    static bool Hash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);
    static void Need([DoesNotReturnIf(false)] bool value) => Wire.Require(value,
        "Observación de instancia no verificable: contexto, derivación, sesión, ancla u orden incompletos o incompatibles.");
    static void Unique(JsonElement value)
    {
        if(value.ValueKind == JsonValueKind.Object) { var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var p in value.EnumerateObject()) { Need(names.Add(p.Name)); Unique(p.Value); } }
        else if(value.ValueKind == JsonValueKind.Array) foreach(var item in value.EnumerateArray()) Unique(item);
    }
    static T Decode<T>(byte[] bytes) { using var j = JsonDocument.Parse(bytes); Unique(j.RootElement); return Wire.Decode<T>(Utf8.GetString(bytes)); }
    static byte[] Artifact(string folder, AblQueryArtifact item, int cap = 262144, bool allowEmpty=false)
    {
        Need(item is not null && Paths.SafeRelative(item.File) && !item.File.Contains(':') && Hash(item.Sha256));
        var path = Paths.Full(Path.Combine(folder, item!.File)); Need(path != folder && Paths.Within(path, folder)); Paths.NoLinks(path);
        var info = new FileInfo(path); Need(info.Exists && (allowEmpty || info.Length>0) && info.Length <= cap);
        var bytes = File.ReadAllBytes(path); Need(bytes.Length <= cap && Sha(bytes).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase)); return bytes;
    }
    sealed record ProcessReceipt(string Label, int Pid, int Exit, bool Closed, List<string> Arguments);
    sealed record Receipt(string Version, string Root, string Source, bool Instrumented, bool TestHooks, string OracleSha256,
        string ExeSha256, string FileVersion, List<ProcessReceipt> Processes, bool Live5079Touched, bool AcceptsF2, string Status);
    sealed record FileHash(string File, string Sha256);
    sealed record Event(string Phase, string Owner, string Receiver, string Dataset, int Line);

    internal static AblRuntimeReport Read(string file, byte[] bytes, Snapshot snapshot, long generation, string? runId, Workspace? workspace, bool retainAllCalls = false)
    {
        Need(workspace is not null); var folder = Path.GetDirectoryName(file)!; var p = Decode<AblInstancePacket>(bytes);
        var withCallbacks=p.Version==CallbackVersion;var withSchema=p.Version==SchemaVersion||withCallbacks;
        Need((p.Version == Version || withSchema) && p.SnapshotId == snapshot.Id && p.Generation == generation && p.ProfileId == snapshot.Profile.Fingerprint
            && !snapshot.IsPartial && snapshot.Profile.LanguageVersion == "11.7" && snapshot.Profile.EncodingName == "iso-8859-1"
            && snapshot.Profile.ProPath is not null && snapshot.Profile.ProPath.SequenceEqual(new[]{"."}) && snapshot.Profile.Defines is {Count:0} && Hash(snapshot.Profile.SchemaVersion));
        Need(Hash(p.DossierId) && Hash(p.DossierSealSha256));
        var dossier=workspace!.ReadRuleIngestion(p.DossierId!);
        Need(dossier.SnapshotId==snapshot.Id && dossier.Generation==generation && dossier.ProfileId==p.ProfileId
            && dossier.Report is not null && dossier.ReportSha256 is not null && Wire.Hash(Wire.Encode(dossier))==p.DossierSealSha256);
        var discovery=workspace.ShowDiscovery(dossier.DiscoveryPlanId);
        Need(discovery.Current && discovery.Checkpoint is not null && discovery.Checkpoint.Id==dossier.CheckpointId);
        var receiptBytes = Artifact(folder, p.Receipt, 65536); var receipt = Decode<Receipt>(receiptBytes);
        Need(receipt.Version == (withCallbacks?"prodataset-instrumented-lab/3":withSchema?"prodataset-instrumented-lab/2":"prodataset-instrumented-lab/1") && receipt.Status == "Captured" && receipt.Instrumented && receipt.TestHooks
            && receipt.Source == "installed Sports2000" && !receipt.Live5079Touched && !receipt.AcceptsF2 && receipt.FileVersion == "11.7.0.1388"
            && receipt.ExeSha256 == AblLaboratoryRuns.CompilerSha256 && Paths.Full(receipt.Root) == folder);
        var hashes = Decode<List<FileHash>>(Artifact(folder, p.Hashes, 65536));
        Need(hashes is {Count: >0 and <=128} && hashes.All(h => Paths.SafeRelative(h.File.Replace('\\','/')) && !h.File.Contains(':') && Hash(h.Sha256))
            && hashes.Select(h => h.File.Replace('\\','/')).Distinct(StringComparer.OrdinalIgnoreCase).Count() == hashes.Count);
        var pins = hashes.ToDictionary(h => h.File.Replace('\\','/'), h => h.Sha256, StringComparer.OrdinalIgnoreCase);
        foreach(var required in new[]{"capture/isolated.pf","capture/isolated.ini","capture/compile.txt","source/qa-driver.p"})Need(pins.ContainsKey(required));
        byte[] Pinned(AblQueryArtifact a, int cap = 262144) { Need(pins.TryGetValue(a.File.Replace('\\','/'), out var hash) && hash == a.Sha256); return Artifact(folder,a,cap); }
        // Check every compiled/executed artifact in the original capture inventory, not only the displayed trace.
        foreach(var h in hashes) _ = Artifact(folder,new(h.File.Replace('\\','/'),h.Sha256),1048576,allowEmpty:true);
        Need(receipt.Processes is {Count: >0 and <=16} && receipt.Processes.All(r => r.Pid > 0 && r.Closed && r.Exit == 0)
            && receipt.Processes.Select(r => r.Label).Distinct().Count() == receipt.Processes.Count);
        var compile=receipt.Processes.SingleOrDefault(r=>r.Label=="compile");
        Need(compile is not null && compile.Arguments.SequenceEqual(new[]{"-b","-basekey","INI","-ininame",Path.Combine(folder,"capture","isolated.ini"),
            "-pf",Path.Combine(folder,"capture","isolated.pf"),"-T",Path.Combine(folder,"capture","temp"),"-db",Path.Combine(folder,"db","sports2000"),
            "-ld","sports2000","-RO","-1","-p",Path.Combine(folder,"source","qa-compile.p")}));
        Need(Encoding.ASCII.GetString(Pinned(new("capture/isolated.pf",pins["capture/isolated.pf"]),16384)).Trim()=="-cpinternal ISO8859-1 -cpstream ISO8859-1 -cpcoll Basic -cpcase Basic");
        var inventory = snapshot.Entries.Where(e => !e.IsDirectory && e.Sha256 is not null).ToDictionary(e => e.Path, StringComparer.Ordinal);
        Need(inventory.Values.Any(e=>e.Sha256==snapshot.Profile.SchemaVersion && e.Path.EndsWith(".df",StringComparison.OrdinalIgnoreCase)));
        Need(p.Sources is {Count: >0 and <=32} && p.Sources.Count == inventory.Count && p.Sources.Select(s => s.Path).Distinct().Count() == p.Sources.Count);
        var original = new Dictionary<string,string[]>(); var executed = new Dictionary<string,string[]>(); var sourceContent=new Dictionary<string,byte[]>();
        foreach(var source in p.Sources)
        {
            Need(inventory.TryGetValue(source.Path,out var entry) && source.Executed.File == "source/" + source.Path);
            var sourceBytes = Artifact(snapshot.Root,new(source.Path,entry!.Sha256!),65536);
            var before = Encoding.Latin1.GetString(sourceBytes).Replace("\r","").Split('\n');
            var after = Encoding.Latin1.GetString(Pinned(source.Executed,65536)).Replace("\r","").Split('\n');
            Need(before.Length <= 5000 && after.Length <= 6000 && source.OriginalLines.Count == before.Length);
            int last = 0;
            for(int i=0;i<before.Length;i++) { var n=source.OriginalLines[i]; Need(n > last && n <= after.Length && before[i] == after[n-1]); last=n; }
            original.Add(source.Path,before); executed.Add(source.Path,after); sourceContent.Add(source.Path,sourceBytes);
        }
        var site=p.Site; Need(site is not null && original.ContainsKey(site.Caller) && original.ContainsKey(site.Target)
            && site.OriginalLine > 0 && site.OriginalLine <= original[site.Caller].Length
            && site.NativeLine > 0 && site.CreationNativeLine > 0 && site.ExecutedLine > 0
            && site.DebugListing.File == "capture/"+site.Caller+".debug" && site.Preprocess.File == "capture/"+site.Caller+".pre"
            && new[]{site.Routine,site.Receiver}.All(n => n is {Length: >0 and <=64} && n.All(c => char.IsAsciiLetterOrDigit(c) || c=='_')));
        foreach(var required in new[]{"capture/"+Path.ChangeExtension(site.Caller,"r"),"capture/"+Path.ChangeExtension(site.Target,"r"),"capture/qa-driver.r",
            "capture/"+site.Caller+".xref","capture/"+site.Target+".pre","capture/"+site.Target+".debug","capture/"+site.Target+".xref","capture/isolated.ini"})Need(pins.ContainsKey(required));
        var compileLines=new List<string>{site.Target+"|ERROR=no",site.Caller+"|ERROR=no","qa-driver.p|ERROR=no"};
        if(withSchema){compileLines.Add("qa-dataset-probe.p|ERROR=no");foreach(var required in new[]{"source/qa-dataset-probe.p","capture/qa-dataset-probe.r","capture/qa-dataset-probe.p.pre","capture/qa-dataset-probe.p.debug","capture/qa-dataset-probe.p.xref"})Need(pins.ContainsKey(required));
            Need(pins["source/qa-dataset-probe.p"]=="e15386e36770553b7525d1b9ac67cf1f753d7bd3319ba6ad7edff1a5aa0bd01c");}
        compileLines.Add("COMPLETE=YES");
        Need(Encoding.ASCII.GetString(Pinned(new("capture/compile.txt",pins["capture/compile.txt"]),16384)).Replace("\r","").TrimEnd('\n').Split('\n').SequenceEqual(compileLines));
        var unit=workspace!.DynamicUnits().SingleOrDefault(u=>u.Current && u.Result.SnapshotId==snapshot.Id && u.Result.Generation==generation
            && u.Result.ProfileId==p.ProfileId && u.Result.UnitPath==site.Caller)?.Result;
        Need(unit is not null && unit.Analysis.ReceiverScopes is {RuntimeVerified:false});
        var callerBytes=sourceContent[site.Caller];
        var calls=unit!.Analysis.Calls.Where(c=>c.Kind=="RunHandle" && callerBytes.Take((int)c.Location.ByteOffset).Count(b=>b==10)+1==site.OriginalLine).ToList();
        Need(calls.Count==1); var call=calls[0];
        var receiver=unit.Analysis.Expressions.Single(e=>e.Id==call.ReceiverExpressionId);
        Need(receiver.Symbol?.Equals(site.Receiver,StringComparison.OrdinalIgnoreCase)==true && receiver.DeclarationId is not null
            && unit.Analysis.ReceiverScopes!.Bindings.Any(b=>b.DeclarationId==receiver.DeclarationId && b.UseLocation==receiver.Location));
        var originalLine=original[site.Caller][site.OriginalLine-1];
        Need(Rx(@"^\s*RUN\s+"+Regex.Escape(site.Routine)+@"\s+IN\s+"+Regex.Escape(site.Receiver)+@"\s*\(").IsMatch(originalLine));
        var projection=p.Sources.Single(s=>s.Path==site.Caller);
        Need(projection.OriginalLines[site.OriginalLine-1]==site.ExecutedLine && executed[site.Caller][site.ExecutedLine-1]==originalLine);
        var listing=Encoding.Latin1.GetString(Pinned(site.DebugListing)).Replace("\r","").Split('\n');
        string DebugLine(int n) { var matches=listing.Select(l=>Rx(@"^\s*(?<n>\d+)   (?<text>.*)$").Match(l)).Where(m=>m.Success && int.Parse(m.Groups["n"].Value)==n).ToList(); Need(matches.Count==1); return matches[0].Groups["text"].Value; }
        Need(DebugLine(site.NativeLine)==originalLine);
        var createLine=DebugLine(site.CreationNativeLine);
        Need(Rx(@"^\s*RUN\s+"+Regex.Escape(site.Target)+@"\s+PERSISTENT\s+SET\s+"+Regex.Escape(site.Receiver)+@"\s*\.\s*$").IsMatch(createLine)
            && original[site.Caller].Count(l=>l==createLine)==1);
        var preprocess=Encoding.Latin1.GetString(Pinned(site.Preprocess)).Replace("\r","").Split('\n');
        Need(preprocess.Count(l=>l==originalLine)==1 && preprocess.Count(l=>l==createLine)==1);
        // A copied label is not an identity probe. Check the actual instrumented expressions.
        var actual=executed[site.Caller];
        string Log(string phase,string owner,string instance,string? dataset=null)=>"LOG-MANAGER:WRITE-MESSAGE(\"RAGOBS|"+phase+"|\" + STRING("+owner+") + \"|\" + STRING("+instance+")"+
            (dataset is null?"":" + \"|\" + STRING(DATASET "+dataset+":HANDLE)")+",\"RAGOBS\").";
        Need(actual.Count(l=>l.Trim()==Log("created","THIS-PROCEDURE",site.Receiver))==1);
        var datasetMatch=Rx(@"^\s*INPUT-OUTPUT DATASET (?<name>[A-Za-z_][A-Za-z0-9_]*) BY-REFERENCE\)\.\s*$").Match(original[site.Caller].ElementAtOrDefault(site.OriginalLine)??"");
        Need(datasetMatch.Success); var dataset=datasetMatch.Groups["name"].Value;
        Need(site.ExecutedLine>=2 && site.ExecutedLine+2<actual.Length && actual[site.ExecutedLine-2].Trim()==Log("before","THIS-PROCEDURE",site.Receiver,dataset)
            && actual[site.ExecutedLine+1].Trim()==Log("after","THIS-PROCEDURE",site.Receiver,dataset));
        Need(executed[site.Target].Count(l=>l.Trim()==Log("enter","SOURCE-PROCEDURE","THIS-PROCEDURE",dataset))==1);
        Need(p.Sessions is {Count: >0 and <=8} && p.Sessions.Select(s=>s.Id).Distinct().Count()==p.Sessions.Count
            && p.Sessions.Select(s=>s.ExecutionId).Distinct().Count()==p.Sessions.Count && (runId is null || p.Sessions.Any(s=>s.Id==runId)));
        var result=new List<AblRuntimeSession>(); string? nativePropath=null;int dispatchCount=0,datasetCount=0,schemaCount=0,mapCount=0,callbackCount=0;
        foreach(var session in p.Sessions)
        {
            Need(session.Id is {Length: >0 and <=32} && session.Id.All(char.IsAsciiLetterOrDigit) && session.ThreadId>0 && Hash(session.ExecutionId));
            var proc=receipt.Processes.SingleOrDefault(r=>r.Label==session.Id); Need(proc is not null && proc.Pid==session.ProcessId);
            var argv=proc!.Arguments;
            var paramIndex=argv.IndexOf("-param"); Need(paramIndex>=0 && paramIndex+1<argv.Count);
            Need(argv.SequenceEqual(new[]{"-b","-basekey","INI","-ininame",Path.Combine(folder,"capture","isolated.ini"),"-pf",Path.Combine(folder,"capture","isolated.pf"),
                "-T",Path.Combine(folder,"capture","temp"),"-db",Path.Combine(folder,"db","sports2000"),"-ld","sports2000","-RO","-1","-p","qa-driver.r","-param",argv[paramIndex+1],
                "-clientlog",Path.Combine(folder,"capture",session.Id+".trace.log"),"-logginglevel","3","-logentrytypes","4GLTrace:3,4GLMessages"})
                && session.Trace.File=="capture/"+session.Id+".trace.log" && session.Markers.File=="capture/markers-"+session.Id+".txt");
            var trace=Pinned(session.Trace); var marker=Encoding.ASCII.GetString(Pinned(session.Markers,16384)).Replace("\r","").Split('\n');
            Need(marker.Count(l=>l=="NUM-DBS=1")==1 && marker.Count(l=>l=="END-NUM-DBS=1")==1 && marker.Count(l=>l=="COMPLETE=YES")==1
                && marker.Count(l=>l=="PROVERSION=11.7")==1 && marker.Count(l=>l.StartsWith("PROPATH=",StringComparison.Ordinal))==1);
            var propath=marker.Single(l=>l.StartsWith("PROPATH=",StringComparison.Ordinal))[8..];
            Need(propath.Split(',').Length<=64 && propath.StartsWith(Path.Combine(folder,"source")+","+Path.Combine(folder,"capture")+",",StringComparison.Ordinal));
            Need(nativePropath is null || nativePropath==propath); nativePropath=propath;
            string? outerHandle=null;
            var outerMarkers=marker.Where(l=>l.StartsWith("CALLER-DATASET=",StringComparison.Ordinal)).ToList();
            var driver=Encoding.Latin1.GetString(Pinned(new("source/qa-driver.p",pins["source/qa-driver.p"]),65536));
            if(outerMarkers.Count==1 && Rx(@"^CALLER-DATASET=\d+$").IsMatch(outerMarkers[0])
                && driver.Contains("\"CALLER-DATASET=\" STRING(DATASET "+dataset+":HANDLE) SKIP.",StringComparison.Ordinal))outerHandle=outerMarkers[0][15..];
            Need(AblQueryObservations.ExecutionKey(trace)==session.ExecutionId);
            var physicalLines=Utf8.GetString(trace).Split('\n');
            var lines=(physicalLines[^1].Length==0?physicalLines[..^1]:physicalLines).Select(l=>l.TrimEnd('\r')).ToArray();
            Need(lines.Length is >0 and <=1000 && lines.All(l=>l.Length>0 && !l.Contains('\r')));
            var bodies=new List<string>(); foreach(var line in lines) { var match=Prefix.Match(line);
                Need(match.Success && int.Parse(match.Groups["pid"].Value)==session.ProcessId && int.Parse(match.Groups["tid"].Value)==session.ThreadId); bodies.Add(match.Groups["body"].Value); }
            Need(bodies[0].StartsWith("-- Logging level set to =",StringComparison.Ordinal));
            AblInstanceStage Stage(string kind,int index) {
                // Locate against original bytes, preserving CRLF/LF exactly.
                var physical=Utf8.GetString(trace).Split('\n'); var start=0;for(int i=0;i<index;i++)start+=Utf8.GetByteCount(physical[i])+1;
                return new(kind,index+1,start,Utf8.GetByteCount(lines[index]),Sha(Utf8.GetBytes(lines[index]))); }
            var creation=new Dictionary<string,(Event Event,int Run,int Return)>(); var accepted=new List<AblObservedCall>(); Event? pending=null; int dispatch=-1,entry=-1;
            var runPattern=Rx(@"^4GLTRACE\s+Run "+Regex.Escape(site.Routine)+" in "+Regex.Escape(site.Target)+@"(?: ""[^""\r\n]*"")? \["+Regex.Escape(site.Routine)+" - "+Regex.Escape(site.Caller)+" @ "+site.NativeLine+@"\]$");
            var returnPattern=Rx(@"^4GLTRACE\s+Return from "+Regex.Escape(site.Routine)+@"(?: ""[^""\r\n]*"")? \["+Regex.Escape(site.Target)+@"\]$");
            var creationPattern=Rx(@"^4GLTRACE\s+Run "+Regex.Escape(site.Target)+@" PERSIST \[Main Block - "+Regex.Escape(site.Caller)+" @ "+site.CreationNativeLine+@"\]$");
            for(int i=0;i<bodies.Count;i++)
            {
                var match=Probe.Match(bodies[i]); if(!match.Success) { Need(!bodies[i].StartsWith("RAGOBS",StringComparison.Ordinal) || bodies[i].Trim()=="RAGOBS         ?"); continue; }
                var e=new Event(match.Groups["phase"].Value,match.Groups["owner"].Value,match.Groups["receiver"].Value,match.Groups["dataset"].Value,i);
                Need(ulong.TryParse(e.Owner,out var ownerValue)&&ownerValue>0 && ulong.TryParse(e.Receiver,out var receiverValue)&&receiverValue>0
                    && (e.Dataset.Length==0 || ulong.TryParse(e.Dataset,out var datasetValue)&&datasetValue>0));
                if(e.Phase=="created") {
                    int createdAt=i-2;
                    if(withSchema){var candidates=Enumerable.Range(Math.Max(0,i-12),Math.Min(12,i)).Where(n=>creationPattern.IsMatch(bodies[n])).ToList();Need(candidates.Count>0);createdAt=candidates[^1];
                        Need(bodies.Skip(createdAt+1).Take(i-createdAt-2).Count(b=>b.Contains("4GLTRACE       Run ",StringComparison.Ordinal))==1
                            &&bodies[createdAt+1].Contains("Run qa-dataset-probe.p ",StringComparison.Ordinal));}
                    Need(pending is null && e.Dataset.Length==0 && i>=2 && creationPattern.IsMatch(bodies[createdAt])
                    && bodies[i-1]=="4GLTRACE       Return from Main Block ["+site.Target+"]" && !creation.ContainsKey(e.Receiver)); creation.Add(e.Receiver,(e,createdAt,i-1)); }
                else if(e.Phase=="before") { Need(pending is null && e.Dataset.Length>0 && creation.ContainsKey(e.Receiver) && creation.Values.Any(c=>c.Event.Owner==e.Owner)
                    && i+2<bodies.Count && runPattern.IsMatch(bodies[i+1])); pending=e; dispatch=i+1; entry=-1; }
                else if(e.Phase=="enter") { Need(pending is not null && i==dispatch+1 && entry<0 && e.Owner==pending.Owner && e.Receiver==pending.Receiver && e.Dataset==pending.Dataset); entry=i; }
                else {
                    Need(pending is not null && entry>0 && i>entry && returnPattern.IsMatch(bodies[i-1]) && e.Owner==pending.Owner && e.Receiver==pending.Receiver && e.Dataset==pending.Dataset
                        && !bodies.Skip(entry+1).Take(i-entry-2).Any(b=>runPattern.IsMatch(b)));
                    var made=creation[e.Receiver]; string Identity(string value)=>Wire.Hash(session.ExecutionId+"|"+session.Trace.Sha256+"|"+session.ProcessId+"|"+value);
                    var proof=new AblInstanceProof(session.ExecutionId,Identity(e.Owner),Identity(e.Receiver),Identity(made.Event.Owner),receiver.DeclarationId!,Identity(e.Dataset),
                        "EqualInstrumentedHandlesDuringCallOnly; formal/shape/copy contract pending",
                        [Stage("CreationRun",made.Run),Stage("CreationReturn",made.Return),Stage("CreationProbe",made.Event.Line),Stage("BeforeDispatch",pending!.Line),Stage("NativeDispatch",dispatch),Stage("CalleeEntry",entry),Stage("NativeReturn",i-1),Stage("AfterDispatch",i)]);
                    var ownerHeaders=original[site.Caller].Select((l,n)=>(Line:l,N:n)).Where(x=>Rx(@"^\s*PROCEDURE\s+"+Regex.Escape(site.Routine)+@"\s*:\s*$").IsMatch(x.Line)).ToList();
                    var outerByValue=ownerHeaders.Count==1 && ownerHeaders[0].N+2<site.OriginalLine-1
                        && Rx(@"^\s*DEFINE\s+OUTPUT\s+PARAMETER\s+DATASET\s+FOR\s+"+Regex.Escape(dataset)+@"\s+BY-VALUE\.\s*$").IsMatch(original[site.Caller][ownerHeaders[0].N+2]);
                    var datasetProof=AblObservedDatasets.Bind(site,dataset,original,sourceContent,Identity(e.Dataset),outerHandle is null?null:Identity(outerHandle),outerByValue);
                    if(datasetProof is not null && !AblObservedDatasets.NativeFormalMatches(Pinned(new("capture/"+site.Target+".pre",pins["capture/"+site.Target+".pre"])),datasetProof))datasetProof=null;
                    if(datasetProof is not null && outerHandle is not null)datasetProof=datasetProof with{OuterMarkerSha256=session.Markers.Sha256,OuterDriverSha256=pins["source/qa-driver.p"]};
                    proof=proof with{Dataset=datasetProof};
                    var stage=proof.Stages[4]; accepted.Add(new(site.Caller,site.Routine,site.NativeLine,site.Routine,site.Target,"ObservedInstrumentedInstanceOnly",null,dispatch+1,session.Trace.Sha256,
                        stage.Utf8Offset,stage.Utf8Length,stage.Sha256,"RUN por handle: creación, entrada, dispatch y retorno correlacionados; parámetros omitidos.",true)
                        {OriginalCallerLine=site.OriginalLine,SourceAnchorState="InstrumentedProjectionDebugPreprocess",CallerSourceSha256=inventory[site.Caller].Sha256,
                            TargetSourceSha256=inventory[site.Target].Sha256,ReturnTraceLine=i,ReturnRangeSha256=proof.Stages[6].Sha256,Instance=proof}); pending=null;
                }
            }
            Need(pending is null && accepted.Count<=64 && bodies.Count(b=>runPattern.IsMatch(b))==accepted.Count);
            Need(!bodies.Any(b=>b.StartsWith("RAGOBS",StringComparison.Ordinal)&&b.Trim()=="RAGOBS         ?") || accepted.Count==0 && creation.Count==0);
            if(withSchema){for(int c=0;c<accepted.Count;c++){var observed=accepted[c];Need(observed.Instance?.Dataset is not null);
                var schema=AblDatasetSchemaObservations.Read(observed,site,dataset,session.Id,trace,snapshot,workspace,unit.Analysis.ReceiverScopes!.IncludeMapId,pins,Pinned,
                    value=>Wire.Hash(session.ExecutionId+"|"+session.Trace.Sha256+"|"+session.ProcessId+"|"+value));
                accepted[c]=observed with{Instance=observed.Instance! with{Dataset=observed.Instance!.Dataset! with{Schema=schema}}};}}
            if(withCallbacks){for(int c=0;c<accepted.Count;c++){var callbacks=AblCallbackObservations.Read(accepted[c],site,sourceContent[site.Target],Pinned(new("source/"+site.Target,pins["source/"+site.Target]),65536),trace,
                    value=>Wire.Hash(session.ExecutionId+"|"+session.Trace.Sha256+"|"+session.ProcessId+"|"+value));
                accepted[c]=accepted[c] with{Instance=accepted[c].Instance! with{Callbacks=callbacks}};}
                Need(lines.Count(l=>l.Contains(" RAGCB ",StringComparison.Ordinal))==accepted.Sum(c=>c.Instance!.Callbacks!.Sum(b=>b.Terms+2)));}
            else Need(!lines.Any(l=>l.Contains(" RAGCB ",StringComparison.Ordinal)));
            var gaps=withSchema?new List<string>{"StaticHandleIdentityUnknown","StaticDatasetContractsStillPending","PhysicalReadWriteAttributionUnverified",withCallbacks?"EventTriggerMechanismUnverified":"CallbacksNotAdmitted"}
                :new List<string>{"StaticHandleIdentityUnknown","DatasetContractPending","SourceMapAndCallbacksPending"};
            if(accepted.Count==0)gaps.Add("NoCompletedInstrumentedDispatch; no equivale a cero filas ni a ausencia de llamadas");
            dispatchCount+=accepted.Count;datasetCount+=accepted.Count(c=>c.Instance?.Dataset is not null);
            schemaCount+=accepted.Count(c=>c.Instance?.Dataset?.Schema?.State=="CompatibleNativeCompiledSchema");mapCount+=accepted.Sum(c=>c.Instance?.Dataset?.Schema?.SourceMaps.Count??0);
            callbackCount+=accepted.Sum(c=>c.Instance?.Callbacks?.Count??0);
            result.Add(new(session.Id,session.ProcessId,accepted.Count>0?"ObservedInstrumentedDispatch":"NoObservedDispatch",runId is null&&!retainAllCalls?[]:accepted,gaps));
        }
        // Recheck sources after artifact validation; caller revalidates authorization/configuration too.
        foreach(var source in p.Sources) _=Artifact(snapshot.Root,new(source.Path,inventory[source.Path].Sha256!),65536);
        Need(workspace.DynamicUnits().Any(u=>u.Current && u.Result.Id==unit.Id));
        Need(Wire.Hash(Wire.Encode(workspace.ReadRuleIngestion(dossier.Id)))==p.DossierSealSha256);
        return new(snapshot.Id,generation,p.ProfileId,"Available",true,runId,"11.7",Wire.Hash(nativePropath!),runId is null?result:result.Where(r=>r.Id==runId).ToList(),Scope+(withSchema?" La extensión contrasta firma compilada y mapa efectivo por separado; no atribuye lecturas físicas." : "")+(withCallbacks?" La acumulación temporal se admite sólo con entrada/términos/efecto/retorno dentro del padre; no por registro." : ""))
            {LaboratoryReceiptSha256=Sha(receiptBytes),Dossier=new(dossier.Id,p.DossierSealSha256!,dossier.ReportSha256!,dossier.CheckpointId!,discovery.Checkpoint!.CompletedStages,
                dispatchCount,datasetCount,"Static report unchanged; no automatic traversal, callback or rule closure")
                {CompatibleNativeSchemas=withSchema?schemaCount:null,EffectiveBufferMaps=withSchema?mapCount:null,ObservedAccumulators=withCallbacks?callbackCount:null}};
    }
}
