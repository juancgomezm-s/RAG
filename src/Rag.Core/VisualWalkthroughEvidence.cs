using System.Security.Cryptography;
using System.Text;
namespace Rag.Core;

public sealed record VisualWalkthroughStep(int Order,string Id,string Screen,string Action,string Condition,
    string? NextId,string Verification,string? CaptureSha256);
public sealed record VisualWalkthroughManifest(string Version,string Application,string ApplicationVersion,
    string Role,string Goal,string CaptureKind,List<VisualWalkthroughStep> Steps);
public sealed record VisualStepSource(int Line,int Utf8Offset,int Utf8Length,string Quote,string Sha256);
public sealed record VisualCaptureInput(string StepId,string Sha256,string PngBase64,string Kind);
public sealed record VisualCaptureAsset(string PublicationId,string ContentVersionId,string SourceSha256,VisualCaptureInput Capture);

public static class VisualWalkthroughEvidence
{
    public const string Header="# RAG visual-walkthrough/1\n";
    public static string StepLine(VisualWalkthroughManifest m,VisualWalkthroughStep s)
    {
        var next=s.NextId is null?"Fin":m.Steps.Single(x=>x.Id==s.NextId).Screen;
        return $"[{s.Id}] {s.Screen} --{s.Action}--> {next} | rol {m.Role} | app {m.ApplicationVersion} | {s.Condition} | verificación {s.Verification}";
    }
    public static VisualWalkthroughManifest? Parse(byte[] bytes)
    {
        if(!bytes.AsSpan().StartsWith(Encoding.UTF8.GetBytes(Header))
            &&!bytes.AsSpan().StartsWith(Encoding.UTF8.GetBytes(Header.Replace("\n","\r\n",StringComparison.Ordinal))))return null;
        Wire.Require(bytes.Length<=131072,"Registro de recorrido fuera de presupuesto.");
        var text=new UTF8Encoding(false,true).GetString(bytes);var start=text.IndexOf("\n```json",StringComparison.Ordinal);
        Wire.Require(start>=0,"Registro de recorrido incompleto.");var after=start+8;
        Wire.Require(after<text.Length&&(text[after]=='\n'||text[after]=='\r'&&after+1<text.Length&&text[after+1]=='\n'),"Separador de registro inválido.");
        var bodyStart=after+(text[after]=='\r'?2:1);var close=text.LastIndexOf("\n```",StringComparison.Ordinal);
        Wire.Require(close>bodyStart&&text[(close+4)..] is "\n" or "\r\n","Registro de recorrido incompleto.");
        var manifest=Wire.Decode<VisualWalkthroughManifest>(text[bodyStart..close]);
        bool Label(string? value)=>value is {Length:>0 and <=512}&&!value.Any(char.IsControl);
        Wire.Require(manifest.Version=="visual-walkthrough/1"&&Label(manifest.Application)&&Label(manifest.ApplicationVersion)
            &&Label(manifest.Role)&&Label(manifest.Goal)&&manifest.CaptureKind is "AuthorizedBrowserRecording" or "SyntheticFixture"
            &&manifest.Steps is {Count: >=1 and <=16},"Contrato de recorrido no admitido.");
        var ids=new HashSet<string>();
        for(var n=0;n<manifest.Steps.Count;n++)
        {
            var s=manifest.Steps[n];
            Wire.Require(s is not null,"Paso de recorrido ausente.");
            Wire.Require(s.Order==n+1&&s.Id is {Length:>0 and <=64}&&s.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&ids.Add(s.Id)
                &&Label(s.Screen)&&Label(s.Action)&&Label(s.Condition)&&s.Verification is "RecordedBrowser" or "FixtureDom" or "Unverified"
                &&(s.CaptureSha256 is null||s.CaptureSha256.Length==64&&s.CaptureSha256.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                &&s.NextId==(n+1<manifest.Steps.Count?manifest.Steps[n+1].Id:null),"Paso, orden o transición de recorrido inválido.");
            Wire.Require(s.Verification!="RecordedBrowser"||manifest.CaptureKind=="AuthorizedBrowserRecording","Una imagen sintética no acredita una observación en navegador.");
            _ = Locate(text[..start],StepLine(manifest,s));
        }
        return manifest;
    }
    public static VisualStepSource Locate(string text,string quote)
    {
        var lines=text.Split('\n');var matching=lines.Select((line,i)=>new{line,i}).Where(x=>x.line.TrimEnd('\r')==quote).ToArray();
        Wire.Require(matching.Length==1,"La transición no conserva una línea de fuente inequívoca.");
        var line=matching[0].i;var prefix=string.Join('\n',lines.Take(line))+(line>0?"\n":"");var bytes=Encoding.UTF8.GetBytes(quote);
        return new(line+1,Encoding.UTF8.GetByteCount(prefix),bytes.Length,quote,Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
    public static byte[] CaptureBytes(VisualCaptureInput capture)=>VisualImageEvidence.PngBytes(capture.PngBase64,capture.Sha256);
}

/// <summary>Same private source/version binding and immutable PNG validation as PDF evidence; one atomic asset per step.</summary>
public sealed class VisualWalkthroughCaptureStore(string directory)
{
    private string PathFor(string publication,string source,string version,string step)
    {
        foreach(var id in new[]{publication,source,version})Wire.Require(id.Length==64&&id.All(char.IsAsciiHexDigit),"Identidad de captura inválida.");
        Wire.Require(step.Length is >0 and <=64&&step.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'),"Paso inválido.");
        Paths.NoLinks(directory);var path=Path.Combine(directory,Wire.Id("visual-flow-capture/1",publication,source,version,step)+".json");
        Wire.Require(!File.Exists(path)||!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),"Captura enlazada no admitida.");return path;
    }
    public VisualCaptureAsset? Load(string publication,string source,string version,string step,string? expected,string kind)
    {
        var path=PathFor(publication,source,version,step);if(!File.Exists(path))return null;
        Wire.Require(new FileInfo(path).Length<=1500000,"Captura fuera de presupuesto.");
        var asset=Wire.Decode<VisualCaptureAsset>(File.ReadAllText(path));
        Wire.Require(asset.PublicationId==publication&&asset.SourceSha256==source&&asset.ContentVersionId==version&&asset.Capture.StepId==step
            &&asset.Capture.Sha256==expected&&asset.Capture.Kind==kind,"La captura pertenece a otra fuente, paso o versión.");
        _=VisualWalkthroughEvidence.CaptureBytes(asset.Capture);return asset;
    }
    public void Publish(VisualCaptureAsset asset,string expected,string kind,CancellationToken token)
    {
        Wire.Require(asset.Capture.Sha256==expected&&asset.Capture.Kind==kind&&asset.Capture.PngBase64.Length<=1400000,"La captura no coincide con el registro autorizado.");
        _=VisualWalkthroughEvidence.CaptureBytes(asset.Capture);token.ThrowIfCancellationRequested();
        var path=PathFor(asset.PublicationId,asset.SourceSha256,asset.ContentVersionId,asset.Capture.StepId);
        if(Load(asset.PublicationId,asset.SourceSha256,asset.ContentVersionId,asset.Capture.StepId,expected,kind) is not null)return;
        Directory.CreateDirectory(directory);var existing=Directory.GetFiles(directory,"*.json");
        var text=Wire.Encode(asset);Wire.Require(existing.Length<256&&existing.Sum(p=>new FileInfo(p).Length)+Encoding.UTF8.GetByteCount(text)<=1024L*1024*1024,"Almacén de capturas fuera de presupuesto.");
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(temporary,text,new UTF8Encoding(false));token.ThrowIfCancellationRequested();
        try{File.Move(temporary,path,false);}catch(IOException) when(File.Exists(path)){_=Load(asset.PublicationId,asset.SourceSha256,asset.ContentVersionId,asset.Capture.StepId,expected,kind);}
    }
}
