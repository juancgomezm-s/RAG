using Rag.Core;
namespace Rag.Web;
internal sealed record CodeLineagePrepare(long ExpectedGeneration, string DataMapId, string ModuleMapId);
internal sealed record CodeLineageRun(long ExpectedGeneration, DataLineageLimits? Budget);
internal sealed partial class CodeWorkbench
{
    private AblSnapshotView LineageScope(string snapshotId, long generation, CodeSourceRevision? configuration, bool writing = false)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && selected.Generation == generation, "La revisión o generación de linaje cambió.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)), "Se requiere perfil explícito para el linaje.");
        RequireConfiguredProfile(snapshotId, configuration);
        Wire.Require(ProfileStatus(selected.Snapshot, true, configuration.Profile, true).AnalysisCurrent == true, "El perfil de linaje no está vigente.");
        if (writing) Wire.Require(!_readOnlyAnalysis && !selected.Snapshot.IsPartial, "Linaje en solo lectura o inventario parcial.");
        return selected;
    }
    private List<AblModuleMap> LineageModules(string snapshotId, long generation) => _workspace!.ModuleMaps()
        .Where(v => v.Result.SnapshotId == snapshotId && v.Result.Generation == generation).Select(v => v.Result).ToList();
    private DataLineagePlan LineagePlan(string snapshotId, long generation, string planId)
    {
        var modules = LineageModules(snapshotId, generation).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var plan = _workspace!.DataLineagePlans().SingleOrDefault(v => v.Result.Id == planId && modules.Contains(v.Result.ModuleMapId));
        Wire.Require(plan is not null, "Plan de linaje ajeno u obsoleto."); return plan.Result;
    }
    private DataLineageResult LineageResult(string snapshotId, long generation, string resultId)
    {
        var result = _workspace!.DataLineageResults().SingleOrDefault(v => v.Result.Id == resultId);
        Wire.Require(result is not null, "Resultado de linaje ajeno u obsoleto."); LineagePlan(snapshotId, generation, result.Result.PlanId); return result.Result;
    }
    public object LineageCatalog(string snapshotId, long generation, CodeSourceRevision? configuration)
    {
        var selected = LineageScope(snapshotId, generation, configuration);
        var modules = LineageModules(snapshotId, generation); var moduleIds = modules.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var data = _workspace!.DataMaps().Where(v => v.Result.SnapshotId == snapshotId && v.Result.Generation == generation).Select(v => v.Result).ToList();
        var plans = _workspace.DataLineagePlans().Where(v => moduleIds.Contains(v.Result.ModuleMapId)).Select(v => v.Result).ToList();
        var planIds = plans.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var results = _workspace.DataLineageResults().Where(v => planIds.Contains(v.Result.PlanId)).Select(v => v.Result).ToList();
        return new { snapshotId, generation, profileId = selected.Snapshot.Profile.Fingerprint, readOnly = _readOnlyAnalysis || selected.Snapshot.IsPartial || _repositoryConfiguration?.RepositorySourceId is not null,
            repositoryReadOnly = _repositoryConfiguration?.RepositorySourceId is not null,
            schemaPaths = selected.Snapshot.Entries.Where(e => e.State == EntryState.Incluida && !e.IsDirectory && Path.GetExtension(e.Path).Equals(".df", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Path).Order(StringComparer.Ordinal).Take(100).ToList(),
            schemaTotal = selected.Snapshot.Entries.Count(e => e.State == EntryState.Incluida && !e.IsDirectory && Path.GetExtension(e.Path).Equals(".df", StringComparison.OrdinalIgnoreCase)),
            dataMaps = data.Take(100).Select(m => new { m.Id, m.SchemaMapId }), moduleMaps = modules.Take(100).Select(m => new { m.Id, m.ValueMapId }),
            plans = plans.TakeLast(100).Select(p => new { p.Id, p.ModuleMapId, p.TypesResultId, state = _workspace.Tasks().Single(t => t.Task.Id == p.TaskId).EffectiveState.ToString() }),
            results = results.TakeLast(100).Select(r => new { r.Id, r.PlanId, nodes = r.Report.Nodes.Count, edges = r.Report.Edges.Count, r.Report.Decision }),
            counts = new { dataMaps = data.Count, moduleMaps = modules.Count, plans = plans.Count, results = results.Count },
            truncated = data.Count > 100 || modules.Count > 100 || plans.Count > 100 || results.Count > 100,
            scopeStatement = "Linaje potencial: no causalidad, valores ni ejecución. Requiere mapas de datos/esquema y módulos previamente construidos para esta revisión." };
    }
    public object PrepareLineage(string snapshotId, CodeLineagePrepare input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        LineageScope(snapshotId, input.ExpectedGeneration, configuration, true); cancellation.ThrowIfCancellationRequested();
        var modules = LineageModules(snapshotId, input.ExpectedGeneration).SingleOrDefault(m => m.Id == input.ModuleMapId);
        var data = _workspace!.DataMaps().SingleOrDefault(v => v.Result.Id == input.DataMapId && v.Result.SnapshotId == snapshotId && v.Result.Generation == input.ExpectedGeneration);
        Wire.Require(modules is not null && data is not null, "Entradas de linaje ajenas u obsoletas.");
        var typesPlan = _workspace.PrepareSchemaTypes(data.Result.Id, modules.ValueMapId, new("web-lineage"));
        var typeRun = _workspace.RunSchemaTypes(typesPlan.Id, new SchemaTypeLimits(), "lineage-web-types", cancellation: cancellation);
        var types = _workspace.SchemaTypeResults(typesPlan.Id).SingleOrDefault();
        if (types is null) return new { stage = "TypesPending", typesPlanId = typesPlan.Id, typeRun, plan = (DataLineagePlan?)null };
        LineageScope(snapshotId, input.ExpectedGeneration, configuration, true);
        var plan = _workspace.PrepareDataLineage(types.Result.Id, modules.Id, new("web-lineage"));
        return new { stage = "Prepared", typesPlanId = typesPlan.Id, typeRun, plan };
    }
    public object RunLineage(string snapshotId, string planId, CodeLineageRun input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        LineageScope(snapshotId, input.ExpectedGeneration, configuration, true); LineagePlan(snapshotId, input.ExpectedGeneration, planId);
        var budget = input.Budget ?? new DataLineageLimits(10000, 40000, 80000); budget.Validate();
        Wire.Require(budget.MaxNodes <= 10000 && budget.MaxEdges <= 40000 && budget.MaxEvidence <= 80000, "Presupuesto Web de linaje excedido.");
        return _workspace!.RunDataLineage(planId, budget, "lineage-web", cancellation: cancellation);
    }
    public object LineageNodes(string snapshotId, long generation, string resultId, string? q, int offset, int take, CodeSourceRevision? configuration)
    {
        LineageScope(snapshotId, generation, configuration);
        Wire.Require(offset is >= 0 and <= 100000 && take is >= 1 and <= 100 && (q?.Length ?? 0) <= 120, "Consulta de nodos fuera de rango.");
        var result = LineageResult(snapshotId, generation, resultId);
        var nodes = result.Report.Nodes.Where(n => string.IsNullOrEmpty(q) || n.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
            || n.UnitPath.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Kind.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.UnitPath, StringComparer.Ordinal).ThenBy(n => n.Label, StringComparer.Ordinal).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
        return new { snapshotId, generation, resultId, total = nodes.Count, globalTotal = result.Report.Nodes.Count, offset, take,
            items = nodes.Skip(offset).Take(take), hasMore = offset + take < nodes.Count, result.Report.Decision,
            unassociated = result.Report.UnassociatedBindingIds.Count, pendingModules = result.Report.PendingModuleCheckIds.Count };
    }
    public object LineageWalk(string snapshotId, long generation, string resultId, string from, string? to, string direction,
        int maxDepth, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        LineageScope(snapshotId, generation, configuration); var result = LineageResult(snapshotId, generation, resultId);
        Wire.Require(maxDepth is >= 1 and <= 64 && direction is "incoming" or "outgoing", "Recorrido fuera de rango.");
        if (!string.IsNullOrEmpty(to)) return new { snapshotId, generation, resultId, kind = "Route", route = _workspace!.RouteDataLineage(resultId, from, to, direction, maxDepth, 200, 1000, cancellation) };
        var trace = _workspace!.TraceDataLineage(resultId, from, direction, maxDepth, 200, 1000, cancellation);
        var ids = trace.Visits.Select(v => v.NodeId).ToHashSet(StringComparer.Ordinal);
        return new { snapshotId, generation, resultId, kind = "Trace", trace, nodes = result.Report.Nodes.Where(n => ids.Contains(n.Id)).ToList() };
    }
}
