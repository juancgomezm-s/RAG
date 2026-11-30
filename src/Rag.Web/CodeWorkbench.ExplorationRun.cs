using Rag.Core;

namespace Rag.Web;

internal sealed record CodeExplorationRunInput(
    string SnapshotId,
    long Generation,
    List<string> SchemaUnitPaths,
    List<string>? Roots = null,
    string Direction = "both",
    int MaxTasksPerPipeline = 25,
    int MaxExplorationTasks = 25,
    AblExploreLimits? GraphLimits = null,
    AblExploreWalkLimits? WalkLimits = null);

internal sealed partial class CodeWorkbench
{
    public object ExplorationPreparation(string snapshotId, CodeSourceRevision configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        var schemaPaths = selected.Snapshot.Entries.Where(entry => entry.State == EntryState.Incluida && !entry.IsDirectory
                && string.Equals(Path.GetExtension(entry.Path), ".df", StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Path).Order(StringComparer.Ordinal).Take(1000).ToList();
        var rootPaths = selected.Snapshot.Entries.Where(entry => entry.State == EntryState.Incluida && !entry.IsDirectory
                && AblAnalyzer.Supports(entry.Path))
            .Select(entry => entry.Path).Order(StringComparer.Ordinal).Take(1000).ToList();
        var canRun = !_readOnlyAnalysis && selected.Current && status.AnalysisCurrent == true && schemaPaths.Count > 0 && rootPaths.Count > 0;
        var reason = _readOnlyAnalysis ? "El análisis está montado en solo lectura."
            : !selected.Current ? "La revisión seleccionada ya no está activa."
            : status.AnalysisCurrent != true ? "El inventario no coincide con el perfil configurado; actualízalo antes de explorar."
            : schemaPaths.Count == 0 ? "La revisión no contiene archivos .df incluidos para seleccionar."
            : rootPaths.Count == 0 ? "La revisión no contiene unidades ABL incluidas para explorar."
            : selected.Snapshot.Entries.Count(entry => entry.State == EntryState.Incluida && !entry.IsDirectory
                && string.Equals(Path.GetExtension(entry.Path), ".df", StringComparison.OrdinalIgnoreCase)) > schemaPaths.Count
                || selected.Snapshot.Entries.Count(entry => entry.State == EntryState.Incluida && !entry.IsDirectory && AblAnalyzer.Supports(entry.Path)) > rootPaths.Count
                ? "La selección paginada permite consultar todas las rutas del inventario; cada recorrido conserva sus límites explícitos."
                : null;
        return new
        {
            canRun,
            snapshotId,
            generation = selected.Generation,
            configurationRevision = configuration.Number,
            schemaPaths,
            rootPaths,
            reason
        };
    }

    public object ExplorationRun(string routeSnapshotId, CodeExplorationRunInput input, CodeSourceRevision configuration,
        CancellationToken cancellation)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis, "El análisis está montado en solo lectura; no se pueden crear planes ni avanzar recorridos.");
        Wire.Require(input.SnapshotId == routeSnapshotId && input.Generation > 0 && input.MaxTasksPerPipeline is >= 1 and <= 100
            && input.MaxExplorationTasks is >= 1 and <= 100,
            "Selecciona la activación vigente y un presupuesto de 1 a 100 tareas por etapa.");
        RequireActivationInput(input.SnapshotId, input.Generation);
        var selected = Inspect(input.SnapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && selected.Generation == input.Generation,
            "El snapshot o su activación cambiaron; actualiza la revisión antes de explorar.");
        RequireConfiguredProfile(input.SnapshotId, configuration);

        var profileId = selected.Snapshot.Profile.Fingerprint;
        var schemaPaths = input.SchemaUnitPaths;
        Wire.Require(schemaPaths is { Count: >= 1 and <= 1000 }
            && schemaPaths.Distinct(StringComparer.Ordinal).Count() == schemaPaths.Count
            && schemaPaths.All(path => Paths.SafeRelative(path) && string.Equals(Path.GetExtension(path), ".df", StringComparison.OrdinalIgnoreCase)
                && selected.Snapshot.Entries.Any(entry => entry.Path == path && entry.State == EntryState.Incluida && !entry.IsDirectory)),
            "Selecciona explícitamente entre 1 y 1000 archivos .df incluidos en esta revisión.");
        Wire.Require(input.Direction is "incoming" or "outgoing" or "both"
            && (input.Roots is null || input.Roots is { Count: >= 1 and <= 1000 }
                && input.Roots.Distinct(StringComparer.Ordinal).Count() == input.Roots.Count
                && input.Roots.All(path => Paths.SafeRelative(path) && AblAnalyzer.Supports(path)
                    && selected.Snapshot.Entries.Any(entry => entry.Path == path && entry.State == EntryState.Incluida && !entry.IsDirectory))),
            "Las unidades de exploración deben pertenecer a la revisión y la dirección debe ser válida.");

        var graphLimits = input.GraphLimits ?? new AblExploreLimits();
        var walkLimits = input.WalkLimits ?? new AblExploreWalkLimits();
        graphLimits.Validate();
        walkLimits.Validate();
        cancellation.ThrowIfCancellationRequested();

        // The Core coordinators reuse deterministic task keys and only claim pending work.
        // Completed extraction and map results therefore remain untouched.
        var dynamicRun = _workspace!.RunDynamic(SourceId, input.MaxTasksPerPipeline, owner: "explore-web", cancellation: cancellation, expectedSnapshotId:input.SnapshotId, expectedGeneration:input.Generation);
        if (cancellation.IsCancellationRequested)
            return new { snapshotId = routeSnapshotId, input.Generation, stage = "dynamic", reason = "La operación se canceló; el checkpoint confirmado se conserva.", dynamicRun, dataRun = (object?)null };
        var dataRun = _workspace.RunData(SourceId, schemaPaths, input.MaxTasksPerPipeline,
            owner: "explore-web", cancellation: cancellation, expectedSnapshotId:input.SnapshotId, expectedGeneration:input.Generation);
        if (cancellation.IsCancellationRequested)
            return new { snapshotId = routeSnapshotId, input.Generation, stage = "data", reason = "La operación se canceló; el checkpoint confirmado se conserva.", dynamicRun, dataRun };

        var dynamic = _workspace.DynamicMaps().SingleOrDefault(item => item.Current
            && item.Result.TaskId == dynamicRun.Plan.MapTaskId)?.Result;
        var data = _workspace.DataMaps().SingleOrDefault(item => item.Current
            && item.Result.TaskId == dataRun.Plan.MapTaskId)?.Result;
        if (dynamic is null || !dynamic.Graph.Complete || data is null || dataRun.MapState != "Resuelta")
            return new { snapshotId = routeSnapshotId, input.Generation, stage = "inputs-pending", reason = "Faltan mapas de datos o llamadas dinámicas completos. Revisa las tareas pendientes antes de continuar.", dynamicRun, dataRun };
        var schemaMap = _workspace.SchemaMaps().SingleOrDefault(item => item.Current && item.Result.Id == data.SchemaMapId)?.Result;
        var moduleMap = _workspace.ModuleMaps().SingleOrDefault(item => item.Current && item.Result.Id == dynamic.ModuleMapId)?.Result;
        var valueMap = moduleMap is null ? null : _workspace.ValueMaps().SingleOrDefault(item => item.Current
            && item.Result.Id == moduleMap.ValueMapId)?.Result;
        var contractMap = valueMap is null ? null : _workspace.ContractMaps().SingleOrDefault(item => item.Current
            && item.Result.Id == valueMap.ContractMapId)?.Result;
        Wire.Require(dynamic.SnapshotId == input.SnapshotId && dynamic.ProfileId == profileId && dynamic.Generation == input.Generation
            && data.SnapshotId == input.SnapshotId && data.ProfileId == profileId && data.Generation == input.Generation
            && schemaMap is not null && contractMap is not null && schemaMap.StructureMapId == contractMap.StructureMapId,
            "Los mapas generados no comparten revisión, perfil, activación y estructura vigentes.");

        var plan = _workspace.PrepareExplore(dynamic.Id, data.Id, input.Roots, input.Direction);
        var run = _workspace.RunExplore(plan.Id, input.MaxExplorationTasks, graphLimits, walkLimits,
            owner: "explore-web", cancellation: cancellation);

        var graph = _workspace.ExploreGraphs().SingleOrDefault(item => item.Current && item.Result.TaskId == plan.GraphTaskId)?.Result;
        var results = _workspace.ExploreResults(plan.Id).Where(item => item.Current).Select(item => item.Result)
            .OrderBy(result => result.RootPath, StringComparer.Ordinal)
            .Select(result => new
            {
                result.Id,
                result.RootPath,
                result.PreviousResultId,
                result.Analysis.Complete,
                visitedNodes = result.Analysis.Visits.Count,
                candidateArcs = result.Analysis.Arcs.Count,
                openQuestions = result.Analysis.NeedIds.Count,
                frontier = result.Analysis.Frontier.Count,
                result.Analysis.StopReasons
            }).ToList();

        return new
        {
            snapshotId = routeSnapshotId,
            input.Generation,
            stage = "exploration",
            reason = run.Cancelled ? "La operación se canceló; el checkpoint confirmado se conserva." : null,
            dynamicRun,
            dataRun,
            planId = run.Plan.Id,
            direction = run.Plan.Direction,
            roots = run.Plan.Roots,
            processed = run.Processed,
            graphState = run.GraphState,
            remainingRoots = run.RemainingRoots,
            cancelled = run.Cancelled,
            budgetExhausted = run.BudgetExhausted,
            graph = graph is null ? null : new
            {
                graph.Id,
                nodes = graph.Graph.Nodes.Count,
                candidateEdges = graph.Graph.Edges.Count,
                openQuestions = graph.Graph.Needs.Count
            },
            results = results.Select(result => new { result.Id, rootPath = result.RootPath, complete = result.Complete }).ToList(),
            details = results,
            run.ScopeStatement
        };
    }
}
