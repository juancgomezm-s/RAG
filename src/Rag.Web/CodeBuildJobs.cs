using System.Text.Json;
using Rag.Core;
namespace Rag.Web;
internal sealed record CodeBuildJobInput(string OperationId,string SnapshotId,long Generation,int Configuration,List<string> SchemaPaths,int WindowBudget=10,int TotalBudget=200);
internal sealed record CodeBuildJobAction(long ExpectedRevision,int AdditionalBudget=0);
internal sealed class CodeBuildJobs : BackgroundService
{
 readonly ManagedCodeSources sources; readonly WorkspaceStore store; readonly object gate=new();
 readonly SemaphoreSlim wake=new(0); readonly string directory; FileStream? lease; string? fatal;
 public CodeBuildJobs(string state,ManagedCodeSources sources){this.sources=sources;directory=Path.Combine(state,"code-build-jobs");store=new(directory);}
 public override Task StartAsync(CancellationToken cancellation)
 {
  Directory.CreateDirectory(directory);Paths.NoLinks(directory);
  lease=new FileStream(Path.Combine(directory,".worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
  try {store.Update(s=>{s.CodeBuildJobs??=new();foreach(var j in s.CodeBuildJobs.Values.ToArray())if(j.State is "Queued" or "Running")s.CodeBuildJobs[j.Id]=j with{State="Paused",Revision=j.Revision+1,UpdatedUtc=DateTime.UtcNow,Message="Host reiniciado. Reanudación explícita; presupuesto reservado conservado."};return 0;});}
  catch{lease.Dispose();throw;}
  return base.StartAsync(cancellation);
 }
 T Read<T>(Func<Dictionary<string,CodeBuildJob>,T> action)=>store.Read(s=>action(s.CodeBuildJobs??new()));
 T Write<T>(Func<Dictionary<string,CodeBuildJob>,T> action){Wire.Require(fatal is null,"Cola bloqueada por persistencia; revisa el estado antes de reiniciar.");try{return store.Update(s=>action(s.CodeBuildJobs??=new()));}catch(Exception e)when(e is IOException or UnauthorizedAccessException){fatal="Persistencia interrumpida; no se ejecutarán más trabajos.";throw;}}
 public object List(string source){lock(gate)return new{enabled=true,fatal,jobs=Read(d=>d.Values.Where(j=>j.SourceId==source).OrderByDescending(j=>j.CreatedUtc).ToArray()),scopeStatement="Construcción textual local. No ejecuta ABL, modelos ni aceptación semántica. Reiniciar el host pausa la cola."};}
 public object Enqueue(string source,CodeBuildJobInput i)
 {
  Wire.Require(Guid.TryParse(i.OperationId,out var operation)&&operation!=Guid.Empty,"OperationId debe ser UUID no vacío.");
  Wire.Require(i.WindowBudget is >=1 and <=200&&i.TotalBudget>=i.WindowBudget&&i.TotalBudget<=10000,"Presupuesto inválido.");
  Wire.Require(i.SchemaPaths is {Count:>=1 and <=20}&&i.SchemaPaths.Distinct(StringComparer.Ordinal).Count()==i.SchemaPaths.Count,"Selecciona esquemas únicos.");
  var id=operation.ToString("N");
  // Validation is read-only; preparation/execution belongs exclusively to the background worker.
  sources.Use(source,i.Configuration,(w,c)=>w.ValidateLineageJob(i.SnapshotId,i.Generation,i.SchemaPaths,c));
  lock(gate){var result=Write(d=>{
   if(d.TryGetValue(id,out var old)){Wire.Require(old.SourceId==source&&old.SnapshotId==i.SnapshotId&&old.Generation==i.Generation&&old.Configuration==i.Configuration&&old.WindowBudget==i.WindowBudget&&old.TotalBudget==i.TotalBudget&&old.SchemaPaths.SequenceEqual(i.SchemaPaths),"OperationId reutilizado con otra petición.");return old;}
   Wire.Require(d.Count<500,"Cola histórica llena: límite 500 trabajos.");
   Wire.Require(!d.Values.Any(j=>j.SourceId==source&&j.State is "Queued" or "Running"),"Ya existe trabajo activo para la fuente.");
   var now=DateTime.UtcNow;var job=new CodeBuildJob(id,source,i.SnapshotId,i.Generation,i.Configuration,i.SchemaPaths.ToList(),i.WindowBudget,i.TotalBudget,0,0,"Queued",1,now,now);d.Add(id,job);return job;});wake.Release();return result;}
 }
 public object Change(string source,string id,CodeBuildJobAction input,bool resume)
 {
  lock(gate){var job=Write(d=>{Wire.Require(d.TryGetValue(id,out var j)&&j.SourceId==source,"Trabajo ajeno o inexistente.");Wire.Require(j.Revision==input.ExpectedRevision,"El trabajo cambió; actualiza.");
   Wire.Require(input.AdditionalBudget is >=0 and <=10000&&j.TotalBudget+input.AdditionalBudget<=10000,"Presupuesto adicional inválido.");
   if(resume){Wire.Require(j.State is "Paused" or "Blocked" or "BudgetExhausted" or "Cancelled","No se puede reanudar este estado.");Wire.Require(!d.Values.Any(x=>x.SourceId==source&&x.Id!=id&&x.State is "Queued" or "Running"),"Otra construcción está activa.");Wire.Require(j.TotalBudget+input.AdditionalBudget>j.BudgetSpent,"Añade presupuesto explícito.");}
   else {Wire.Require(input.AdditionalBudget==0,"Cancelar no a�ade presupuesto.");Wire.Require(j.State is "Queued" or "Running" or "Paused" or "Blocked" or "BudgetExhausted","No se puede cancelar este estado.");}
   var next=j with{State=resume?"Queued":"Cancelled",TotalBudget=j.TotalBudget+input.AdditionalBudget,Revision=j.Revision+1,UpdatedUtc=DateTime.UtcNow,Message=resume?"Reanudación explícita solicitada.":"Cancelado: una ventana ya iniciada puede terminar; no se iniciará otra."};d[id]=next;return next;});wake.Release();return job;}
 }
 protected override async Task ExecuteAsync(CancellationToken stoppingToken)
 {
  while(!stoppingToken.IsCancellationRequested){await wake.WaitAsync(stoppingToken);if(fatal is not null)continue;
   while(!stoppingToken.IsCancellationRequested&&fatal is null){CodeBuildJob? job;int reserved=0;
    try{lock(gate){job=Read(d=>d.Values.OrderBy(j=>j.CreatedUtc).FirstOrDefault(j=>j.State=="Queued"));if(job is null)break;
     reserved=Math.Min(job.WindowBudget,job.TotalBudget-job.BudgetSpent);var chosen=job;
     job=Write(d=>d[chosen.Id]=chosen with{State="Running",BudgetSpent=chosen.BudgetSpent+reserved,Revision=chosen.Revision+1,UpdatedUtc=DateTime.UtcNow});}
     var output=await sources.UseAsync(job.SourceId,job.Configuration,(w,c)=>Task.Run(()=>w.RunLineageWorkflow(job.SnapshotId,new CodeLineageInputs(job.Generation,job.SchemaPaths,reserved),c,stoppingToken),stoppingToken));
     var json=JsonSerializer.SerializeToElement(output);var processed=json.GetProperty("processed").GetInt32();var stage=json.GetProperty("stage").GetString();var result=json.GetProperty("resultId").GetString();
     Wire.Require(processed>=0&&processed<=reserved,"Executor excedió la reserva.");
     lock(gate)Write(d=>{var j=d[job.Id];var spent=j.BudgetSpent-reserved+processed;var state=j.State=="Cancelled"?"Cancelled":stage=="GraphAvailable"?"Completed":processed==0?"Blocked":spent>=j.TotalBudget?"BudgetExhausted":"Queued";return d[j.Id]=j with{State=state,Processed=j.Processed+processed,BudgetSpent=spent,Stage=stage,ResultId=result,Revision=j.Revision+1,UpdatedUtc=DateTime.UtcNow,Message=state=="Completed"?"Grafo construido, no aceptación semántica.":state=="Blocked"?"Sin progreso. Revisa tareas y dependencias; no hay reintento automático.":j.Message};});
    }catch(Exception e)when(e is IOException or UnauthorizedAccessException){fatal="Persistencia/lectura interrumpida. Se detuvo la cola sin reintentar.";}
    catch(Exception e)when(e is InvalidOperationException or ArgumentException or OperationCanceledException or JsonException){
     lock(gate){var active=Read(d=>d.Values.FirstOrDefault(j=>j.State=="Running"));if(active is not null)try{Write(d=>d[active.Id]=active with{State=stoppingToken.IsCancellationRequested?"Paused":"Blocked",Revision=active.Revision+1,UpdatedUtc=DateTime.UtcNow,Message="Ventana interrumpida. Reserva conservada; revisa alcance y tareas antes de reanudar."});}catch{fatal="No se pudo persistir la pausa.";}}
    }
   }
  }
 }
 public override void Dispose(){lease?.Dispose();wake.Dispose();base.Dispose();}
}
internal sealed partial class CodeWorkbench
{
 public object ValidateLineageJob(string snapshotId,long generation,List<string> schemas,CodeSourceRevision configuration){var view=LineageScope(snapshotId,generation,configuration,true);Wire.Require(schemas.All(p=>view.Snapshot.Entries.Any(e=>e.Path==p&&e.State==EntryState.Incluida&&!e.IsDirectory&&Path.GetExtension(p).Equals(".df",StringComparison.OrdinalIgnoreCase))),"Esquema ajeno al inventario.");return true;}
}
