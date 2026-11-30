using Rag.Core;

namespace Rag.Web;

internal sealed record CodeEvaluationRegisterInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    EvaluationProtocolSpec? Spec);
internal sealed record CodeEvaluationFreezeInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? VariantKey, string? PackageId);
internal sealed record CodeEvaluationOutcomeInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? VariantKey, string? Outcome, string? ReasonCode);
internal sealed record CodeEvaluationPage<T>(List<T> Items, int Total, int Offset, int PageSize, bool Partial);
internal sealed record CodeEvaluationRunSummary(string Id, string ProtocolId, string VariantKey, string Outcome,
    string? PackageId, string? OutputSha256, string? ReasonCode, DateTimeOffset RecordedUtc,
    long RegisteredRevision, int ClaimsCount);
internal sealed record CodeEvaluationVariantView(string VariantKey, string Outcome, bool Current,
    CodeEvaluationRunSummary? Run, CodeEvaluationPage<AblResultView<EvaluationResult>> Results,
    CodeEvaluationPage<AblResultView<EvaluationReferenceResult>> ReferenceResults);
internal sealed record CodeEvaluationReferenceView(string Id, string BasisResultId, string? ParentId,
    string Version, long RegisteredRevision, DateTimeOffset CreatedUtc, string InputSha256,
    string ReferenceSha256, string ReviewerDeclaration, string ReasonCode,
    List<CodeEvaluationReferenceDimensionView> Dimensions);
internal sealed record CodeEvaluationReferenceDimensionView(string Kind, int? ReferenceCount, string CountBasis,
    int AddedKeyCount, int RetiredKeyCount, int ConfirmedKeyCount);

internal sealed partial class CodeWorkbench
{
    private const int EvaluationCatalogPageSize = 20;
    private const int EvaluationVariantPageSize = 5;
    private const int EvaluationResultPageSize = 10;
    private const int EvaluationReferencePageSize = 10;

    public object ExplorationEvaluationCatalog(string snapshotId, long? expectedGeneration,
        int? protocolOffset, int? packageOffset, int? take, bool historical, CodeSourceRevision? configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        var indexProtocols = EvaluationPageOffset(protocolOffset);
        var indexPackages = EvaluationPageOffset(packageOffset);
        var pageSize = CheckedPageSize(take, EvaluationCatalogPageSize, 1, EvaluationCatalogPageSize);
        var analysisCurrent = EvaluationProfileCurrent(selected, configuration);
        var current = selected.Current && generation == selected.Generation;
        Wire.Require(current || historical, "La consulta histórica requiere historical=true.");

        var protocolRows = _workspace!.EvaluationProtocols(all: true)
            .Where(row => row.Result.SnapshotId == snapshotId
                && row.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
                && row.Result.Generation == generation)
            .OrderBy(row => row.Result.RegisteredRevision).ThenBy(row => row.Result.Id, StringComparer.Ordinal).ToList();
        var protocolPage = Page(protocolRows, indexProtocols, pageSize);

        var tasks = selected.Tasks.Select(row => row.Task).ToDictionary(task => task.Id, StringComparer.Ordinal);
        var packageRows = _workspace.HypothesisPackages(all: true)
            .Where(row => (!current || row.Current) && tasks.TryGetValue(row.Result.TaskId, out var task)
                && task.SnapshotId == snapshotId && task.ProfileId == selected.Snapshot.Profile.Fingerprint
                && task.Generation == generation)
            .OrderBy(row => row.Result.CreatedRevision).ThenBy(row => row.Result.Id, StringComparer.Ordinal)
            .Select(row =>
            {
                var package = row.Result;
                return new
                {
                    packageId = package.Id,
                    row.Current,
                    package.CreatedUtc,
                    package.CreatedRevision,
                    outputSha256 = Wire.Hash(Wire.Encode(package)),
                    candidateCount = package.Model.Candidates.Count,
                    unknownCount = package.Model.Candidates.Sum(candidate => candidate.Fields.Count(field => field.State == "Unknown"))
                };
            }).ToList();
        var packagePage = Page(packageRows, indexPackages, pageSize);

        var priorProposalExists = selected.Tasks.Any(row => row.Task.SnapshotId == snapshotId
            && row.Task.ProfileId == selected.Snapshot.Profile.Fingerprint && row.Task.Generation == generation
            && row.Task.Kind == "abl.hypothesis.v1");
        var canRegister = !_readOnlyAnalysis && current
            && analysisCurrent && !priorProposalExists;
        var blockReason = _readOnlyAnalysis ? "La copia montada está en solo lectura."
            : !current ? "La revisión no es la vigente de esta fuente."
            : !analysisCurrent ? "El perfil o la generación configurados no coinciden con esta revisión."
            : priorProposalExists ? "El Core no permite registrar criterios retrospectivamente después de preparar propuestas."
            : null;
        return new
        {
            snapshotId,
            profileId = selected.Snapshot.Profile.Fingerprint,
            generation,
            current,
            historical = !current,
            readOnly = _readOnlyAnalysis,
            analysisCurrent,
            canRegister,
            blockReason,
            methodology = "hypothesis-evaluation/1",
            dimensions = new[] { "Rule", "Condition", "Effect", "Exception", "Scope", "Validity", "Evidence" },
            currentOnly = current,
            warnings = (selected.Snapshot.IsPartial
                ? new[] { "PARTIAL_INVENTORY_DOES_NOT_ESTABLISH_COVERAGE" }
                : Array.Empty<string>()).Concat(new[]
                {
                    "HISTORY_EXPOSES_LATEST_ACTIVATION_ONLY",
                    "DECLARED_REVIEWER_NOT_AUTHENTICATED",
                    "REFERENCE_INDEPENDENCE_NOT_ATTESTED_BY_SYSTEM",
                    "TECHNICAL_MEASUREMENT_ONLY_NOT_F2_ACCEPTANCE"
                }).ToArray(),
            protocols = new CodeEvaluationPage<object>(protocolPage.Items.Select(row => (object)new
            {
                protocolId = row.Result.Id,
                row.Current,
                row.Result.RegisteredRevision,
                row.Result.CreatedUtc,
                row.Result.InputSha256,
                row.Result.Spec.SampleKey,
                row.Result.Spec.ReferenceSha256,
                row.Result.Spec.MatchingVersion,
                row.Result.Spec.VisibilityDeclaration,
                variantCount = row.Result.Spec.Variants.Count
            }).ToList(), protocolRows.Count, indexProtocols, pageSize, indexProtocols + protocolPage.Items.Count < protocolRows.Count),
            packages = new CodeEvaluationPage<object>(packagePage.Items.Select(item => (object)item).ToList(),
                packageRows.Count, indexPackages, pageSize, indexPackages + packagePage.Items.Count < packageRows.Count)
        };
    }

    public EvaluationProtocol RegisterExplorationEvaluation(string snapshotId, CodeEvaluationRegisterInput input,
        CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        Wire.Require(input.Spec is not null, "Incluye el protocolo de evaluación completo.");
        return _workspace!.RegisterEvaluation(snapshotId, input.Spec!);
    }

    public object ExplorationEvaluationDetails(string snapshotId, string protocolId, long? expectedGeneration,
        bool historical, int? variantOffset, int? variantTake, int? resultOffset, int? resultTake,
        int? referenceResultOffset, int? referenceResultTake, int? referenceOffset, int? referenceTake,
        CodeSourceRevision? configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        var currentSnapshot = selected.Current && generation == selected.Generation;
        Wire.Require(currentSnapshot || historical, "La consulta histórica requiere historical=true.");
        var currentProfile = EvaluationProfileCurrent(selected, configuration);
        var protocol = _workspace!.EvaluationProtocols(all: true).SingleOrDefault(row => row.Result.Id == protocolId)?.Result;
        Wire.Require(protocol is not null && protocol.SnapshotId == snapshotId
            && protocol.ProfileId == selected.Snapshot.Profile.Fingerprint && protocol.Generation == generation,
            "El protocolo no pertenece a la fuente, snapshot, perfil y generación seleccionados.");
        var comparison = _workspace.CompareEvaluation(protocolId);
        var variantPage = Page(comparison.Variants, NormalizeOffset(variantOffset), CheckedPageSize(variantTake, EvaluationVariantPageSize, 1, EvaluationVariantPageSize));
        var resultsStart = NormalizeOffset(resultOffset);
        var resultsSize = CheckedPageSize(resultTake, EvaluationResultPageSize, 1, EvaluationResultPageSize);
        var referenceResultsStart = NormalizeOffset(referenceResultOffset);
        var referenceResultsSize = CheckedPageSize(referenceResultTake, EvaluationReferencePageSize, 1, EvaluationReferencePageSize);
        var refsStart = NormalizeOffset(referenceOffset);
        var refsSize = CheckedPageSize(referenceTake, EvaluationReferencePageSize, 1, EvaluationReferencePageSize);

        var variants = variantPage.Items.Select(item =>
        {
            var results = item.Results.OrderBy(row => row.Result.CreatedUtc).ThenBy(row => row.Result.Id, StringComparer.Ordinal).ToList();
            var referenceResults = (item.ReferenceResults ?? []).OrderBy(row => row.Result.CreatedUtc)
                .ThenBy(row => row.Result.Id, StringComparer.Ordinal).ToList();
            return new CodeEvaluationVariantView(item.VariantKey, item.Outcome, item.Current,
                item.Run is null ? null : Summarize(item.Run),
                Page(results, resultsStart, resultsSize), Page(referenceResults, referenceResultsStart, referenceResultsSize));
        }).ToList();
        var referenceViews = comparison.References ?? [];
        var references = referenceViews.OrderBy(item => item.RegisteredRevision).ThenBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => new CodeEvaluationReferenceView(item.Id, item.BasisResultId, item.ParentId, item.Version,
                item.RegisteredRevision, item.CreatedUtc, item.InputSha256, item.Spec.ReferenceSha256,
                item.Spec.ReviewerDeclaration, item.Spec.ReasonCode,
                item.Spec.Dimensions.Select(dimension => new CodeEvaluationReferenceDimensionView(dimension.Kind,
                    dimension.ReferenceCount, dimension.CountBasis, dimension.AddedKeys.Count,
                    dimension.RetiredKeys.Count, dimension.ConfirmedKeys.Count)).ToList()))
            .ToList();
        return new
        {
            protocol,
            current = currentSnapshot && currentProfile,
            historical = !currentSnapshot,
            historyScope = "LatestActivationOnly",
            warnings = new[] { "HISTORY_EXPOSES_LATEST_ACTIVATION_ONLY" },
            analysisCurrent = currentProfile,
            scopeStatement = comparison.ScopeStatement,
            variants = new CodeEvaluationPage<CodeEvaluationVariantView>(variants, comparison.Variants.Count,
                NormalizeOffset(variantOffset), variantPage.PageSize, NormalizeOffset(variantOffset) + variantPage.Items.Count < comparison.Variants.Count),
            references = Page(references, refsStart, refsSize)
        };
    }

    public CodeEvaluationRunSummary FreezeExplorationEvaluation(string snapshotId, string protocolId,
        CodeEvaluationFreezeInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        RequireCurrentEvaluationProtocol(snapshotId, input.ExpectedGeneration!.Value, protocolId);
        Wire.Require(!string.IsNullOrWhiteSpace(input.VariantKey) && input.VariantKey.Length <= 80
            && !string.IsNullOrWhiteSpace(input.PackageId) && input.PackageId.Length <= 256,
            "Selecciona una variante y un expediente con identificadores válidos.");
        return Summarize(_workspace!.FreezeEvaluation(protocolId, input.VariantKey!, input.PackageId!));
    }

    public CodeEvaluationRunSummary RecordExplorationEvaluationOutcome(string snapshotId, string protocolId,
        CodeEvaluationOutcomeInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        RequireCurrentEvaluationProtocol(snapshotId, input.ExpectedGeneration!.Value, protocolId);
        Wire.Require(!string.IsNullOrWhiteSpace(input.VariantKey) && input.VariantKey.Length <= 80
            && (input.Outcome is "Failed" or "Cancelled" or "NoOutput")
            && !string.IsNullOrWhiteSpace(input.ReasonCode) && input.ReasonCode.Length <= 80,
            "Indica una variante, resultado sin salida y motivo codificado válidos.");
        return Summarize(_workspace!.RecordEvaluationOutcome(protocolId, input.VariantKey!, input.Outcome!, input.ReasonCode!));
    }

    private void RequireEvaluationWriteScope(string snapshotId, string? expectedSnapshotId, long? expectedGeneration,
        CodeSourceRevision? configuration)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis, "La copia montada está en solo lectura.");
        Wire.Require(expectedSnapshotId == snapshotId && expectedGeneration is > 0,
            "Confirma el snapshot y la generación esperados para esta escritura.");
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && selected.Generation == expectedGeneration,
            "La revisión o generación cambió; vuelve a cargar la evaluación.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)),
            "Confirma un perfil de análisis explícito antes de registrar o congelar.");
        RequireConfiguredProfile(snapshotId, configuration!);
        Wire.Require(ProfileStatus(selected.Snapshot, true, configuration!.Profile, true).AnalysisCurrent == true,
            "El perfil no coincide con la activación actual.");
    }

    private void RequireCurrentEvaluationProtocol(string snapshotId, long generation, string protocolId)
    {
        Wire.Require(protocolId is { Length: >= 1 and <= 256 }, "Indica el protocolo exacto.");
        var protocol = _workspace!.EvaluationProtocols(all: true).SingleOrDefault(row => row.Result.Id == protocolId)?.Result;
        Wire.Require(protocol is not null && protocol.SnapshotId == snapshotId
            && protocol.ProfileId == Inspect(snapshotId).Snapshot.Profile.Fingerprint && protocol.Generation == generation
            && _workspace.EvaluationProtocols().Any(row => row.Result.Id == protocolId && row.Current),
            "El protocolo no pertenece a la activación actual de esta fuente.");
    }

    private static long RequireEvaluationGeneration(AblSnapshotView selected, long? generation)
    {
        Wire.Require(generation is > 0, "Indica la generación exacta de la revisión seleccionada.");
        Wire.Require(generation == selected.Generation,
            "Este workbench expone únicamente la última activación de la snapshot; la generación solicitada no es la última.");
        return generation!.Value;
    }

    private bool EvaluationProfileCurrent(AblSnapshotView selected, CodeSourceRevision? configuration)
    {
        var explicitProfile = configuration is not null
            && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null));
        if (!explicitProfile) return false;
        if (selected.Current) RequireConfiguredProfile(selected.Snapshot.Id, configuration!);
        return ProfileStatus(selected.Snapshot, selected.Current, configuration!.Profile, true).AnalysisCurrent == true;
    }

    private static CodeEvaluationRunSummary Summarize(EvaluationRun run) => new(run.Id, run.ProtocolId,
        run.VariantKey, run.Outcome, run.PackageId, run.OutputSha256, run.ReasonCode, run.RecordedUtc,
        run.RegisteredRevision, run.Claims.Count);

    private static int EvaluationPageOffset(int? offset) => NormalizeOffset(offset);

    private static int NormalizeOffset(int? offset)
    {
        var value = offset ?? 0;
        Wire.Require(value is >= 0 and <= 1_000_000, "El desplazamiento de página debe estar entre 0 y 1 000 000.");
        return value;
    }

    private static int CheckedPageSize(int? value, int fallback, int minimum, int maximum)
    {
        var size = value ?? fallback;
        Wire.Require(size >= minimum && size <= maximum, $"El tamaño de página debe estar entre {minimum} y {maximum}.");
        return size;
    }

    private static CodeEvaluationPage<T> Page<T>(IReadOnlyList<T> items, int offset, int size)
    {
        var page = items.Skip(offset).Take(size).ToList();
        return new(page, items.Count, offset, size, offset + page.Count < items.Count);
    }
}
