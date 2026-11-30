namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateAblCodeSynthesisPartitionManifests(WorkspaceState state)
    {
        if (state.AblCodeSynthesisPartitionManifests is null) return;
        foreach (var (id, manifest) in state.AblCodeSynthesisPartitionManifests)
        {
            Wire.Require(manifest is not null && id == manifest.Id
                && manifest.Version == AblCodeSynthesisPartitionManifest.CurrentVersion
                && IsAblCodeSynthesisSha256(manifest.CandidateInventorySha256)
                && IsAblCodeSynthesisSha256(manifest.InputSha256)
                && IsAblCodeSynthesisSha256(manifest.RuleCandidateReportId)
                && manifest.Candidates is not null && manifest.CoverageGaps is not null,
                "Manifiesto de particiones sin identidad, inventario o colecciones coherentes.");
            manifest!.Limits.Validate();
            ValidateAblCodeSynthesisGenerator(manifest.Generator);
            Wire.Require(manifest.InputSha256 == manifest.CalculateInputSha256()
                && id == Wire.Id(AblCodeSynthesisPartitionManifest.CurrentVersion, manifest.InputSha256),
                "La huella del manifiesto de particiones no coincide con su contenido.");
            Wire.Require(state.Snapshots.ContainsKey(manifest.SnapshotId)
                && state.ExploreResults.ContainsKey(manifest.ExploreResultId)
                && state.DataMaps.ContainsKey(manifest.DataMapId)
                && state.ControlMaps.ContainsKey(manifest.ControlMapId),
                "Manifiesto sin snapshot, recorrido o mapas persistidos.");
            var snapshot = state.Snapshots[manifest.SnapshotId];
            var explore = state.ExploreResults[manifest.ExploreResultId];
            Wire.Require(state.ExploreGraphs.ContainsKey(explore.GraphId), "Manifiesto sin grafo.");
            var graph = state.ExploreGraphs[explore.GraphId];
            var data = state.DataMaps[manifest.DataMapId];
            var control = state.ControlMaps[manifest.ControlMapId];
            Wire.Require(manifest.Generation > 0 && manifest.Generation <= state.SourceGenerations.GetValueOrDefault(snapshot.SourceId)
                && snapshot.Profile.Fingerprint == manifest.ProfileId
                && graph.SnapshotId == manifest.SnapshotId && graph.ProfileId == manifest.ProfileId
                && graph.Generation == manifest.Generation && graph.DataMapId == manifest.DataMapId
                && data.SnapshotId == manifest.SnapshotId && data.ProfileId == manifest.ProfileId
                && data.Generation == manifest.Generation && data.ControlMapId == manifest.ControlMapId
                && control.SnapshotId == manifest.SnapshotId && control.ProfileId == manifest.ProfileId
                && control.Generation == manifest.Generation,
                "El manifiesto mezcla snapshot, perfil, mapas o activacion.");
            if (manifest.MemberAssignmentMapId is not null)
                Wire.Require(state.MemberAssignmentMaps.TryGetValue(manifest.MemberAssignmentMapId, out var member)
                    && member.SnapshotId == manifest.SnapshotId && member.ProfileId == manifest.ProfileId
                    && member.Generation == manifest.Generation && member.ControlMapId == manifest.ControlMapId,
                    "Manifiesto con mapa de asignaciones incompatible.");
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var partitionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in manifest.Candidates)
            {
                Wire.Require(entry is not null && HypothesisProjection.Key(entry.CandidateKey)
                    && keys.Add(entry.CandidateKey) && partitionIds.Add(entry.PartitionId)
                    && entry.SupportIds is not null && entry.EvidenceIds is not null && entry.BlockedReasons is not null
                    && entry.SupportIds.Distinct(StringComparer.Ordinal).Count() == entry.SupportIds.Count
                    && entry.SupportIds.All(IsAblCodeSynthesisSupportId)
                    && entry.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == entry.EvidenceIds.Count
                    && entry.EvidenceIds.All(evidenceId => state.Evidence.TryGetValue(evidenceId, out var evidence)
                        && evidence.SnapshotId == manifest.SnapshotId && evidence.ProfileId == manifest.ProfileId
                        && evidence.Generation == manifest.Generation),
                    "Particion con claves, soportes o evidencia fuera del inventario.");
                var expectedPartitionId = Wire.Id("abl-code-synthesis-candidate-partition/1", manifest.ExploreResultId,
                    manifest.RuleCandidateReportId, manifest.CandidateInventorySha256,
                    Wire.Hash(Wire.Encode(manifest.Generator)), Wire.Hash(Wire.Encode(manifest.Limits)),
                    manifest.MemberAssignmentMapId ?? "", entry!.CandidateKey);
                Wire.Require(entry.PartitionId == expectedPartitionId
                    && (entry.CandidateInputSha256 is null || IsAblCodeSynthesisSha256(entry.CandidateInputSha256))
                    && (entry.ContextUtf8Bytes is null || entry.ContextUtf8Bytes >= 0)
                    && (entry.PromptUtf8Bytes is null || entry.PromptUtf8Bytes >= 0)
                    && entry.BlockedReasons.All(reason => !string.IsNullOrWhiteSpace(reason))
                    && entry.BlockedReasons.Distinct(StringComparer.Ordinal).Count() == entry.BlockedReasons.Count,
                    "Identidad, huellas o presupuestos de particion invalidos.");
                if (entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus)
                    Wire.Require(entry.CandidateContextComplete && entry.BlockedReasons.Count == 0
                        && entry.CandidateInputSha256 is not null && entry.EvidenceIds.Count > 0
                        && entry.EvidenceIds.Count <= manifest.Limits.MaxEvidenceReferences
                        && entry.ContextUtf8Bytes is > 0 && entry.ContextUtf8Bytes <= manifest.Limits.MaxContextUtf8Bytes
                        && entry.PromptUtf8Bytes is > 0 && entry.PromptUtf8Bytes <= manifest.Generator.MaxPromptUtf8Bytes,
                        "Una particion Ready no puede ocultar huecos o exceder presupuesto.");
                else
                    Wire.Require(entry.Status == AblCodeSynthesisPartitionManifest.BlockedStatus
                        && !entry.CandidateContextComplete && entry.BlockedReasons.Count > 0,
                        "Una particion no preparada debe conservar bloqueo y motivo.");
            }
            Wire.Require(manifest.Candidates.Select(entry => entry.CandidateKey)
                    .SequenceEqual(manifest.Candidates.Select(entry => entry.CandidateKey).Order(StringComparer.Ordinal))
                && manifest.AllPartitionsReady == (manifest.Candidates.Count > 0
                    && manifest.Candidates.All(entry => entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus))
                && manifest.CoverageGaps.All(reason => !string.IsNullOrWhiteSpace(reason))
                && manifest.CoverageGaps.Distinct(StringComparer.Ordinal).Count() == manifest.CoverageGaps.Count
                && (manifest.SourceReportComplete || manifest.CoverageGaps.Contains("RULE_CANDIDATE_REPORT_PARTIAL", StringComparer.Ordinal)),
                "El manifiesto no conserva orden, estados o huecos de cobertura.");
        }
    }

    private static AblCodeSynthesisCandidatePartition? ValidatePartitionPlanBinding(WorkspaceState state, AblCodeSynthesisPlan plan)
    {
        if (plan.Version == AblCodeSynthesisVersion)
        {
            Wire.Require(plan.PartitionManifestId is null && plan.PartitionId is null
                && plan.PartitionCandidateKey is null && plan.PartitionCandidateContextComplete is null,
                "Un plan historico no puede adquirir alcance de particion.");
            return null;
        }
        Wire.Require(plan.Version == AblCodeSynthesisPartitionManifest.PartitionPlanVersion
            && plan.PartitionManifestId is not null && plan.PartitionId is not null
            && plan.PartitionCandidateKey is not null && plan.PartitionCandidateContextComplete == true
            && state.AblCodeSynthesisPartitionManifests is not null
            && state.AblCodeSynthesisPartitionManifests.ContainsKey(plan.PartitionManifestId),
            "Plan particionado sin manifiesto y alcance completo.");
        var manifest = state.AblCodeSynthesisPartitionManifests![plan.PartitionManifestId!];
        var entry = manifest.Candidates.SingleOrDefault(item => item.PartitionId == plan.PartitionId);
        Wire.Require(entry is not null && entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus
            && entry.CandidateContextComplete && entry.CandidateKey == plan.PartitionCandidateKey
            && entry.CandidateInputSha256 == plan.InputSha256
            && manifest.ExploreResultId == plan.ExploreResultId && manifest.RuleCandidateReportId == plan.RuleCandidateReportId
            && manifest.DataMapId == plan.DataMapId && manifest.ControlMapId == plan.ControlMapId
            && manifest.MemberAssignmentMapId == plan.MemberAssignmentMapId
            && manifest.SnapshotId == plan.SnapshotId && manifest.ProfileId == plan.ProfileId
            && manifest.Generation == plan.Generation && manifest.Limits == plan.Limits
            && Wire.Encode(manifest.Generator) == Wire.Encode(plan.Generator),
            "El plan mezcla particion, contexto, mapas o identidad del generador.");
        return entry;
    }

    private static void ValidatePartitionReportBinding(WorkspaceState state, AblCodeSynthesisPlan plan, AblCodeSynthesisReport report)
    {
        if (plan.PartitionManifestId is null)
        {
            Wire.Require(report.PartitionManifestId is null && report.PartitionId is null
                && report.PartitionCandidateKey is null && report.PartitionCandidateContextComplete is null,
                "Un reporte historico no puede adquirir alcance de particion.");
            return;
        }
        var manifest = state.AblCodeSynthesisPartitionManifests![plan.PartitionManifestId];
        var entry = manifest.Candidates.Single(item => item.PartitionId == plan.PartitionId);
        Wire.Require(report.PartitionManifestId == plan.PartitionManifestId && report.PartitionId == plan.PartitionId
            && report.PartitionCandidateKey == plan.PartitionCandidateKey && report.PartitionCandidateContextComplete == true
            && report.Candidates.Count == 1 && report.Candidates[0].CandidateKey == entry.CandidateKey
            && new HashSet<string>(report.Citations.Select(item => item.EvidenceId), StringComparer.Ordinal).SetEquals(entry.EvidenceIds)
            && new HashSet<string>((report.Candidates[0].AspectSupports ?? []).Select(item => item.SupportId!)
                .Where(item => item is not null), StringComparer.Ordinal).SetEquals(entry.SupportIds),
            "El reporte particionado perdio o mezclo soportes/citas de su candidato.");
        if (manifest.Candidates.Count > 1 || !manifest.SourceReportComplete
            || manifest.CoverageGaps.Any(gap => gap.StartsWith("UNLINKED_SCHEMA_DECLARATIONS:", StringComparison.Ordinal)))
            Wire.Require(!report.ContextComplete, "La completitud local no acredita cobertura global.");
        if (report.Spec is not null)
            Wire.Require(report.Spec.Candidates.Count == 1 && report.Spec.Candidates[0].Key == entry.CandidateKey,
                "La propuesta generada no pertenece a la particion seleccionada.");
    }

    private static void ValidatePartitionGeneratedBinding(HypothesisGeneratedBy generated, AblCodeSynthesisPlan plan)
    {
        if (plan.PartitionManifestId is null)
            Wire.Require(generated.PartitionManifestId is null && generated.PartitionId is null
                && generated.PartitionCandidateKey is null, "GeneratedBy historico no puede adquirir particion.");
        else
            Wire.Require(generated.PartitionManifestId == plan.PartitionManifestId
                && generated.PartitionId == plan.PartitionId && generated.PartitionCandidateKey == plan.PartitionCandidateKey
                && generated.SelectedKeys.Count == 1 && generated.SelectedKeys[0] == plan.PartitionCandidateKey,
                "GeneratedBy mezcla una seleccion de otra particion.");
    }
}
