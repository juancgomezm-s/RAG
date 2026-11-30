using Rag.Core;
namespace Rag.Web;
internal sealed record CodeRecoveryPlanInput(long ExpectedGeneration,List<string> Roots,bool AddExhaustedAttempt,string? PlanId=null,string? Reason=null);
internal sealed partial class CodeWorkbench
{
 public object PreviewLineageRecoveryPlan(string snapshotId,CodeRecoveryPlanInput input,CodeSourceRevision? configuration,CancellationToken cancellation)
 {
  LineageScope(snapshotId,input.ExpectedGeneration,configuration);var plan=_workspace!.PreviewTaskRecovery(SourceId,snapshotId,input.ExpectedGeneration,input.Roots,input.AddExhaustedAttempt,cancellation);
  Wire.Require(plan.Items.Where(t=>t.Recoverable).All(t=>LineageTaskKind(t.Kind)),"El plan incluye tareas fuera del pipeline autorizado.");return new{snapshotId,generation=input.ExpectedGeneration,plan};
 }
 public object ApplyLineageRecoveryPlan(string snapshotId,CodeRecoveryPlanInput input,CodeSourceRevision? configuration,CancellationToken cancellation)
 {
  LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
  var preview=_workspace!.PreviewTaskRecovery(SourceId,snapshotId,input.ExpectedGeneration,input.Roots,input.AddExhaustedAttempt,cancellation);
  Wire.Require(preview.Items.Where(t=>t.Recoverable).All(t=>LineageTaskKind(t.Kind)),"El plan incluye tareas fuera del pipeline autorizado.");
  var results=_workspace.ApplyTaskRecovery(SourceId,snapshotId,input.ExpectedGeneration,input.Roots,input.AddExhaustedAttempt,input.PlanId??"",input.Reason??"",cancellation);
  return new{snapshotId,generation=input.ExpectedGeneration,count=results.Count,items=results.Select(t=>new{t.Id,state=t.State.ToString()}),message="Dependencias recuperables preparadas en una sola transacción. No se ejecutaron tareas; continúe el pipeline explícitamente."};
 }
}
