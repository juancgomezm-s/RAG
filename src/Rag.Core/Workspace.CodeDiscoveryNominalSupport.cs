namespace Rag.Core;
public sealed record CodeDiscoveryNominalSupport(string Version,string ResultId,string GraphId,string DataMapId,string SnapshotId,string ProfileId,long Generation,
    string CandidateKey,string BindingId,string UnitResultId,string AccessId,string UnitPath,string SourceSha256,string DataBindingStatus,
    bool Complete,List<string> BlockReasons,string? IncludeMapId,string? ContrastId,AblExpandedUseContrast? Reference,AblExpandedNominalReport? Expanded,
    bool EffectiveBindingVerified,bool RuntimeVerified,string ScopeStatement)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AblTypedAccessSupport? TypedReference { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? TargetType { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? TargetId { get; init; }
}
public sealed partial class Workspace
{
    public CodeDiscoveryNominalSupport ReadCodeDiscoveryNominalSupport(string sourceId,string root,string resultId,string candidateKey,string expectedDataMapId,CancellationToken cancellation=default)
        =>ReadCodeDiscoveryNominalSupportCore(sourceId,root,resultId,"candidate",candidateKey,expectedDataMapId,false,cancellation);
    public CodeDiscoveryNominalSupport ReadCodeDiscoveryTypedNominalSupport(string sourceId,string root,string resultId,string targetType,string targetId,string expectedDataMapId,CancellationToken cancellation=default)
        =>ReadCodeDiscoveryNominalSupportCore(sourceId,root,resultId,targetType,targetId,expectedDataMapId,true,cancellation);
    private CodeDiscoveryNominalSupport ReadCodeDiscoveryNominalSupportCore(string sourceId,string root,string resultId,string targetType,string candidateKey,string expectedDataMapId,bool typed,CancellationToken cancellation)
    {
        Wire.Require(targetType is "candidate" or "openQuestion","Unknown review target type.");
        cancellation.ThrowIfCancellationRequested();
        var selected=_store.Read(state=>
        {
            var result=RequireExploreResult(state,resultId);Wire.Require(CurrentExploreResult(state,result)&&result.Analysis.Complete,"Nominal support requires a complete current exploration.");
            var graph=state.ExploreGraphs[result.GraphId];var data=state.DataMaps[graph.DataMapId];
            Wire.Require(data.Id==expectedDataMapId,"The selected review data map changed.");
            var snapshot=RequireAblSnapshot(state,sourceId,root,data.SnapshotId);
            AblDataBinding binding;
            if(targetType=="candidate")
            {
            var suggestions=HypothesisSuggestionBuilder.Build(state,result,CodeDiscoveryReviewLimits.DecisionSuggestions,cancellation);
            Wire.Require(suggestions.Complete,"Candidate inventory is incomplete.");
            var candidate=suggestions.Items.SingleOrDefault(c=>c.Key==candidateKey);Wire.Require(candidate is not null,"Candidate is not part of this exploration.");
            binding=data.Graph.Bindings.Single(b=>b.Id==candidate.BindingId);
            Wire.Require(binding.UnitResultId==candidate.DataResultId&&data.UnitResultIds.Contains(binding.UnitResultId),"Candidate data unit mismatch.");
            }
            else
            {
                var question=graph.Graph.Needs.SingleOrDefault(n=>n.Id==candidateKey&&result.Analysis.NeedIds.Contains(n.Id)&&n.Code.StartsWith("DATA_",StringComparison.Ordinal));
                Wire.Require(question is not null,"Question is not a data need in this exploration.");
                var bindings=data.Graph.Bindings.Where(b=>question.SourceEvidenceIds.Contains(b.EvidenceId)&&question.SourceEvidenceIds.Contains(b.SourceEvidenceId)).ToList();
                Wire.Require(bindings.Count==1,"Question does not identify a unique data binding.");binding=bindings[0];
            }
            var unit=state.DataUnits[binding.UnitResultId];var access=unit.Analysis.Accesses.Single(a=>a.Id==binding.AccessId);
            Wire.Require(CurrentData(state,unit)&&unit.SnapshotId==data.SnapshotId&&unit.ProfileId==data.ProfileId&&unit.Generation==data.Generation
                &&access.StatementId==binding.StatementId&&access.Role==binding.Role&&access.Name==binding.Name,"Access identity changed.");
            var schemaTableNames=state.SchemaMaps[data.SchemaMapId].Objects.Where(o=>o.Definition.Kind=="Table").Select(o=>o.Definition.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return(Result:result,Graph:graph,Data:data,Unit:unit,Access:access,Binding:binding,Snapshot:snapshot,SchemaTableNames:schemaTableNames);
        });
        var maps=ProfileIncludeMaps().Where(m=>m.Current&&m.Result.SnapshotId==selected.Data.SnapshotId&&m.Result.ProfileId==selected.Data.ProfileId&&m.Result.Generation==selected.Data.Generation).ToList();
        var blocks=new List<string>();AblExpandedUseContrastReport? contrast=null;AblExpandedUseContrast? reference=null;AblTypedAccessSupport? typedReference=null;
        if(maps.Count!=1)blocks.Add("CURRENT_PROFILE_INCLUDE_MAP_NOT_UNIQUE_OR_MISSING");
        else
        {
            contrast=ContrastCertifiedExpandedOwnMemberUses(selected.Unit.StructureResultId,selected.Unit.Id,maps[0].Result.Id,cancellation);
            blocks.AddRange(contrast.BlockReasons);
            Wire.Require(contrast.Baseline.SnapshotId==selected.Data.SnapshotId&&contrast.Baseline.ProfileId==selected.Data.ProfileId&&contrast.Baseline.Generation==selected.Data.Generation,"Nominal support profile changed.");
            if(contrast.ComparisonComplete)
            {
                reference=contrast.References.SingleOrDefault(r=>r.AccessId==selected.Access.Id);
                if(reference is null&&typed)typedReference=ReadTypedAccessSupport(selected.Unit,selected.Access,selected.Binding,selected.SchemaTableNames,maps[0].Result.Id,contrast.Expanded,blocks,cancellation);
                if(reference is null&&typedReference is null)blocks.Add("SELECTED_BINDING_OUTSIDE_NOMINAL_REFERENCE_SUBSET");
                else if(reference is not null)Wire.Require(reference.Name==selected.Access.Name&&reference.PhysicalLocation==selected.Access.Location,"Nominal access does not match the selected binding.");
            }
        }
        cancellation.ThrowIfCancellationRequested();
        _store.Read(state=>{Wire.Require(state.ExploreResults.TryGetValue(resultId,out var result)&&CurrentExploreResult(state,result)&&result.GraphId==selected.Graph.Id,"Exploration became obsolete during nominal support.");return true;});
        return new(typed?"code-discovery-nominal-support/2":"code-discovery-nominal-support/1",resultId,selected.Graph.Id,selected.Data.Id,selected.Data.SnapshotId,selected.Data.ProfileId,selected.Data.Generation,
            targetType=="candidate"?candidateKey:"",selected.Binding.Id,selected.Unit.Id,selected.Access.Id,selected.Unit.UnitPath,selected.Unit.SourceSha256,selected.Binding.Status,
            blocks.Count==0,blocks,maps.Count==1?maps[0].Result.Id:null,contrast?.Id,reference,contrast?.Expanded,false,false,
            "Read-only nominal assistance for this exact review candidate and data binding. Declared/hypothetical profile is not verified effective. No decision, binding, rule validation or historical migration performed; old and current IDs are not interchangeable.")
            {TypedReference=typedReference,TargetType=typed?targetType:null,TargetId=typed?candidateKey:null};
    }
}
