namespace Rag.Core;
public sealed partial class Workspace
{
    // Instance-scoped synchronization seam for the defensive Core harness; unset in production.
    internal Action? RuleIngestionBeforePublish { get; set; }
    internal Action<int>? RulePropagationAfterStep { get; set; }
    /// <summary>Opción explícita posterior a Scan: analiza y sella candidatos antes de consultas. No modifica Scan.</summary>
    public RuleIngestionDossier AnalyzeRuleIngestion(string snapshotId, DiscoveryRecipe recipe,
        RuleCandidateLimits? limits = null, CancellationToken cancellation = default, RuleEffectPropagationLimits? propagationLimits = null)
    {
        limits ??= new(20000,1000,10000,128); limits.Validate();
        propagationLimits ??= new(); propagationLimits.Validate();
        Wire.Require(recipe.Direction == "outgoing" && recipe.MaxTasksPerStage <= 1000
            && limits.MaxCandidates <= 1000 && limits.MaxBindings <= 20000 && limits.MaxEvidenceReferences <= 10000,
            "Ingesta de candidatos requiere salida por raíz y presupuestos acotados.");
        var existing = _store.Read(s =>
        {
            var snapshot = SnapshotById(s,snapshotId); DiscoveryContract.ValidateRecipe(snapshot,recipe);
            Wire.Require(s.Latest.GetValueOrDefault(snapshot.SourceId)==snapshotId,"Revisión de ingesta obsoleta.");
            var planId=DiscoveryContract.PlanId(snapshotId,snapshot.Profile.Fingerprint,s.SourceGenerations[snapshot.SourceId],Wire.Hash(Wire.Encode(recipe)));
            var d=s.RuleIngestionDossiers?.GetValueOrDefault(RuleIngestionContract.Id(planId,limits,propagationLimits));
            if(d is not null) RequireCurrentRuleIngestion(s,d);
            return d;
        });
        if(existing is not null)return existing;
        var plan=PrepareDiscovery(snapshotId,recipe);
        var view=ShowDiscovery(plan.Id);var stages=view.Checkpoint?.CompletedStages??0;
        if(stages<4 && !cancellation.IsCancellationRequested)
            view=RunDiscovery(plan.Id,4-stages,"rule-ingestion",cancellation:cancellation);
        Wire.Require(view.TaskState!="EnCurso","Análisis de ingesta en curso; espere al propietario del claim.");
        RuleCandidateReport? report=null;
        if(view.Checkpoint is {CompletedStages: >=4} cp && !cancellation.IsCancellationRequested)
            report=SuggestRuleCandidates(cp.Outputs.ExploreResultId!,limits,cancellation);
        var propagation=report is null?null:AnalyzeRuleEffectPropagation(report,propagationLimits,cancellation);
        var state=cancellation.IsCancellationRequested?"Cancelled":report is {Complete:true} && propagation is {Converged:true}
            ? report.Candidates.Count==0?"NoCandidatesInScope":"Candidates"
            : view.PendingTasks.Any(t=>t.Task.State==WorkState.Fallida)?"Failed":"Partial";
        var reasons=report?.StopReasons.ToList()??new List<string>();
        reasons.AddRange(propagation?.StopReasons??[]);
        if(state is "Partial" or "Cancelled" or "Failed")reasons.Add(state.ToUpperInvariant());
        RuleIngestionBeforePublish?.Invoke();
        var publish = false;
        return _store.Update(s=>
        {
            var current=RequireDiscovery(s,plan.Id);
            Wire.Require(DiscoveryContract.Last(s,plan.Id)?.Id==view.Checkpoint?.Id,"El checkpoint cambió antes de sellar.");
            if(report is not null) HypothesisInput(s,report.ExploreResultId);
            var id=RuleIngestionContract.Id(plan.Id,limits,propagationLimits);
            s.RuleIngestionDossiers??=new(StringComparer.Ordinal);
            if(s.RuleIngestionDossiers.TryGetValue(id,out var prior))return prior;
            // Recheck producer cancellation at the serialized publication boundary.
            // A prior immutable winner is returned above without republishing it.
            if(cancellation.IsCancellationRequested)
            {
                state="Cancelled";
                reasons.Add("CANCELLED");
            }
            var dossier=new RuleIngestionDossier(id,RuleIngestionContract.Version,plan.Id,view.Checkpoint?.Id,
                current.SnapshotId,current.ProfileId,current.Generation,limits,state,report,
                report is null?null:Wire.Hash(Wire.Encode(report)),reasons.Distinct(StringComparer.Ordinal).ToList(),s.Revision+1)
                {PropagationLimits=propagationLimits,EffectPropagation=propagation};
            s.RuleIngestionDossiers.Add(id,dossier);publish=true;return dossier;
        }, _=>publish);
    }
    private RuleEffectPropagation AnalyzeRuleEffectPropagation(RuleCandidateReport report,RuleEffectPropagationLimits limits,CancellationToken cancellation)
    {
        var p=_store.Read(s=>RuleEffectPropagationBuilder.Build(s,report,limits,cancellation,RulePropagationAfterStep));
        if(cancellation.IsCancellationRequested)return p;
        var ids=RuleEffectPropagationBuilder.Citations(p).Select(c=>c.EvidenceId).Distinct(StringComparer.Ordinal).ToList();
        if(ids.Count==0)return p;
        var metadata=_store.Read(s=>{var snapshot=s.Snapshots[p.SnapshotId];var paths=ids.Select(id=>s.Evidence[id].UnitPath).Distinct(StringComparer.Ordinal).ToHashSet();
            var units=snapshot.Entries.Where(e=>paths.Contains(e.Path)).ToList();return(snapshot,units);});
        string? stop=null;IReadOnlyList<AblEvidenceExcerpt>? excerpts=null;
        if(metadata.units.Count>1000||metadata.units.Any(u=>u.State!=EntryState.Incluida||u.Bytes is null||u.Bytes>4L*1024*1024)||metadata.units.Sum(u=>u.Bytes??0)>64L*1024*1024)stop="READ_BUDGET";
        else try{excerpts=ReadAblEvidenceBatch(metadata.snapshot.SourceId,metadata.snapshot.Root,p.SnapshotId,ids,cancellation);}
            catch(OperationCanceledException){stop="READ_CANCELLED";}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentOutOfRangeException){stop="READ_FAILED";}
        if(cancellation.IsCancellationRequested)stop="READ_CANCELLED";
        // Revalidate activation/maps after external reads; a stale producer cannot seal.
        _store.Read(s=>HypothesisInput(s,p.ExploreResultId));
        if(excerpts is not null)p=RuleEffectPropagationBuilder.Attach(p,excerpts.ToDictionary(e=>e.Evidence.Id,StringComparer.Ordinal));
        if(stop is not null)p=RuleEffectPropagationBuilder.Seal(p with{State=stop=="READ_CANCELLED"?"Cancelled":"Partial",Converged=false,
            StopReasons=p.StopReasons.Append(stop).Concat(stop=="READ_CANCELLED"?["CANCELLED"]:[]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()});
        return p;
    }
    private static void RequireCurrentRuleIngestion(WorkspaceState s,RuleIngestionDossier d)
    {
        var p=RequireDiscovery(s,d.DiscoveryPlanId);
        if(d.Report is not null)HypothesisInput(s,d.Report.ExploreResultId);
        Wire.Require(p.ProfileId==d.ProfileId&&p.Generation==d.Generation,"Expediente de otro perfil o generación.");
    }
    public RuleIngestionDossier ReadRuleIngestion(string id)=>_store.Read(s=>
    {
        var d=s.RuleIngestionDossiers?.GetValueOrDefault(id);Wire.Require(d is not null,"Expediente de ingesta inexistente.");
        RequireCurrentRuleIngestion(s,d);return d;
    });
    public List<RuleIngestionDossier> RuleIngestionDossiers(string snapshotId)=>_store.Read(s=>
    {
        var snapshot=SnapshotById(s,snapshotId);
        Wire.Require(s.Latest.GetValueOrDefault(snapshot.SourceId)==snapshotId,"Revisión de ingesta obsoleta.");
        return (s.RuleIngestionDossiers?.Values ?? Enumerable.Empty<RuleIngestionDossier>())
            .Where(d=>d.SnapshotId==snapshotId).OrderBy(d=>d.CreatedRevision).ToList();
    });
}
