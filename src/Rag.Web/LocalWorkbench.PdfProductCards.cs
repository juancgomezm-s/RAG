using System.Text;
using System.Text.RegularExpressions;
using Rag.Core;
namespace Rag.Web;

internal sealed record DeclaredPdfProduct(string Name,List<SourcePageFact> Fields);
internal sealed record PdfPreparationItem(string Path,string State,int Count,bool Reused);
internal sealed partial class LocalWorkbench
{
    // Narrow, document-declared format: one product and literal "Label: value" lines
    // in a single retrieved PDF segment. Never guess attributes from marketing prose.
    internal static DeclaredPdfProduct? ParseDeclaredPdfProduct(string text)
    {
        if(Encoding.UTF8.GetByteCount(text)>8192)return null;
        var matches=Regex.Matches(text,@"(?m)^([^\r\n:]{1,80}):[ \t]*([^\r\n]{1,512})\r?$");
        var names=matches.Cast<Match>().Where(m=>PageWords(m.Groups[1].Value) is "producto" or "nombre del producto").ToList();
        if(names.Count!=1)return null;
        var name=names[0].Groups[2].Value.Trim();if(name.Length is <3 or >160||PageWords(name).Length<3)return null;
        var fields=new List<SourcePageFact>();var labels=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(Match m in matches){
            var label=m.Groups[1].Value.Trim();var key=PageWords(label);
            if(key is "producto" or "nombre del producto" or "figura" or "ilustracion")continue;
            var value=m.Groups[2];if(key.Length==0||value.Value.Any(char.IsControl)||!labels.Add(key)||fields.Count==12)return null;
            var bytes=Encoding.UTF8.GetBytes(value.Value);
            fields.Add(new(label,value.Value,Encoding.UTF8.GetByteCount(text.AsSpan(0,value.Index)),bytes.Length,SourcePageHash(bytes)));
        }
        return fields.Count>0?new(name,fields):null;
    }
    private static bool ProductMentioned(string query,string name)=>(" "+PageWords(query)+" ").Contains(" "+PageWords(name)+" ",StringComparison.Ordinal);
    private static bool ProductIllustration(PdfFigure figure,string name)
    {
        var caption=PageWords(figure.Caption);
        // An explicit label links this occurrence to the name; proximity alone is insufficient.
        return caption=="figura "+PageWords(name)||caption=="ilustracion "+PageWords(name);
    }
    private SearchResult EnrichNativeProductCards(SearchInput input,SearchResult result,CancellationToken token)
    {
        var found=new List<(CitationView Citation,DeclaredPdfProduct Product)>();
        foreach(var c in result.Citations.Where(c=>c.Page.HasValue)){
            var actual=Evidence(c.ResultId,c.Id,token).View;
            var product=ParseDeclaredPdfProduct(actual.Text);
            if(product is not null&&ProductMentioned(input.Query??"",product.Name))found.Add((actual,product));
        }
        if(found.Count==0)return EnrichLayoutProductCards(input,result,token);
        if(found.Count>1)return result with{SourcePage=new("Ambiguous","Hay varias fichas para ese nombre. Precisa el documento o la variante.")};
        var selected=found[0];var view=selected.Citation;var productData=selected.Product;
        var report=CurrentFigures(view);
        var candidates=report?.Figures.Where(f=>f.Page==view.Page&&ProductIllustration(f,productData.Name)).ToList()??[];
        var figures=new List<PdfFigureView>();
        if(candidates.Count==1){var f=candidates[0];figures.Add(new(f.Id,f.Page,f.Region,productData.Name,"declared-product-label",report!.SourceSha256,view.SnapshotId,f.Sha256,
            FigureUrl(view,f,report!),$"/api/evidence/{view.ResultId}/{view.Id}"));}
        _=Evidence(view.ResultId,view.Id,token);
        var bytes=Encoding.UTF8.GetBytes(view.Text);var hash=SourcePageHash(bytes);
        var origin=new SourcePageOrigin(view.UnitPath,view.Page!.Value,view.SourceSha256!,hash,0,bytes.Length,hash,""){TextScope="pdf-citation-segment"};
        return result with{SourcePage=new(figures.Count==1?"Ready":"NoVerifiedIllustration",figures.Count==1?"Información del producto.":"Información del producto; ilustración no disponible.",productData.Name,view,origin,figures){Fields=productData.Fields}};
    }
    public async Task<object> SyncWithProductCardsAsync(LibrarySyncInput input,CancellationToken token)
    {
        Wire.Require(!input.PrepareProductCards||ManagesLibrary&&_figurePython is not null&&_figureWorker is not null,
            "Preparar fichas requiere gestión y Docling configurado.");
        var synced=await SyncAsync(input,token);
        if(!input.PrepareProductCards)return synced;
        var prepared=await PrepareCurrentPdfCardsAsync(synced,token);
        return new{synced.Outcome,synced.Library,pdfPreparation=prepared};
    }
    private async Task<List<PdfPreparationItem>> PrepareCurrentPdfCardsAsync(DocumentLibrarySyncReport synced,CancellationToken token)
    {
        var prepared=new List<PdfPreparationItem>();
        if(synced.Outcome is LibrarySyncOutcome.Published or LibrarySyncOutcome.Unchanged){
            var admin=_workspace.GetDocumentLibraryAdministration(_library!)!;
            var published=_store.Read(s=>s.DocumentLibraries![_library!].Published!.Manifest);
            Wire.Require(published.Id==synced.Library.PublishedId&&admin.Library.PublishedId==published.Id,"La publicación cambió antes de preparar ilustraciones.");
            // Las ilustraciones se preparan de PDF legibles de hasta 1 MiB y 64 páginas; los demás se consultan solo por su texto.
            foreach(var row in admin.Documents.Where(r=>Path.GetExtension(r.Document.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)
                &&r.Unreadable is null&&r.Document.Bytes<=Workspace.LibraryFileByteLimit).Take(8)){
                token.ThrowIfCancellationRequested();
                if(!row.Allowed||!DocumentReaderScope.Allows(row.Audiences)){prepared.Add(new(row.Document.Path,"AccessRevoked",0,false));continue;}
                try{
                    // Published paths may include an inbox prefix; use the result's resource,
                    // not a guessed UnitPath or the current filesystem path.
                    var extracted=_workspace.ReadPublishedLibraryResource(_library!,published.Id,row.Document.ResourceId,row.Document.Sha256,token);
                    Wire.Require(extracted.Complete,"La extracción publicada no está completa.");
                    var segment=extracted.Segments.FirstOrDefault();
                    if(segment is null){prepared.Add(new(row.Document.Path,"NoText",0,false));continue;}
                    if(extracted.Segments.Any(s=>s.Location.PdfPage>64))continue;
                    var report=await PreparePublishedPdfFigures(new(published.Id,segment.EvidenceId),token);
                    prepared.Add(new(row.Document.Path,report.State,report.Count,report.Reused));
                }catch(InvalidOperationException){prepared.Add(new(row.Document.Path,"Failed",0,false));}
            }
        }
        return prepared;
    }
}
