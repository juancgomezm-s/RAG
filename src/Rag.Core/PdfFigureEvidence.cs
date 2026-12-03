using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace Rag.Core;

public sealed record PdfFigure(string Id,int Page,double[] Region,double PageWidth,double PageHeight,
    string Caption,string CaptionKind,string Sha256,string PngBase64);
public sealed record PdfFigureOmission(string Id,int Page,double[] Region,double PageWidth,double PageHeight,string Reason);
public sealed record PdfFigureReport(string Version,string SourceSha256,List<PdfFigure> Figures,string Scope)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PdfFigureOmission>? Omissions {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LayoutVersion {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PdfLayoutPage>? LayoutPages {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PublicationId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentVersionId {get;init;}
}

/// <summary>Private, optional ingestion supplement. Reads never generate evidence or authorize access.</summary>
public sealed class PdfFigureEvidenceStore(string directory)
{
    public const string Version="docling-pdf-figures/1";
    private string FilePath(string key)
    {
        Wire.Require(key.Length==64&&key.All(char.IsAsciiHexDigit),"Identidad visual inválida.");
        Paths.NoLinks(directory);
        var path=Path.Combine(directory,key+".json");
        Wire.Require(!File.Exists(path)||!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),"Evidencia visual enlazada no admitida.");
        return path;
    }
    public static string Key(string result,string source,string version)=>Wire.Id("pdf-figure-supplement/1",result,source,version);
    public static string LayoutKey(string result,string source,string version)=>Wire.Id("pdf-figure-layout-supplement/1",result,source,version);
    public PdfFigureReport? Load(string key,string source)
    {
        var path=FilePath(key);if(!File.Exists(path))return null;
        Wire.Require(new FileInfo(path).Length<=16*1024*1024,"Expediente visual fuera de presupuesto.");
        var report=Wire.Decode<PdfFigureReport>(File.ReadAllText(path));Validate(report,source);ValidateIdentity(key,report);return report;
    }
    public PdfFigureReport? Reusable(string source,bool requireLayout=false)
    {
        Paths.NoLinks(directory);if(!Directory.Exists(directory))return null;
        var files=Directory.GetFiles(directory,"*.json");Wire.Require(files.Length<=128,"Almacén visual fuera de presupuesto.");
        foreach(var file in files.Order(StringComparer.Ordinal)){
            var key=Path.GetFileNameWithoutExtension(file);var safe=FilePath(key);
            Wire.Require(new FileInfo(safe).Length<=16*1024*1024,"Expediente visual fuera de presupuesto.");
            var report=Wire.Decode<PdfFigureReport>(File.ReadAllText(safe));
            if(report.SourceSha256!=source||requireLayout&&report.LayoutVersion!=PdfCatalogLayout.Version)continue;
            Validate(report,source);ValidateIdentity(key,report);return report;
        }
        return null;
    }
    public void Publish(string key,PdfFigureReport report,string source,CancellationToken token)
    {
        Validate(report,source);ValidateIdentity(key,report);var text=Wire.Encode(report);Wire.Require(Encoding.UTF8.GetByteCount(text)<=16*1024*1024,"Expediente visual fuera de presupuesto.");
        token.ThrowIfCancellationRequested();var path=FilePath(key);Directory.CreateDirectory(directory);
        if(File.Exists(path)){_ = Load(key,source);return;}
        var existing=Directory.GetFiles(directory,"*.json");
        Wire.Require(existing.Length<128&&existing.Sum(p=>new FileInfo(p).Length)+(long)Encoding.UTF8.GetByteCount(text)<=1024L*1024*1024,"Almacén visual fuera de presupuesto; no se eliminan versiones automáticamente.");
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temp,text,new UTF8Encoding(false));token.ThrowIfCancellationRequested();
        try{File.Move(temp,path,false);}catch(IOException) when(File.Exists(path)){_ = Load(key,source);}
    }
    public static byte[] Bytes(PdfFigure figure)=>VisualImageEvidence.PngBytes(figure.PngBase64,figure.Sha256);
    private static void ValidateIdentity(string key,PdfFigureReport report)
    {
        Wire.Require(report.PublicationId is {Length:64}&&report.ContentVersionId is {Length:64}
            &&report.PublicationId.All(char.IsAsciiHexDigit)&&report.ContentVersionId.All(char.IsAsciiHexDigit)
            &&(key==Key(report.PublicationId,report.SourceSha256,report.ContentVersionId)
                ||report.LayoutVersion==PdfCatalogLayout.Version&&key==LayoutKey(report.PublicationId,report.SourceSha256,report.ContentVersionId)),"El expediente visual no conserva su publicación y versión exactas.");
    }
    public static void Validate(PdfFigureReport report,string source)
    {
        PdfCatalogLayout.Validate(report);
        Wire.Require(source.Length==64&&source.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')&&report.Version==Version&&report.SourceSha256==source&&report.Figures.Count<=32,"Informe visual de otra fuente o versión.");
        var ids=new HashSet<string>();long total=0;
        foreach(var f in report.Figures)
        {
            Wire.Require(f.Id.Length<=64&&f.Id.Length>0&&f.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&ids.Add(f.Id)
                &&f.Page is >=1 and <=64&&f.Region.Length==4&&f.Region.All(double.IsFinite)
                &&double.IsFinite(f.PageWidth)&&double.IsFinite(f.PageHeight)&&f.PageWidth>0&&f.PageHeight>0
                &&f.Region[0]>=0&&f.Region[1]>=0&&f.Region[2]>f.Region[0]&&f.Region[3]>f.Region[1]
                &&f.Region[2]<=f.PageWidth+0.01&&f.Region[3]<=f.PageHeight+0.01
                &&f.Caption.Length<=2048&&f.CaptionKind is "caption" or "nearby-text"&&f.PngBase64.Length<=1400000,"Localizador de figura inválido.");
            total+=Bytes(f).Length;Wire.Require(total<=8388608,"Figuras fuera de presupuesto.");
        }
        Wire.Require(report.Omissions is null || report.Omissions.Count+report.Figures.Count<=128,"Omisiones visuales fuera de presupuesto.");
        foreach(var missing in report.Omissions??[])
            Wire.Require(missing is not null&&missing.Id is {Length:>0 and <=64}
                &&missing.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&ids.Add(missing.Id)
                &&missing.Reason=="bitmap-unavailable"&&missing.Page is >=1 and <=64
                &&missing.Region is {Length:4}&&missing.Region.All(double.IsFinite)
                &&double.IsFinite(missing.PageWidth)&&double.IsFinite(missing.PageHeight)&&missing.PageWidth>0&&missing.PageHeight>0
                &&missing.Region[0]>=0&&missing.Region[1]>=0&&missing.Region[2]>missing.Region[0]&&missing.Region[3]>missing.Region[1]
                &&missing.Region[2]<=missing.PageWidth+0.01&&missing.Region[3]<=missing.PageHeight+0.01,"Procedencia de omisión visual inválida.");
    }
    public static IReadOnlyList<PdfFigure> Select(PdfFigureReport report,int page,string query)
    {
        Wire.Require(query.Length<=2048,"Consulta visual fuera de presupuesto.");
        var stop=new HashSet<string>(new[]{"que","qué","como","cómo","figura","imagen","pdf","para","del","las","los","una","con"});
        var terms=Regex.Matches(query.ToLowerInvariant(),@"[\p{L}\p{N}]{3,}").Select(m=>m.Value).Where(t=>!stop.Contains(t)).Distinct().Take(16).ToArray();
        return report.Figures.Where(f=>f.Page==page).Select(f=>new{f,score=terms.Count(t=>Regex.Matches(f.Caption.ToLowerInvariant(),@"[\p{L}\p{N}]{3,}").Any(m=>m.Value==t))})
            .Where(x=>x.score>0).OrderByDescending(x=>x.score).ThenBy(x=>x.f.Id,StringComparer.Ordinal).Take(2).Select(x=>x.f).ToList();
    }
    public static async Task<PdfFigureReport> ExtractAsync(string python,string worker,byte[] source,CancellationToken cancellation)
    {
        Wire.Require(source.Length is >0 and <=1048576&&source.AsSpan().StartsWith("%PDF-"u8),"PDF fuera de presupuesto.");
        var input=Path.Combine(Path.GetTempPath(),"rag-visual-"+Guid.NewGuid().ToString("N")+".pdf");
        await File.WriteAllBytesAsync(input,source,cancellation);
        try
        {
            var start=new ProcessStartInfo(python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{"-I","-B",worker,input})start.ArgumentList.Add(arg);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(TimeSpan.FromSeconds(120));
            using var process=Process.Start(start)??throw new InvalidOperationException("No se inició el worker visual.");
            try
            {
                async Task<string> ReadBounded(Stream stream,int cap){using var memory=new MemoryStream();var buffer=new byte[8192];int read;while((read=await stream.ReadAsync(buffer,deadline.Token))>0){Wire.Require(memory.Length+read<=cap,"Salida de worker fuera de presupuesto.");await memory.WriteAsync(buffer.AsMemory(0,read),deadline.Token);}return Encoding.UTF8.GetString(memory.ToArray());}
                var output=ReadBounded(process.StandardOutput.BaseStream,16*1024*1024);var error=ReadBounded(process.StandardError.BaseStream,65536);
                await Task.WhenAll(output,error,process.WaitForExitAsync(deadline.Token));Wire.Require(process.ExitCode==0,"Docling no completó las figuras.");
                var report=Wire.Decode<PdfFigureReport>(await output);Validate(report,Convert.ToHexStringLower(SHA256.HashData(source)));return report;
            }
            catch{if(!process.HasExited)process.Kill(true);throw;}
        }
        finally{File.Delete(input);}
    }
}
