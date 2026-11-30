using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object OwnMemberReferenceCatalog(string snapshotId,long generation,int offset,CodeSourceRevision? configuration)
    {
        // Same read-only snapshot/profile gate as the existing includes catalog.
        var selected=IncludesScope(snapshotId,generation,configuration);
        Wire.Require(offset is >=0 and <=100000,"Catalog offset out of bounds.");
        var structures=_workspace!.StructureUnits().Select(x=>x.Result).Where(s=>s.SnapshotId==snapshotId&&s.Generation==generation
            &&s.Analysis.Complete&&s.Analysis.Declarations.Any(d=>d.DeclaringClass is not null)).ToDictionary(s=>s.Id);
        var entries=_workspace.DataUnits().Select(x=>x.Result).Where(d=>d.Analysis.Complete&&structures.ContainsKey(d.StructureResultId))
            .OrderBy(d=>d.UnitPath,StringComparer.Ordinal).ThenBy(d=>d.Id,StringComparer.Ordinal).ToList();
        return new {snapshotId,generation,profileId=selected.Snapshot.Profile.Fingerprint,offset,take=100,total=entries.Count,
            units=entries.Skip(offset).Take(100).Select(d=>new {d.UnitPath,structureResultId=d.StructureResultId,dataResultId=d.Id}),
            scopeStatement="Only current complete data/structure pairs with declared own members. No inherited lookup or runtime verification."};
    }
    public AblOwnMemberReferenceReport OwnMemberReferences(string snapshotId,long generation,string? structureResultId,
        string? dataResultId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        RequireAvailable();var selected=Inspect(snapshotId);RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current&&selected.Generation==generation,"La revision o generacion del reporte cambio.");
        Wire.Require(configuration is not null&&(configuration.AnalysisProfileExplicit??(configuration.RepositorySourceId is null)),"Se requiere perfil explicito.");
        RequireConfiguredProfile(snapshotId,configuration);
        Wire.Require(ProfileStatus(selected.Snapshot,true,configuration.Profile,true).AnalysisCurrent==true,"Perfil de analisis no vigente.");
        Wire.Require(!string.IsNullOrWhiteSpace(structureResultId)&&structureResultId.Length<=256
            &&!string.IsNullOrWhiteSpace(dataResultId)&&dataResultId.Length<=256,"Selecciona estructura y datos exactos.");
        Wire.Require(_workspace!.StructureUnits().Any(u=>u.Result.Id==structureResultId&&u.Result.SnapshotId==snapshotId&&u.Result.Generation==generation),"Estructura ajena a la revision.");
        var result=_workspace.ReadOwnMemberReferences(structureResultId,dataResultId,cancellation);
        Wire.Require(result.SnapshotId==snapshotId&&result.Generation==generation&&result.ProfileId==selected.Snapshot.Profile.Fingerprint,"Reporte de otro contexto.");
        return result;
    }
    public object OwnMemberProvenanceCatalog(string snapshotId,long generation,string? structureResultId,string? dataResultId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var baseline=OwnMemberReferences(snapshotId,generation,structureResultId,dataResultId,configuration,cancellation);
        var unit=_workspace!.StructureUnits().Single(x=>x.Result.Id==structureResultId).Result;
        var maps=_workspace.ProfileIncludeMaps().Select(x=>x.Result).Where(m=>m.SnapshotId==snapshotId&&m.Generation==generation&&m.ProfileId==baseline.ProfileId
            &&m.Projection.Roots.Count(r=>r.UnitPath==unit.UnitPath)==1).OrderBy(m=>m.Id,StringComparer.Ordinal).ToList();
        Wire.Require(maps.Count<=100,"Demasiados mapas; no se trunca el catalogo.");
        return new {baselineId=baseline.Id,snapshotId,generation,profileId=baseline.ProfileId,maps=maps.Select(m=>new {m.Id,m.AdapterVersion,m.Projection.Complete,m.Projection.BudgetExhausted})};
    }
    public AblOwnMemberProvenanceReport OwnMemberProvenance(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var baseline=OwnMemberReferences(snapshotId,generation,structureResultId,dataResultId,configuration,cancellation);
        Wire.Require(!string.IsNullOrWhiteSpace(includeMapId)&&includeMapId.Length<=256,"Selecciona un mapa de includes exacto.");
        var result=_workspace!.ReadOwnMemberReferenceProvenance(structureResultId!,dataResultId!,includeMapId,cancellation);
        Wire.Require(result.Baseline.Id==baseline.Id&&result.IncludeMapId==includeMapId,"La identidad del reporte cambio.");
        return result;
    }
    public AblExpandedNominalReport ExpandedOwnMemberScopes(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedProvenanceId,CodeSourceRevision? configuration,CancellationToken cancellation,bool typed=false,bool extended=false,bool terminalFinally=false,bool labeledWhile=false,bool availableElse=false)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedProvenanceId)&&expectedProvenanceId.Length<=256,"Selecciona procedencia exacta antes de reconstruir.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        Wire.Require(provenance.Id==expectedProvenanceId,"La procedencia cambio.");
        var result=availableElse?_workspace!.ReadExpandedAvailableElseScopes(structureResultId!,dataResultId!,includeMapId!,cancellation):labeledWhile?_workspace!.ReadExpandedLabeledWhileScopes(structureResultId!,dataResultId!,includeMapId!,cancellation):terminalFinally?_workspace!.ReadExpandedTerminalFinallyScopes(structureResultId!,dataResultId!,includeMapId!,cancellation):extended?_workspace!.ReadExpandedRichTypedScopes(structureResultId!,dataResultId!,includeMapId!,cancellation):typed?_workspace!.ReadExpandedTypedScopes(structureResultId!,dataResultId!,includeMapId!,cancellation)
            :_workspace!.ReadExpandedOwnMemberScopes(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.ProvenanceReportId==provenance.Id,"Reconstruccion ajena.");return result;
    }
    public AblTypedObjectUsesReport RichTypedHandleUses(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona ambitos tipados exactos.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ReadRichTypedHandleUses(structureResultId!,dataResultId!,includeMapId!,cancellation:cancellation);
        Wire.Require(result.Expanded.Id==expectedExpandedId&&result.Expanded.ProvenanceReportId==provenance.Id,"Los ambitos tipados cambiaron.");return result;
    }
    public AblTypedObjectUsesReport ExplicitTypedObjectUses(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona ambitos tipados exactos.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ReadExplicitTypedObjectUses(structureResultId!,dataResultId!,includeMapId!,cancellation:cancellation);
        Wire.Require(result.Expanded.Id==expectedExpandedId&&result.Expanded.ProvenanceReportId==provenance.Id,"Los ambitos tipados cambiaron.");return result;
    }
    public AblExpandedUseContrastReport CertifiedExpandedOwnMemberUseContrast(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona ambitos expandidos exactos.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ContrastCertifiedExpandedOwnMemberUses(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.Expanded.Id==expectedExpandedId&&result.ProvenanceReportId==provenance.Id,"El reporte expandido cambio.");return result;
    }
    public AblExpandedUseContrastReport RichExpandedOwnMemberUseContrast(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona ambitos expandidos exactos.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ContrastRichExpandedOwnMemberUses(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.Expanded.Id==expectedExpandedId&&result.ProvenanceReportId==provenance.Id,"El reporte expandido cambio.");return result;
    }
    public AblExpandedUseContrastReport ExpandedOwnMemberUseContrast(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona ambitos expandidos exactos.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ContrastExpandedOwnMemberUses(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.Expanded.Id==expectedExpandedId&&result.ProvenanceReportId==provenance.Id,"El reporte expandido cambio.");return result;
    }
    public AblOpaqueNameInventory OpaqueOwnMemberNames(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona el reporte expandido exacto.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ReadOpaqueNominalNames(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.ExpandedReportId==expectedExpandedId&&result.ProvenanceReportId==provenance.Id,"El inventario opaco pertenece a otro reporte.");return result;
    }
    public AblExpandedDiagnosticOriginsReport ExpandedDiagnosticOrigins(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona el reporte expandido exacto.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ReadExpandedDiagnosticOrigins(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.ExpandedReportId==expectedExpandedId&&result.ProvenanceReportId==provenance.Id,"Diagnosticos ajenos al reporte seleccionado.");return result;
    }
    public AblIncludedAssignmentsReport IncludedAssignments(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona el reporte expandido exacto.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ReadIncludedAssignments(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.Usage.Expanded.Id==expectedExpandedId&&result.Usage.ProvenanceReportId==provenance.Id,"Usos incluidos ajenos al reporte seleccionado.");return result;
    }    public AblIncludedSimpleUsesReport IncludedSimpleUses(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedExpandedId)&&expectedExpandedId.Length<=256,"Selecciona el reporte expandido exacto.");
        var provenance=OwnMemberProvenance(snapshotId,generation,structureResultId,dataResultId,includeMapId,configuration,cancellation);
        var result=_workspace!.ReadIncludedSimpleUses(structureResultId!,dataResultId!,includeMapId!,cancellation);
        Wire.Require(result.Expanded.Id==expectedExpandedId&&result.ProvenanceReportId==provenance.Id,"Usos incluidos ajenos al reporte seleccionado.");return result;
    }
    public AblIncludedDependencyTrace IncludedDependenciesV2(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,string? expectedAssignmentsId,string? declarationId,int maxDepth,int maxNodes,int maxEdges,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedAssignmentsId)&&expectedAssignmentsId.Length<=256&&!string.IsNullOrWhiteSpace(declarationId)&&declarationId.Length<=256,"Selecciona asignaciones y declaracion exactas.");
        var assignments=IncludedAssignments(snapshotId,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,configuration,cancellation);
        Wire.Require(assignments.Id==expectedAssignmentsId,"Asignaciones distintas de la seleccion.");
        var result=_workspace!.TraceIncludedAssignmentInputsV2(structureResultId!,dataResultId!,includeMapId!,declarationId!,maxDepth,maxNodes,maxEdges,cancellation);
        Wire.Require(result.Input.Id==assignments.Id,"Asignaciones cambiaron durante consulta.");return result;
    }
    public AblIncludedDependencyTrace IncludedDependencies(string snapshotId,long generation,string? structureResultId,string? dataResultId,string? includeMapId,string? expectedExpandedId,string? expectedAssignmentsId,string? declarationId,int maxDepth,int maxNodes,int maxEdges,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedAssignmentsId)&&expectedAssignmentsId.Length<=256&&!string.IsNullOrWhiteSpace(declarationId)&&declarationId.Length<=256,"Selecciona asignaciones y declaracion exactas.");
        var assignments=IncludedAssignments(snapshotId,generation,structureResultId,dataResultId,includeMapId,expectedExpandedId,configuration,cancellation);
        Wire.Require(assignments.Id==expectedAssignmentsId,"Asignaciones distintas de la seleccion.");
        var result=_workspace!.TraceIncludedAssignmentInputs(structureResultId!,dataResultId!,includeMapId!,declarationId!,maxDepth,maxNodes,maxEdges,cancellation);
        Wire.Require(result.Input.Id==assignments.Id,"Asignaciones cambiaron durante consulta.");return result;
    }

}






