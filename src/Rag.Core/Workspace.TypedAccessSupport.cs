using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblTypedAccessSupport(string Name,string Role,string Status,string ScopeId,string? TableDeclarationId,string? FieldDeclarationId,
    List<string> CandidateDeclarationIds,List<AblProjectedControlOriginSlice> Origins,List<string> Reasons,List<string> DataContextReasons);
public sealed partial class Workspace
{
    private AblTypedAccessSupport? ReadTypedAccessSupport(AblDataResult unit,AblDataAccess access,AblDataBinding binding,HashSet<string> schemaTableNames,string mapId,AblExpandedNominalReport expected,List<string> blocks,CancellationToken cancellation)
    {
        AblTypedAccessSupport? found=null;
        var statement=unit.Analysis.Statements.Single(s=>s.Id==access.StatementId);
        if(statement.FormUnknown||access.Name is null||access.Role is not ("ReadRecord" or "ReadField" or "WriteField"))return null;
        var report=ReadExpandedNominalScopesCore(unit.StructureResultId,unit.Id,mapId,true,cancellation,(expanded,bytes,profile,mapper)=>
        {
            var control=new AblControlAnalyzer().AnalyzeProjected(bytes,profile.EncodingName,profile,new(MaxFileBytes:1024*1024,MaxTokens:50000),new(MaxNodes:10000,MaxEdges:20000,MaxDepth:128),cancellation);
            if(!control.Complete||control.RemainingTokens!=0){blocks.Add("TYPED_SUPPORT_CONTROL_INCOMPLETE");return;}var nodes=control.Nodes.ToDictionary(n=>n.Id);
            var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
            {
                if(!complete||tokens.Any(t=>t.Kind is "directive" or "{" or "}"))return;
                static bool Word(T t,string w)=>t.Kind=="word"&&t.Value.Equals(w,StringComparison.OrdinalIgnoreCase);
                static bool Simple(T t)=>t.Kind=="word"&&AblDynamicAnalyzer.Simple(t.Value)&&!t.Value.Contains('.');
                static bool Qualified(T t)=>t.Kind=="word"&&t.Value.Split('.') is {Length:2} parts&&parts.All(AblDynamicAnalyzer.Simple);
                foreach(var node in control.Nodes.Where(n=>!n.Synthetic&&n.Header is not null&&n.Extent is not null))
                {
                    cancellation.ThrowIfCancellationRequested();var h=node.Header!;var ts=tokens.Where(t=>ContainsTypedRange(h,locate(t.Start,t.End))).ToArray();int index=-1;
                    if(node.Kind=="Loop"&&node.Symbol=="FOR"&&ts.Length==5&&Word(ts[0],"FOR")&&Word(ts[1],"EACH")&&Simple(ts[2])&&Word(ts[3],"SHARE-LOCK")&&ts[4].Kind==":"&&access.Role=="ReadRecord")index=2;
                    if(node.Kind=="Loop"&&node.Symbol=="FOR"&&ts.Length==9&&Word(ts[0],"FOR")&&Word(ts[1],"FIRST")&&Simple(ts[2])&&Word(ts[3],"NO-LOCK")&&Word(ts[4],"WHERE")&&Qualified(ts[5])&&Word(ts[6],"EQ")&&Qualified(ts[7])&&ts[8].Kind==":"&&access.Role=="ReadField")index=7;
                    if(node.Kind=="Statement"&&node.Symbol=="ASSIGN"&&node.Header==node.Extent&&ts.Length==5&&Word(ts[0],"ASSIGN")&&Qualified(ts[1])&&ts[2].Kind=="="&&Qualified(ts[3])&&ts[4].Kind=="."&&access.Role=="WriteField")index=1;
                    if(index<0)continue;var origins=mapper.MapVirtualRange(h.ByteOffset,h.ByteLength);
                    if(origins.Count!=1||origins[0].SourceUnitPath!=unit.UnitPath||origins[0].SourceSha256!=unit.SourceSha256||origins[0].SourceByteOffset is not {} start||origins[0].VirtualLength!=h.ByteLength)continue;
                    var nameLocation=locate(ts[index].Start,ts[index].End);var physical=new EvidenceLocation(start+nameLocation.ByteOffset-h.ByteOffset,nameLocation.ByteLength,null);
                    if(physical!=access.Location||!ts[index].Value.Equals(access.Name,StringComparison.OrdinalIgnoreCase)||start!=statement.Location.ByteOffset||locate(ts[0].Start,ts[^2].End).ByteLength!=statement.Location.ByteLength)continue;
                    var owners=expanded.Scopes.Where(s=>s.Kind=="Method"&&ContainsTypedRange(s.VirtualExtent,node.Extent!)).ToList();if(owners.Count!=1)continue;var scope=owners[0];var parent=node;var seen=new HashSet<string>();var owned=false;
                    while(parent.ParentId is {} id&&nodes.TryGetValue(id,out parent!)){if(!seen.Add(id)||seen.Count>128||parent.Kind is "Catch" or "Finally")break;if(parent.Kind=="Method"){owned=parent.Header==scope.VirtualHeader&&node.ScopeId==parent.Id;break;}}
                    if(!owned)continue;
                    var parts=access.Name.Split('.');var name=parts[0];var typed=expanded.TypedDeclarations!;
                    var tables=typed.Where(d=>d.ScopeId==scope.ParentId&&d.Declaration.Kind==AblDataDeclarationKind.TempTable&&d.Declaration.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToList();
                    var reasons=new List<string>{"EXPLICIT_TEMP_TABLE_DECLARATION_CANDIDATES_ONLY","NO_DB_BINDING_RUNTIME_OR_INHERITED_LOOKUP","PERSISTED_CONTEXT_VETOES_RETAINED"};
                    var collision=expanded.Declarations.Any(d=>(d.ScopeId==scope.Id||d.ScopeId==scope.ParentId)&&d.Declaration.Name.Equals(name,StringComparison.OrdinalIgnoreCase))
                        ||typed.Any(d=>(d.ScopeId==scope.Id||d.ScopeId==scope.ParentId)&&d.Declaration.ParentId is null&&d.Declaration.Kind!=AblDataDeclarationKind.TempTable&&d.Declaration.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
                    var status=collision?"NameInteractionUnknown":schemaTableNames.Contains(name)||binding.CandidateIds.Count>0?"SchemaNameInteractionUnknown":tables.Count==0?"NoOwnTempTableCandidate":tables.Count>1?"AmbiguousTempTableDeclarations":"OwnTempTableCandidate";
                    string? tableId=null,fieldId=null;var ids=tables.Select(t=>t.Declaration.Id).ToList();
                    if(status=="OwnTempTableCandidate")
                    {
                        var table=tables[0];if(table.Declaration.Location.ByteOffset+table.Declaration.Location.ByteLength>nameLocation.ByteOffset)status="NonPriorTempTable";
                        else
                        {
                            tableId=table.Declaration.Id;
                            if(parts.Length==2){var fields=typed.Where(d=>d.Declaration.ParentId==tableId&&d.ScopeId==scope.ParentId&&d.Declaration.Kind==AblDataDeclarationKind.Field&&d.Declaration.Name.Equals(parts[1],StringComparison.OrdinalIgnoreCase)).ToList();ids.AddRange(fields.Select(f=>f.Declaration.Id));status=fields.Count==1?"OwnTempTableFieldCandidate":fields.Count==0?"FieldNotDeclared":"AmbiguousFieldDeclarations";if(fields.Count==1)fieldId=fields[0].Declaration.Id;}
                        }
                    }
                    if(ids.Count>100){blocks.Add("TYPED_SUPPORT_CANDIDATE_BUDGET");found=null;return;}
                    found=new(access.Name,access.Role,status,scope.Id,tableId,fieldId,ids,mapper.MapVirtualRange(nameLocation.ByteOffset,nameLocation.ByteLength),reasons,binding.ContextReasons?.ToList()??[]);
                }
            });
            if(!lexical.Complete){blocks.Add("TYPED_SUPPORT_LEXICAL_INCOMPLETE");found=null;}
        },extended:true,terminalFinally:true,labeledWhile:true,availableElse:true);
        Wire.Require(report.Id==expected.Id,"Typed support expansion changed.");return found;
    }
}
