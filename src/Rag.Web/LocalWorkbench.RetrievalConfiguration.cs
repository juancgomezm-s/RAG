using Rag.Core;

namespace Rag.Web;

/// <summary>FUN-008, FUN-018, EVA-009: configuración declarada de cada consulta, con fusión, reranking y semántica de puntuaciones.</summary>
internal sealed record RetrievalConfigurationView(int TopK, int LexicalWindow, int VectorWindow, double MinCosine, int NeighborRadius,
    int MaxResources, string Fusion, string Reranking, string ScoreSemantics, string PreQueries, RetrievalPrefilterView? Prefilter);
internal sealed record RetrievalPrefilterView(ResourceEligibilityRule Rule, int EligibleResources, int ExcludedResources, string Semantics);
internal sealed record ResourceFieldView(string Name, string Value, string Authority);

internal sealed partial class LocalWorkbench
{
    private const string FusionDeclaration = "fusión por rango recíproco (RRF, k=60) entre las ventanas léxica y vectorial";
    private const string RerankingDeclaration = "ninguno: el orden final es el de la fusión, sin reordenamiento posterior";
    private const string ScoreDeclaration = "puntuaciones por señal y de fusión ordinales; no son probabilidad de verdad ni comparables entre consultas";

    private static bool HasRetrievalOptions(SearchInput input) => input.TopK is not null || input.LexicalWindow is not null
        || input.VectorWindow is not null || input.MinCosine is not null || input.NeighborRadius is not null || input.MaxResources is not null
        || input.Prefilter is not null || input.IncludeResourceFields;

    private static DocumentHybridContextSpec WithRetrievalOptions(DocumentHybridContextSpec context, SearchInput input)
    {
        Wire.Require(input.TopK is null or >= 1 and <= 20 && input.LexicalWindow is null or >= 1 and <= 100 && input.VectorWindow is null or >= 1 and <= 100
            && input.MinCosine is null or >= 0 and <= 1 && input.NeighborRadius is null or >= 0 and <= 3 && input.MaxResources is null or >= 1 and <= 10,
            "Valores de recuperación fuera de rango: top_k 1-20, ventanas 1-100, coseno mínimo 0-1, vecinos 0-3, recursos 1-10.");
        var search = context.Search with
        {
            TopK = input.TopK ?? context.Search.TopK,
            LexicalWindow = input.LexicalWindow ?? context.Search.LexicalWindow,
            VectorWindow = input.VectorWindow ?? context.Search.VectorWindow,
            MinCosine = input.MinCosine ?? context.Search.MinCosine
        };
        Wire.Require(search.TopK <= Math.Max(search.LexicalWindow, search.VectorWindow), "top_k no puede superar la mayor ventana de candidatos.");
        return context with
        {
            Search = search,
            NeighborRadius = input.NeighborRadius ?? context.NeighborRadius,
            MaxResources = input.MaxResources ?? context.MaxResources,
            MaxSegments = Math.Max(context.MaxSegments, search.TopK)
        };
    }

    private RetrievalPrefilterView? EnterPrefilter(string library, SearchInput input, out IDisposable? scope)
    {
        scope = null;
        if (input.Prefilter is null) return null;
        if (input.Prefilter.FieldName is { } fieldName)
            Wire.Require(_workspace.ResourceSchemaFor(library)?.Fields.SingleOrDefault(f => f.Name == fieldName) is { } declared
                && (declared.Roles ?? []).Contains("filter") && !(declared.Roles ?? []).Contains("security"),
                $"El campo «{fieldName}» no está declarado para filtrar en el esquema.");
        var preview = _workspace.PreviewResourceEligibility(library, input.Prefilter);
        scope = DocumentQueryPrefilter.Enter(new(preview.Rows.Where(r => r.Eligible).Select(r => r.ResourceId).ToHashSet(StringComparer.Ordinal)));
        return new(input.Prefilter, preview.Eligible, preview.Excluded,
            "Prefiltro: delimita los recursos consultados y no aporta evidencia. Se aplica después de permisos y audiencias.");
    }

    private static RetrievalConfigurationView Configuration(DocumentHybridContextSpec context, RetrievalPrefilterView? prefilter) =>
        new(context.Search.TopK, context.Search.LexicalWindow, context.Search.VectorWindow, context.Search.MinCosine, context.NeighborRadius,
            context.MaxResources, FusionDeclaration, RerankingDeclaration, ScoreDeclaration, "ninguna", prefilter);

    /// <summary>FUN-010/DAT-022: añade a cada cita los campos del catálogo declarados con papel «return».</summary>
    private List<CitationView> WithResourceFields(string library, List<CitationView> citations)
    {
        if (_workspace.ResourceSchemaFor(library) is not { } schema) return citations;
        var returned = schema.Fields.Where(f => (f.Roles ?? []).Contains("return") && !(f.Roles ?? []).Contains("security"))
            .Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        if (returned.Count == 0) return citations;
        var byPath = _workspace.DocumentLibraryDocuments(library).ToDictionary(d => d.Path, d => d.ResourceId, StringComparer.Ordinal);
        return citations.Select(c => byPath.TryGetValue(c.UnitPath, out var resourceId)
            ? c with { ResourceFields = _workspace.ReadResourceCatalog(library, resourceId, includeRestricted: false).Entry.Fields
                .Where(f => returned.Contains(f.Name)).Select(f => new ResourceFieldView(f.Name, f.Value, f.Authority.ToString())).ToList() }
            : c).ToList();
    }
}
