using Rag.Core;
namespace Rag.Web;
internal sealed record PdfFigureIngestInput(string ResultId,string EvidenceId);
internal sealed record PdfFigurePreparation(string State,int Count,bool Reused);
internal sealed record PdfFigureView(string Id,int Page,double[] Region,string Caption,string CaptionKind,
    string SourceSha256,string ContentVersionId,string FigureSha256,string ImageUrl,string OriginalUrl);
internal sealed partial class LocalWorkbench
{
    private string? _figurePython;
    private string? _figureWorker;
    private PdfFigureEvidenceStore FigureStore=>new(Path.Combine(_store.DirectoryPath,"pdf-figure-evidence"));
    private static string FigureKey(CitationView view)=>PdfFigureEvidenceStore.Key(view.ResultId,view.SourceSha256!,view.SnapshotId);
    private static string LayoutFigureKey(CitationView view)=>PdfFigureEvidenceStore.LayoutKey(view.ResultId,view.SourceSha256!,view.SnapshotId);
    private PdfFigureReport? CurrentFigures(CitationView view)=>FigureStore.Load(LayoutFigureKey(view),view.SourceSha256!)??FigureStore.Load(FigureKey(view),view.SourceSha256!);
    private static string FigurePreparationState(PdfFigureReport report)=>report.Omissions?.Count>0?"Partial":report.Figures.Count==0?"Empty":"Complete";
    private static string FigureUrl(CitationView view,PdfFigure f,PdfFigureReport report)=>$"/api/evidence/{view.ResultId}/{view.Id}/figures/{f.Id}"+(report.LayoutVersion is null?"":"?layout=true");
    public async Task<object> IngestPdfFigures(PdfFigureIngestInput input,CancellationToken token)
        => await PreparePublishedPdfFigures(input,token);
    private async Task<PdfFigurePreparation> PreparePublishedPdfFigures(PdfFigureIngestInput input,CancellationToken token)
    {
        Wire.Require(ManagesLibrary&&_figurePython is not null&&_figureWorker is not null,"La ingesta visual requiere gestión y Docling configurado.");
        var original=Evidence(input.ResultId,input.EvidenceId,token,true);
        Wire.Require(original.View.Page is null||original.Original is not null,"Las ilustraciones se preparan solo en archivos PDF de hasta 1 MiB. El texto y las citas de este documento siguen disponibles.");
        Wire.Require(original.View.Page is not null&&original.Original is not null,"La cita no identifica un PDF autorizado.");
        var view=original.View;var key=LayoutFigureKey(view);
        if(FigureStore.Load(key,view.SourceSha256!) is {} prior)return new(FigurePreparationState(prior),prior.Figures.Count,true);
        var cached=FigureStore.Reusable(view.SourceSha256!,requireLayout:true);
        var report=cached??await PdfFigureEvidenceStore.ExtractAsync(_figurePython,_figureWorker,original.Original,token);
        var current=Evidence(input.ResultId,input.EvidenceId,token,true);
        Wire.Require(current.View.SourceSha256==report.SourceSha256&&current.View.SnapshotId==view.SnapshotId,"El PDF o permiso cambió durante la ingesta visual.");
        report=report with{PublicationId=input.ResultId,ContentVersionId=view.SnapshotId};
        FigureStore.Publish(key,report,view.SourceSha256!,token);
        return new(FigurePreparationState(report),report.Figures.Count,cached is not null);
    }
    public object PdfFigures(string result,string evidence,string query,CancellationToken token)
    {
        var view=Evidence(result,evidence,token).View;
        if(view.Page is not {} page)return new{state="NotPdf",figures=Array.Empty<PdfFigureView>()};
        var report=CurrentFigures(view);
        if(report is null)return new{state="NotGenerated",figures=Array.Empty<PdfFigureView>()};
        var selected=PdfFigureEvidenceStore.Select(report,page,query);
        _ = Evidence(result,evidence,token);
        return new{state=selected.Count==0?"NoRelevantFigures":"Ready",omittedOnPage=report.Omissions?.Count(o=>o.Page==page)??0,
            figures=selected.Select(f=>new PdfFigureView(f.Id,f.Page,f.Region,f.Caption,f.CaptionKind,
            report.SourceSha256,view.SnapshotId,f.Sha256,FigureUrl(view,f,report),view.Link!)).ToArray()};
    }
    public byte[] PdfFigureBytes(string result,string evidence,string id,CancellationToken token,bool layout=false)
    {
        var view=Evidence(result,evidence,token).View;
        Wire.Require(view.Page.HasValue,"La cita no identifica una página PDF.");
        var report=layout?FigureStore.Load(LayoutFigureKey(view),view.SourceSha256!):FigureStore.Load(FigureKey(view),view.SourceSha256!)??FigureStore.Load(LayoutFigureKey(view),view.SourceSha256!);
        var figure=report?.Figures.SingleOrDefault(f=>f.Id==id&&f.Page==view.Page.Value);
        Wire.Require(figure is not null,"La figura no pertenece a esta cita vigente.");
        var bytes=PdfFigureEvidenceStore.Bytes(figure);_ = Evidence(result,evidence,token);return bytes;
    }
}
