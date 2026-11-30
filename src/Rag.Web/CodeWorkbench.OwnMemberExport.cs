using Rag.Core;
namespace Rag.Web;
internal sealed record CodeOwnMemberEvidenceOmission(string EvidenceId,string Reason);
internal sealed record CodeOwnMemberEvidencePackage(string Format,string ReportId,AblOwnMemberReferenceReport Baseline,
    AblOwnMemberProvenanceReport? Provenance,int RequestedCitations,int MaxCitations,int MaxCitationBytes,
    long SelectedCitationBytes,List<AblEvidenceExcerpt> Citations,List<CodeOwnMemberEvidenceOmission> Omissions,
    bool EvidenceReadComplete,bool TextDecodedComplete,bool SymbolsResolvedThroughIncludes,bool RuntimeVerified,string Notice);
internal sealed partial class CodeWorkbench
{
    public CodeOwnMemberEvidencePackage ExportOwnMemberEvidence(string snapshotId,long generation,string? structureResultId,
        string? dataResultId,string? includeMapId,string? expectedReportId,int maxCitations,int maxCitationBytes,
        CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId)&&expectedReportId.Length<=256,"Selecciona el reporte exacto antes de exportar.");
        Wire.Require(maxCitations is >=1 and <=500&&maxCitationBytes is >=1 and <=262144,"Presupuesto de citas fuera de limites.");
        var baseline=OwnMemberReferences(snapshotId,generation,structureResultId,dataResultId,configuration,cancellation);
        var provenance=includeMapId is null?null:OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var reportId=provenance?.Id??baseline.Id;
        Wire.Require(reportId==expectedReportId&&(provenance is null||provenance.Baseline.Id==baseline.Id),"El reporte cambio; no se sustituye la exportacion.");
        var ids=new HashSet<string>(StringComparer.Ordinal);
        void Add(string? id){if(!string.IsNullOrWhiteSpace(id))ids.Add(id);}
        foreach(var scope in baseline.Scopes)Add(scope.HeaderEvidenceId);
        foreach(var reference in baseline.References){Add(reference.AccessEvidenceId);foreach(var id in reference.DeclarationEvidenceIds)Add(id);}
        if(provenance is not null)
        {
            foreach(var occurrence in provenance.Occurrences){Add(occurrence.MarkerEvidenceId);Add(occurrence.TargetEvidenceId);}
            // Only original source ranges: virtual EvidenceId and generated anchors are not physical citations.
            foreach(var segment in provenance.Segments)if(segment.SourceLocation is not null)Add(segment.SourceEvidenceId);
        }
        var records=_workspace!.Evidence().Where(e=>ids.Contains(e.Id)).ToDictionary(e=>e.Id,StringComparer.Ordinal);
        var selected=new List<string>();var omitted=new List<CodeOwnMemberEvidenceOmission>();long bytes=0;
        foreach(var id in ids.Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(records.TryGetValue(id,out var record)&&record.SnapshotId==snapshotId&&record.ProfileId==baseline.ProfileId&&record.Generation==generation,"La evidencia del reporte ya no pertenece al contexto vigente.");
            var size=record.Location.ByteLength;
            var reason=size is <=0 or >8192?"PhysicalRangePreviewLimit":selected.Count>=maxCitations?"CitationCountBudget":bytes+size>maxCitationBytes?"CitationByteBudget":null;
            if(reason is not null){omitted.Add(new(id,reason));continue;}
            selected.Add(id);bytes+=size;
        }
        var citations=_workspace.ReadAblEvidenceBatch(SourceId,_root!,snapshotId,selected,cancellation).ToList();
        // Recheck current identity after physical I/O. This is not a transaction across external files.
        var after=includeMapId is null?OwnMemberReferences(snapshotId,generation,structureResultId,dataResultId,configuration,cancellation).Id
            :OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation).Id;
        Wire.Require(after==reportId,"El contexto cambio durante la exportacion.");
        return new("abl-own-member-evidence-package/1",reportId,baseline,provenance,ids.Count,maxCitations,maxCitationBytes,bytes,
            citations,omitted,omitted.Count==0,citations.All(c=>c.Text is not null),false,false,
            "Citas fisicas verificadas al leer, no snapshot atomico de archivos ni validacion semantica. Omisiones explicitas por presupuesto. Rangos virtuales/generados no se presentan como citas fisicas. /1 y /2 conservan incertidumbre; no resuelve simbolos por includes ni demuestra ejecucion.");
    }
}
