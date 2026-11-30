using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
 public object SymbolDependencies(string snapshotId,long generation,string symbolId,string direction,int maxDepth,int maxNodes,
  CodeSourceRevision? configuration,CancellationToken cancellation)
 {
  LineageScope(snapshotId,generation,configuration);Wire.Require(direction is "incoming" or "outgoing"&&maxDepth is >=1 and <=32&&maxNodes is >=1 and <=100,"Presupuesto o dirección inválidos.");
  var selected=InspectSymbols(snapshotId);Wire.Require(selected.CanFollowMap&&selected.Map is not null,"Mapa estructural vigente requerido.");
  var scope=new SymbolScope(this,selected);var root=scope.Node(symbolId);Wire.Require(root is not null&&scope.CanRead(root.UnitResultId),"Símbolo ajeno o no legible.");
  var calls=selected.Map.Result.Edges.Where(e=>e.Kind.StartsWith("Call:",StringComparison.Ordinal)||e.Kind=="ExternalCandidate").ToList();
  var adjacency=calls.Where(e=>(direction=="outgoing"?e.From:e.To) is not null).GroupBy(e=>direction=="outgoing"?e.From!:e.To!).ToDictionary(g=>g.Key,g=>g.OrderBy(e=>e.EvidenceId,StringComparer.Ordinal).ToList(),StringComparer.Ordinal);
  var visited=new Dictionary<string,(int Depth,string? Parent,string? Via)>(StringComparer.Ordinal){{symbolId,(0,null,null)}};
  var queue=new Queue<string>();queue.Enqueue(symbolId);var frontier=new HashSet<string>(StringComparer.Ordinal);var relations=new List<object>();var reasons=new HashSet<string>();int unresolved=0,hidden=0;var edgeBudget=false;
  while(queue.Count>0){cancellation.ThrowIfCancellationRequested();var id=queue.Dequeue();var depth=visited[id].Depth;
   foreach(var edge in adjacency.GetValueOrDefault(id)??[]){
    if(relations.Count>=200){edgeBudget=true;frontier.Add(id);reasons.Add("Edges");break;}
    if(!scope.CanRead(edge.UnitResultId)){hidden++;continue;}
    var target=direction=="outgoing"?edge.To:edge.From;var next=target is null?null:scope.Node(target);
    if(next is not null&&!scope.CanRead(next.UnitResultId)){hidden++;continue;}
    relations.Add(new{from=edge.From,to=edge.To,edge.Kind,edge.TargetName,edge.EvidenceId});
    if(next is null){unresolved++;continue;}
    if(visited.ContainsKey(next.Id))continue;
    if(depth>=maxDepth){frontier.Add(id);reasons.Add("Depth");continue;}
    if(visited.Count>=maxNodes){frontier.Add(id);reasons.Add("Nodes");continue;}
    visited.Add(next.Id,(depth+1,id,edge.EvidenceId));queue.Enqueue(next.Id);
   }
   if(edgeBudget){foreach(var remaining in queue)frontier.Add(remaining);break;}
  }
  LineageScope(snapshotId,generation,configuration);
  return new{snapshotId,generation,symbolId,direction,mapId=selected.Map.Result.Id,maxDepth,maxNodes,
   nodes=visited.Select(v=>new{symbol=scope.Link(scope.Node(v.Key)!),depth=v.Value.Depth,parentId=v.Value.Parent,viaEvidenceId=v.Value.Via}),relations,
   traversalComplete=frontier.Count==0&&hidden==0,frontier=frontier.Order(StringComparer.Ordinal),stopReasons=reasons.Order(StringComparer.Ordinal),unresolved,hidden,
   scopeStatement="Recorrido de llamadas candidatas registradas, no ejecución ni impacto efectivo. El padre y la cita describen un testigo BFS, no todos los caminos. Un recorrido completo no resuelve llamadas dinámicas ni acredita cobertura del código no analizado."};
 }
}
