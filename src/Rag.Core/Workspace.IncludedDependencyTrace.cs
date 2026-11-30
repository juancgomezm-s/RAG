namespace Rag.Core;
public sealed record AblIncludedDependencyNode(string DeclarationId,int MinimumDepth);
public sealed record AblIncludedDependencyEdge(string Id,string FromDeclarationId,string? ToDeclarationId,string AssignmentId,string WriteUseId,string ReadUseId,string Status);
public sealed record AblIncludedDependencyFrontier(string DeclarationId,string Reason,string? RelatedId);
public sealed record AblIncludedDependencyTrace(string Id,string Version,AblIncludedAssignmentsReport Input,string RootDeclarationId,int MaxDepth,int MaxNodes,int MaxEdges,bool TraversalComplete,List<AblIncludedDependencyNode> Nodes,List<AblIncludedDependencyEdge> Edges,List<AblIncludedDependencyFrontier> Frontiers,List<string> StopReasons,List<List<string>> CycleWitnesses,bool CycleWitnessesTruncated,bool ExecutionReachabilityVerified,string ScopeStatement)
{
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public List<string>? GlobalInputLimitations {get;init;}
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public List<string>? TraversalStopReasons {get;init;}
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? ObservedGraphTraversalComplete {get;init;}
}
public sealed partial class Workspace
{
 public AblIncludedDependencyTrace TraceIncludedAssignmentInputs(string structureResultId,string dataResultId,string includeMapId,string declarationId,int maxDepth=8,int maxNodes=250,int maxEdges=1000,CancellationToken cancellation=default)
 {
  return TraceIncludedAssignmentInputsVersion(structureResultId,dataResultId,includeMapId,declarationId,maxDepth,maxNodes,maxEdges,false,cancellation);
 }
 public AblIncludedDependencyTrace TraceIncludedAssignmentInputsV2(string structureResultId,string dataResultId,string includeMapId,string declarationId,int maxDepth=8,int maxNodes=250,int maxEdges=1000,CancellationToken cancellation=default)
 =>TraceIncludedAssignmentInputsVersion(structureResultId,dataResultId,includeMapId,declarationId,maxDepth,maxNodes,maxEdges,true,cancellation);
 private AblIncludedDependencyTrace TraceIncludedAssignmentInputsVersion(string structureResultId,string dataResultId,string includeMapId,string declarationId,int maxDepth,int maxNodes,int maxEdges,bool v2,CancellationToken cancellation)
 {
  Wire.Require(maxDepth is >=0 and <=16&&maxNodes is >=1 and <=500&&maxEdges is >=1 and <=2000,"Dependency trace budget invalid.");
  var input=ReadIncludedAssignments(structureResultId,dataResultId,includeMapId,cancellation);
  Wire.Require(input.Usage.ScanComplete,"Included assignment scan incomplete; no trace.");
  Wire.Require(input.Usage.Expanded.Declarations.Any(d=>d.Declaration.Id==declarationId),"Select a declaration from this exact expanded report.");
  var result=BuildIncludedDependencyTrace(input,declarationId,maxDepth,maxNodes,maxEdges,v2,cancellation,null);
  Wire.Require(ReadIncludedAssignments(structureResultId,dataResultId,includeMapId,cancellation).Id==input.Id,"Included dependency input changed.");return result;
 }
 private static AblIncludedDependencyTrace BuildIncludedDependencyTrace(AblIncludedAssignmentsReport input,string declarationId,int maxDepth,int maxNodes,int maxEdges,bool v2,CancellationToken cancellation,Action<string>? progress)
 {
  var uses=input.Usage.Uses.ToDictionary(u=>u.Id);var stops=new SortedSet<string>(StringComparer.Ordinal);var nodes=new List<AblIncludedDependencyNode>{new(declarationId,0)};var edges=new List<AblIncludedDependencyEdge>();var frontiers=new List<AblIncludedDependencyFrontier>();
  static string? Target(AblIncludedSimpleUse u)=>u.Status is "ExpandedLocalCandidate" or "ExpandedOwnCandidate"&&u.CandidateDeclarationIds.Count==1?u.CandidateDeclarationIds[0]:null;
  var writes=new Dictionary<string,List<AblIncludedAssignment>>(StringComparer.Ordinal);var uncertain=new Dictionary<string,List<string>>(StringComparer.Ordinal);
  foreach(var a in input.Assignments)
  {
   cancellation.ThrowIfCancellationRequested();var w=uses[a.WriteUseId];var target=Target(w);
   if(target is not null){if(!writes.TryGetValue(target,out var list))writes[target]=list=[];list.Add(a);}
   else foreach(var candidate in w.CandidateDeclarationIds){if(!uncertain.TryGetValue(candidate,out var list))uncertain[candidate]=list=[];list.Add(w.Id);}
  }
  if(input.Usage.SkippedStatements.Count>0)stops.Add("EXCLUDED_ASSIGN_STATEMENTS_PRESENT");
  if(input.Assignments.Any(a=>Target(uses[a.WriteUseId]) is null))stops.Add("UNRESOLVED_WRITE_TARGETS_PRESENT");
  var seen=new HashSet<string>(StringComparer.Ordinal){declarationId};var queue=new Queue<AblIncludedDependencyNode>();queue.Enqueue(nodes[0]);var exhausted=false;
  while(queue.TryDequeue(out var node))
  {
   progress?.Invoke("BFS");cancellation.ThrowIfCancellationRequested();
   if(uncertain.TryGetValue(node.DeclarationId,out var unknown)){if(v2)stops.Add("UNCERTAIN_WRITE_NOT_FOLLOWED");foreach(var id in unknown)frontiers.Add(new(node.DeclarationId,"UNCERTAIN_WRITE_NOT_FOLLOWED",id));}
   if(!writes.TryGetValue(node.DeclarationId,out var assignments)){frontiers.Add(new(node.DeclarationId,"NO_INCLUDED_ASSIGNMENT_OBSERVED",null));continue;}
   if(node.MinimumDepth>=maxDepth){stops.Add("DEPTH_BUDGET");frontiers.Add(new(node.DeclarationId,"DEPTH_BUDGET",null));continue;}
   foreach(var a in assignments)
   {
    cancellation.ThrowIfCancellationRequested();if(a.ReadUseIds.Count==0)frontiers.Add(new(node.DeclarationId,"NO_NAMED_READ_IN_SUBSET",a.Id));
    foreach(var readId in a.ReadUseIds)
    {
     cancellation.ThrowIfCancellationRequested();if(edges.Count>=maxEdges){stops.Add("EDGE_BUDGET");frontiers.Add(new(node.DeclarationId,"EDGE_BUDGET",a.Id));exhausted=true;break;}
     var read=uses[readId];var target=Target(read);
     if(target is not null&&!seen.Contains(target)&&nodes.Count>=maxNodes){stops.Add("NODE_BUDGET");frontiers.Add(new(node.DeclarationId,"NODE_BUDGET",readId));exhausted=true;break;}
     edges.Add(new(Wire.Id("included-dependency-edge",a.Id,readId),node.DeclarationId,target,a.Id,a.WriteUseId,readId,target is null?"UnresolvedRead":"NominalCandidateLink"));
     if(target is null){stops.Add("UNRESOLVED_READ");frontiers.Add(new(node.DeclarationId,"UNRESOLVED_READ",readId));}
     else if(seen.Add(target)){var next=new AblIncludedDependencyNode(target,node.MinimumDepth+1);nodes.Add(next);queue.Enqueue(next);}
    }
    if(exhausted)break;
   }
   if(exhausted)break;
  }
  foreach(var pending in queue)frontiers.Add(new(pending.DeclarationId,"TRAVERSAL_NOT_EXPANDED",null));
  var globalLimitations=stops.Where(x=>x is "EXCLUDED_ASSIGN_STATEMENTS_PRESENT" or "UNRESOLVED_WRITE_TARGETS_PRESENT").ToList();
  var traversalStops=stops.Except(globalLimitations).ToList();
  // DFS witnesses describe cycles in the returned candidate graph only, not executable paths.
  var adjacent=edges.Where(e=>e.ToDeclarationId is not null).GroupBy(e=>e.FromDeclarationId).ToDictionary(g=>g.Key,g=>v2?g.DistinctBy(e=>e.ToDeclarationId).ToList():g.ToList());var colors=new Dictionary<string,int>();var path=new List<string>();var witnesses=new List<List<string>>();var witnessesTruncated=false;
  void Visit(string id)
  {
   progress?.Invoke("DFS");cancellation.ThrowIfCancellationRequested();colors[id]=1;path.Add(id);
   if(adjacent.TryGetValue(id,out var links))foreach(var edge in links)
   {
    cancellation.ThrowIfCancellationRequested();var to=edge.ToDeclarationId!;colors.TryGetValue(to,out var color);
    if(color==0)Visit(to);else if(color==1){if(witnesses.Count<100){var start=path.IndexOf(to);witnesses.Add(path.Skip(start).Append(to).ToList());}else witnessesTruncated=true;}
   }
   path.RemoveAt(path.Count-1);colors[id]=2;
  }
  foreach(var n in nodes)if(!colors.ContainsKey(n.DeclarationId))Visit(n.DeclarationId);
  var result=new AblIncludedDependencyTrace("",v2?"abl-included-dependency-trace/2":"abl-included-dependency-trace/1",input,declarationId,maxDepth,maxNodes,maxEdges,stops.Count==0,nodes,edges,frontiers,stops.ToList(),witnesses,witnessesTruncated,false,"Transitive syntactic potential inputs through exact nominal candidate declaration IDs. No execution reachability, ordering, values, types, effective binding or reaching definitions. Assignments from different routines may meet at the same own-member candidate, not prove a call path. No observed included assignment is an inventory boundary, not a proven external input. Only this closed include subset; no exhaustive access/flow claim. Cycle witnesses (at most100) are candidate graph witnesses, not runtime loops.");
  if(v2)result=result with{GlobalInputLimitations=globalLimitations,TraversalStopReasons=traversalStops,ObservedGraphTraversalComplete=traversalStops.Count==0,ScopeStatement=result.ScopeStatement+" Version2 deduplicates parallel edges for cycle witnesses only; evidence edges retained. ObservedGraphTraversalComplete excludes global input limitations and never asserts semantic completeness."};
  return result with{Id=Wire.Hash(Wire.Encode(result))};
 }
}
