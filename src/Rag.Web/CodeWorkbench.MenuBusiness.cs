using Rag.Core;
namespace Rag.Web;
internal sealed record CodeMenuBusinessQuery(long ExpectedGeneration,List<string> Paths,string Question,int MaxItems=100,string? PackageCaseId=null);
internal sealed partial class CodeWorkbench
{
    /// <summary>Pregunta de negocio sobre un item de menú: solo lectura, sin modelo ni ejecución; reutiliza la evidencia vigente.</summary>
    public object MenuBusiness(string snapshotId,CodeMenuBusinessQuery input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        LineageScope(snapshotId,input.ExpectedGeneration,configuration);
        Wire.Require(input.Paths is {Count:>=1 and <=32}&&input.Paths.All(p=>p.Length is >0 and <=1024)&&input.Paths.Distinct(StringComparer.Ordinal).Count()==input.Paths.Count,
            "Seleccione 1-32 unidades distintas del menú y sus llamadas.");
        Wire.Require(!string.IsNullOrWhiteSpace(input.Question)&&input.Question.Length<=4000&&input.MaxItems is >=1 and <=500,"Pregunta de 1-4000 caracteres y presupuesto de 1-500 elementos.");
        var answer=_workspace!.AnswerMenuBusinessQuestion(SourceId,snapshotId,input.ExpectedGeneration,input.Question,input.Paths,input.MaxItems,cancellation);
        Wire.Require(answer.SnapshotId==snapshotId&&answer.Generation==input.ExpectedGeneration,"La revisión cambió durante la consulta.");
        LineageScope(snapshotId,input.ExpectedGeneration,configuration);
        var item=answer.SelectedMenuItem is null?null:answer.Menu.Declarations.SingleOrDefault(d=>d.Id==answer.SelectedMenuItem);
        return new {snapshotId,generation=input.ExpectedGeneration,answerId=Wire.Id("menu-business-answer/1",Wire.Encode(answer)),
            answer.Question,answer.Status,answer.Text,answer.MatchingMethod,answer.ProfileId,
            menu=new {answer.Menu.AdapterVersion,answer.Menu.Coverage,answer.Menu.CurrentAtCompletion,answer.Menu.ScopeStatement,
                declarations=answer.Menu.Declarations.Count,edges=answer.Menu.Edges.Count,gaps=answer.Menu.Gaps.Take(50),gapCount=answer.Menu.Gaps.Count},
            selectedMenuItem=item is null?null:new {item.Id,item.Name,item.Label,item.Citation},
            answer.SelectedEdges,answer.DirectUnitWrites,answer.DeclaredTriggers,answer.ConditionalTriggerUnitWrites,
            verifiedEvidence=answer.VerifiedEvidence.Select(e=>new {e.Evidence.Id,e.Evidence.UnitPath,e.Evidence.SourceSha256,e.Evidence.Location,e.Evidence.Claim,e.Text,e.RangeSha256}),
            answer.Gaps,acceptsBusinessRule=false};
    }
}
