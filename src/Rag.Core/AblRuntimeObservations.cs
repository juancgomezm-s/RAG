using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace Rag.Core;

// Read-only, opt-in fixture evidence. Not a workspace collection or a trusted execution service.
public sealed record AblRuntimeSource(string Path,string Sha256);
public sealed record AblRuntimeRepository(string Id,string Root);
public sealed record AblRuntimeRun(string Id,int ProcessId,string TraceFile,string TraceSha256,string MarkerFile,string MarkerSha256)
{
    public string? EntryUnitPath { get; init; }
}
public sealed record AblRuntimeManifest(string Version,bool Synthetic,string SnapshotId,long Generation,string ProfileId,
    string NativeSourceRoot,string NativePropath,string RuntimeVersion,List<AblRuntimeSource> Sources,List<AblRuntimeRun> Runs)
{
    public List<AblRuntimeRepository> Repositories { get; init; } = [];
}
public sealed record AblObservedCall(string Caller,string CallerRoutine,int CallerLine,string TargetName,string? TargetUnitPath,
    string Binding,int? Depth,int TraceLine,string TraceSha256,long Utf8Offset,int Utf8Length,string RangeSha256,string Summary,
    bool ReturnObserved)
{
    public string? StaticCallEvidenceId { get; init; }
    public string? CallerRepositoryId { get; init; }
    public string? TargetRepositoryId { get; init; }
    public int? ParentTraceLine { get; init; }
    public string? CallerSourceSha256 { get; init; }
    public string? TargetSourceSha256 { get; init; }
    public string? SourceAnchorState { get; init; }
    public int? OriginalCallerLine { get; init; }
    public int? ReturnTraceLine { get; init; }
    public string? ReturnRangeSha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblInstanceProof? Instance { get; init; }
}
public sealed record AblRuntimeSession(string Id,int ProcessId,string State,List<AblObservedCall> Calls,List<string> Gaps);
public sealed record AblRuntimeReport(string SnapshotId,long Generation,string ProfileId,string State,bool Synthetic,
    string? SelectedRunId,string? RuntimeVersion,string? NativePropathSha256,List<AblRuntimeSession> Runs,string ScopeStatement)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblCapturePreflight? CapturePreflight { get; init; }
    public string? LaboratoryReceiptSha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblRuntimeDossierLink? Dossier { get; init; }
}
public static class AblRuntimeObservations
{
    public const string Scope="Observaciones locales de sesiones sintéticas, subconjunto RUN externo y un hilo. Una entrada acredita esa invocación, no una regla general ni efectos de negocio. Sin entradas admitidas significa evidencia insuficiente, no ausencia de ejecución. El perfil estático cubre el inventario local; el PROPATH nativo adjunto incluye bibliotecas no analizadas. No autentica procedencia empresarial ni equivale a PASOE/TAS.";
    private static readonly Regex Entry=new(@"\bP-(?<pid>\d+)\s+T-(?<thread>\d+)\s+\d+\s+4GL\s+4GLTRACE\s+Run\s+(?<target>[^\s""\[]+)(?:\s+""[^""\r\n]*"")?\s+\[(?<routine>[^\[\]\r\n]+?) - (?<caller>[^\[\]\r\n]+?) @ (?<line>\d+)\]$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static readonly Regex Returned=new(@"\b4GLTRACE\s+Return from Main Block(?:\s+""[^""\r\n]*"")?\s+\[(?<target>[^\[\]\r\n]+)\]$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static readonly Regex TraceIdentity=new(@"\bP-(?<pid>\d+)\s+T-(?<thread>\d+)\s+\d+\s+4GL\s+4GLTRACE\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool Hash(string s)=>s is {Length:64}&&s.All(char.IsAsciiHexDigit);
    private static byte[] Read(string path,int cap){Paths.NoLinks(path);Wire.Require(new FileInfo(path).Length is >0&&new FileInfo(path).Length<=cap,"Evidencia nativa fuera de presupuesto.");var b=File.ReadAllBytes(path);Wire.Require(b.Length<=cap,"Evidencia nativa cambió de tamaño.");return b;}
    private static string RelativeFile(string folder,string path){Wire.Require(Paths.SafeRelative(path),"Ruta de evidencia nativa no relativa.");var full=Paths.Full(Path.Combine(folder,path));Wire.Require(full.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Evidencia fuera del expediente configurado.");return full;}
    public static AblRuntimeReport Read(string? manifestFile,Snapshot snapshot,long generation,string? runId,Workspace? context=null)
    {
        if(manifestFile is null)return new(snapshot.Id,generation,snapshot.Profile.Fingerprint,"NotConfigured",true,runId,null,null,[],Scope);
        manifestFile=Paths.Full(manifestFile);var bytes=Read(manifestFile,65536);
        using var document=System.Text.Json.JsonDocument.Parse(bytes);
        if(document.RootElement.TryGetProperty("version",out var instanceVersion)&&instanceVersion.GetString() is AblInstanceObservations.Version or AblInstanceObservations.SchemaVersion or AblInstanceObservations.CallbackVersion)
            return AblInstanceObservations.Read(manifestFile,bytes,snapshot,generation,runId,context);
        if(document.RootElement.TryGetProperty("version",out var laboratoryVersion)&&laboratoryVersion.GetString()==AblLaboratoryRuns.Version)
            return AblLaboratoryRuns.Read(manifestFile,bytes,snapshot,generation,runId);
        if(document.RootElement.TryGetProperty("version",out var version)&&version.GetString()==AblCapturedEvidence.Version)
            return AblCapturedEvidence.Read(manifestFile,bytes,snapshot,generation,runId,context);
        return ReadNativeBytes(manifestFile,bytes,snapshot,generation,runId);
    }
    internal static AblRuntimeReport ReadNativeBytes(string manifestFile,byte[] manifestBytes,Snapshot snapshot,long generation,string? runId,bool verifiedLaboratory=false)
    {
        AblRuntimeReport Report(string state,List<AblRuntimeSession> runs,string? version=null,string? propath=null)=>new(snapshot.Id,generation,snapshot.Profile.Fingerprint,state,true,runId,version,propath,runs,Scope);
        manifestFile=Paths.Full(manifestFile);var folder=Path.GetDirectoryName(manifestFile)!;
        var m=Wire.Decode<AblRuntimeManifest>(new UTF8Encoding(false,true).GetString(manifestBytes));
        Wire.Require((verifiedLaboratory?m.Version==AblLaboratoryRuns.NativeVersion:m.Version is "abl-runtime-observations/1" or "abl-runtime-observations/2")&&m.Synthetic&&m.SnapshotId==snapshot.Id&&m.Generation==generation&&m.ProfileId==snapshot.Profile.Fingerprint,"Observación ajena a la revisión, generación o perfil seleccionado.");
        Wire.Require(m.Sources is {Count:>0 and <=64}&&m.Runs is {Count:<=8}&&m.Runs.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()==m.Runs.Count,"Expediente nativo fuera de presupuesto o con sesiones duplicadas.");
        Wire.Require(m.RuntimeVersion=="11.7"&&m.NativeSourceRoot is not null&&m.NativePropath is {Length:>0 and <=8192}&&m.NativePropath.Split(',')[0].Equals(m.NativeSourceRoot,StringComparison.OrdinalIgnoreCase),"Contexto nativo ficticio no comprobable.");
        var inventory=snapshot.Entries.Where(e=>!e.IsDirectory&&e.Sha256 is not null).ToDictionary(e=>e.Path,StringComparer.OrdinalIgnoreCase);
        Wire.Require(m.Repositories is not null&&(((m.Version=="abl-runtime-observations/1"||verifiedLaboratory)&&m.Repositories.Count==0)||(m.Version=="abl-runtime-observations/2"&&m.Repositories.Count is >0 and <=8)),"Versión o repositorios nativos incompatibles.");
        var repositories=m.Repositories!;
        Wire.Require(repositories.All(r=>r.Id is {Length:>0 and <=32}&&r.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&Paths.SafeRelative(r.Root)&&r.Root==r.Root.Replace('\\','/').TrimEnd('/'))
            &&repositories.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()==repositories.Count,"Repositorios nativos inválidos o duplicados.");
        if(repositories.Count>0)Wire.Require(inventory.Keys.All(path=>repositories.Count(r=>path.StartsWith(r.Root+"/",StringComparison.OrdinalIgnoreCase))==1)
            &&repositories.All(r=>inventory.Keys.Any(path=>path.StartsWith(r.Root+"/",StringComparison.OrdinalIgnoreCase))),"Cada archivo debe pertenecer a un único repositorio declarado no vacío.");
        string? Repository(string? unit)=>unit is null?null:repositories.SingleOrDefault(r=>unit.StartsWith(r.Root+"/",StringComparison.OrdinalIgnoreCase))?.Id;
        Wire.Require(m.Sources.Select(s=>s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==m.Sources.Count&&m.Sources.Count==inventory.Count,"Manifiesto de fuentes incompleto o duplicado.");
        foreach(var source in m.Sources)
        {
            Wire.Require(Paths.SafeRelative(source.Path)&&Hash(source.Sha256)&&inventory.TryGetValue(source.Path,out var entry)&&entry.Sha256!.Equals(source.Sha256,StringComparison.OrdinalIgnoreCase),"Bytes de fuentes nativas no corresponden a la revisión seleccionada.");
            Wire.Require(Sha(Read(Path.Combine(snapshot.Root,source.Path),65536)).Equals(source.Sha256,StringComparison.OrdinalIgnoreCase),"Fuente seleccionada cambiada desde la observación.");
        }
        string? Unit(string value)
        {
            if(Path.IsPathFullyQualified(value))
            {var prefix=Paths.Full(m.NativeSourceRoot)+Path.DirectorySeparatorChar;if(!value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;value=value[prefix.Length..];}
            value=value.Replace('\\','/');if(inventory.ContainsKey(value))return inventory.Keys.Single(k=>k.Equals(value,StringComparison.OrdinalIgnoreCase));
            // A basename never chooses one of several inventory paths.
            var matches=inventory.Keys.Where(k=>k.EndsWith('/'+value,StringComparison.OrdinalIgnoreCase)).ToArray();return matches.Length==1?matches[0]:null;
        }
        var sessions=new List<AblRuntimeSession>();
        foreach(var run in m.Runs)
        {
            Wire.Require(run.Id.Length is >0 and <=32&&run.Id.All(char.IsAsciiLetterOrDigit)&&run.ProcessId>0&&Hash(run.TraceSha256)&&Hash(run.MarkerSha256),"Identidad de sesión nativa inválida.");
            Wire.Require((m.Version=="abl-runtime-observations/1"&&run.EntryUnitPath is null)||((m.Version=="abl-runtime-observations/2"||verifiedLaboratory)&&run.EntryUnitPath is not null&&inventory.ContainsKey(run.EntryUnitPath)),"Entrada de sesión ajena al inventario o al contrato.");
            var bytes=Read(RelativeFile(folder,run.TraceFile),131072);var markers=Read(RelativeFile(folder,run.MarkerFile),16384);
            Wire.Require(Sha(bytes).Equals(run.TraceSha256,StringComparison.OrdinalIgnoreCase)&&Sha(markers).Equals(run.MarkerSha256,StringComparison.OrdinalIgnoreCase),"Evidencia nativa modificada.");
            var markerText=Encoding.ASCII.GetString(markers);var markerLines=markerText.Replace("\r","").Split('\n');
            var expectedDatabases=verifiedLaboratory?"1":"0";
            Wire.Require(markerLines.Contains("NUM-DBS="+expectedDatabases)&&markerLines.Contains("END-NUM-DBS="+expectedDatabases)&&markerLines.Contains("PROPATH="+m.NativePropath)&&markerLines.Contains("PROVERSION="+m.RuntimeVersion),"La sesión no conserva contexto sin DB y PROPATH declarado (o laboratorio verificado).");
            var calls=new List<AblObservedCall>();var stack=new List<int>();var gaps=new List<string>();var threads=new HashSet<string>();long offset=0;int number=0;var contextIntact=true;
            foreach(var physical in new UTF8Encoding(false,true).GetString(bytes).Split('\n'))
            {
                var line=physical.TrimEnd('\r');number++;Wire.Require(number<=1000,"Traza nativa demasiado extensa.");var identity=TraceIdentity.Match(line);
                if(identity.Success){Wire.Require(int.Parse(identity.Groups["pid"].Value)==run.ProcessId,"Traza de otro proceso; no se mezclan sesiones.");threads.Add(identity.Groups["thread"].Value);Wire.Require(threads.Count==1,"Traza multihilo fuera del alcance de este importador.");}
                var entry=Entry.Match(line);
                if(entry.Success)
                {
                    var caller=Unit(entry.Groups["caller"].Value);var target=entry.Groups["target"].Value;var unit=Unit(target);int sourceLine=int.Parse(entry.Groups["line"].Value);
                    if(caller is null){gaps.Add("Llamador no correlacionado con el inventario en línea "+number);contextIntact=false;offset+=Encoding.UTF8.GetByteCount(physical)+1;continue;}
                    Wire.Require(sourceLine>0&&sourceLine<=100000,"Línea del llamador fuera de alcance.");
                    // Caller and return contexts corroborate a parent. Log order alone never does.
                    if(entry.Groups["routine"].Value!="Main Block")contextIntact=false;
                    int? parent=contextIntact&&stack.Count>0&&calls[stack[^1]].TargetUnitPath==caller?stack[^1]:null;
                    int? depth=!contextIntact?null:stack.Count==0?(run.EntryUnitPath is null||run.EntryUnitPath.Equals(caller,StringComparison.OrdinalIgnoreCase)?1:null):parent is {} p&&calls[p].Depth is {} parentDepth?parentDepth+1:null;
                    if(depth is null)gaps.Add("Nesting no corroborado en línea "+number);
                    var summary=$"Run {target} [{entry.Groups["routine"].Value} - {caller} @ {sourceLine}] (parámetros omitidos)";
                    calls.Add(new(caller,entry.Groups["routine"].Value,sourceLine,target,unit,unit is null?"ObservedNameOnly":"ObservedNameMatchedToInventory",depth,number,run.TraceSha256,offset,Encoding.UTF8.GetByteCount(line),Sha(Encoding.UTF8.GetBytes(line)),summary,false)
                    {CallerRepositoryId=Repository(caller),TargetRepositoryId=Repository(unit),ParentTraceLine=depth is not null&&parent is {} parentIndex?calls[parentIndex].TraceLine:null,
                        CallerSourceSha256=inventory[caller].Sha256,TargetSourceSha256=unit is null?null:inventory[unit].Sha256});stack.Add(calls.Count-1);
                }
                else if(Returned.Match(line) is {Success:true} returned)
                {if(contextIntact&&stack.Count>0&&calls[stack[^1]].TargetUnitPath is {} current&&Unit(returned.Groups["target"].Value)==current){var index=stack[^1];calls[index]=calls[index] with{ReturnObserved=true,ReturnTraceLine=number,ReturnRangeSha256=Sha(Encoding.UTF8.GetBytes(line))};stack.RemoveAt(stack.Count-1);}
                    else if(stack.Count>0){contextIntact=false;gaps.Add("Retorno sin contexto corroborado en línea "+number);}}
                else if(identity.Success&&(line.Contains(" Run ",StringComparison.Ordinal)||line.Contains(" Return from ",StringComparison.Ordinal)))
                {contextIntact=false;gaps.Add("Entrada o retorno no soportado en línea "+number);}
                offset+=Encoding.UTF8.GetByteCount(physical)+1;
            }
            if(stack.Count>0)gaps.Add("Faltan retornos para entradas observadas; no se afirma finalización.");
            sessions.Add(new(run.Id,run.ProcessId,calls.Count==0?"NoObservedCalls":gaps.Count>0?"Partial":"ObservedEntries",calls,gaps));
        }
        Wire.Require(runId is null||sessions.Any(s=>s.Id==runId),"Sesión nativa no declarada.");
        return Report(sessions.Count==0?"NoRuns":"Available",runId is null?sessions.Select(s=>s with{Calls=[]}).ToList():sessions.Where(s=>s.Id==runId).ToList(),m.RuntimeVersion,Wire.Hash(m.NativePropath));
    }
}
