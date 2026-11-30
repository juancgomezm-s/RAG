using Rag.Core;
namespace Rag.Web;
internal sealed record CodeLineageBatchRetry(long ExpectedGeneration,List<TaskRetrySelection> Tasks,string Reason);
internal sealed partial class CodeWorkbench
{
    public object RetryLineageBatch(string snapshotId,CodeLineageBatchRetry input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var selected=LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
        Wire.Require(input.Tasks is {Count:>=1 and <=50}&&input.Tasks.All(t=>t is not null),"Seleccione 1-50 tareas para recuperar.");
        foreach(var item in input.Tasks)
        {
            var task=selected.Tasks.SingleOrDefault(v=>v.Task.Id==item.Id)?.Task;
            Wire.Require(task is not null&&LineageTaskKind(task.Kind)&&LineageRetryState(task.State),"Lote contiene tarea ajena o no recuperable.");
        }
        var results=_workspace!.RetryTasksBatch(SourceId,snapshotId,input.ExpectedGeneration,input.Tasks,input.Reason,cancellation);
        return new {snapshotId,generation=input.ExpectedGeneration,count=results.Count,
            items=results.Select(t=>new {t.Id,state=t.State.ToString(),t.Attempts,t.MaxAttempts}),
            message="Lote preparado de forma atomica. Ninguna tarea se ejecuto; continue las etapas correspondientes."};
    }
}
