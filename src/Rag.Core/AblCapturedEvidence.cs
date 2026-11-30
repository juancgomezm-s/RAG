using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Rag.Core;

// Read-only companion to the existing synthetic native trace contract. Never reads reference answers.
public sealed record AblCapturedArtifact(string File,string Sha256);
public sealed record AblCapturedReference(string ProtocolId,string Sha256,bool IndependentCustodianDeclared,string CustodianDeclaration);
public sealed record AblCapturedPacket(string Version,AblCapturedArtifact RuntimeManifest,AblCapturedArtifact EffectivePropath,AblCapturedReference? Reference);
public sealed record AblCaptureCheck(string Key,string State,string Detail);
public sealed record AblCapturePreflight(string Version,string State,bool RuntimeConsumed,int PropathEntries,int UnanalyzedPropathEntries,
    string? RuntimeManifestSha256,string? EffectivePropathSha256,string? ProtocolId,List<AblCaptureCheck> Checks)
{
    public bool ReservedReferenceRead => false;
    public bool IndependenceAuthenticated => false;
    public bool RepresentativeCorpusAuthenticated => false;
    public bool AuthorizesExecution => false;
    public bool AcceptsF2 => false;
}
public static class AblCapturedEvidence
{
    public const string Version="abl-captured-evidence/1";
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    private static string Sha(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
    private static void Unique(JsonElement e)
    {
        if(e.ValueKind==JsonValueKind.Object){var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(var p in e.EnumerateObject()){Wire.Require(keys.Add(p.Name),"Claves duplicadas en paquete.");Unique(p.Value);}}
        if(e.ValueKind==JsonValueKind.Array)foreach(var item in e.EnumerateArray())Unique(item);
    }
    private static byte[] Artifact(string folder,AblCapturedArtifact? artifact,int cap)
    {
        Wire.Require(artifact is not null&&Hash(artifact.Sha256)&&Paths.SafeRelative(artifact.File)&&!artifact.File.Contains(':'),"Localizador o huella inválidos.");
        var path=Paths.Full(Path.Combine(folder,artifact!.File));Wire.Require(Paths.Within(path,folder),"Archivo fuera del paquete.");
        Paths.NoLinks(path);Wire.Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"Archivo enlazado no admitido.");
        Wire.Require(new FileInfo(path).Length is >0&&new FileInfo(path).Length<=cap,"Archivo fuera de presupuesto.");
        var bytes=System.IO.File.ReadAllBytes(path);Wire.Require(bytes.Length<=cap&&Sha(bytes).Equals(artifact.Sha256,StringComparison.OrdinalIgnoreCase),"Huella no coincide.");return bytes;
    }
    public static AblRuntimeReport Read(string file,byte[] bytes,Snapshot snapshot,long generation,string? runId,Workspace? context)
    {
        var checks=new List<AblCaptureCheck>();AblCapturedPacket? packet=null;var count=0;var extra=0;var stage="packet";
        AblRuntimeReport Finish(AblRuntimeReport? report,string state)=>
            (report??new AblRuntimeReport(snapshot.Id,generation,snapshot.Profile.Fingerprint,"CaptureUnavailable",true,runId,null,null,[],AblRuntimeObservations.Scope))
            with{CapturePreflight=new(Version,state,report is not null,count,extra,packet?.RuntimeManifest?.Sha256,packet?.EffectivePropath?.Sha256,packet?.Reference?.ProtocolId,checks)};
        try
        {
            using var json=JsonDocument.Parse(bytes);Unique(json.RootElement);
            packet=Wire.Decode<AblCapturedPacket>(new UTF8Encoding(false,true).GetString(bytes));Wire.Require(packet.Version==Version,"Versión incompatible.");
            var folder=Path.GetDirectoryName(file)!;
            stage="runtimeManifest";var nativeBytes=Artifact(folder,packet.RuntimeManifest,65536);
            var native=Wire.Decode<AblRuntimeManifest>(new UTF8Encoding(false,true).GetString(nativeBytes));
            Wire.Require(native.Runs is {Count:<=8}&&native.NativePropath is {Length:>0 and <=8192}&&native.NativeSourceRoot is {Length:>0},"Contexto nativo incompleto.");
            checks.Add(new("runtimeManifest","Verified","Manifiesto leído por huella; la revisión, perfil y fuentes se validan antes de admitir llamadas."));
            stage="effectivePropath";var markers=Artifact(folder,packet.EffectivePropath,16384);
            Wire.Require(native.Runs.Any(r=>Paths.SafeRelative(r.MarkerFile)&&Paths.Full(Path.Combine(Path.GetDirectoryName(Path.Combine(folder,packet.RuntimeManifest.File))!,r.MarkerFile)).Equals(Paths.Full(Path.Combine(folder,packet.EffectivePropath.File)),StringComparison.OrdinalIgnoreCase)&&Hash(r.MarkerSha256)&&r.MarkerSha256.Equals(packet.EffectivePropath.Sha256,StringComparison.OrdinalIgnoreCase)),"PROPATH no pertenece a las sesiones declaradas.");
            var lines=new UTF8Encoding(false,true).GetString(markers).Replace("\r","").Split('\n');
            Wire.Require(lines.Count(x=>x.StartsWith("PROPATH=",StringComparison.Ordinal))==1&&lines.Single(x=>x.StartsWith("PROPATH=",StringComparison.Ordinal))=="PROPATH="+native.NativePropath
                &&lines.Count(x=>x.StartsWith("PROVERSION=",StringComparison.Ordinal))==1&&lines.Contains("PROVERSION="+native.RuntimeVersion),"PROPATH o versión no coinciden con captura.");
            var paths=native.NativePropath.Split(',');count=paths.Length;var configured=snapshot.Profile.ProPath;
            Wire.Require(configured is {Count:>0}&&paths.Length>=configured.Count,"PROPATH estático sin correspondencia.");
            for(var i=0;i<configured.Count;i++)
            {
                Wire.Require(configured[i]=="."||Paths.SafeRelative(configured[i]),"Perfil estático fuera del subconjunto local.");
                var expected=configured[i]=="."?native.NativeSourceRoot:Path.Combine(native.NativeSourceRoot,configured[i]);
                Wire.Require(Paths.Full(expected).Equals(Paths.Full(paths[i]),StringComparison.OrdinalIgnoreCase),"Orden PROPATH distinto al perfil seleccionado.");
            }
            extra=paths.Length-configured.Count;
            checks.Add(new("effectivePropath","Verified","Orden capturado verificado contra el prefijo del perfil; "+extra+" entradas adicionales no analizadas. No acredita codepages, esquema ni alias efectivos."));
            // Native reader consumes exactly the manifest bytes just hashed; it still validates all sources and trace/marker bytes.
            stage="runtimeScope";var runtime=AblRuntimeObservations.ReadNativeBytes(Path.Combine(folder,packet.RuntimeManifest.File),nativeBytes,snapshot,generation,runId);
            checks.Add(new("runtimeScope","Verified","Revisión, generación, perfil, fuentes y sesiones comprobados; posibilidades estáticas no se convierten en observaciones."));
            stage="referenceCommitment";var r=packet.Reference;var pinned=false;
            if(r is not null&&Hash(r.Sha256)&&r.ProtocolId is {Length:>0 and <=128}&&context is not null)
                pinned=context.EvaluationProtocols().Any(p=>p.Current&&p.Result.Id==r.ProtocolId&&p.Result.SnapshotId==snapshot.Id&&p.Result.Generation==generation
                    &&p.Result.ProfileId==snapshot.Profile.Fingerprint&&p.Result.Spec.ReferenceSha256.Equals(r.Sha256,StringComparison.OrdinalIgnoreCase));
            checks.Add(new("referenceCommitment",pinned?"Verified":"Missing","Solo compromiso de protocolo vigente y huella; no se abre la referencia ni se acredita reserva representativa."));
            var declared=pinned&&r!.IndependentCustodianDeclared&&!string.IsNullOrWhiteSpace(r.CustodianDeclaration)&&r.CustodianDeclaration.Length<=512;
            checks.Add(new("independentCustodian",declared?"Declared":"Missing","Custodia declarada, nunca independencia autenticada. La referencia y criterios de admisión se revisan por separado."));
            checks.Add(new("f2Acceptance","Pending","Faltan acreditación representativa, perfil efectivo completo y referencia independiente; este preflight no reemplaza evaluation f2 preflight ni acepta F2."));
            return Finish(runtime,pinned&&declared?"TechnicalLinksVerified":"Incomplete");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException or DecoderFallbackException)
        {
            checks.Add(new(stage,e is FileNotFoundException or DirectoryNotFoundException?"Missing":e is UnauthorizedAccessException?"Inaccessible":"Rejected","No se admite la traza: falta un archivo o no coincide el contrato, huella, revisión, perfil o contexto. El análisis estático permanece independiente."));
            return Finish(null,"Unavailable");
        }
    }
}
