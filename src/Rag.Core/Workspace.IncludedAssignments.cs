using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblIncludedAssignment(string Id,string OccurrenceId,string SourceUnitPath,EvidenceLocation PhysicalStatement,EvidenceLocation PhysicalExpression,string WriteUseId,List<string> ReadUseIds,string Relation,bool ValuesOrExecutionOrderVerified);
public sealed record AblIncludedAssignmentsReport(string Id,string Version,AblIncludedSimpleUsesReport Usage,List<AblIncludedAssignment> Assignments,string ScopeStatement);
public sealed partial class Workspace
{
 public AblIncludedAssignmentsReport ReadIncludedAssignments(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
 {
  var assignments=new List<AblIncludedAssignment>();var usage=ReadIncludedUsesCore(structureResultId,dataResultId,includeMapId,true,assignments,cancellation);
  return new(Wire.Id("abl-included-assignments/1",usage.Id,Wire.Encode(assignments)),"abl-included-assignments/1",usage,assignments,"Closed token subset only. Each bare target links to names textually present in its own RHS expression and invocation. Plus is opaque: no arithmetic, concatenation, type, order, value or reaching-definition inference. Constants are not read uses; unresolved names remain unknown. No runtime, inherited lookup or effective binding. Historical simple-use report unchanged.");
 }
 private sealed record IncludedAssignmentSyntax(T Target,int ExpressionStart,int ExpressionEnd,List<T> Reads);
 private static bool TryIncludedAssignments(IReadOnlyList<T> tokens,int start,int end,out List<IncludedAssignmentSyntax> assignments,bool arithmetic=false)
 {
  assignments=[];var position=start;var parsed=new List<IncludedAssignmentSyntax>();
  static bool Name(T t)=>t.Kind=="word"&&AblDynamicAnalyzer.Simple(t.Value)&&!t.Value.Contains('.');
  static bool Constant(T t)=>t.Kind=="string"&&t.Literal||t.Kind=="word"&&(t.Value.Length>0&&t.Value.All(char.IsAsciiDigit)||new[]{"TRUE","FALSE","YES","NO"}.Contains(t.Value,StringComparer.OrdinalIgnoreCase));
  bool Atom(List<T> reads,int depth)
  {
   if(position>=end||depth>16)return false;var t=tokens[position++];
   if(t.Kind=="("){if(!Expression(reads,depth+1)||position>=end||tokens[position++].Kind!=")")return false;return true;}
   if(Constant(t))return true;if(!Name(t))return false;reads.Add(t);return true;
  }
  bool Expression(List<T> reads,int depth)
  {
   if(!Atom(reads,depth))return false;while(position<end&&(tokens[position].Kind=="+"||arithmetic&&tokens[position].Kind=="word"&&tokens[position].Value is "-" or "*" or "/")){position++;if(!Atom(reads,depth))return false;}return true;
  }
  while(position<end)
  {
   if(parsed.Count>=64||!Name(tokens[position])||Constant(tokens[position]))return false;
   var target=tokens[position++];if(position>=end||tokens[position++].Kind!="=")return false;
   var expressionStart=position;var reads=new List<T>();if(!Expression(reads,0))return false;
   parsed.Add(new(target,tokens[expressionStart].Start,tokens[position-1].End,reads));
   if(position<end&&(position+1>=end||!Name(tokens[position])||tokens[position+1].Kind!="="))return false;
  }
  if(parsed.Count==0)return false;assignments=parsed;return true;
 }
}
