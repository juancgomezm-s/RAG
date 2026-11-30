using Rag.Core;
namespace Rag.Web;
internal sealed record CodeTriggerQuery(long ExpectedGeneration,List<string> Paths,int MaxDeclarations=1000,int Offset=0,string? Filter=null,string? ExpectedReportId=null,string? UnitPath=null,int? FindingIndex=null);
internal sealed partial class CodeWorkbench
{
    public object SchemaTriggers(string snapshotId,CodeTriggerQuery input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        LineageScope(snapshotId,input.ExpectedGeneration,configuration);
        Wire.Require(input.Paths is {Count:>=1 and <=8}&&input.MaxDeclarations is >=1 and <=2000&&input.Offset is >=0 and <=2000&&(input.Filter?.Length??0)<=120,"Seleccione 1-8 esquemas; presupuesto 1-2000 y filtro hasta 120 caracteres.");
        var limits=new SchemaTriggerLimits(MaxDeclarations:input.MaxDeclarations);
        if(input.UnitPath is not null||input.FindingIndex.HasValue)
        {
            Wire.Require(input.UnitPath is not null&&input.FindingIndex.HasValue&&input.ExpectedReportId is not null,"Vista previa requiere identidad y declaracion exactas.");
            return _workspace!.ReadSchemaTriggerDeclaration(SourceId,snapshotId,input.ExpectedGeneration,input.Paths,limits,input.ExpectedReportId,input.UnitPath,input.FindingIndex.Value,cancellation);
        }
        var report=_workspace!.InspectSchemaTriggers(SourceId,input.Paths,limits,cancellation);
        Wire.Require(report.SnapshotId==snapshotId&&report.Generation==input.ExpectedGeneration&&report.CurrentAtCompletion,"La revision cambio durante la inspeccion.");
        var reportId=Wire.Id("schema-trigger-report/1",Wire.Encode(report));
        Wire.Require(input.ExpectedReportId is null||input.ExpectedReportId==reportId,"La inspeccion cambio; vuelva a consultar.");
        var all=report.Units.SelectMany(u=>u.Findings.Select((f,i)=>new {u.UnitPath,findingIndex=i,finding=f})).ToList();
        var rows=all.Where(r=>string.IsNullOrEmpty(input.Filter)||r.finding.Table.Contains(input.Filter,StringComparison.OrdinalIgnoreCase)
            ||(r.finding.Field?.Contains(input.Filter,StringComparison.OrdinalIgnoreCase)??false)||(r.finding.Procedure?.Contains(input.Filter,StringComparison.OrdinalIgnoreCase)??false)
            ||r.finding.Event.ToString().Contains(input.Filter,StringComparison.OrdinalIgnoreCase)).ToList();
        LineageScope(snapshotId,input.ExpectedGeneration,configuration);
        return new {snapshotId,generation=input.ExpectedGeneration,reportId,report.ScopeStatement,report.Limits,total=rows.Count,globalTotal=all.Count,offset=input.Offset,take=25,hasMore=input.Offset+25<rows.Count,
            complete=report.Units.All(u=>u.CompleteSubset),units=report.Units.Select(u=>new {u.UnitPath,u.SourceSha256,u.CompleteSubset,u.Diagnostics}),items=rows.Skip(input.Offset).Take(25)};
    }
}
