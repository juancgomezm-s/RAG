using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblProjectedActionName(string Name,EvidenceLocation PhysicalLocation,EvidenceLocation VirtualLocation);
public sealed record AblProjectedSimpleAction(string Id,string ControlNodeId,int AssignmentOrdinal,string SourceUnitPath,string SourceSha256,EvidenceLocation PhysicalStatement,EvidenceLocation PhysicalExpression,List<AblProjectedControlOriginSlice> StatementOrigins,AblProjectedActionName Target,List<AblProjectedActionName> Inputs,List<ProjectedCandidateGuard> Guards);
public sealed record AblProjectedActionSkip(string ControlNodeId,string Reason,EvidenceLocation? VirtualStatement);
public sealed record AblProjectedSimpleActionsReport(string Id,string Version,string IncludeMapId,string RootId,string RootPath,string SnapshotId,string ProfileId,long Generation,bool ScanComplete,List<string> BlockReasons,List<AblProjectedSimpleAction> Actions,List<AblProjectedActionSkip> Skipped,bool EffectiveContextVerified,bool RuntimeVerified,string ScopeStatement)
{
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? GuardCoverage {get;init;}
}
public sealed partial class Workspace
{
 private sealed record ProjectedActionTokens(List<T> Tokens,List<EvidenceLocation> Locations,Func<int,int,EvidenceLocation> Locate);
 public AblProjectedSimpleActionsReport ReadProjectedSimpleActions(string includeMapId,string rootPath,CancellationToken cancellation=default)
  => ReadProjectedSimpleActionsCore(includeMapId,rootPath,false,cancellation);
 public AblProjectedSimpleActionsReport ReadProjectedSimpleActionsV4(string includeMapId,string rootPath,CancellationToken cancellation=default)
  => ReadProjectedSimpleActionsCore(includeMapId,rootPath,true,cancellation);
 private AblProjectedSimpleActionsReport ReadProjectedSimpleActionsCore(string includeMapId,string rootPath,bool arithmetic,CancellationToken cancellation)
 {
  cancellation.ThrowIfCancellationRequested();
  var context=_store.Read(state=>{var map=RequireProfileIncludeMap(state,includeMapId);return(Map:map,Snapshot:state.Snapshots[map.SnapshotId]);});
  var control=AnalyzeProfileIncludeControl(includeMapId,rootPath,new(MaxFileBytes:1024*1024,MaxTokens:50000),new(MaxNodes:5000,MaxEdges:10000),cancellation);
  cancellation.ThrowIfCancellationRequested();
  var actions=new List<AblProjectedSimpleAction>();var skips=new List<AblProjectedActionSkip>();var blocks=new List<string>();
  AblProjectedSimpleActionsReport Result(){var scope="Simple ASSIGN actions discovered from candidate projected control, independently of physical control maps or rule-candidate reports. Exact physical statement and closed names/literals/parentheses/plus subset only. Input names and guards are syntax, not symbols, values, order, effective binding, execution or business policy. ScanComplete covers this scan, never language completeness; exclusions remain explicit. Generated guard segments are not physical citations. Historical reports/maps unchanged. IF ancestry only; actions within loops, CATCH/FINALLY, declared policies, transactions, labelled blocks or unrecognized ancestor kinds are excluded explicitly; no complete control-context claim. Opaque module declarations (including possible BLOCK-LEVEL policies, USING or annotations) exclude module actions without classifying their semantics.";if(arithmetic)scope=scope.Replace("parentheses/plus subset only", "parentheses and isolated binary +, -, *, / tokens only; operators are opaque and precedence, types and values are not evaluated");var r=new AblProjectedSimpleActionsReport("",arithmetic?"abl-projected-simple-actions/4":"abl-projected-simple-actions/3",includeMapId,control.RootId,rootPath,context.Map.SnapshotId,context.Map.ProfileId,context.Map.Generation,blocks.Count==0,blocks,actions,skips,false,false,scope){GuardCoverage="IfAncestorsOnlyOtherContextsExcluded"};return r with{Id=Wire.Hash(Wire.Encode(r))};}
  if(!control.Complete){blocks.Add("PROJECTED_CONTROL_INCOMPLETE");return Result();}
  var cache=new Dictionary<string,ProjectedActionTokens>(StringComparer.Ordinal);var nodes=control.VirtualControl.Nodes.ToDictionary(n=>n.Id);long bytes=0;int tokensTotal=0,totalGuardSlices=0,totalInputs=0;var guardOrigins=new Dictionary<string,List<AblProjectedControlOriginSlice>>();
  var opaqueModuleParents=nodes.Values.Where(n=>n.Kind=="OpaqueDeclaration"&&n.ParentId is not null&&nodes.TryGetValue(n.ParentId,out var p)&&p.Kind=="Module").Select(n=>n.ParentId!).ToHashSet();
  var policyParents=nodes.Values.Where(n=>n.Kind=="Policy"&&n.ParentId is not null).Select(n=>n.ParentId!).ToHashSet();
  var handlerParents=nodes.Values.Where(n=>n.Kind is "Catch" or "Finally"&&n.ParentId is not null).Select(n=>n.ParentId!).ToHashSet();
  foreach(var node in control.VirtualControl.Nodes.Where(n=>n.Kind=="Statement"&&n.Symbol=="ASSIGN"))
  {
   cancellation.ThrowIfCancellationRequested();if(actions.Count>=5000){blocks.Add("ACTION_BUDGET");break;}
   if(node.Header is not {ByteLength:>0} header){skips.Add(new(node.Id,"ACTION_HEADER_MISSING",node.Header));continue;}
   var origins=control.MapVirtualRange(header.ByteOffset,header.ByteLength);var first=origins.FirstOrDefault();var physicalOffset=first?.SourceByteOffset;var expected=physicalOffset;
   bool physical=first?.SourceUnitPath is not null&&first.SourceSha256 is not null&&physicalOffset is not null;
   foreach(var origin in origins){if(origin.SourceUnitPath!=first?.SourceUnitPath||origin.SourceSha256!=first?.SourceSha256||origin.OccurrenceId!=first?.OccurrenceId||origin.SourceByteOffset!=expected||origin.SourceEvidenceId is null)physical=false;expected+=origin.VirtualLength;}
   if(!physical){skips.Add(new(node.Id,"ACTION_NOT_CONTIGUOUS_PHYSICAL_SOURCE",header));continue;}
   var path=first!.SourceUnitPath!;
   if(!cache.TryGetValue(path,out var lex))
   {
    var entry=context.Snapshot.Entries.Single(e=>e.Path==path);
    if(!TryReserveProjectedSourceBytes(ref bytes,entry.Bytes??long.MaxValue,ProjectedSourceBytesBudget)){blocks.Add("SOURCE_BYTE_BUDGET");break;}
    ProjectedActionTokens? observed=null;var lexical=new AblAnalyzer().AnalyzeWithTokens(context.Snapshot,entry,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>{tokensTotal+=tokens.Count;if(complete&&tokensTotal<=50000)observed=new(tokens.ToList(),tokens.Select(t=>locate(t.Start,t.End)).ToList(),locate);});
    if(!lexical.Complete||observed is null){blocks.Add("SOURCE_LEXICAL_INCOMPLETE_OR_BUDGET");break;}cache[path]=lex=observed;
   }
   var begin=lex.Locations.BinarySearch(new(physicalOffset!.Value,0,null),Comparer<EvidenceLocation>.Create((a,b)=>a.ByteOffset.CompareTo(b.ByteOffset)));
   if(begin<0){skips.Add(new(node.Id,"ACTION_TOKEN_START_UNVERIFIED",header));continue;}
   var end=FindIncludedStatementEnd(begin,lex.Tokens.Count,index=>lex.Tokens[index].Kind==".",cancellation);
   if(end==lex.Tokens.Count||end-begin>128){skips.Add(new(node.Id,end==lex.Tokens.Count?"ACTION_UNTERMINATED":"ACTION_TOKEN_BUDGET",header));continue;}
   if(lex.Locations[end].ByteOffset+lex.Locations[end].ByteLength!=physicalOffset+header.ByteLength||!lex.Tokens[begin].Value.Equals("ASSIGN",StringComparison.OrdinalIgnoreCase)) {skips.Add(new(node.Id,"ACTION_TOKEN_RANGE_UNVERIFIED",header));continue;}
   if(!TryIncludedAssignments(lex.Tokens,begin+1,end,out var assignments,arithmetic)){skips.Add(new(node.Id,"ACTION_FORM_OUTSIDE_CLOSED_SUBSET",header));continue;}
   var guards=new List<ProjectedCandidateGuard>();var seen=new HashSet<string>();var child=node;bool ancestry=true;string? excludedContext=null;
   while(child.ParentId is {} parentId)
   {
    cancellation.ThrowIfCancellationRequested();if(!seen.Add(parentId)||!nodes.TryGetValue(parentId,out var parent)){ancestry=false;break;}
    excludedContext=parent.Kind switch{"Loop"=>"ACTION_CONTEXT_LOOP_EXCLUDED","Catch"=>"ACTION_CONTEXT_CATCH_EXCLUDED","Finally"=>"ACTION_CONTEXT_FINALLY_EXCLUDED",_=>null};
    if(excludedContext is null&&opaqueModuleParents.Contains(parent.Id))excludedContext="ACTION_CONTEXT_OPAQUE_MODULE_POLICY_OR_METADATA_EXCLUDED";
    if(excludedContext is null&&parent.TransactionDeclared)excludedContext="ACTION_CONTEXT_TRANSACTION_EXCLUDED";
    if(excludedContext is null&&policyParents.Contains(parent.Id))excludedContext="ACTION_CONTEXT_POLICY_EXCLUDED";
    if(excludedContext is null&&handlerParents.Contains(parent.Id))excludedContext="ACTION_CONTEXT_HANDLER_BLOCK_EXCLUDED";
    if(excludedContext is null&&parent.BlockLabel is not null)excludedContext="ACTION_CONTEXT_LABEL_EXCLUDED";
    if(excludedContext is null&&parent.Kind is not("If" or "Block" or "Module" or "Class" or "Method" or "Constructor" or "Procedure" or "Function"))excludedContext="ACTION_CONTEXT_KIND_EXCLUDED";
    if(excludedContext is not null){ancestry=false;break;}
    if(parent.Kind=="If")
    {
     if(parent.Predicate is not {ByteLength:>0} predicate||child.Role is not("Then" or "Else")){ancestry=false;break;}
     if(!guardOrigins.TryGetValue(parent.Id,out var slices))guardOrigins[parent.Id]=slices=control.MapVirtualRange(predicate.ByteOffset,predicate.ByteLength);guards.Add(new(parent.Id,child.Role,predicate,slices,slices.All(s=>s.SourceUnitPath is not null&&s.SourceByteOffset is not null)));
    }
    child=parent;
   }
   if(blocks.Count>0)break;
   if(!ancestry){skips.Add(new(node.Id,excludedContext??"ACTION_GUARD_ANCESTRY_UNVERIFIED",header));continue;}
   totalGuardSlices+=(guards.Sum(g=>g.Origins.Count)+origins.Count)*assignments.Count;if(totalGuardSlices>20000){blocks.Add("ACTION_OR_GUARD_ORIGIN_BUDGET");break;}
   AblProjectedActionName Name(T token){var location=lex.Locate(token.Start,token.End);return new(token.Value,location,new(header.ByteOffset+location.ByteOffset-physicalOffset!.Value,location.ByteLength,token.Value));}
   var ordinal=0;foreach(var a in assignments){totalInputs+=a.Reads.Count;if(actions.Count>=5000||totalInputs>10000){blocks.Add("ACTION_OR_INPUT_BUDGET");break;}actions.Add(new(Wire.Id("projected-simple-action",includeMapId,control.RootId,node.Id,(ordinal++).ToString(System.Globalization.CultureInfo.InvariantCulture)),node.Id,ordinal-1,path,first.SourceSha256!,new(physicalOffset!.Value,header.ByteLength,null),lex.Locate(a.ExpressionStart,a.ExpressionEnd),origins,Name(a.Target),a.Reads.Select(Name).ToList(),guards));}
   if(blocks.Count>0)break;
  }
  cancellation.ThrowIfCancellationRequested();var refreshed=AnalyzeProfileIncludeControl(includeMapId,rootPath,new(MaxFileBytes:1024*1024,MaxTokens:50000),new(MaxNodes:5000,MaxEdges:10000),cancellation);cancellation.ThrowIfCancellationRequested();Wire.Require(Wire.Encode(refreshed)==Wire.Encode(control),"Projected sources/control changed during action discovery.");
  if(blocks.Count>0)actions.Clear();return Result();
 }
}
