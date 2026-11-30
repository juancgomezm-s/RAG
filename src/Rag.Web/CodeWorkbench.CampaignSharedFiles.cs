using Rag.Core;

namespace Rag.Web;

internal sealed record CodeSharedDecisionInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedDecisionToken, CampaignSharedFileDecisionSpec? Decision);

internal sealed partial class CodeWorkbench
{
    private EvaluationCampaign ScopedEvaluationCampaign(string snapshotId, string campaignId)
    {
        var row = _workspace!.EvaluationCampaignsForSnapshot(snapshotId).SingleOrDefault(x => x.Result.Id == campaignId);
        Wire.Require(row is not null && row.Current, "Campaña ajena a esta revisión u obsoleta.");
        foreach (var item in row.Result.Samples)
        {
            var snapshot = _workspace.GetSnapshot(item.SnapshotId);
            Wire.Require(Paths.Within(snapshot.Root, _root!), "La campaña contiene fuentes fuera de la carpeta autorizada.");
            RequireRepositoryReadable(snapshot);
        }
        return row.Result;
    }

    public object SharedFileCampaigns(string snapshotId, long? expectedGeneration, int? offset, int? take, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        Wire.Require(selected.Current && EvaluationProfileCurrent(selected, configuration), "La revisión o perfil no están vigentes.");
        var rows = _workspace!.EvaluationCampaignsForSnapshot(snapshotId).Where(x => x.Current).ToList();
        var accessible = new List<EvaluationCampaign>();
        foreach (var row in rows)
        {
            var snapshots = row.Result.Samples.Select(x => _workspace.GetSnapshot(x.SnapshotId)).ToList();
            if (snapshots.All(x => Paths.Within(x.Root, _root!) && RepositoryReadContextMatches(x))) accessible.Add(row.Result);
        }
        var start = NormalizeOffset(offset); var size = CheckedPageSize(take, 20, 1, 100);
        return new { snapshotId, generation, readOnly = _readOnlyAnalysis, campaigns = accessible.Skip(start).Take(size).Select(x => new { x.Id, x.Spec.Key }).ToList(),
            offset = start, pageSize = size, total = accessible.Count, partial = start + size < accessible.Count };
    }

    public object SharedFileReview(string snapshotId, long? expectedGeneration, string campaignId, int? matchOffset, int? historyOffset, int? take, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        Wire.Require(selected.Current && EvaluationProfileCurrent(selected, configuration), "La revisión o perfil no están vigentes.");
        ScopedEvaluationCampaign(snapshotId, campaignId);
        var review = _workspace!.CampaignSharedFileReview(campaignId);
        var matchesStart = NormalizeOffset(matchOffset); var historyStart = NormalizeOffset(historyOffset); var size = CheckedPageSize(take, 20, 1, 100);
        return new { snapshotId, generation, campaignId, review.DecisionToken, readOnly = _readOnlyAnalysis,
            matches = review.Matches.Skip(matchesStart).Take(size).ToList(), matchOffset = matchesStart, matchTotal = review.Matches.Count,
            matchesPartial = matchesStart + size < review.Matches.Count,
            history = review.History.AsEnumerable().Reverse().Skip(historyStart).Take(size).ToList(), historyOffset = historyStart, historyTotal = review.History.Count,
            historyPartial = historyStart + size < review.History.Count, pageSize = size };
    }

    public CampaignSharedFileDecision RecordSharedFileDecision(string snapshotId, string campaignId, CodeSharedDecisionInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        ScopedEvaluationCampaign(snapshotId, campaignId);
        Wire.Require(input.Decision is not null && input.ExpectedDecisionToken is { Length: 64 }, "Selecciona la coincidencia y confirma la versión de decisiones.");
        return _workspace!.RecordCampaignSharedFileDecision(campaignId, input.Decision!, input.ExpectedDecisionToken);
    }
}
