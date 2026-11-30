namespace Rag.Core;
public sealed record TaskRetrySelection(string Id,int ExpectedAttempt,int ExpectedMaxAttempts,bool AddAttempt);
public sealed partial class Workspace
{
    public List<WorkItem> RetryTasksBatch(string sourceId,string snapshotId,long generation,IReadOnlyList<TaskRetrySelection> selections,string reason,CancellationToken cancellation=default)
    {
        Wire.Require(selections is {Count:>=1 and <=50}&&selections.All(x=>x is not null)&&selections.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()==selections.Count,"Seleccione 1-50 tareas distintas.");
        Wire.Require(!string.IsNullOrWhiteSpace(reason)&&reason.Length<=500,"Motivo de lote de 1-500 caracteres requerido.");
        cancellation.ThrowIfCancellationRequested();
        return _store.Update(state=>
        {
            RequireSourceActivation(state,sourceId,snapshotId,generation);
            var results=new List<WorkItem>();
            foreach(var selection in selections)
            {
                cancellation.ThrowIfCancellationRequested();var task=TaskById(state,selection.Id);
                Wire.Require(task.SourceId==sourceId&&task.SnapshotId==snapshotId&&task.Generation==generation
                    &&task.Attempts==selection.ExpectedAttempt&&task.MaxAttempts==selection.ExpectedMaxAttempts,"Cambio la seleccion o presupuesto del lote. Relea las tareas.");
                results.Add(RetryInState(state,selection.Id,reason,selection.AddAttempt?1:0,null,selection.ExpectedAttempt));
            }
            cancellation.ThrowIfCancellationRequested();return results;
        });
    }
}
