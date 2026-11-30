namespace Rag.Core;

internal static class EvaluationCampaignProjection
{
    internal const string Version = "evaluation-campaign/1", Kind = "abl.evaluation-campaign.v1";
    internal const string AssessmentVersion = "evaluation-campaign/2";
    internal const string AdjudicatedVersion = "evaluation-campaign/3";
    internal const string IncidentOverlapVersion = "evaluation-campaign/4";
    internal static List<CampaignSampleManifest> Manifest(WorkspaceState s, CampaignSpec spec)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.Key) && spec.Samples is not null && spec.Samples.Count is >= 2 and <= 32
            && spec.Samples.All(x => x is not null) && spec.Samples.Select(x => x.Key).Distinct().Count() == spec.Samples.Count
            && spec.Samples.Select(x => x.ProtocolId).Distinct().Count() == spec.Samples.Count, "Campaña/muestras vacías, duplicadas o fuera de límite.");
        Wire.Require(spec.Samples.Any(x => x.Role == "Development") && spec.Samples.Any(x => x.Role == "HeldOut"), "Declare desarrollo y muestra reservada por separado.");
        Wire.Require(spec.Requirements is not null && spec.Requirements.Count is >= 1 and <= 7 && spec.Requirements.All(r => r is not null)
            && spec.Requirements.Select(r => r.Dimension).Distinct().Count() == spec.Requirements.Count, "Requisitos de medición vacíos/duplicados.");
        foreach (var r in spec.Requirements) Wire.Require(HypothesisEvaluationProjection.Dimensions.Contains(r.Dimension) && (r.Precision || r.Recall)
            && (r.Dimension != "Evidence" || !r.Recall), "Dimensión/métrica obligatoria inválida.");
        var seen = new HashSet<string>(StringComparer.Ordinal); var manifests = new List<CampaignSampleManifest>(); string? variants = null;
        foreach (var sample in spec.Samples)
        {
            Wire.Require(HypothesisProjection.Key(sample.Key) && sample.Role is "Development" or "HeldOut" && sample.AfterSampleKeys is not null
                && sample.AfterSampleKeys.Distinct().Count() == sample.AfterSampleKeys.Count && sample.AfterSampleKeys.All(seen.Contains), "Claves/roles/dependencias de muestra inválidos; declare antecedentes antes de utilizarlos.");
            Wire.Require(s.EvaluationProtocols.TryGetValue(sample.ProtocolId, out var p), "Protocolo de muestra desconocido.");
            var variantSet = Wire.Encode(p.Spec.Variants.OrderBy(v => v.Key, StringComparer.Ordinal).ToList());
            Wire.Require(variants is null || variants == variantSet, "Las variantes y versiones declaradas deben coincidir entre las muestras."); variants = variantSet;
            var snapshot = s.Snapshots[p.SnapshotId]; var entries = snapshot.Entries.Where(e => !e.IsDirectory && e.State == EntryState.Incluida).OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
            var digest = Wire.Hash(Wire.Encode(entries.OrderBy(e => e.Sha256, StringComparer.Ordinal).ThenBy(e => e.Bytes).Select(e => new { e.Bytes, e.Sha256 }).ToList()));
            manifests.Add(new(sample.Key, p.Id, p.SnapshotId, p.ProfileId, p.Generation, digest, p.Spec.ReferenceSha256, entries.Count, snapshot.IsPartial, snapshot.Profile.Unknowns())); seen.Add(sample.Key);
        }
        return manifests;
    }
    internal static void ValidateIncident(EvaluationCampaign c, CampaignIncidentSpec spec, WorkspaceState s)
    {
        Wire.Require(spec is not null && spec.Category is "DataLeak" or "SessionMix" or "ReferenceLeak" && HypothesisProjection.Key(spec.ReporterDeclaration)
            && HypothesisProjection.Key(spec.ReasonCode), "Incidencia/categoría/declarante/motivo inválidos.");
        Wire.Require(spec.SampleKey is null || c.Spec.Samples.Any(x => x.Key == spec.SampleKey), "Muestra ajena a la incidencia.");
        Wire.Require(spec.VariantKey is null || c.Spec.Samples.Where(x => spec.SampleKey is null || x.Key == spec.SampleKey)
            .Any(x => s.EvaluationProtocols[x.ProtocolId].Spec.Variants.Any(v => v.Key == spec.VariantKey)), "Variante ajena a la incidencia.");
    }
    internal static List<string> RelevantIncidents(WorkspaceState s, EvaluationCampaign target, long asOf)
    {
        var ids = new List<string>();
        foreach (var incident in s.CampaignIncidents.Values.Where(i => i.RegisteredRevision <= asOf))
        {
            if (incident.CampaignId == target.Id) { ids.Add(incident.Id); continue; }
            var source = s.EvaluationCampaigns[incident.CampaignId];
            var affected = source.Samples.Where(x => incident.Spec.SampleKey is null || x.Key == incident.Spec.SampleKey).ToList();
            if (incident.Spec.Category is "DataLeak" or "ReferenceLeak")
            {
                if (target.Samples.Any(t => affected.Any(a => a.CorpusSha256 == t.CorpusSha256 || a.ReferenceSha256 == t.ReferenceSha256))) ids.Add(incident.Id);
            }
            else
            {
                var fingerprints = affected.SelectMany(a => s.EvaluationProtocols[a.ProtocolId].Spec.Variants)
                    .Where(v => incident.Spec.VariantKey is null || v.Key == incident.Spec.VariantKey).Select(FlowFingerprint).ToHashSet(StringComparer.Ordinal);
                if (target.Samples.SelectMany(t => s.EvaluationProtocols[t.ProtocolId].Spec.Variants).Any(v => fingerprints.Contains(FlowFingerprint(v)))) ids.Add(incident.Id);
            }
        }
        return ids.Order(StringComparer.Ordinal).ToList();
    }
    internal static (bool Shared, bool Unknown) DataLeakOverlap(WorkspaceState s, EvaluationCampaign target, CampaignIncident incident)
    {
        var source = s.EvaluationCampaigns[incident.CampaignId];
        var affected = source.Samples.Where(x => incident.Spec.SampleKey is null || x.Key == incident.Spec.SampleKey).ToList();
        static (HashSet<(string, long)> Hashes, bool Unknown) Files(WorkspaceState state, IEnumerable<CampaignSampleManifest> samples)
        {
            var hashes = new HashSet<(string, long)>(); var unknown = false;
            foreach (var manifest in samples)
            {
                var entries = state.Snapshots[manifest.SnapshotId].Entries.Where(e => !e.IsDirectory && e.State == EntryState.Incluida).ToList();
                unknown |= manifest.InventoryPartial || manifest.IncludedUnits == 0 || entries.Any(e => e.Sha256 is null || e.Bytes is null);
                foreach (var entry in entries.Where(e => e.Sha256 is not null && e.Bytes is not null)) hashes.Add((entry.Sha256!, entry.Bytes!.Value));
            }
            return (hashes, unknown);
        }
        var a = Files(s, affected); var b = Files(s, target.Samples);
        return (a.Hashes.Overlaps(b.Hashes), a.Unknown || b.Unknown);
    }
    internal static List<string> RelevantIncidentsWithFileOverlap(WorkspaceState s, EvaluationCampaign target, long asOf)
    {
        var ids = RelevantIncidents(s, target, asOf).ToHashSet(StringComparer.Ordinal);
        foreach (var incident in s.CampaignIncidents.Values.Where(i => i.RegisteredRevision <= asOf && i.CampaignId != target.Id && i.Spec.Category == "DataLeak"))
        {
            var relation = DataLeakOverlap(s, target, incident);
            if (relation.Shared || relation.Unknown) ids.Add(incident.Id);
        }
        return ids.Order(StringComparer.Ordinal).ToList();
    }
    private static string FlowFingerprint(EvaluationVariant v) => Wire.Hash(Wire.Encode(new { v.SystemVersion, v.InstructionsSha256, v.ModelVersion }));
    internal static void ValidateSelection(WorkspaceState s, EvaluationCampaign c, CampaignAssessmentSpec spec)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.ReviewerDeclaration) && spec.Selections is not null && spec.Selections.Count <= 1024
            && spec.Selections.All(x => x is not null) && spec.Selections.Select(x => Wire.Id(x.SampleKey, x.VariantKey)).Distinct().Count() == spec.Selections.Count, "Selecciones/revisor de campaña inválidos o duplicados.");
        foreach (var selection in spec.Selections)
        {
            var sample = c.Samples.SingleOrDefault(x => x.Key == selection.SampleKey); Wire.Require(sample is not null, "Selección de otra muestra.");
            Wire.Require(s.EvaluationResults.TryGetValue(selection.SourceResultId, out var result), "Medición seleccionada inexistente.");
            var run = s.EvaluationRuns[result.RunId]; Wire.Require(run.ProtocolId == sample.ProtocolId && run.VariantKey == selection.VariantKey, "Medición de otra muestra/variante.");
            if (selection.ReferenceResultId is { } reference)
                Wire.Require(s.ReferenceEvaluationResults.TryGetValue(reference, out var r) && r.SourceResultId == result.Id, "Comparación adjudicada de otra medición.");
        }
    }
    internal static List<string> Dependencies(WorkspaceState s, CampaignAssessmentSpec spec) => spec.Selections
        .Select(x => s.HypothesisPackages[s.EvaluationRuns[s.EvaluationResults[x.SourceResultId].RunId].PackageId!].TaskId).Distinct().Order(StringComparer.Ordinal).ToList();
    internal static List<string> ObservedRuns(WorkspaceState s, EvaluationCampaign c, long asOf)
    {
        var protocols = c.Samples.Select(x => x.ProtocolId).ToHashSet(StringComparer.Ordinal);
        return s.EvaluationRuns.Values.Where(r => protocols.Contains(r.ProtocolId) && r.RegisteredRevision <= asOf).Select(r => r.Id).Order(StringComparer.Ordinal).ToList();
    }
    private static HashSet<string> Ancestors(CampaignSpec spec, CampaignSampleSpec sample)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal); var pending = new Stack<string>(sample.AfterSampleKeys);
        while (pending.TryPop(out var key)) if (seen.Add(key)) foreach (var parent in spec.Samples.Single(x => x.Key == key).AfterSampleKeys) pending.Push(parent);
        return seen;
    }
    private static List<CampaignSampleManifest> Earlier(EvaluationCampaign c, CampaignSampleSpec sample)
    {
        var ancestors = Ancestors(c.Spec, sample);
        return c.Spec.Samples.TakeWhile(x => x.Key != sample.Key).Where(x => x.Role == "Development" || ancestors.Contains(x.Key)).Select(x => c.Samples.Single(m => m.Key == x.Key)).ToList();
    }
    internal static List<(string Held, string Previous, string Sha256, long Bytes)> SharedFiles(WorkspaceState s, EvaluationCampaign c)
    {
        var matches = new HashSet<(string Held, string Previous, string Sha256, long Bytes)>();
        foreach (var held in c.Spec.Samples.Where(x => x.Role == "HeldOut"))
        {
            var heldManifest = c.Samples.Single(x => x.Key == held.Key);
            var files = s.Snapshots[heldManifest.SnapshotId].Entries.Where(x => !x.IsDirectory && x.State == EntryState.Incluida && x.Sha256 is not null && x.Bytes is not null).Select(x => (x.Sha256!, x.Bytes!.Value)).ToHashSet();
            foreach (var previous in Earlier(c, held))
                foreach (var entry in s.Snapshots[previous.SnapshotId].Entries.Where(x => !x.IsDirectory && x.State == EntryState.Incluida && x.Sha256 is not null && x.Bytes is not null))
                    if (files.Contains((entry.Sha256!, entry.Bytes!.Value))) matches.Add((held.Key, previous.Key, entry.Sha256!, entry.Bytes!.Value));
        }
        return matches.OrderBy(x => x.Held, StringComparer.Ordinal).ThenBy(x => x.Previous, StringComparer.Ordinal).ThenBy(x => x.Sha256, StringComparer.Ordinal).ThenBy(x => x.Bytes).ToList();
    }
    internal static void ValidateSharedDecision(WorkspaceState s, EvaluationCampaign c, CampaignSharedFileDecisionSpec spec)
    {
        Wire.Require(spec is not null && spec.Decision is "Accept" or "Withdraw" && HypothesisProjection.Key(spec.ReviewerDeclaration)
            && HypothesisProjection.Key(spec.ReasonCode) && HypothesisProjection.Key(spec.EvidenceReference), "Decisión, declarante, motivo o referencia inválidos.");
        Wire.Require(SharedFiles(s, c).Contains((spec.HeldSampleKey, spec.PreviousSampleKey, spec.Sha256, spec.Bytes)), "La decisión no corresponde a un archivo compartido de esta campaña.");
    }
    internal static List<string> CurrentSharedDecisions(WorkspaceState s, EvaluationCampaign c, long asOf) => s.CampaignSharedFileDecisions.Values
        .Where(x => x.CampaignId == c.Id && x.RegisteredRevision <= asOf)
        .GroupBy(x => (x.Spec.HeldSampleKey, x.Spec.PreviousSampleKey, x.Spec.Sha256, x.Spec.Bytes))
        .Select(g => g.OrderByDescending(x => x.RegisteredRevision).First().Id).Order(StringComparer.Ordinal).ToList();
    internal static bool IsIncidentOverlapPlan(CampaignAssessmentPlan p) => p.SharedDecisionIds is not null
        && p.Id == Wire.Id("campaign-assessment", p.CampaignId, p.InputSha256, Wire.Encode(p.IncidentIds), Wire.Encode(p.ObservedRunIds), Wire.Encode(p.SharedDecisionIds), IncidentOverlapVersion);
    internal static CampaignAssessment Build(WorkspaceState s, EvaluationCampaign c, CampaignAssessmentPlan plan, CampaignBudget budget, string version, CancellationToken cancellation = default)
    {
        Wire.Require(version is Version or AssessmentVersion or AdjudicatedVersion or IncidentOverlapVersion, "Versión de evaluación de campaña desconocida.");
        budget.Validate(); var count = c.Spec.Samples.Sum(x => s.EvaluationProtocols[x.ProtocolId].Spec.Variants.Count);
        if (count > budget.MaxSlots || plan.IncidentIds.Count > budget.MaxIncidents) throw new EvaluationBudgetException("Presupuesto de variantes/incidencias de campaña agotado.");
        var issues = new List<CampaignIssue>(); var slots = new List<CampaignSlot>();
        var exactIncidents = version == IncidentOverlapVersion ? RelevantIncidents(s, c, s.Revision).ToHashSet(StringComparer.Ordinal) : null;
        foreach (var id in plan.IncidentIds)
        {
            var incident = s.CampaignIncidents[id];
            var unknown = version == IncidentOverlapVersion && incident.Spec.Category == "DataLeak" && !exactIncidents!.Contains(id)
                && !DataLeakOverlap(s, c, incident).Shared;
            issues.Add(unknown ? new("INCIDENT_OVERLAP_UNDETERMINED", "Pending", IncidentId: id) : new("INCIDENT_" + incident.Spec.Category, "Blocking", IncidentId: id));
        }
        foreach (var sample in c.Spec.Samples)
        {
            cancellation.ThrowIfCancellationRequested(); var manifest = c.Samples.Single(x => x.Key == sample.Key); var protocol = s.EvaluationProtocols[sample.ProtocolId];
            if (manifest.InventoryPartial || manifest.IncludedUnits == 0) issues.Add(new("CORPUS_PARTIAL_OR_EMPTY", "Pending", sample.Key));
            if (manifest.ProfileUnknowns.Count > 0) issues.Add(new("PROFILE_UNKNOWN", "Pending", sample.Key));
            if (sample.Role == "HeldOut")
            {
                var ancestors = Ancestors(c.Spec, sample);
                var earlier = c.Spec.Samples.TakeWhile(x => x.Key != sample.Key).Where(x => x.Role == "Development" || ancestors.Contains(x.Key)).Select(x => c.Samples.Single(m => m.Key == x.Key)).ToList();
                if (earlier.Any(x => x.CorpusSha256 == manifest.CorpusSha256 || x.ReferenceSha256 == manifest.ReferenceSha256)) issues.Add(new("HELDOUT_REUSED_CONTENT_OR_REFERENCE", "Blocking", sample.Key));
                if (version is AssessmentVersion or AdjudicatedVersion or IncidentOverlapVersion)
                {
                    var entries = s.Snapshots[manifest.SnapshotId].Entries.Where(x => !x.IsDirectory && x.State == EntryState.Incluida).ToList();
                    var previousEntries = earlier.SelectMany(x => s.Snapshots[x.SnapshotId].Entries.Where(e => !e.IsDirectory && e.State == EntryState.Incluida)).ToList();
                    if (entries.Concat(previousEntries).Any(x => x.Sha256 is null || x.Bytes is null))
                        issues.Add(new("CORPUS_FILE_HASH_UNKNOWN", "Pending", sample.Key));
                    var hashes = previousEntries.Where(x => x.Sha256 is not null && x.Bytes is not null).Select(x => (x.Sha256, x.Bytes)).ToHashSet();
                    if (entries.Any(x => x.Sha256 is not null && x.Bytes is not null && hashes.Contains((x.Sha256, x.Bytes))))
                    {
                        var shared = version is AdjudicatedVersion or IncidentOverlapVersion ? SharedFiles(s, c).Where(x => x.Held == sample.Key).ToList() : [];
                        var decisions = (plan.SharedDecisionIds ?? []).Select(id => s.CampaignSharedFileDecisions[id].Spec).ToList();
                        var allAccepted = (version is AdjudicatedVersion or IncidentOverlapVersion) && shared.All(x => decisions.Any(d => d.HeldSampleKey == x.Held && d.PreviousSampleKey == x.Previous && d.Sha256 == x.Sha256 && d.Bytes == x.Bytes && d.Decision == "Accept"));
                        issues.Add(new("HELDOUT_SHARED_FILE_CONTENT_REVIEW", allAccepted ? "Informational" : "Pending", sample.Key));
                    }
                }
                if (!c.Spec.Samples.Any(x => x.Role == "Development" && ancestors.Contains(x.Key))) issues.Add(new("TUNING_ANTECEDENT_NOT_DECLARED", "Pending", sample.Key));
            }
            foreach (var variant in protocol.Spec.Variants)
            {
                cancellation.ThrowIfCancellationRequested(); var run = plan.ObservedRunIds.Select(id => s.EvaluationRuns[id]).SingleOrDefault(r => r.ProtocolId == protocol.Id && r.VariantKey == variant.Key);
                var selected = plan.Spec.Selections.SingleOrDefault(x => x.SampleKey == sample.Key && x.VariantKey == variant.Key);
                EvaluationMeasurement? measured = selected is null ? null : s.EvaluationResults[selected.SourceResultId].Measurement;
                var adjusted = selected?.ReferenceResultId is { } refId ? s.ReferenceEvaluationResults[refId].Measurement : null;
                slots.Add(new(sample.Key, sample.Role, variant.Key, run?.Outcome ?? "NotRecorded", selected?.SourceResultId, measured, adjusted));
                if (run is null) issues.Add(new("RUN_NOT_RECORDED", "Pending", sample.Key, variant.Key));
                else if (run.Outcome != "Frozen") issues.Add(new("RUN_" + run.Outcome, "Blocking", sample.Key, variant.Key));
                else if (selected is null) issues.Add(new("MEASUREMENT_NOT_SELECTED", "Pending", sample.Key, variant.Key));
                if (measured is null) continue;
                if (!measured.Complete || measured.Metrics.Any(m => m.NotAdjudicable > 0)) issues.Add(new("ADJUDICATION_INCOMPLETE", "Pending", sample.Key, variant.Key));
                if (sample.Role != "HeldOut") continue;
                foreach (var requirement in c.Spec.Requirements)
                {
                    var d = protocol.Spec.Dimensions.Single(x => x.Kind == requirement.Dimension); var m = measured.Metrics.Single(x => x.Dimension == d.Kind);
                    if (requirement.Precision && d.MinimumPrecision is null || requirement.Recall && d.MinimumRecall is null || requirement.MinimumSample && d.MinimumAdjudicated is null)
                        issues.Add(new("PRIOR_CRITERION_NOT_CONFIGURED", "Pending", sample.Key, variant.Key, d.Kind));
                    if (requirement.Precision && m.Precision.Value is null || requirement.Recall && m.Recall.Value is null) issues.Add(new("REQUIRED_METRIC_UNAVAILABLE", "Pending", sample.Key, variant.Key, d.Kind));
                    if (requirement.MinimumSample && d.MinimumAdjudicated is { } min && m.CorrectSupported + m.Incorrect + m.InsufficientEvidence < min) issues.Add(new("MINIMUM_SAMPLE_NOT_MET", "Pending", sample.Key, variant.Key, d.Kind));
                    if (requirement.Precision && d.MinimumPrecision is { } p && m.Precision.Value < p || requirement.Recall && d.MinimumRecall is { } r && m.Recall.Value < r)
                        issues.Add(new("PRIOR_TARGET_NOT_MET", "Blocking", sample.Key, variant.Key, d.Kind));
                }
            }
        }
        var status = issues.Any(i => i.Severity == "Blocking") ? "Blocked" : issues.Any(i => i.Severity == "Pending") ? "Pending" : "ReadyForIndependentReview";
        return new(status, count, plan.Spec.Selections.Count, slots, issues, plan.IncidentIds, "TechnicalReadinessOnly",
            ["CUSTODY_AND_REVIEWER_DECLARATIONS_NOT_AUTHENTICATED", "EXACT_CONTENT_REUSE_CHECK_NOT_PROOF_OF_INDEPENDENCE", "NO_GLOBAL_METRIC_AGGREGATION_OR_AUTOMATIC_PROMOTION"]);
    }
}
