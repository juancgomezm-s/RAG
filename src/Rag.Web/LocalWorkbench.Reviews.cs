using Rag.Core;

namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    private readonly ReviewStore _reviews;

    public async Task<SearchResult> SearchAsync(SearchInput input, CancellationToken cancellation)
    {
        Wire.Require(input.DocxRowMaxSegments is >= 1 and <= 16 && input.DocxRowMaxUtf8Bytes is >= 1 and <= 16384
            && (input.ExpandDocxTableRows || input.DocxRowMaxSegments == 3 && input.DocxRowMaxUtf8Bytes == 6500),
            "Los presupuestos de fila requieren el modo fila y admiten 1 a 16 fragmentos y 1 a 16384 bytes UTF-8.");
        Wire.Require(input.MaxQueryTerms is >= 1 and <= 64, "El presupuesto de consulta admite de 1 a 64 términos distintos.");
        Wire.Require(input.MaxQueryTerms == 16 || _library is not null && string.IsNullOrEmpty(input.ResultId),
            "El presupuesto ampliado de consulta requiere la biblioteca configurada, sin corpus alternativo.");
        if (input.ReviewId is not { } id) return await SearchCoreAsync(input, cancellation);
        Wire.Require(id != Guid.Empty && _library is not null && _generator is not null
            && input.Mode is "answer" or "synthesis" && input.ResultId is null,
            "Guardar una ejecución requiere una consulta con respuesta en la biblioteca.");
        var question = input.Query?.Trim();
        Wire.Require(question is { Length: > 0 and <= 2048 }, "Escribe una pregunta de entre 1 y 2048 caracteres.");
        var prior = _workspace.ReadDocumentLibraryReviewScope(_library, scope =>
        {
            var record = _reviews.Read(id);
            if (record is null) return null;
            Wire.Require(CanRead(record, scope) && record.Question == question && record.Metadata.Mode == input.Mode
                && record.Metadata.Capture.Settings.Retrieval.ExpandDocxTableRows == input.ExpandDocxTableRows
                && record.Metadata.Capture.Settings.Retrieval.MaxSegments == input.DocxRowMaxSegments
                && record.Metadata.Capture.Settings.Retrieval.MaxUtf8Bytes == input.DocxRowMaxUtf8Bytes
                && (record.Metadata.Capture.Settings.Retrieval.Search.MaxQueryTerms ?? 16) == input.MaxQueryTerms,
                "El identificador corresponde a otra consulta o a un alcance anterior. Inicia una ejecución nueva.");
            return record.Result;
        });
        if (prior is not null) return prior;
        var result = await SearchCoreAsync(input, cancellation);
        var capture = result.Capture;
        Wire.Require(capture is not null, "La consulta no generó un registro de revisión.");
        var saved = new SavedReview(new(id, DateTimeOffset.UtcNow, _library, Wire.Hash(question), result.Mode, result.IndexSha256, capture),
            question, result with { ReviewId = id, Citations = result.Citations.Select(citation => citation with { Text = "" }).ToList(), RetrievalTrace = null });
        _workspace.ReadDocumentLibraryReviewScope(_library, scope =>
        {
            Wire.Require(CanRead(saved, scope), "La publicación o el acceso cambiaron antes de guardar la ejecución.");
            _reviews.Save(saved, cancellation);
            return true;
        });
        return result with { ReviewId = id };
    }

    public List<ReviewSummary> Reviews()
    {
        if (_library is null) return [];
        return _workspace.ReadDocumentLibraryReviewScope(_library, scope => _reviews.Recent()
            .Where(record => record.Metadata.LibraryId == _library)
            .Select(record => CanViewReview(record, scope) ? new ReviewSummary(record.Metadata, record.Question, record.Result.Status)
                : new ReviewSummary(record.Metadata, null, null)).ToList());
    }

    public ReviewView Review(Guid id) => ReadReviews(scope => View(RequireReview(id), scope));

    public ClaimJudgment SaveJudgment(Guid id, int claimIndex, ClaimJudgmentInput input, CancellationToken cancellation) =>
        ReadReviews(scope =>
        {
            var record = RequireReview(id);
            Wire.Require(CanRead(record, scope), "La publicación o el acceso cambiaron. El dictamen no está disponible.");
            Wire.Require(record.Result.Claims is { } claims && claimIndex >= 0 && claimIndex < claims.Count,
                "La afirmación no existe en esa ejecución.");
            var reviewer = input.Reviewer?.Trim();
            var note = input.Note?.Trim();
            Wire.Require(input.Id != Guid.Empty && input.PreviousId != Guid.Empty && Enum.IsDefined(input.Verdict),
                "El dictamen debe tener un identificador y un veredicto válido.");
            Wire.Require(input.Origin is null || Enum.IsDefined(input.Origin.Value), "La procedencia declarada no es válida.");
            Wire.Require(reviewer is { Length: > 0 and <= 80 } && !reviewer.Any(char.IsControl),
                "Escribe una identidad declarada de entre 1 y 80 caracteres.");
            Wire.Require(note is null || note.Length <= 800, "La nota admite hasta 800 caracteres.");
            return _reviews.AppendJudgment(id, claimIndex,
                input with { Reviewer = reviewer, Note = string.IsNullOrEmpty(note) ? null : note }, cancellation);
        });

    public ReviewComparison CompareReviews(Guid left, Guid right) => ReadReviews(scope =>
        CompareReviewViews(View(RequireReview(left), scope), View(RequireReview(right), scope)));

    private static ReviewComparison CompareReviewViews(ReviewView a, ReviewView b)
    {
        var x = a.Metadata;
        var y = b.Metadata;
        var differences = new List<string>();
        if (x.QuestionSha256 != y.QuestionSha256) differences.Add("Pregunta");
        differences.AddRange(ReviewConditionDifferences(x, y, ignoreQuery: false));
        var conditionsChanged = differences.Any(difference => difference is not ("Modelo generador" or "Prompt"));
        return new ReviewComparison(a, b, conditionsChanged ? "ConditionsChanged" : differences.Count > 0 ? "ModelOrPromptChanged" : "SameConditions",
            differences, CompareJudgments(a, b, !conditionsChanged));
    }

    private static List<string> ReviewConditionDifferences(ReviewMetadata x, ReviewMetadata y, bool ignoreQuery = true)
    {
        var differences = new List<string>();
        if (x.Capture.Scope.PublicationId != y.Capture.Scope.PublicationId) differences.Add("Publicación");
        if (x.Capture.Scope.AccessSha256 != y.Capture.Scope.AccessSha256) differences.Add("Documentos accesibles");
        if (x.IndexSha256 != y.IndexSha256) differences.Add("Índice consultado");
        if (x.Mode != y.Mode || x.Capture.AnswerVersion != y.Capture.AnswerVersion) differences.Add("Modo o contrato de respuesta");
        var xs = x.Capture.Settings;
        var ys = y.Capture.Settings;
        if (ignoreQuery ? RetrievalConditions(xs.Retrieval) != RetrievalConditions(ys.Retrieval) : xs.Retrieval != ys.Retrieval)
            differences.Add("Configuración de recuperación");
        if (xs.Embeddings != ys.Embeddings || xs.EmbeddingsTimeoutSeconds != ys.EmbeddingsTimeoutSeconds) differences.Add("Configuración de embeddings");
        var xg = xs.Generator;
        var yg = ys.Generator;
        if (xg.TimeoutSeconds != yg.TimeoutSeconds || xg.MaxOutputTokens != yg.MaxOutputTokens
            || xg.MaxPromptUtf8Bytes != yg.MaxPromptUtf8Bytes) differences.Add("Límites de generación");
        if (xg.Model != yg.Model || xg.Digest != yg.Digest) differences.Add("Modelo generador");
        if (xg.PromptSha256 != yg.PromptSha256) differences.Add("Prompt");
        return differences;
    }

    private static DocumentHybridContextSpec RetrievalConditions(DocumentHybridContextSpec retrieval) =>
        retrieval with { Search = retrieval.Search with { Query = "" } };

    private static JudgmentComparison? CompareJudgments(ReviewView left, ReviewView right, bool canAlign)
    {
        if (left.Result is null || right.Result is null) return null;
        var leftJudgments = LatestJudgments(left);
        var rightJudgments = LatestJudgments(right);
        var pairs = new List<JudgmentPair>();
        if (canAlign && left.Result.Claims is { } leftClaims && right.Result.Claims is { } rightClaims)
        {
            var used = new HashSet<int>();
            for (var i = 0; i < leftClaims.Count; i++)
            {
                var j = Enumerable.Range(0, rightClaims.Count)
                    .FirstOrDefault(index => !used.Contains(index) && SameClaim(rightClaims[index], leftClaims[i]), -1);
                if (j < 0) continue;
                used.Add(j);
                var a = leftJudgments.GetValueOrDefault(i);
                var b = rightJudgments.GetValueOrDefault(j);
                pairs.Add(new(i, j, a?.Verdict, b?.Verdict, a?.Origin, b?.Origin));
            }
        }
        return new(canAlign, leftJudgments.Count, rightJudgments.Count, pairs);
    }

    private static bool SameClaim(AnswerClaimView a, AnswerClaimView b) =>
        a.Text == b.Text && a.EvidenceId == b.EvidenceId && a.Quote == b.Quote && a.EvidenceVersion == b.EvidenceVersion
        && (a.Evidence is null ? b.Evidence is null : b.Evidence is not null && a.Evidence.SequenceEqual(b.Evidence));

    private static Dictionary<int, ClaimJudgment> LatestJudgments(ReviewView view) => (view.Judgments ?? [])
        .GroupBy(entry => entry.ClaimIndex).ToDictionary(history => history.Key, history => history.Last());

    private T ReadReviews<T>(Func<DocumentLibraryReviewScope?, T> read)
    {
        Wire.Require(_library is not null, "La revisión requiere una biblioteca.");
        return _workspace.ReadDocumentLibraryReviewScope(_library, read);
    }

    private SavedReview RequireReview(Guid id)
    {
        var record = _reviews.Read(id);
        Wire.Require(record is not null && record.Metadata.LibraryId == _library, "La ejecución guardada no está disponible.");
        return record;
    }

    private bool CanRead(SavedReview record, DocumentLibraryReviewScope? scope) =>
        record.Metadata.LibraryId == _library && record.Metadata.Capture.Scope == scope;

    private bool CanViewReview(SavedReview record, DocumentLibraryReviewScope? scope) =>
        CanRead(record, scope) || (record.Metadata.LibraryId == _library && scope is not null
        && record.Metadata.Capture.Scope.AccessSha256 == scope.AccessSha256
        && _workspace.HasDocumentLibraryPublicationProof(record.Metadata.LibraryId,
            record.Metadata.Capture.Scope.PublicationId, scope.AccessSha256));

    private ReviewView View(SavedReview record, DocumentLibraryReviewScope? scope)
    {
        if (!CanViewReview(record, scope)) return new(record.Metadata, null, null);
        return new(record.Metadata, record.Question, record.Result, _reviews.ReadJudgments(record.Metadata.Id, record.Result.Claims?.Count ?? 0))
        { Historical = !CanRead(record, scope) };
    }
}
