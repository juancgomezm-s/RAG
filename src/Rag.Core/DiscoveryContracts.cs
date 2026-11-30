namespace Rag.Core;

// Receta técnica explícita. Los presupuestos solicitados no reescriben salidas ya materializadas.
public sealed record DiscoveryRecipe
{
    public string Key { get; init; } = "";
    public string RootPath { get; init; } = "";
    public List<string> SchemaPaths { get; init; } = [];
    public string Direction { get; init; } = "both";
    public int MaxTasksPerStage { get; init; } = 100;
    public AblLimits Text { get; init; } = new();
    public AblStructureLimits Structure { get; init; } = new();
    public AblCallLimits Calls { get; init; } = new();
    public AblValueLimits Values { get; init; } = new();
    public AblModuleLimits Modules { get; init; } = new();
    public AblDynamicLimits Dynamic { get; init; } = new();
    public AblIncludeLimits Includes { get; init; } = new();
    public AblSchemaLimits Schema { get; init; } = new();
    public AblControlLimits Control { get; init; } = new();
    public AblDataLimits Data { get; init; } = new();
    public AblExploreLimits Graph { get; init; } = new();
    public AblExploreWalkLimits Walk { get; init; } = new();
    public HypothesisSuggestionLimits Suggestions { get; init; } = new();
    public HypothesisLimits Hypotheses { get; init; } = new();
}
public sealed record DiscoveryPlan(string Id, string Version, string SnapshotId, string ProfileId, long Generation,
    string InputSha256, DiscoveryRecipe Recipe, string TaskId, long RegisteredRevision);
public sealed record DiscoveryOutputs(string? DynamicMapId = null, string? IncludeMapId = null, string? DataMapId = null,
    string? ExplorePlanId = null, string? ExploreResultId = null, HypothesisSuggestionReport? Suggestions = null,
    string? HypothesisPlanId = null, string? PackageId = null);
public sealed record DiscoveryCheckpoint(string Id, string PlanId, string? PreviousId, int Sequence, int Attempt,
    int CompletedStages, DiscoveryOutputs Outputs, List<string> StageTaskIds, string? StopReason, long RegisteredRevision);
public sealed record DiscoveryView(DiscoveryPlan Plan, bool Current, string TaskState, string NextStage,
    DiscoveryCheckpoint? Checkpoint, List<TaskView> PendingTasks, string ScopeStatement);

internal static class DiscoveryContract
{
    internal const string Version = "local-discovery/1";
    internal const string Kind = "local.discovery.v1";
    internal static readonly string[] Stages = ["Dynamic", "Includes", "Data", "Explore", "Suggestions", "Hypotheses", "Complete"];
    internal const string Scope = "Recorrido técnico local sobre una activación inventariada; relaciones y propuestas inferidas. "
        + "No ejecuta ABL, valores o reglas, no prueba independencia semántica, no aprueba negocio ni acepta fases. "
        + "Los presupuestos solicitados no sustituyen los límites/versiones de los artefactos reutilizados.";
    internal static void ValidateRecipe(Snapshot snapshot, DiscoveryRecipe r)
    {
        Wire.Require(r is not null && HypothesisProjection.Key(r.Key) && Paths.SafeRelative(r.RootPath)
            && r.Direction is "both" or "incoming" or "outgoing" && r.MaxTasksPerStage is >= 1 and <= 10000,
            "Receta, clave, raíz, dirección o presupuesto inválidos.");
        Wire.Require(!snapshot.IsPartial && snapshot.Entries.Any(e => e.Path == r.RootPath && e.State == EntryState.Incluida && AblAnalyzer.Supports(e.Path)),
            "La receta requiere inventario completo y una raíz ABL incluida.");
        Wire.Require(r.SchemaPaths is not null && r.SchemaPaths.Count is >= 1 and <= 10000
            && r.SchemaPaths.Distinct(StringComparer.Ordinal).Count() == r.SchemaPaths.Count
            && r.SchemaPaths.SequenceEqual(r.SchemaPaths.Order(StringComparer.Ordinal))
            && r.SchemaPaths.All(p => Paths.SafeRelative(p) && p.EndsWith(".df", StringComparison.OrdinalIgnoreCase)
                && snapshot.Entries.Any(e => e.Path == p && e.State == EntryState.Incluida)), "Esquema explícito, incluido, ordenado y sin duplicados requerido.");
        Wire.Require(r.Text is not null && r.Structure is not null && r.Calls is not null && r.Values is not null && r.Modules is not null
            && r.Dynamic is not null && r.Includes is not null && r.Schema is not null && r.Control is not null && r.Data is not null
            && r.Graph is not null && r.Walk is not null && r.Suggestions is not null && r.Hypotheses is not null, "Presupuestos nulos en receta.");
        r.Text.Validate(); r.Structure.Validate(); r.Calls.Validate(); r.Values.Validate(); r.Modules.Validate(); r.Dynamic.Validate();
        r.Includes.Validate(); r.Schema.Validate(); r.Control.Validate(); r.Data.Validate(); r.Graph.Validate(); r.Walk.Validate(); r.Suggestions.Validate(); r.Hypotheses.Validate();
    }
    internal static string PlanId(string snapshot, string profile, long generation, string hash)
        => Wire.Id(Version, snapshot, profile, generation.ToString(System.Globalization.CultureInfo.InvariantCulture), hash);
    internal static string CheckpointId(DiscoveryCheckpoint c) => Wire.Id("discovery-checkpoint", Wire.Encode(c with { Id = "" }));
    internal static DiscoveryCheckpoint? Last(WorkspaceState s, string planId)
        => s.DiscoveryCheckpoints.Values.Where(c => c.PlanId == planId).OrderByDescending(c => c.Sequence).FirstOrDefault();
    internal static void ValidateOutputs(WorkspaceState s, DiscoveryPlan p, int stages, DiscoveryOutputs o)
    {
        Wire.Require(stages is >= 0 and <= 6 && o is not null
            && (o.DynamicMapId is not null) == (stages >= 1) && (o.IncludeMapId is not null) == (stages >= 2)
            && (o.DataMapId is not null) == (stages >= 3) && (o.ExplorePlanId is not null) == (stages >= 4)
            && (o.ExploreResultId is not null) == (stages >= 4) && (o.Suggestions is not null) == (stages >= 5), "Salidas fuera del orden de etapas.");
        void Epoch(string taskId)
        {
            Wire.Require(s.Tasks.TryGetValue(taskId, out var t) && t.SnapshotId == p.SnapshotId && t.ProfileId == p.ProfileId
                && t.Generation == p.Generation, "Una salida del recorrido pertenece a otra activación.");
        }
        if (stages >= 1) { Wire.Require(s.DynamicMaps.TryGetValue(o.DynamicMapId!, out var d) && d.Graph.Complete, "Mapa dinámico ausente o parcial."); Epoch(d.TaskId); }
        if (stages >= 2) { Wire.Require(s.IncludeMaps.TryGetValue(o.IncludeMapId!, out var i) && i.Projection.Complete, "Mapa includes ausente o parcial."); Epoch(i.TaskId); }
        if (stages >= 3)
        {
            Wire.Require(s.DataMaps.ContainsKey(o.DataMapId!), "Mapa de datos ausente."); var d = s.DataMaps[o.DataMapId!]; Epoch(d.TaskId);
            Wire.Require(s.SchemaMaps[d.SchemaMapId].SchemaUnitPaths.SequenceEqual(p.Recipe.SchemaPaths), "Mapa de datos con otro conjunto de esquemas.");
        }
        if (stages >= 4)
        {
            Wire.Require(s.ExplorePlans.TryGetValue(o.ExplorePlanId!, out var ep) && ep.DynamicMapId == o.DynamicMapId && ep.DataMapId == o.DataMapId
                && ep.Direction == p.Recipe.Direction && ep.Roots.SequenceEqual([p.Recipe.RootPath]), "Plan de exploración de otras entradas.");
            Wire.Require(s.ExploreResults.TryGetValue(o.ExploreResultId!, out var er) && er.PlanId == ep.Id && er.RootPath == p.Recipe.RootPath
                && er.Analysis.Complete, "Recorrido inexistente, parcial o de otra raíz."); Epoch(er.TaskId);
        }
        if (stages >= 5)
        {
            var expected = HypothesisSuggestionBuilder.Build(s, s.ExploreResults[o.ExploreResultId!], p.Recipe.Suggestions);
            Wire.Require(o.Suggestions!.Complete && Wire.Encode(expected) == Wire.Encode(o.Suggestions), "Vista previa incompleta o alterada.");
        }
        var hasOutput = stages == 6 && o.Suggestions!.Items.Count > 0;
        Wire.Require((o.HypothesisPlanId is not null) == hasOutput && (o.PackageId is not null) == hasOutput, "Expediente ficticio o fuera de etapa.");
        if (hasOutput)
        {
            Wire.Require(s.HypothesisPlans.TryGetValue(o.HypothesisPlanId!, out var hp) && hp.ExploreResultId == o.ExploreResultId
                && hp.SuggestedBy is not null && hp.SuggestedBy.ReportId == o.Suggestions!.Id && hp.SupersedesPackageId is null
                && Wire.Encode(hp.Spec) == Wire.Encode(HypothesisSuggestionBuilder.Select(o.Suggestions, null)), "Expediente ajeno a las sugerencias completas.");
            Wire.Require(s.HypothesisPackages.TryGetValue(o.PackageId!, out var package) && package.PlanId == hp.Id, "Salida de otro expediente."); Epoch(package.TaskId);
        }
    }
    internal static DiscoveryOutputs Prefix(DiscoveryOutputs o, int count) => new(count >= 1 ? o.DynamicMapId : null,
        count >= 2 ? o.IncludeMapId : null, count >= 3 ? o.DataMapId : null, count >= 4 ? o.ExplorePlanId : null,
        count >= 4 ? o.ExploreResultId : null, count >= 5 ? o.Suggestions : null, count >= 6 ? o.HypothesisPlanId : null, count >= 6 ? o.PackageId : null);
}
