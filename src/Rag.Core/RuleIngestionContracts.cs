namespace Rag.Core;
public sealed record RuleIngestionDossier(string Id, string Version, string DiscoveryPlanId, string? CheckpointId,
    string SnapshotId, string ProfileId, long Generation, RuleCandidateLimits Limits, string State,
    RuleCandidateReport? Report, string? ReportSha256, List<string> Reasons, long CreatedRevision)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RuleEffectPropagationLimits? PropagationLimits { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RuleEffectPropagation? EffectPropagation { get; init; }
}
internal static class RuleIngestionContract
{
    internal const string Version = "rule-candidate-ingestion/2", LegacyVersion = "rule-candidate-ingestion/1";
    internal static string Id(string plan, RuleCandidateLimits limits, RuleEffectPropagationLimits? propagation = null) => Wire.Id(Version, plan, Wire.Encode(limits), Wire.Encode(propagation ?? new()));
    internal static void Validate(WorkspaceState s, RuleIngestionDossier d)
    {
        Wire.Require(s.DiscoveryPlans.TryGetValue(d.DiscoveryPlanId, out var p), "Expediente de ingesta sin plan.");
        d.Limits.Validate();
        Wire.Require(d.Version is Version or LegacyVersion && d.Id == (d.Version == LegacyVersion ? Wire.Id(LegacyVersion,p.Id,Wire.Encode(d.Limits)) : Id(p.Id,d.Limits,d.PropagationLimits)) && d.SnapshotId == p.SnapshotId
            && d.ProfileId == p.ProfileId && d.Generation == p.Generation && p.Recipe.Direction == "outgoing"
            && d.CreatedRevision > p.RegisteredRevision && d.CreatedRevision <= s.Revision
            && d.State is "Candidates" or "NoCandidatesInScope" or "Partial" or "Cancelled" or "Failed"
            && d.Reasons is not null, "Identidad o estado de expediente de ingesta inválidos.");
        if (d.Version == LegacyVersion) Wire.Require(d.PropagationLimits is null && d.EffectPropagation is null, "Expediente v1 reinterpretado.");
        else { Wire.Require(d.PropagationLimits is not null, "Expediente v2 sin presupuesto de propagación."); d.PropagationLimits.Validate(); }
        DiscoveryCheckpoint? checkpoint = null;
        if(d.CheckpointId is not null) Wire.Require(s.DiscoveryCheckpoints.TryGetValue(d.CheckpointId,out checkpoint)
            && checkpoint.PlanId == p.Id && checkpoint.RegisteredRevision < d.CreatedRevision, "Checkpoint ajeno al expediente.");
        Wire.Require((d.Report is null) == (d.ReportSha256 is null), "Hash sin reporte de candidatos.");
        if(d.Report is { } r)
        {
            Wire.Require(checkpoint is { CompletedStages: >= 4 } && r.ExploreResultId == checkpoint.Outputs.ExploreResultId
                && r.DataMapId == checkpoint.Outputs.DataMapId && r.SnapshotId == d.SnapshotId && r.ProfileId == d.ProfileId
                && r.Generation == d.Generation && Wire.Encode(r.Limits) == Wire.Encode(d.Limits)
                && d.ReportSha256 == Wire.Hash(Wire.Encode(r)), "Reporte de candidatos ajeno o alterado.");
            if (d.Version == Version)
            {
                Wire.Require(d.EffectPropagation is not null && Wire.Encode(d.EffectPropagation.Limits) == Wire.Encode(d.PropagationLimits), "Propagación o presupuesto ausentes.");
                RuleEffectPropagationBuilder.Validate(s,r,d.EffectPropagation);
                Wire.Require(d.State is not ("Candidates" or "NoCandidatesInScope") || d.EffectPropagation.Converged, "Éxito con propagación parcial.");
            }
            Wire.Require(d.State is not ("Candidates" or "NoCandidatesInScope") || r.Complete
                && (d.State == "Candidates" ? r.Candidates.Count > 0 : r.Candidates.Count == 0), "Cobertura de candidatos incoherente.");
        }
        else Wire.Require(d.State is not ("Candidates" or "NoCandidatesInScope") && d.EffectPropagation is null, "Éxito de ingesta sin reporte.");
    }
}
