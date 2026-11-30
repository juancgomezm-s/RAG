using System.Globalization;
using Rag.Core;
namespace Rag.Web;
internal sealed record CodeCandidateCursor(int ResultIndex,int CandidateIndex,string QueryId,string? ReportId);
internal sealed partial class CodeWorkbench
{
 public object SearchCandidates(string snapshotId,long generation,string query,int resultIndex,int candidateIndex,string? queryId,string? reportId,int take,CodeSourceRevision? configuration,CancellationToken cancellation)
 {
  var scope=IncludesScope(snapshotId,generation,configuration);
  Wire.Require(!string.IsNullOrWhiteSpace(query)&&query.Length<=160&&!query.Any(char.IsControl)&&resultIndex>=0&&candidateIndex>=0&&take is >=1 and <=25,"Consulta o presupuesto inválidos.");
  var plans=_workspace!.ExplorePlans().Where(p=>p.SnapshotId==snapshotId&&p.Generation==generation&&p.ProfileId==scope.Snapshot.Profile.Fingerprint).Select(p=>p.Id).ToHashSet(StringComparer.Ordinal);
  var results=_workspace.ExploreResults().Where(v=>plans.Contains(v.Result.PlanId)).Select(v=>v.Result).OrderBy(r=>r.Id,StringComparer.Ordinal).ToList();
  var identity=Wire.Id("candidate-search/1",snapshotId,generation.ToString(CultureInfo.InvariantCulture),query,Wire.Encode(results.Select(r=>r.Id).ToList()));
  Wire.Require((resultIndex==0&&candidateIndex==0&&queryId is null)||queryId==identity,"La consulta o conjunto de expedientes cambió.");
  Wire.Require(resultIndex<=results.Count&&(candidateIndex==0||!string.IsNullOrWhiteSpace(reportId)),"Cursor de candidato inválido.");
  var hits=new List<object>();var reports=new List<object>();var examined=0;var loaded=0;CodeCandidateCursor? next=null;var limits=new RuleCandidateLimits();
  for(var ri=resultIndex;ri<results.Count;ri++)
  {
   cancellation.ThrowIfCancellationRequested();if(loaded==2){next=new(ri,0,identity,null);break;}loaded++;
   var result=results[ri];RuleCandidateReport report;
   try{report=ExplorationRuleCandidates(snapshotId,result.Id,limits,cancellation,configuration).Report;}
   catch(OperationCanceledException){throw;}
   catch(InvalidOperationException){IncludesScope(snapshotId,generation,configuration);reports.Add(new{resultId=result.Id,available=false,reason="ReportUnavailable"});continue;}
   var start=ri==resultIndex?candidateIndex:0;
   Wire.Require(start<=report.Candidates.Count&&(start==0||report.Id==reportId),"El reporte cambió durante la continuación.");
   reports.Add(new{resultId=result.Id,reportId=report.Id,available=true,complete=report.Complete,candidates=report.Candidates.Count,report.RemainingBindings,skipped=report.Skipped.Count,report.StopReasons});
   for(var ci=start;ci<report.Candidates.Count;ci++)
   {
    cancellation.ThrowIfCancellationRequested();examined++;var c=report.Candidates[ci];
    var facts=new[]{c.Condition,c.Action,c.Scope,c.Validity}.Concat(c.Alternatives).Concat(c.Exceptions).Concat(c.Finalizations??[]).ToList();
    var matched=new List<string>();if(c.UnitPath.Contains(query,StringComparison.OrdinalIgnoreCase))matched.Add("path");
    if(facts.Any(f=>(f.Summary?.Contains(query,StringComparison.OrdinalIgnoreCase)??false)))matched.Add("summary");
    if(facts.Any(f=>f.Citations.Any(e=>e.Text?.Contains(query,StringComparison.OrdinalIgnoreCase)??false)))matched.Add("citation");
    if(c.NominalSchemaCandidates?.Any(n=>n.Name.Contains(query,StringComparison.OrdinalIgnoreCase))==true)matched.Add("nominal-schema");
    if(matched.Count==0)continue;
    string? Short(string? text)=>text is null?null:text.Length<=240?text:text[..240]+"…";
    hits.Add(new{resultId=result.Id,reportId=report.Id,candidateKey=c.Key,c.UnitPath,c.State,matchedFields=matched,
     condition=new{c.Condition.State,summary=Short(c.Condition.Summary)},action=new{c.Action.State,summary=Short(c.Action.Summary)},
     citations=facts.SelectMany(f=>f.Citations).DistinctBy(e=>e.EvidenceId).Take(8).Select(e=>new{e.EvidenceId,e.UnitPath,e.ByteOffset,e.ByteLength,e.SourceSha256,e.RangeSha256}),
     citationCount=facts.SelectMany(f=>f.Citations).DistinctBy(e=>e.EvidenceId).Count(),c.Warnings,reportComplete=report.Complete});
    if(hits.Count==take){next=ci+1<report.Candidates.Count?new(ri,ci+1,identity,report.Id):ri+1<results.Count?new(ri+1,0,identity,null):null;break;}
   }
   if(hits.Count==take)break;
  }
  IncludesScope(snapshotId,generation,configuration);
  return new{snapshotId,generation,query,queryId=identity,totalResults=results.Count,reportsRead=loaded,examinedCandidates=examined,hits,reports,next,limits,
   semanticValidation=false,generatedByModel=false,scopeStatement="Coincidencias literales entre candidatos estructurales, no reglas aceptadas ni ranking semántico. Hasta dos reportes por página, con límites/omisiones propios conservados. Un candidato puede aparecer en varios expedientes; son ocurrencias, no resultados únicos. Observaciones secuenciales, no snapshot físico atómico."};
 }
}
