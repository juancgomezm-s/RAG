using Rag.Core;
namespace Rag.Web;
internal sealed record CodeLineageRetry(long ExpectedGeneration, int ExpectedAttempt, bool AddAttempt, string Reason);
internal sealed partial class CodeWorkbench
{
    private static bool LineageTaskKind(string kind) => kind is ExtractKind or GraphKind or StructureKind or StructureMapKind
        or ContractKind or ContractMapKind or "abl.values.v1" or "abl.values-map.v1" or "abl.modules.v1" or "abl.modules-map.v1"
        or "abl.schema.v3" or "abl.schema-map.v3" or "abl.control.v2" or "abl.control-map.v2" or "abl.data.v3" or "abl.data-map.v3" or "abl.data.v4" or "abl.data-map.v4"
        or "abl.data.v8" or "abl.data-map.v8"
        or "abl.data.v9" or "abl.data-map.v9"
        or "abl.structure.v7" or "abl.structure-map.v7" or "abl.structure.v8" or "abl.structure-map.v8"
        or "abl.structure.v10" or "abl.structure-map.v10"
        or "abl.structure.v9" or "abl.structure-map.v9"
        or "abl.dynamic.v1" or "abl.dynamic-map.v1" or "abl.dynamic.v2" or "abl.dynamic-map.v2" or "abl.dynamic.v3" or "abl.dynamic-map.v3" or "local.schema-types.v1" or "local.data-lineage.v1" or "local.data-lineage.v2" or "local.data-lineage.v3";
    private static bool LineageRetryState(WorkState state) => state is WorkState.Parcial or WorkState.Fallida or WorkState.Bloqueada or WorkState.Cancelada;
    public object LineageTasks(string snapshotId, long generation, int offset, string? q, bool onlyProblems, CodeSourceRevision? configuration)
    {
        var selected = LineageScope(snapshotId, generation, configuration);
        Wire.Require(offset is >= 0 and <= 100000 && (q?.Length ?? 0) <= 120, "Consulta de tareas fuera de rango.");
        var all = selected.Tasks.Where(v => LineageTaskKind(v.Task.Kind)).ToList();
        var rows = all.Where(v => (!onlyProblems || v.EffectiveState is not WorkState.Resuelta)
            && (string.IsNullOrEmpty(q) || v.Task.Kind.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (v.Task.UnitPath?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || v.Task.Id.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(v => v.Task.Kind, StringComparer.Ordinal).ThenBy(v => v.Task.UnitPath, StringComparer.Ordinal).ThenBy(v => v.Task.Id, StringComparer.Ordinal).ToList();
        var readOnly = _readOnlyAnalysis || selected.Snapshot.IsPartial;
        return new { snapshotId, generation, readOnly, offset, take = 25, total = rows.Count, globalTotal = all.Count, hasMore = offset + 25 < rows.Count,
            counts = all.GroupBy(v => v.EffectiveState.ToString()).ToDictionary(g => g.Key, g => g.Count()),
            items = rows.Skip(offset).Take(25).Select(v => new { v.Task.Id, v.Task.Kind, v.Task.UnitPath,
                state = v.Task.State.ToString(), effectiveState = v.EffectiveState.ToString(), v.Task.Attempts, v.Task.MaxAttempts,
                v.Task.Result, v.Blockers, v.Task.DependsOn,
                canRetry = !readOnly && LineageRetryState(v.Task.State), needsAdditionalAttempt = v.Task.Attempts >= v.Task.MaxAttempts,
                history = v.Task.History.TakeLast(10), historyTotal = v.Task.History.Count }),
            scopeStatement = "Reintentar solo devuelve una tarea a pendiente. No la ejecuta, no modifica dependencias ni borra el historial. Corrige primero la causa y luego continua la etapa correspondiente." };
    }
    public object RetryLineageTask(string snapshotId, string taskId, CodeLineageRetry input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var selected = LineageScope(snapshotId, input.ExpectedGeneration, configuration, true);
        Wire.Require(input.ExpectedAttempt >= 0 && !string.IsNullOrWhiteSpace(input.Reason) && input.Reason.Length <= 500,
            "Indique intento vigente y motivo de 1-500 caracteres.");
        var task = selected.Tasks.SingleOrDefault(v => v.Task.Id == taskId)?.Task;
        Wire.Require(task is not null && LineageTaskKind(task.Kind) && LineageRetryState(task.State)
            && task.Attempts == input.ExpectedAttempt, "La tarea es ajena, cambio o no admite recuperacion.");
        cancellation.ThrowIfCancellationRequested();
        var retried = _workspace!.Retry(task.Id, "Recuperacion Web de linaje: " + input.Reason.Trim(), input.AddAttempt ? 1 : 0,
            expectedAttempt: input.ExpectedAttempt);
        return new { snapshotId, generation = input.ExpectedGeneration, taskId = retried.Id,
            state = retried.State.ToString(), retried.Attempts, retried.MaxAttempts,
            message = "Tarea preparada para continuar. No se ejecuto automaticamente; relee los bloqueos y continua la etapa." };
    }
}
