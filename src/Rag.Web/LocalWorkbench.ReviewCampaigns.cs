using Rag.Core;

namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    private const string CampaignVersion = "answer-retrospective-campaign/1";

    public List<CampaignSummary> ReviewCampaigns(bool historical = false) => ReadReviews(scope =>
    {
        if (scope is null) return [];
        if (!historical) return CampaignsForScope(scope, historical: false).ToList();
        return _workspace.DocumentLibraryHistoricalReviewScopes(_library!)
            .SelectMany(previous => CampaignsForScope(previous, historical: true))
            .OrderByDescending(saved => saved.CreatedUtc).ThenBy(saved => saved.Id, StringComparer.Ordinal).Take(100).ToList();
    });

    private IEnumerable<CampaignSummary> CampaignsForScope(DocumentLibraryReviewScope scope, bool historical) => _reviews.Campaigns(CampaignScopeKey(scope))
        .Where(saved => saved.Inputs.Scope == scope && saved.Inputs.LibraryId == _library && saved.Inputs.Version == CampaignVersion)
        .Select(saved => new CampaignSummary(saved.Id, saved.CreatedUtc, saved.Inputs.Title, saved.Inputs.ParentId,
            saved.Inputs.RootId ?? saved.Id, historical ? scope.PublicationId : null));

    public CampaignView SaveReviewCampaign(CampaignInput input, CancellationToken cancellation) => ReadReviews(scope =>
    {
        Wire.Require(scope is not null, "La campaña requiere una publicación accesible.");
        var title = CampaignText(input.Title, 100, "Escribe un título de hasta 100 caracteres.");
        Wire.Require(input.Cases is { Count: >= 1 and <= 32 } && input.Cases.All(item => item is not null),
            "Incluye entre 1 y 32 casos.");
        var parent = input.ParentId is { } parentId ? RequireCampaign(scope, parentId) : null;
        if (parent is not null)
            Wire.Require(input.Cases.Count >= parent.Inputs.Cases.Count && parent.Inputs.Cases.Zip(input.Cases)
                .All(pair => pair.First.Key == pair.Second.Key?.Trim() && pair.First.Label == pair.Second.Label?.Trim()),
                "Conserva las claves, nombres y orden de los casos existentes. Añade los nuevos al final.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var reviews = new HashSet<Guid>();
        var cases = new List<CampaignCaseView>();
        foreach (var item in input.Cases)
        {
            cancellation.ThrowIfCancellationRequested();
            var key = item.Key?.Trim();
            Wire.Require(key is { Length: >= 1 and <= 32 } && key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                && keys.Add(key), "Cada caso requiere una clave única de hasta 32 letras ASCII, números, guiones o guiones bajos.");
            var label = CampaignText(item.Label, 120, "Escribe un nombre de caso de hasta 120 caracteres.");
            Wire.Require(Enum.IsDefined(item.State), "Elige un estado para cada caso.");
            if (item.State == CampaignCaseState.Saved)
            {
                Wire.Require(item.ReviewId is { } reviewId && reviewId != Guid.Empty && reviews.Add(reviewId) && item.FailureScope is null,
                    "Cada caso con ejecución debe elegir una ejecución distinta y carecer de un fallo declarado.");
                var review = RequireEvaluationAccess(item.ReviewId.Value, scope);
                var entry = new CampaignCase(key, label, item.State, item.ReviewId, Wire.Hash(Wire.Encode(review)), item.EvaluationId, null);
                cases.Add(CampaignCaseDetails(entry, review));
            }
            else
            {
                Wire.Require(item.ReviewId is null && item.EvaluationId is null, "Un caso sin ejecución guardada carece de ejecución y evaluación.");
                var reason = item.State == CampaignCaseState.Failed
                    ? CampaignText(item.FailureScope, 400, "Describe el alcance del fallo sin ejecución, hasta 400 caracteres.") : null;
                Wire.Require(item.State == CampaignCaseState.Failed || item.FailureScope is null, "El alcance se registra en los casos con fallo.");
                cases.Add(CampaignCaseDetails(new(key, label, item.State, null, null, null, reason), null));
            }
        }
        var inputs = new CampaignInputs(CampaignVersion, _library!, scope, title, parent?.Id,
            parent?.Inputs.RootId ?? parent?.Id, cases.Select(row => row.Case).ToList());
        return SummarizeCampaign(_reviews.SaveCampaign(CampaignScopeKey(scope), inputs, cancellation), cases);
    });

    public CampaignView ReviewCampaign(string id, string? publicationId = null) => ReadReviews(scope =>
        ReadCampaignView(CampaignReadScope(scope, publicationId), id) with { Historical = publicationId is not null });

    public CampaignReviewContext ReviewCampaignCase(string id, string key, string? publicationId = null) => ReadReviews(scope =>
    {
        var campaignScope = CampaignReadScope(scope, publicationId);
        var campaign = ReadCampaignView(campaignScope, id);
        var index = campaign.Cases.FindIndex(row => row.Case.Key == key);
        Wire.Require(index >= 0, "El caso no existe en esa versión.");
        var item = campaign.Cases[index];
        Wire.Require(item.Case.ReviewId.HasValue, "El caso todavía no tiene una ejecución guardada.");
        var review = RequireEvaluationAccess(item.Case.ReviewId.Value, campaignScope);
        Wire.Require(Wire.Hash(Wire.Encode(review)) == item.Case.ReviewSha256, "La ejecución difiere de la que fijó la campaña.");
        var before = publicationId is null ? campaign.Cases.Take(index).LastOrDefault(row => row.NeedsReview)?.Case.Key : null;
        var after = publicationId is null ? campaign.Cases.Skip(index + 1).FirstOrDefault(row => row.NeedsReview)?.Case.Key : null;
        return new CampaignReviewContext(id, campaign.Campaign.Inputs.Title, key, item.Case.Label, index + 1, campaign.Cases.Count,
            before, after, item.Evaluation?.Id, item.Evidence?.Pending, item.Origins?.PendingHuman, View(review, scope));
    });

    private DocumentLibraryReviewScope? CampaignReadScope(DocumentLibraryReviewScope? current, string? publicationId)
    {
        if (publicationId is null) return current;
        ValidateId(publicationId);
        var historical = _workspace.DocumentLibraryHistoricalReviewScopes(_library!, publicationId).SingleOrDefault();
        Wire.Require(historical is not null, "La publicación histórica no está disponible con los documentos y el acceso actuales.");
        return historical;
    }

    public CampaignComparison CompareReviewCampaigns(string left, string right) => ReadReviews(scope =>
    {
        var a = ReadCampaignView(scope, left);
        var b = ReadCampaignView(scope, right);
        Wire.Require((a.Campaign.Inputs.RootId ?? a.Campaign.Id) == (b.Campaign.Inputs.RootId ?? b.Campaign.Id),
            "Elige dos versiones de la misma campaña.");
        var previous = a.Cases.ToDictionary(item => item.Case.Key, StringComparer.Ordinal);
        var current = b.Cases.ToDictionary(item => item.Case.Key, StringComparer.Ordinal);
        var changes = new List<CampaignCaseChange>();
        foreach (var key in previous.Keys.Union(current.Keys, StringComparer.Ordinal))
        {
            var x = previous.GetValueOrDefault(key);
            var y = current.GetValueOrDefault(key);
            var differences = new List<string>();
            if (x is null) differences.Add("Solo en la segunda versión");
            else if (y is null) differences.Add("Solo en la primera versión");
            else
            {
                if (x.Case.Label != y.Case.Label) differences.Add("Nombre del caso");
                if (x.Case.State != y.Case.State) differences.Add("Estado del caso");
                if (x.Case.FailureScope != y.Case.FailureScope) differences.Add("Alcance del fallo");
                if (x.Case.ReviewId != y.Case.ReviewId) differences.Add("Ejecución");
                if (x.Case.EvaluationId != y.Case.EvaluationId) differences.Add("Evaluación");
                if (x.Origins != y.Origins) differences.Add("Procedencia y pendientes humanos");
                if (x.Execution is { } aExecution && y.Execution is { } bExecution)
                {
                    if (aExecution.QuestionSha256 != bExecution.QuestionSha256) differences.Add("Pregunta");
                    differences.AddRange(ReviewConditionDifferences(aExecution, bExecution));
                    if (x.Status != y.Status || x.Reason != y.Reason || x.Coverage != y.Coverage)
                        differences.Add("Salida o cobertura del modelo");
                }
            }
            changes.Add(new(key, differences));
        }
        return new CampaignComparison(a, b, changes);
    });

    private CampaignView ReadCampaignView(DocumentLibraryReviewScope? scope, string id)
    {
        var saved = RequireCampaign(scope, id);
        var cases = saved.Inputs.Cases.Select(item => CampaignCaseDetails(item,
            item.ReviewId is { } reviewId ? RequireEvaluationAccess(reviewId, scope) : null)).ToList();
        return SummarizeCampaign(saved, cases);
    }

    private SavedCampaign RequireCampaign(DocumentLibraryReviewScope? scope, string id)
    {
        ValidateId(id);
        var saved = scope is null ? null : _reviews.ReadCampaign(CampaignScopeKey(scope), id);
        Wire.Require(saved is not null && saved.Inputs.LibraryId == _library && saved.Inputs.Scope == scope
            && saved.Inputs.Version == CampaignVersion, "La campaña no está disponible para la publicación o el acceso actual.");
        return saved;
    }

    private CampaignCaseView CampaignCaseDetails(CampaignCase item, SavedReview? review)
    {
        if (review is null) return new(item, null, null, null, null, null, null, null, null, null);
        Wire.Require(item.ReviewSha256 == Wire.Hash(Wire.Encode(review)), "La ejecución difiere de la que fijó la campaña.");
        var evaluated = item.EvaluationId is { } id ? ReadReviewEvaluation(review, id) : null;
        var metadata = review.Metadata;
        var conditionId = Wire.Hash(Wire.Encode(new
        {
            metadata.Capture.Scope, metadata.IndexSha256, metadata.Mode, metadata.Capture.AnswerVersion,
            Settings = metadata.Capture.Settings with { Retrieval = RetrievalConditions(metadata.Capture.Settings.Retrieval) }
        }));
        return new(item, metadata, review.Question, review.Result.Status, review.Result.Reason, review.Result.Details,
            evaluated?.Evaluation, evaluated?.Evidence, conditionId,
            evaluated?.Origins ?? JudgmentOrigins.From(review.Result.Claims?.Count ?? 0, []));
    }

    private static CampaignView SummarizeCampaign(SavedCampaign saved, List<CampaignCaseView> cases)
    {
        var executions = cases.Where(row => row.Execution is not null).ToList();
        var evaluated = executions.Count(row => row.Evaluation is not null);
        var answered = executions.Count(row => row.Status == "Answered");
        var partial = executions.Count(row => row.Status == "Partial");
        var abstained = executions.Count(row => row.Status == "InsufficientEvidence" && row.Reason is "ModelAbstained" or "NoRetrievedEvidence");
        var counts = new CampaignCounts(cases.Count, cases.Count(row => row.Case.State == CampaignCaseState.Pending),
            cases.Count(row => row.Case.State == CampaignCaseState.Failed), executions.Count, evaluated, executions.Count - evaluated,
            answered, partial, abstained, executions.Count - answered - partial - abstained,
            executions.Count(row => row.Coverage is { } limits && (limits.ContextOmissions > 0 || limits.PromptOmissions > 0)));
        var first = executions.FirstOrDefault()?.Execution;
        var groups = executions.GroupBy(row => row.ConditionsId!, StringComparer.Ordinal).Select(group =>
        {
            var example = group.First().Execution!;
            var metrics = group.Select(row => row.Evidence).OfType<EvaluationMetric>().ToList();
            return new CampaignConditions(group.Key, group.Select(row => row.Case.Key).ToList(), example,
                ReviewConditionDifferences(first!, example), metrics.Count, metrics.Sum(metric => metric.Claims),
                metrics.Sum(metric => metric.Pending), metrics.Sum(metric => metric.Precision.Numerator),
                metrics.Sum(metric => metric.Precision.Denominator ?? 0),
                new(group.Sum(row => row.Origins!.Human), group.Sum(row => row.Origins!.Assistant),
                    group.Sum(row => row.Origins!.Unspecified), group.Sum(row => row.Origins!.PendingHuman)));
        }).ToList();
        return new(saved, cases, counts, groups);
    }

    private string CampaignScopeKey(DocumentLibraryReviewScope scope) => Wire.Id(_library!, scope.PublicationId, scope.AccessSha256);

    private static string CampaignText(string? value, int max, string message)
    {
        var clean = value?.Trim();
        Wire.Require(clean is { Length: > 0 } && clean.Length <= max && !clean.Any(char.IsControl), message);
        return clean;
    }
}
