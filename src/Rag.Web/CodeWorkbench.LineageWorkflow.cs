using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
 public object RunLineageWorkflow(string snapshotId,CodeLineageInputs input,CodeSourceRevision? configuration,CancellationToken cancellation)
 {
  var (modules,data,moduleMap,dataMap)=BuildLineageInputsCore(snapshotId,input,configuration,cancellation);
  var processed=modules.Processed+(data?.Processed??0);string? typesPlanId=null,planId=null,resultId=null;var stage="InputsPending";
  object Response()=>new{kind="LineageWorkflow",snapshotId,generation=input.ExpectedGeneration,stage,processed,budget=input.MaxTasks,typesPlanId,planId,resultId,
   moduleMapId=moduleMap?.Id,dataMapId=dataMap?.Id,moduleState=modules.MapState,dataState=data?.MapState??"NotRun",
   message=stage=="GraphAvailable"?"Grafo potencial disponible; revisa sus límites y evidencias. No es aceptación de reglas.":"Etapa pendiente: continúa explícitamente o revisa bloqueos. No se reintentan fallos automáticamente.",
   scopeStatement="Pipeline textual acotado a esta activación. Un presupuesto global cuenta tareas procesadas de módulos, datos, tipos y linaje; preparar planes no cuenta como ejecución. No ejecuta ABL ni modelos."};
  if(modules.MapState!="Resuelta"||data?.MapState!="Resuelta"||moduleMap is null||dataMap is null)return Response();
  LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);cancellation.ThrowIfCancellationRequested();
  stage="TypesPending";
  if(processed>=input.MaxTasks)return Response();
  var typesPlan=_workspace!.PrepareSchemaTypes(dataMap.Id,moduleMap.ValueMapId,new("web-lineage"));typesPlanId=typesPlan.Id;
  var types=_workspace.SchemaTypeResults(typesPlan.Id).SingleOrDefault();
  if(types is null){var run=_workspace.RunSchemaTypes(typesPlan.Id,new SchemaTypeLimits(),"lineage-web-workflow",cancellation:cancellation);processed+=run.Processed;types=_workspace.SchemaTypeResults(typesPlan.Id).SingleOrDefault();}
  if(types is null)return Response();
  LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);cancellation.ThrowIfCancellationRequested();stage="GraphPending";
  if(processed>=input.MaxTasks)return Response();
  var plan=_workspace.PrepareDataLineage(types.Result.Id,moduleMap.Id,new("web-lineage"));planId=plan.Id;
  var result=_workspace.DataLineageResults().SingleOrDefault(v=>v.Result.PlanId==plan.Id);
  if(result is null){var run=_workspace.RunDataLineage(plan.Id,new DataLineageLimits(10000,40000,80000),"lineage-web-workflow",cancellation:cancellation);processed+=run.Processed;result=_workspace.DataLineageResults().SingleOrDefault(v=>v.Result.PlanId==plan.Id);}
  LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
  if(result is not null){resultId=result.Result.Id;stage="GraphAvailable";}return Response();
 }
}
