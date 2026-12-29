using Rag.Core;
using System.Text;
namespace Rag.Web;
internal sealed record VisualWalkthroughIngestInput(string ResultId,string EvidenceId,List<VisualCaptureInput> Captures);
internal sealed partial class LocalWorkbench
{
    private VisualWalkthroughCaptureStore WalkthroughStore=>new(Path.Combine(_store.DirectoryPath,"visual-walkthrough-captures"));
    private (CitationView View,byte[] Bytes,VisualWalkthroughManifest? Manifest) ReadWalkthrough(string result,string evidence,CancellationToken token)
    {
        var current=EvidenceOriginal(result,evidence,token);
        // A walkthrough is a small text file, so a large document is never one.
        if(current.View.Page is not null||current.View.Docx is not null||current.View.Csv is not null||current.Original?.Path is not null)return(current.View,[],null);
        Wire.Require(current.Original?.Bytes is not null&&current.View.SourceSha256 is not null,"Falta la fuente verificable del recorrido.");
        return(current.View,current.Original!.Bytes!,VisualWalkthroughEvidence.Parse(current.Original.Bytes!));
    }
    public object VisualWalkthrough(string result,string evidence,CancellationToken token)
    {
        var source=ReadWalkthrough(result,evidence,token);var m=source.Manifest;
        if(m is null)return new{state="NotWalkthrough",steps=Array.Empty<object>()};
        var text=new UTF8Encoding(false,true).GetString(source.Bytes);var prefix=text[..text.IndexOf("\n```json",StringComparison.Ordinal)];
        var steps=m.Steps.Select(s=>{
            var capture=WalkthroughStore.Load(result,source.View.SourceSha256!,source.View.SnapshotId,s.Id,s.CaptureSha256,m.CaptureKind);
            var locator=VisualWalkthroughEvidence.Locate(prefix,VisualWalkthroughEvidence.StepLine(m,s));
            return new{s.Order,s.Id,s.Screen,s.Action,s.Condition,s.NextId,s.Verification,source=locator,
                imageState=capture is null?"MissingCapture":"Available",imageUrl=capture is null?null:$"/api/evidence/{result}/{evidence}/walkthrough/captures/{s.Id}",
                captureSha256=capture?.Capture.Sha256,expectedCaptureSha256=s.CaptureSha256,captureKind=m.CaptureKind};
        }).ToArray();
        _=Evidence(result,evidence,token);
        return new{state=steps.Any(s=>s.imageState=="MissingCapture")?"StepsWithMissingCaptures":"Ready",m.Application,m.ApplicationVersion,m.Role,m.Goal,
            source.View.SourceSha256,contentVersionId=source.View.SnapshotId,source.View.UnitPath,originalUrl=source.View.Link,steps,
            scope="Pasos y condiciones del registro de fuente; no ejecución de la aplicación por el RAG. El rol documentado no concede acceso; rigen los permisos de la biblioteca."};
    }
    public object IngestWalkthroughCaptures(VisualWalkthroughIngestInput input,CancellationToken token)
    {
        Wire.Require(ManagesLibrary,"La ingesta de capturas requiere mantenimiento autorizado.");
        Wire.Require(input.Captures is {Count: >=1 and <=16}&&input.Captures.All(c=>c is not null)&&input.Captures.Select(c=>c.StepId).Distinct().Count()==input.Captures.Count,"Lote de capturas inválido.");
        var source=ReadWalkthrough(input.ResultId,input.EvidenceId,token);var m=source.Manifest;
        Wire.Require(m is not null,"La cita no identifica un registro de recorrido.");
        long total=0;
        // Validate the full batch before writing. Complete individual assets remain valid after cancellation.
        foreach(var capture in input.Captures){var step=m.Steps.SingleOrDefault(s=>s.Id==capture.StepId);Wire.Require(step?.CaptureSha256 is not null&&step.CaptureSha256==capture.Sha256&&m.CaptureKind==capture.Kind,"Captura ajena al registro.");total+=VisualWalkthroughEvidence.CaptureBytes(capture).Length;Wire.Require(total<=8388608,"Lote de imágenes fuera de presupuesto.");}
        foreach(var capture in input.Captures)
        {
            var current=ReadWalkthrough(input.ResultId,input.EvidenceId,token);
            Wire.Require(current.View.SourceSha256==source.View.SourceSha256&&current.View.SnapshotId==source.View.SnapshotId,"El registro o su acceso cambió.");
            WalkthroughStore.Publish(new(input.ResultId,source.View.SnapshotId,source.View.SourceSha256!,capture),capture.Sha256,m.CaptureKind,token);
        }
        return VisualWalkthrough(input.ResultId,input.EvidenceId,token);
    }
    public byte[] WalkthroughCaptureBytes(string result,string evidence,string stepId,CancellationToken token)
    {
        var source=ReadWalkthrough(result,evidence,token);var m=source.Manifest;
        var step=m?.Steps.SingleOrDefault(s=>s.Id==stepId);Wire.Require(step is not null&&m is not null,"Paso no disponible para esta fuente.");
        var capture=WalkthroughStore.Load(result,source.View.SourceSha256!,source.View.SnapshotId,stepId,step.CaptureSha256,m.CaptureKind);
        Wire.Require(capture is not null,"No hay captura disponible; el paso documentado se conserva.");
        var bytes=VisualWalkthroughEvidence.CaptureBytes(capture.Capture);_=Evidence(result,evidence,token);return bytes;
    }
}
