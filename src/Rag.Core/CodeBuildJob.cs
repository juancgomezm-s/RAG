namespace Rag.Core;
public sealed record CodeBuildJob(string Id, string SourceId, string SnapshotId, long Generation, int Configuration,
 List<string> SchemaPaths, int WindowBudget, int TotalBudget, int Processed, int BudgetSpent, string State, long Revision,
 DateTime CreatedUtc, DateTime UpdatedUtc, string? Stage = null, string? ResultId = null, string? Message = null);

public static class CodeBuildJobValidation
{
 public static void Validate(Dictionary<string,CodeBuildJob>? jobs){if(jobs is null)return;Wire.Require(jobs.Count<=500,"Demasiados trabajos de construcción.");foreach(var (id,j) in jobs){
  Wire.Require(j is not null&&id==j.Id&&Guid.TryParseExact(id,"N",out _)&&j.SourceId.Length is >0 and <=128&&j.SnapshotId.Length==64&&j.Generation>0&&j.Configuration>0,"Identidad de trabajo inválida.");
  Wire.Require(j.WindowBudget is >=1 and <=200&&j.TotalBudget>=j.WindowBudget&&j.TotalBudget<=10000&&j.Processed>=0&&j.BudgetSpent>=j.Processed&&j.BudgetSpent<=j.TotalBudget&&j.Revision>0,"Presupuesto o revisión de trabajo inválido.");
  Wire.Require(j.SchemaPaths is {Count:>=1 and <=20}&&j.SchemaPaths.All(p=>!string.IsNullOrWhiteSpace(p)&&p.Length<=1024)&&j.SchemaPaths.Distinct(StringComparer.Ordinal).Count()==j.SchemaPaths.Count,"Selección de trabajo inválida.");
  Wire.Require(j.State is "Queued" or "Running" or "Paused" or "Blocked" or "BudgetExhausted" or "Cancelled" or "Completed","Estado de trabajo inválido.");
  Wire.Require(j.CreatedUtc!=default&&j.UpdatedUtc>=j.CreatedUtc,"Fecha de trabajo inválida.");
 }}
}
