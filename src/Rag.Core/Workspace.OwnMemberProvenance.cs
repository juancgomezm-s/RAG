namespace Rag.Core;

public sealed record AblOwnMemberIncludeUnit(string Id,string UnitPath,string SourceSha256);
public sealed record AblOwnMemberProvenanceReport(string Id,string Version,AblOwnMemberReferenceReport Baseline,
    string IncludeMapId,string IncludeAdapterVersion,AblProfileIncludeRoot Root,bool MapComplete,bool BudgetExhausted,
    List<AblOwnMemberIncludeUnit> Units,List<AblProfileIncludeOccurrence> Occurrences,List<AblProfileIncludeSegment> Segments,
    List<string> ProfileUnknowns,bool SymbolsResolvedThroughIncludes,bool EffectiveContextVerified,bool RuntimeVerified,string ScopeStatement);

public sealed partial class Workspace
{
    public const string OwnMemberProvenanceVersion="abl-own-member-references/2";
    public AblOwnMemberProvenanceReport ReadOwnMemberReferenceProvenance(string structureResultId,string dataResultId,
        string includeMapId,CancellationToken cancellation=default)
    {
        // The v1 report and all historical bindings remain untouched, including ContextUnknown.
        var baseline=ReadOwnMemberReferences(structureResultId,dataResultId,cancellation);
        return _store.Read(state=>
        {
            cancellation.ThrowIfCancellationRequested();
            var structure=state.StructureUnits[structureResultId];var data=state.DataUnits[dataResultId];
            Wire.Require(CurrentStructure(state,structure)&&CurrentData(state,data),"Nominal inputs became obsolete.");
            var map=RequireProfileIncludeMap(state,includeMapId);
            Wire.Require(map.SnapshotId==baseline.SnapshotId&&map.ProfileId==baseline.ProfileId&&map.Generation==baseline.Generation,
                "Include provenance belongs to a different snapshot, profile or generation.");
            var roots=map.Projection.Roots.Where(r=>r.UnitPath==structure.UnitPath).ToList();
            Wire.Require(roots.Count==1,"The physical unit must have one explicit include projection root.");
            var root=roots[0];var units=state.IncludeProfilePreprocessing!.Units;
            Wire.Require(units.TryGetValue(root.UnitResultId,out var source)&&source.SourceSha256==structure.SourceSha256,
                "Projection root does not preserve the physical source identity.");
            var occurrences=map.Projection.Occurrences.Where(o=>o.RootId==root.Id).ToList();
            var segments=map.Projection.Segments.Where(s=>s.RootId==root.Id).ToList();
            Wire.Require(occurrences.Count<=2000&&segments.Count<=5000,"Include provenance report budget exceeded; no silent truncation.");
            var used=new HashSet<string>(StringComparer.Ordinal){root.UnitResultId};
            foreach(var occurrence in occurrences)
            {cancellation.ThrowIfCancellationRequested();used.Add(occurrence.UnitResultId);if(occurrence.TargetUnitResultId is {} target)used.Add(target);}
            foreach(var segment in segments){used.Add(segment.AnchorUnitResultId);if(segment.SourceUnitResultId is {} sourceId)used.Add(sourceId);}
            var physical=used.Order(StringComparer.Ordinal).Select(id=>new AblOwnMemberIncludeUnit(id,units[id].UnitPath,units[id].SourceSha256)).ToList();
            var unknowns=state.Snapshots[baseline.SnapshotId].Profile.Unknowns().ToList();
            var id=Wire.Id(OwnMemberProvenanceVersion,baseline.Id,map.Id,Wire.Encode(root),Wire.Encode(physical),Wire.Encode(occurrences),Wire.Encode(segments),Wire.Encode(unknowns));
            return new AblOwnMemberProvenanceReport(id,OwnMemberProvenanceVersion,baseline,map.Id,map.AdapterVersion,root,map.Projection.Complete,map.Projection.BudgetExhausted,
                physical,occurrences,segments,unknowns,false,false,false,
                "Read-only include provenance for the exact declared profile. CandidateExpanded is not effective expansion verification. Physical and generated segments remain distinct. v1 statuses unchanged; no symbol resolution through includes, inherited lookup or runtime execution claimed.");
        });
    }
}
