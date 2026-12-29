using Rag.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Buffers.Binary;
namespace Rag.Web;
internal sealed record SourcePageImage(string Id,string File,string Sha256,double[] Region,string Verification);
internal sealed record SourcePageField(string Label,int Offset,int Length,string RangeSha256);
internal sealed record SourcePageFact(string Label,string Text,int Offset,int Length,string RangeSha256);
internal sealed record SourcePagePassage(string Text,string BlockId,double[] Region,int Offset,int Length,string RangeSha256);
internal sealed record SourcePageBinding(int Page,string Label,List<string> Aliases,string Section,string SectionSha256,int Offset,int Length,string RangeSha256,List<SourcePageImage> Images,string PublicationId,string EvidenceId)
{
    public List<SourcePageField> Fields {get;init;}=[];
}
internal sealed record SourcePageConfiguration(string Version,string Library,string OriginalFile,string OriginalName,string OriginalSha256,List<SourcePageBinding> Pages)
{
    public bool LexicalOnly {get;init;}=true;
}
internal sealed record SourcePageOrigin(string Document,int Page,string SourceSha256,string SectionSha256,int Offset,int Length,string RangeSha256,string Text)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TextScope {get;init;}
}
internal sealed record SourcePageAnswer(string State,string Message,string? Label=null,CitationView? Citation=null,SourcePageOrigin? Origin=null,List<PdfFigureView>? Figures=null)
{
    public List<SourcePageFact> Fields {get;init;}=[];
    public List<SourcePagePassage> Passages {get;init;}=[];
}
internal sealed partial class LocalWorkbench
{
    private SourcePageConfiguration? _sourcePages;private string? _sourcePageRoot;
    private static string SourcePageHash(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool PageHash(string value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    private static string PageWords(string text)=>Regex.Replace(new string(text.Normalize(NormalizationForm.FormD).Where(c=>System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant(),@"[^\p{L}\p{N}]+"," ").Trim();
    private string SourcePageFile(string relative)
    {
        Wire.Require(_sourcePageRoot is not null&&Paths.SafeRelative(relative),"Ruta de evidencia de página inválida.");
        var path=Paths.Full(Path.Combine(_sourcePageRoot!,relative));Wire.Require(path.StartsWith(_sourcePageRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Evidencia fuera del expediente local.");Paths.NoLinks(path);return path;
    }
    private static byte[] SourcePageBytes(string file,int limit)
    {
        Paths.NoLinks(file);Wire.Require(new FileInfo(file).Length is >0&&new FileInfo(file).Length<=limit,"Evidencia de página fuera de presupuesto.");var bytes=File.ReadAllBytes(file);Wire.Require(bytes.Length<=limit,"Evidencia de página cambió de tamaño.");return bytes;
    }
    private void RequireOriginalPageVersion()
    {
        Wire.Require(_sourcePages is not null,"No hay origen PDF configurado.");
        var file=SourcePageFile(_sourcePages!.OriginalFile);Paths.NoLinks(file);
        // Same read-sharing contract as ReadAllBytes; deny writers/deletion while hashing.
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan);
        RequireOriginalPageStreamVersion(input,_sourcePages.OriginalSha256);
    }
    private static void RequireOriginalPageStreamVersion(Stream input,string expectedSha256)
    {
        const int limit=32*1024*1024;
        var length=input.Length;
        Wire.Require(length is >0 and <=limit,"Evidencia de página fuera de presupuesto.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer=stackalloc byte[16*1024];
        Span<byte> header=stackalloc byte[5];var prefix=0;long total=0;
        int read;
        while((read=input.Read(buffer))!=0)
        {
            total+=read;
            Wire.Require(total<=length&&total<=limit,"Evidencia de página cambió de tamaño.");
            if(prefix<header.Length){var take=Math.Min(header.Length-prefix,read);buffer[..take].CopyTo(header[prefix..]);prefix+=take;}
            hash.AppendData(buffer[..read]);
        }
        Wire.Require(total==length&&input.Length==length,"Evidencia de página cambió de tamaño.");
        Wire.Require(prefix==header.Length&&header.SequenceEqual("%PDF-"u8)
            &&Convert.ToHexStringLower(hash.GetHashAndReset())==expectedSha256,"La versión del PDF de origen cambió.");
    }
    public void ConfigureSourcePages(string file)
    {
        Wire.Require(_library is not null,"El expediente de páginas requiere una biblioteca explícita.");
        file=Paths.Full(file);_sourcePageRoot=Path.GetDirectoryName(file)!;
        var config=Wire.Decode<SourcePageConfiguration>(Encoding.UTF8.GetString(SourcePageBytes(file,1024*1024)));
        Wire.Require(config.Version is "derived-pdf-page-evidence/1" or "derived-pdf-page-evidence/2" or "derived-pdf-page-evidence/3"&&config.Library==_library&&PageHash(config.OriginalSha256)
            &&config.OriginalName is {Length:>0 and <=180}&&Path.GetFileName(config.OriginalName)==config.OriginalName
            &&config.Pages is {Count:>0 and <=128}&&config.Pages.Select(p=>p.Page).Distinct().Count()==config.Pages.Count,"Expediente de páginas incompatible.");
        Wire.Require(config.LexicalOnly||config.Version=="derived-pdf-page-evidence/3","El uso del espacio vectorial normal requiere expediente de paginas version 3.");
        foreach(var p in config.Pages){
            Wire.Require(p.Fields is {Count:<=12}&&(config.Version!="derived-pdf-page-evidence/1"||p.Fields.Count==0),"Campos de ficha incompatibles.");
            Wire.Require(p.Fields.Select(f=>f.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count()==p.Fields.Count
                &&p.Fields.All(f=>f.Label is {Length:>0 and <=80}&&f.Label.All(c=>!char.IsControl(c))&&f.Offset>=0&&f.Length is >0 and <=1024
                    &&f.Offset<=p.Length-f.Length&&PageHash(f.RangeSha256)),"Rangos de ficha inválidos.");
            Wire.Require(p.Page is >=1 and <=128&&p.Label is {Length:>0 and <=160}&&p.Aliases is {Count:>0 and <=8}&&p.Aliases.All(a=>a.Length is >0 and <=120&&PageWords(a).Length>0)
                &&Paths.SafeRelative(p.Section)&&PageHash(p.SectionSha256)&&PageHash(p.RangeSha256)&&p.Offset>=0&&p.Length is >0 and <=8192
                &&p.Images is {Count:<=2}&&PageHash(p.PublicationId)&&PageHash(p.EvidenceId),"Vínculo de página inválido.");
            Wire.Require(p.Images.Select(i=>i.Id).Distinct().Count()==p.Images.Count,"Imágenes de página duplicadas.");
            foreach(var image in p.Images)Wire.Require(image.Id is {Length:>0 and <=64}&&image.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&Paths.SafeRelative(image.File)&&PageHash(image.Sha256)
                &&image.Region is {Length:4}&&image.Region.All(double.IsFinite)&&image.Region[0]>=0&&image.Region[1]>=0&&image.Region[2]>image.Region[0]&&image.Region[3]>image.Region[1]
                &&image.Verification=="visually-corroborated-local","La ilustración requiere un vínculo y una corroboración explícitos.");
        }
        _sourcePages=config;RequireOriginalPageVersion();
    }
    private SourcePageBinding CurrentSourcePageBinding(SourcePageBinding bound,CancellationToken token)
    {
        var admin=_workspace.GetDocumentLibraryAdministration(_library!);
        Wire.Require(admin?.Library.PublishedId is not null,"La biblioteca no tiene una publicación vigente.");
        if(admin!.Library.PublishedId==bound.PublicationId)return bound;
        // Re-anchor unchanged derived bytes after an unrelated document is reingested.
        // Never promote a changed section, retired document or revoked permission.
        var document=admin.Documents.SingleOrDefault(d=>d.Allowed&&d.Document.Path==bound.Section&&d.Document.Sha256==bound.SectionSha256)?.Document;
        Wire.Require(document is not null,"La sección revisada cambió o no tiene acceso vigente.");
        var manifest=_store.Read(s=>s.DocumentLibraries![_library!].Published!.Manifest);
        Wire.Require(manifest.Id==admin.Library.PublishedId,"La publicación cambió durante el reanclaje de la cita.");
        var segment=_workspace.ReadPublishedLibraryParts(_library!,manifest.Id,document!.ResourceId,bound.SectionSha256,token).SelectMany(r=>r.Segments).First(s=>s.Location.ByteOffset<bound.Offset+bound.Length&&s.Location.ByteOffset+s.Location.ByteLength>bound.Offset);
        _=Evidence(manifest.Id,segment.EvidenceId,token);
        return bound with{PublicationId=manifest.Id,EvidenceId=segment.EvidenceId};
    }
    private (SourcePageBinding Page,CitationView Citation,SourcePageOrigin Origin) ResolveSourcePage(string result,string evidence,int page,CancellationToken token)
    {
        // Authorization always precedes page metadata or image disclosure.
        var source=EvidenceOriginal(result,evidence,token);
        Wire.Require(_sourcePages is not null,"No hay expediente de páginas configurado.");
        var binding=_sourcePages!.Pages.SingleOrDefault(p=>p.Page==page);Wire.Require(binding is not null,"Página no declarada.");
        var p=CurrentSourcePageBinding(binding!,token);
        Wire.Require(result==p!.PublicationId&&evidence==p.EvidenceId&&source.View.UnitPath==p.Section&&source.View.SourceSha256==p.SectionSha256&&source.Original is not null
            &&source.View.ByteOffset<p.Offset+p.Length&&source.View.ByteOffset+source.View.ByteLength>p.Offset,"La cita no corresponde a esa página y versión derivada.");
        Wire.Require(source.Original!.Bytes is not {} whole||SourcePageHash(whole)==p.SectionSha256,"La sección derivada cambió.");
        var range=source.Original.Range(p.Offset,p.Length)??throw new InvalidOperationException("La sección derivada cambió.");Wire.Require(SourcePageHash(range)==p.RangeSha256,"El texto de página cambió.");
        // Fields are literal UTF-8 spans inside the authorized page, never generated values.
        _=SourcePageFacts(p,range);
        var text=new UTF8Encoding(false,true).GetString(range);Wire.Require(p.Aliases.All(a=>(" "+PageWords(text)+" ").Contains(" "+PageWords(a)+" ",StringComparison.Ordinal)),"Alias sin soporte literal en la ficha.");
        RequireOriginalPageVersion();token.ThrowIfCancellationRequested();_ = Evidence(result,evidence,token);
        return(p,source.View,new(_sourcePages.OriginalName,p.Page,_sourcePages.OriginalSha256,p.SectionSha256,p.Offset,p.Length,p.RangeSha256,text));
    }
    private static List<SourcePageFact> SourcePageFacts(SourcePageBinding page,byte[] range)
    {
        return page.Fields.Select(f=>{
            var bytes=range.AsSpan(f.Offset,f.Length).ToArray();
            Wire.Require(SourcePageHash(bytes)==f.RangeSha256,"El campo de ficha no coincide con la fuente.");
            var text=Regex.Replace(new UTF8Encoding(false,true).GetString(bytes),@"\s+"," ").Trim();
            Wire.Require(text.Length>0,"Campo de ficha vacío.");
            return new SourcePageFact(f.Label,text,page.Offset+f.Offset,f.Length,f.RangeSha256);
        }).ToList();
    }
    private List<string> MatchedPageAliases(string query)
    {
        var words=" "+PageWords(query)+" ";var matches=_sourcePages!.Pages.SelectMany(p=>p.Aliases).Select(PageWords).Distinct().Where(a=>words.Contains(" "+a+" ",StringComparison.Ordinal)).ToList();
        return matches.Where(a=>!matches.Any(other=>a!=other&&(" "+other+" ").Contains(" "+a+" ",StringComparison.Ordinal))).Take(8).ToList();
    }
    public async Task<SearchResult> SearchWithSourcePagesAsync(SearchInput input,CancellationToken token)
    {
        Wire.Require(_sourcePages?.LexicalOnly!=true||input.Mode is null or "lexical","La consulta de fichas de páginas admite el modo Por palabras en este corte.");
        var result=await SearchAsync(input,token);
        using var queryScope=result.QueryPrefilter is {} selected?DocumentQueryPrefilter.Enter(selected):null;
        if(_sourcePages is null)return EnrichNativeProductCards(input,result,token);
        var cached=EnrichSourcePages(input,result,token);
        return cached.SourcePage?.State=="NoMatch"?EnrichNativeProductCards(input,cached,token):cached;
    }
    public SearchResult EnrichSourcePages(SearchInput input,SearchResult result,CancellationToken token)
    {
        if(_sourcePages is null)return result;
        Wire.Require((input.Query?.Length??0)<=2048,"Consulta de página fuera de presupuesto.");
        var aliases=MatchedPageAliases(input.Query??"");var found=new List<(SourcePageBinding Page,CitationView Citation,SourcePageOrigin Origin)>();
        foreach(var bound in _sourcePages.Pages){
            if(!bound.Aliases.Any(a=>aliases.Contains(PageWords(a))))continue;
            // Named lookup is anchored to an existing RAG citation. No source label, text or image
            // is returned until that publication/citation is authorized and byte-verified.
            SourcePageBinding p;try{p=CurrentSourcePageBinding(bound,token);_=Evidence(p.PublicationId,p.EvidenceId,token);}catch(InvalidOperationException){continue;}
            found.Add(ResolveSourcePage(p.PublicationId,p.EvidenceId,p.Page,token));
        }
        SourcePageAnswer answer;
        if(found.Count==0)answer=new("NoMatch","No se identificó una ficha recuperada y autorizada; no se añade ninguna imagen.");
        else if(found.Count>1)answer=new("Ambiguous","Hay varias fichas o presentaciones. Precisa la variante; no se seleccionó una imagen.");
        else{
            var selected=found[0];var figures=selected.Page.Images.Select(i=>new PdfFigureView(i.Id,selected.Page.Page,i.Region,selected.Page.Label,"visually-corroborated-page-image",selected.Origin.SourceSha256,selected.Origin.SourceSha256,i.Sha256,
                $"/api/evidence/{selected.Citation.ResultId}/{selected.Citation.Id}/figures/{i.Id}?sourcePage={selected.Page.Page}&sourceVersion={selected.Origin.SourceSha256}",
                $"/api/evidence/{selected.Citation.ResultId}/{selected.Citation.Id}?sourcePage={selected.Page.Page}&sourceVersion={selected.Origin.SourceSha256}")).ToList();
            answer=new(figures.Count==0?"NoVerifiedIllustration":"Ready",figures.Count==0?"Ficha recuperada; falta una ilustración corroborada.":"Información e ilustración de la guía.",selected.Page.Label,selected.Citation,selected.Origin with{Text=string.Empty},figures)
                {Fields=SourcePageFacts(selected.Page,Encoding.UTF8.GetBytes(selected.Origin.Text))};
        }
        return result with{SourcePage=answer};
    }
    public CitationView SourcePageCitation(string result,string evidence,int page,CancellationToken token,string? sourceVersion=null)
    {
        var resolved=ResolveSourcePage(result,evidence,page,token);
        Wire.Require(sourceVersion is null||sourceVersion==resolved.Origin.SourceSha256,"La versión del PDF citado cambió.");
        return resolved.Citation with{SourcePage=resolved.Origin,Text=resolved.Origin.Text};
    }
    public byte[] SourcePageFigureBytes(string result,string evidence,int page,string id,CancellationToken token,string? sourceVersion=null)
    {
        var resolved=ResolveSourcePage(result,evidence,page,token);var image=resolved.Page.Images.SingleOrDefault(i=>i.Id==id);Wire.Require(image is not null,"La imagen no pertenece a la página corroborada.");
        Wire.Require(sourceVersion is null||sourceVersion==resolved.Origin.SourceSha256,"La versión del PDF citado cambió.");
        var bytes=SourcePageBytes(SourcePageFile(image!.File),4*1024*1024);
        Wire.Require(SourcePageHash(bytes)==image.Sha256&&bytes.Length>24&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),"PNG de página modificado o inválido.");
        var width=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));var height=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));Wire.Require(width>0&&height>0&&(long)width*height<=4_000_000,"Imagen de página fuera de presupuesto de píxeles.");
        _=SourcePageCitation(result,evidence,page,token,sourceVersion);return bytes;
    }
}
