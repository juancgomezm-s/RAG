using Rag.Core;
namespace Rag.Web;
internal sealed record CodeExpandedDiagnosticPackage(string Format,string ReportId,AblExpandedDiagnosticOriginsReport Report,int RequestedCitations,int MaxCitations,int MaxCitationBytes,long SelectedCitationBytes,List<AblEvidenceExcerpt> Citations,List<CodeOwnMemberEvidenceOmission> Omissions,bool EvidenceReadComplete,bool TextDecodedComplete,bool BindingMayProceed,bool RuntimeVerified,string Notice);
internal sealed partial class CodeWorkbench
{
 public CodeExpandedDiagnosticPackage ExportExpandedDiagnostics(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,string? expectedReportId,int maxCitations,int maxCitationBytes,CodeSourceRevision? configuration,CancellationToken cancellation)
 {
  Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId)&&expectedReportId.Length<=256,"Selecciona el diagnostico exacto antes de exportar.");
  Wire.Require(maxCitations is >=1 and <=500&&maxCitationBytes is >=1 and <=262144,"Presupuesto de citas fuera de limites.");
  var report=ExpandedDiagnosticOrigins(snapshotId,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,configuration,cancellation);
  Wire.Require(report.Id==expectedReportId,"El diagnostico cambio; no se sustituye la exportacion.");
  var ids=new HashSet<string>(StringComparer.Ordinal);
  foreach(var diagnostic in report.Diagnostics)foreach(var origin in diagnostic.Origins)
  {cancellation.ThrowIfCancellationRequested();if(origin.SourceUnitPath is not null&&origin.SourceByteOffset is not null&&origin.SourceEvidenceId is {} id)ids.Add(id);}
  var records=_workspace!.Evidence().Where(e=>ids.Contains(e.Id)).ToDictionary(e=>e.Id,StringComparer.Ordinal);var selected=new List<string>();var omitted=new List<CodeOwnMemberEvidenceOmission>();long bytes=0;
  foreach(var id in ids.Order(StringComparer.Ordinal))
  {
   cancellation.ThrowIfCancellationRequested();Wire.Require(records.TryGetValue(id,out var record)&&record.SnapshotId==snapshotId&&record.ProfileId==report.ProfileId&&record.Generation==generation,"La cita no pertenece al contexto del diagnostico.");
   var size=record.Location.ByteLength;var reason=size is <=0 or >8192?"PhysicalRangePreviewLimit":selected.Count>=maxCitations?"CitationCountBudget":bytes+size>maxCitationBytes?"CitationByteBudget":null;
   if(reason is not null){omitted.Add(new(id,reason));continue;}selected.Add(id);bytes+=size;
  }
  var citations=_workspace.ReadAblEvidenceBatch(SourceId,_root!,snapshotId,selected,cancellation).ToList();
  Wire.Require(ExpandedDiagnosticOrigins(snapshotId,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,configuration,cancellation).Id==report.Id,"El contexto cambio durante la exportacion.");
  return new("abl-expanded-diagnostic-package/1",report.Id,report,ids.Count,maxCitations,maxCitationBytes,bytes,citations,omitted,omitted.Count==0,citations.All(c=>c.Text is not null),false,false,
   "Observed diagnostics with physical containing-segment citations verified at read time. Citation completeness concerns requested physical citations only, not diagnostic completeness or absence of blockers. Generated/unmapped ranges remain explicit in report. Not an atomic source snapshot, semantic validation or runtime proof.");
 }
}
