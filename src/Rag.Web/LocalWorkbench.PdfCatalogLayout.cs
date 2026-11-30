using System.Text;
using Rag.Core;
namespace Rag.Web;
internal sealed partial class LocalWorkbench
{
    private List<CitationView> NamedPreparedCatalogCitations(SearchInput input,CancellationToken token)
    {
        var named=new List<CitationView>();
        if(_library is null||input.ResultId is not null)return named;
        var admin=_workspace.GetDocumentLibraryAdministration(_library);if(admin?.Library.PublishedId is not {} publication)return named;
        var manifest=_store.Read(s=>s.DocumentLibraries![_library!].Published!.Manifest);
        Wire.Require(manifest.Id==publication,"La publicación cambió durante la consulta por título.");
        var staged=Workspace.OpenReadOnly(Path.Combine(_store.DirectoryPath,"document-library/state"));
        foreach(var row in admin.Documents.Where(d=>d.Allowed&&DocumentReaderScope.Allows(d.Audiences)&&DocumentQueryPrefilter.Allows(d.Document.ResourceId)&&Path.GetExtension(d.Document.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)).Take(8)){
            token.ThrowIfCancellationRequested();
            var checkpoint=manifest.Completed.Single(c=>c.Document.ResourceId==row.Document.ResourceId);
            var resource=staged.DocumentResults(all:true).Single(r=>r.Result.Id==checkpoint.ResultId).Result.Resources.Single(r=>r.SourceSha256==row.Document.Sha256);
            var segments=resource.Segments.Where(s=>checkpoint.SegmentIds.Contains(s.Id)&&s.Location.PdfPage.HasValue).ToList();
            if(segments.Count==0)continue;
            // Current document authorization precedes reading even its prepared title metadata.
            var authorized=Evidence(publication,segments[0].EvidenceId,token).View;var report=CurrentFigures(authorized);
            if(report?.LayoutVersion!=PdfCatalogLayout.Version)continue;
            foreach(var page in report.LayoutPages!){
                var selection=PdfCatalogLayout.Select(report,page.Page,input.Query??"",page.Text);
                if(selection.State is not ("Ready" or "TextOnly" or "Ambiguous"))continue;
                var title=page.Blocks.SingleOrDefault(b=>b.Id==selection.TitleId);
                var anchor=segments.FirstOrDefault(s=>s.Location.PdfPage==page.Page&&(title is null||s.Text.Contains(title.Text,StringComparison.Ordinal)));
                if(anchor is not null)named.Add(Evidence(publication,anchor.EvidenceId,token).View);
            }
        }
        return named;
    }
    private SearchResult EnrichLayoutProductCards(SearchInput input,SearchResult result,CancellationToken token)
    {
        var found=new List<(CitationView Citation,PdfFigureReport Report,PdfCatalogSelection Selection)>();bool hasLayout=false,ambiguous=false;
        var candidates=result.Citations.Where(c=>c.Page.HasValue).Concat(NamedPreparedCatalogCitations(input,token)).DistinctBy(c=>(c.ResultId,c.Id));
        foreach(var c in candidates){
            var view=Evidence(c.ResultId,c.Id,token).View;var report=CurrentFigures(view);
            if(report?.LayoutVersion!=PdfCatalogLayout.Version)continue;
            hasLayout=true;var selected=PdfCatalogLayout.Select(report,view.Page!.Value,input.Query??"",view.Text);
            if(selected.State=="Ambiguous"){ambiguous=true;continue;}
            if(selected.State is "Ready" or "TextOnly")found.Add((view,report,selected));
        }
        found=found.DistinctBy(f=>(f.Citation.ResultId,f.Citation.UnitPath,f.Citation.Page,f.Selection.TitleId)).ToList();
        if(!hasLayout)return result;
        if(ambiguous||found.Count>1)return result with{SourcePage=new("Ambiguous","La maquetación o el nombre admite varias fichas. Precisa el producto o el documento; no se elige una imagen.")};
        if(found.Count==0)return result with{SourcePage=new("NoMatch","No se identificó una ficha inequívoca dentro de las páginas recuperadas. Precisa el nombre completo; no se añade una imagen.")};
        var f=found[0];var viewSelected=f.Citation;var bytes=Encoding.UTF8.GetBytes(viewSelected.Text);
        var passages=f.Selection.Blocks.Select(b=>{
            var literal=bytes.AsSpan(b.TextUtf8Start,b.TextUtf8Length).ToArray();
            Wire.Require(literal.SequenceEqual(Encoding.UTF8.GetBytes(b.Text)),"El bloque de catálogo no coincide con su cita.");
            return new SourcePagePassage(b.Text,b.Id,b.Region,b.TextUtf8Start,b.TextUtf8Length,SourcePageHash(literal));
        }).ToList();
        var figures=f.Selection.Figures.Select(p=>new PdfFigureView(p.Id,p.Page,p.Region,f.Selection.Name!,"isolated-layout-candidate",f.Report.SourceSha256,viewSelected.SnapshotId,p.Sha256,FigureUrl(viewSelected,p,f.Report),$"/api/evidence/{viewSelected.ResultId}/{viewSelected.Id}")).ToList();
        _=Evidence(viewSelected.ResultId,viewSelected.Id,token);
        var hash=SourcePageHash(bytes);var origin=new SourcePageOrigin(Path.GetFileName(viewSelected.UnitPath),viewSelected.Page!.Value,viewSelected.SourceSha256!,hash,0,bytes.Length,hash,""){TextScope="pdf-layout-citation-segment"};
        var message=figures.Count==0?"Información verificable; no hay una ilustración inequívoca.":"Información del catálogo.";
        if(f.Selection.Partial)message+=" Se muestran los extractos disponibles; la cobertura de la ficha es parcial.";
        return result with{SourcePage=new(figures.Count==0?"NoVerifiedIllustration":"Ready",message,f.Selection.Name,viewSelected,origin,figures){Passages=passages}};
    }
}
