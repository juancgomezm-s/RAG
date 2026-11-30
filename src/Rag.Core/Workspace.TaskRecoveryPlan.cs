namespace Rag.Core;
public sealed record TaskRecoveryPlanItem(string Id,string Kind,string? UnitPath,string State,int Attempts,int MaxAttempts,List<string> DependsOn,bool Recoverable,string? Result,string HistoryHash);
public sealed record TaskRecoveryPlan(string Id,string SourceId,string SnapshotId,long Generation,List<string> Roots,bool AddExhaustedAttempt,List<TaskRecoveryPlanItem> Items,List<TaskRetrySelection> Selections,bool Truncated,List<string> Blockers,bool CanApply);
public sealed partial class Workspace
{
 public TaskRecoveryPlan PreviewTaskRecovery(string sourceId,string snapshotId,long generation,IReadOnlyList<string> roots,bool addExhaustedAttempt,CancellationToken cancellation=default)
  =>_store.Read(s=>TaskRecoveryPlanInState(s,sourceId,snapshotId,generation,roots,addExhaustedAttempt,cancellation));
 private static TaskRecoveryPlan TaskRecoveryPlanInState(WorkspaceState s,string sourceId,string snapshotId,long generation,IReadOnlyList<string> roots,bool addExhaustedAttempt,CancellationToken cancellation)
 {
  RequireSourceActivation(s,sourceId,snapshotId,generation);
  Wire.Require(roots is {Count:>=1 and <=50}&&roots.All(r=>!string.IsNullOrWhiteSpace(r))&&roots.Distinct(StringComparer.Ordinal).Count()==roots.Count,"Seleccione 1-50 objetivos distintos.");
  var ordered=roots.Order(StringComparer.Ordinal).ToList();var queue=new Queue<string>(ordered);var seen=new HashSet<string>(StringComparer.Ordinal);var items=new List<TaskRecoveryPlanItem>();var selections=new List<TaskRetrySelection>();var blockers=new List<string>();
  while(queue.Count>0&&seen.Count<2000){cancellation.ThrowIfCancellationRequested();var id=queue.Dequeue();if(!seen.Add(id))continue;var t=TaskById(s,id);
   Wire.Require(t.SourceId==sourceId&&t.SnapshotId==snapshotId&&t.Generation==generation,"Dependencia ajena u obsoleta; no se puede preparar este plan.");
   var retry=t.State is WorkState.Parcial or WorkState.Fallida or WorkState.Bloqueada or WorkState.Cancelada;
   items.Add(new(t.Id,t.Kind,t.UnitPath,t.State.ToString(),t.Attempts,t.MaxAttempts,t.DependsOn.Order(StringComparer.Ordinal).ToList(),retry,t.Result,Wire.Hash(Wire.Encode(t.History))));
   if(retry){var exhausted=t.Attempts>=t.MaxAttempts;if(exhausted&&!addExhaustedAttempt)blockers.Add("Presupuesto agotado: "+t.Id);selections.Add(new(t.Id,t.Attempts,t.MaxAttempts,exhausted&&addExhaustedAttempt));}
   if(t.State is WorkState.EnCurso or WorkState.Obsoleta)blockers.Add("Estado no recuperable en lote: "+t.Id+" ("+t.State+")");
   if(t.State!=WorkState.Resuelta)foreach(var dep in t.DependsOn.Order(StringComparer.Ordinal))if(!seen.Contains(dep))queue.Enqueue(dep);
  }
  var truncated=queue.Any(id=>!seen.Contains(id));if(truncated)blockers.Add("Recorrido truncado a 2000 tareas; no se aplica parcialmente.");
  if(selections.Count>50)blockers.Add("Más de 50 recuperables; seleccione un objetivo menor.");if(selections.Count==0)blockers.Add("No hay tareas recuperables en esta selección.");
  items=items.OrderBy(t=>t.Id,StringComparer.Ordinal).ToList();selections=selections.OrderBy(t=>t.Id,StringComparer.Ordinal).ToList();
  var idHash=Wire.Id("task-recovery-plan/1",sourceId,snapshotId,generation.ToString(System.Globalization.CultureInfo.InvariantCulture),Wire.Encode(ordered),Wire.Encode(addExhaustedAttempt),Wire.Encode(items),Wire.Encode(blockers));
  return new(idHash,sourceId,snapshotId,generation,ordered,addExhaustedAttempt,items,selections,truncated,blockers,blockers.Count==0);
 }
 public List<WorkItem> ApplyTaskRecovery(string sourceId,string snapshotId,long generation,IReadOnlyList<string> roots,bool addExhaustedAttempt,string expectedPlanId,string reason,CancellationToken cancellation=default)
 {
  Wire.Require(!string.IsNullOrWhiteSpace(reason)&&reason.Length<=500,"Indique causa corregida y motivo (1-500 caracteres).");cancellation.ThrowIfCancellationRequested();
  return _store.Update(s=>{
   var plan=TaskRecoveryPlanInState(s,sourceId,snapshotId,generation,roots,addExhaustedAttempt,cancellation);
   Wire.Require(plan.Id==expectedPlanId&&plan.CanApply,"Plan cambió o tiene bloqueos; genere y revise otra vista previa.");
   var results=new List<WorkItem>();foreach(var task in plan.Selections){cancellation.ThrowIfCancellationRequested();results.Add(RetryInState(s,task.Id,reason,task.AddAttempt?1:0,null,task.ExpectedAttempt));}
   cancellation.ThrowIfCancellationRequested();return results;
  });
 }
}
