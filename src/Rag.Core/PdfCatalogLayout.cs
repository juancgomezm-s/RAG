using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace Rag.Core;

public sealed record PdfLayoutBlock(string Id,string Text,int TextUtf8Start,int TextUtf8Length,double[] Region,string Kind);
public sealed record PdfLayoutPage(int Page,double Width,double Height,string Text,List<PdfLayoutBlock> Blocks);
public sealed record PdfCatalogSelection(string State,string? Name,string? TitleId,double[]? Region,
    List<PdfLayoutBlock> Blocks,List<PdfFigure> Figures,bool Partial,string Reason);

/// <summary>Bounded geometric association, not semantic interpretation of a picture or business fields.</summary>
public static class PdfCatalogLayout
{
    public const string Version="pdf-catalog-layout/1";
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static string Words(string text)=>Regex.Replace(new string(text.Normalize(NormalizationForm.FormD).Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant(),@"[^\p{L}\p{N}]+"," ").Trim();
    public static void Validate(PdfFigureReport report)
    {
        if(report.LayoutVersion is null&&report.LayoutPages is null)return;
        Wire.Require(report.LayoutVersion==Version&&report.LayoutPages is {Count:>0 and <=64},"Metadatos geométricos incompatibles.");
        var ids=new HashSet<string>();int total=0;long bytes=0;
        Wire.Require(report.LayoutPages!.Select(p=>p.Page).SequenceEqual(report.LayoutPages.Select(p=>p.Page).Distinct().Order()),"Páginas geométricas duplicadas o desordenadas.");
        foreach(var page in report.LayoutPages){
            Wire.Require(page.Page is >=1 and <=64&&double.IsFinite(page.Width)&&double.IsFinite(page.Height)&&page.Width is >0 and <=20000&&page.Height is >0 and <=20000
                &&page.Blocks is {Count:<=512},"Página geométrica fuera de presupuesto.");
            var text=Utf8.GetBytes(page.Text);bytes+=text.Length;total+=page.Blocks.Count;
            Wire.Require(bytes<=1048576&&total<=4096,"Texto o bloques geométricos fuera de presupuesto.");
            var offset=0;
            foreach(var b in page.Blocks){
                var block=Utf8.GetBytes(b.Text);
                Wire.Require(b.Id is {Length:>0 and <=64}&&b.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')&&ids.Add(b.Id)
                    &&block.Length is >0 and <=8192&&b.Kind is "native-text" or "heading"&&b.TextUtf8Start==offset&&b.TextUtf8Length==block.Length
                    &&offset<=text.Length-block.Length&&text.AsSpan(offset,block.Length).SequenceEqual(block)&&Box(b.Region,page),"Bloque geométrico o tramo UTF-8 inválido.");
                offset+=block.Length;
                if(b!=page.Blocks[^1]){Wire.Require(offset<text.Length&&text[offset]==10,"Separador geométrico inválido.");offset++;}
            }
            Wire.Require(offset==text.Length,"Los bloques no cubren el texto derivado.");
        }
        Wire.Require(report.Figures.All(f=>report.LayoutPages.Any(p=>p.Page==f.Page&&Math.Abs(p.Width-f.PageWidth)<.02&&Math.Abs(p.Height-f.PageHeight)<.02)),"Figura fuera de las páginas geométricas.");
    }
    private static bool Box(double[] b,PdfLayoutPage p)=>b is {Length:4}&&b.All(double.IsFinite)&&b[0]>=0&&b[1]>=0&&b[2]>b[0]&&b[3]>b[1]&&b[2]<=p.Width+.02&&b[3]<=p.Height+.02;
    private static bool Inside(double[] b,double[] r)=>b[0]>=r[0]-.02&&b[1]>=r[1]-.02&&b[2]<=r[2]+.02&&b[3]<=r[3]+.02;
    private static double Height(PdfLayoutBlock b)=>b.Region[3]-b.Region[1];
    private static bool Title(PdfLayoutBlock b,double median)
    {
        var letters=b.Text.Where(char.IsLetter).ToArray();
        return letters.Length>=3&&b.Text.Length<=120&&!b.Text.Contains('\n')&&Words(b.Text).Split(' ').Length<=8
            &&(b.Kind=="heading"||b.Text.Contains('®')||b.Text.Contains('™')||Height(b)>=median*1.8||Height(b)>=median*1.35&&letters.All(char.IsUpper));
    }
    public static PdfCatalogSelection Select(PdfFigureReport report,int pageNumber,string query,string citedText)
    {
        Wire.Require(query.Length<=2048,"Consulta de catálogo fuera de presupuesto.");
        var page=report.LayoutPages?.SingleOrDefault(p=>p.Page==pageNumber);
        PdfCatalogSelection Empty(string state,string reason)=>new(state,null,null,null,[],[],false,reason);
        if(page is null||page.Blocks.Count==0)return Empty("Unavailable","No hay geometría de página.");
        var heights=page.Blocks.Select(Height).Order().ToArray();var median=heights[heights.Length/2];
        // A single native vertical text block has no horizontal height peers.
        // Admit only its complete literal name; other page text disables this fallback.
        bool Vertical(PdfLayoutBlock b)=>Height(b)>(b.Region[2]-b.Region[0])*3;
        var titles=page.Blocks.Where(b=>Title(b,median)||page.Blocks.Count==1&&Vertical(b)
            &&b.Text.Count(char.IsLetter)>=3&&b.Text.Length<=120&&!b.Text.Contains('\n')&&Words(b.Text).Split(' ').Length<=8).ToList();var words=" "+Words(query)+" ";
        var matched=titles.Where(b=>words.Contains(" "+Words(b.Text)+" ",StringComparison.Ordinal)).ToList();
        if(matched.Count!=1)return Empty(matched.Count>1?"Ambiguous":"NoMatch",matched.Count>1?"La consulta nombra varias fichas; precisa el producto.":"No se identificó un título completo e inequívoco.");
        var title=matched[0];var h=Height(title);
        if(page.Blocks.Count==1&&Vertical(title)){
            // Normalized coordinates of rotated pages may put an illustration beside
            // the title. Do not expand this inference to pages containing other text.
            if(citedText!=page.Text)return Empty("Unavailable","El título vertical no coincide con el segmento citado completo.");
            var midY=(title.Region[1]+title.Region[3])/2;
            var figures=report.Figures.Where(f=>f.Page==pageNumber).ToList();
            var lateral=figures.Where(f=>f.Region[2]-f.Region[0]>=10&&f.Region[3]-f.Region[1]>=10
                &&(f.Region[2]-f.Region[0])*(f.Region[3]-f.Region[1])<page.Width*page.Height*.85
                &&(f.Region[2]<=title.Region[0]||f.Region[0]>=title.Region[2])
                &&f.Region[1]<=midY&&f.Region[3]>=midY).ToList();
            if(lateral.Count==1&&!figures.Any(f=>f.Id!=lateral[0].Id
                &&f.Region[0]<lateral[0].Region[2]&&f.Region[2]>lateral[0].Region[0]
                &&f.Region[1]<lateral[0].Region[3]&&f.Region[3]>lateral[0].Region[1])){
                var image=lateral[0];
                return new("Ready",title.Text,title.Id,
                    [Math.Min(title.Region[0],image.Region[0]),Math.Min(title.Region[1],image.Region[1]),
                     Math.Max(title.Region[2],image.Region[2]),Math.Max(title.Region[3],image.Region[3])],
                    [],[image],false,"Título vertical único con una ilustración lateral aislada.");
            }
            return new("TextOnly",title.Text,title.Id,title.Region,[],[],true,"No hay una única ilustración lateral verificable.");
        }
        var peers=titles.Where(b=>Height(b)>=h*.7||b.Text.Contains('®')||b.Text.Contains('™')).ToList();
        var row=peers.Where(b=>Math.Abs(b.Region[1]-title.Region[1])<=Math.Max(h,Height(b))*.8).OrderBy(b=>b.Region[0]).ToList();
        if(row.Count>4||peers.Count>16)return Empty("Ambiguous","Hay demasiados encabezados candidatos.");
        var bottom=peers.Where(b=>b.Region[1]>title.Region[3]+h).Select(b=>b.Region[1]-1).DefaultIfEmpty(page.Height).Min();
        var region=new[]{0d,Math.Max(0,title.Region[1]-.02),page.Width,bottom};
        var pictures=report.Figures.Where(f=>f.Page==pageNumber&&(f.Region[2]-f.Region[0])*(f.Region[3]-f.Region[1])<page.Width*page.Height*.85&&f.Region[2]-f.Region[0]>=10&&f.Region[3]-f.Region[1]>=10).ToList();
        double? Gutter(PdfLayoutBlock a,PdfLayoutBlock b){
            var low=(a.Region[0]+a.Region[2])/2;var high=(b.Region[0]+b.Region[2])/2;
            var occupied=page.Blocks.Where(x=>x.Region[1]>=region[1]&&x.Region[3]<=bottom).Select(x=>x.Region)
                .Concat(pictures.Where(x=>x.Region[1]>=region[1]&&x.Region[3]<=bottom).Select(x=>x.Region))
                .Where(x=>x[2]>low&&x[0]<high).Select(x=>(L:Math.Max(low,x[0]),R:Math.Min(high,x[2]))).OrderBy(x=>x.L).ToList();
            var cursor=low;var gaps=new List<(double L,double R)>();foreach(var x in occupied){if(x.L-cursor>=8)gaps.Add((cursor,x.L));cursor=Math.Max(cursor,x.R);}if(high-cursor>=8)gaps.Add((cursor,high));
            var gap=gaps.OrderByDescending(x=>x.R-x.L).FirstOrDefault();return gap.R-gap.L>=8?(gap.L+gap.R)/2:null;
        }
        var index=row.FindIndex(b=>b.Id==title.Id);
        if(index<0)return Empty("Ambiguous","El título no tiene una región estable.");
        if(index>0){var x=Gutter(row[index-1],title);if(x is null)return Empty("Ambiguous","No se separan inequívocamente las columnas.");region[0]=x.Value;}
        if(index+1<row.Count){var x=Gutter(title,row[index+1]);if(x is null)return Empty("Ambiguous","No se separan inequívocamente las columnas.");region[2]=x.Value;}
        // A smaller peer title may not be classified as a heading. One detected title
        // never authorizes text from the whole page: require an isolated aligned image
        // to bound that column, otherwise preserve only the verified title/citation.
        bool textBoundaryUnknown=false;
        if(row.Count==1){
            var center=(title.Region[0]+title.Region[2])/2;
            var aligned=pictures.Where(f=>Inside(f.Region,region)&&f.Region[0]<=center&&f.Region[2]>=center).ToList();
            bool overlaps(PdfFigure a,PdfFigure b)=>a.Id!=b.Id&&a.Region[0]<b.Region[2]&&a.Region[2]>b.Region[0]&&a.Region[1]<b.Region[3]&&a.Region[3]>b.Region[1];
            if(aligned.Count==1&&!pictures.Any(p=>overlaps(aligned[0],p))){
                var image=aligned[0];region[0]=Math.Max(region[0],Math.Min(title.Region[0],image.Region[0])-8);
                region[2]=Math.Min(region[2],Math.Max(title.Region[2],image.Region[2])+8);region[3]=Math.Min(region[3],image.Region[3]);
            }else textBoundaryUnknown=true;
        }
        var charStart=page.Text.IndexOf(citedText,StringComparison.Ordinal);
        if(charStart<0||page.Text.IndexOf(citedText,charStart+1,StringComparison.Ordinal)>=0)return Empty("Unavailable","La geometría no coincide con el segmento citado.");
        var start=Utf8.GetByteCount(page.Text.AsSpan(0,charStart));var length=Utf8.GetByteCount(citedText);
        if(title.TextUtf8Start<start||title.TextUtf8Start+title.TextUtf8Length>start+length)return Empty("Unavailable","El título queda fuera del segmento citado.");
        var eligible=page.Blocks.Where(b=>b.Id!=title.Id&&Inside(b.Region,region)).OrderBy(b=>b.Region[1]).ThenBy(b=>b.Region[0]).ToList();
        var selected=new List<PdfLayoutBlock>();int budget=0;
        foreach(var b in eligible){if(textBoundaryUnknown||b.TextUtf8Start<start||b.TextUtf8Start+b.TextUtf8Length>start+length||selected.Count==8||budget+b.TextUtf8Length>1200)continue;selected.Add(b with{TextUtf8Start=b.TextUtf8Start-start});budget+=b.TextUtf8Length;}
        var images=textBoundaryUnknown?[]:pictures.Where(f=>Inside(f.Region,region)).ToList();
        return new(images.Count==1?"Ready":"TextOnly",title.Text,title.Id,region,selected,images.Count==1?images:[],textBoundaryUnknown||selected.Count!=eligible.Count,
            images.Count==1?"Región aislada con una ilustración candidata.":"No hay una única ilustración dentro de la región; se conserva solo el texto verificable.");
    }
}
