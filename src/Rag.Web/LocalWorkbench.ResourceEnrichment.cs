using Rag.Core;

namespace Rag.Web;

internal sealed record ClassifyInput(ClassificationSpec? Spec, bool? Apply);
internal sealed record SyntheticQuestionsInput(int? MaxPerResource, string? ExcludeTagSet, string? ExcludeTag);
internal sealed record EntityCandidatesInput(List<EntityTypeSpec>? Types, int? MaxMentions);

// F3-H7: enriquecimiento determinista en la Web.
internal sealed partial class LocalWorkbench
{
    public ClassificationReport Classify(ClassifyInput input)
    {
        Wire.Require(input.Spec is not null && input.Apply.HasValue, "Indica la especificación de clasificación y si se aplica.");
        Wire.Require(!input.Apply.Value || ManagesLibrary, "Aplicar etiquetas requiere gestionar la biblioteca.");
        return _workspace.ClassifyResources(CatalogLibrary(), input.Spec, input.Apply.Value);
    }

    public SyntheticQuestionReport SyntheticQuestions(SyntheticQuestionsInput input) =>
        _workspace.GenerateSyntheticQuestions(CatalogLibrary(), input.MaxPerResource ?? 1, input.ExcludeTagSet ?? "evaluacion", input.ExcludeTag ?? "referencia-ciega");

    public EntityCandidateReport EntityCandidates(EntityCandidatesInput input)
    {
        Wire.Require(input.Types is not null, "Indica los tipos de entidad con sus ejemplos.");
        return _workspace.ExtractEntityCandidates(CatalogLibrary(), input.Types, input.MaxMentions ?? 500);
    }
}
