using Rag.Core;

namespace Rag.Web;

internal sealed record CodeCampaignRegistrationInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? Key, string? DevelopmentProtocolId, string? HeldProtocolId, List<CampaignRequirement>? Requirements);

internal sealed partial class CodeWorkbench
{
    private List<EvaluationProtocol> ScopedCampaignProtocols()
    {
        var protocols = new List<EvaluationProtocol>();
        var snapshots = _workspace!.Snapshots().ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var row in _workspace!.EvaluationProtocols().Where(x => x.Current))
        {
            var snapshot = snapshots[row.Result.SnapshotId];
            if (Paths.Within(snapshot.Root, _root!) && RepositoryReadContextMatches(snapshot)) protocols.Add(row.Result);
        }
        return protocols;
    }

    public object CampaignProtocolCatalog(string snapshotId, long? expectedGeneration, int? offset, int? take, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        Wire.Require(selected.Current && EvaluationProfileCurrent(selected, configuration), "La revisión o perfil no están vigentes.");
        var protocols = ScopedCampaignProtocols(); var start = NormalizeOffset(offset); var size = CheckedPageSize(take, 20, 1, 100);
        return new { snapshotId, generation, readOnly = _readOnlyAnalysis, offset = start, pageSize = size, total = protocols.Count,
            partial = start + size < protocols.Count, protocols = protocols.Skip(start).Take(size).Select(p => new
            { protocolId = p.Id, p.SnapshotId, p.ProfileId, p.Generation, p.Spec.SampleKey, p.Spec.VisibilityDeclaration,
              p.Spec.MatchingVersion, dimensions = p.Spec.Dimensions, variants = p.Spec.Variants,
              canDevelop = p.SnapshotId == snapshotId && p.Generation == generation }).ToList() };
    }

    public EvaluationCampaign RegisterCodeCampaign(string snapshotId, CodeCampaignRegistrationInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        Wire.Require(input.Key is not null && input.DevelopmentProtocolId is not null && input.HeldProtocolId is not null && input.Requirements is not null,
            "Indica clave, dos protocolos y criterios explícitos.");
        var protocols = ScopedCampaignProtocols();
        var dev = protocols.SingleOrDefault(p => p.Id == input.DevelopmentProtocolId);
        var held = protocols.SingleOrDefault(p => p.Id == input.HeldProtocolId);
        Wire.Require(dev is not null && held is not null && dev.Id != held.Id && dev.SnapshotId == snapshotId && dev.Generation == input.ExpectedGeneration,
            "Los protocolos no son distintos, vigentes o autorizados para esta revisión.");
        var spec = new CampaignSpec(input.Key!, [new("desarrollo", dev!.Id, "Development", []), new("reservada", held!.Id, "HeldOut", ["desarrollo"])], input.Requirements!);
        return _workspace!.RegisterCampaign(spec);
    }
}
