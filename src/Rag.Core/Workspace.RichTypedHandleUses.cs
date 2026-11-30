using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed partial class Workspace
{
    public const string RichTypedHandleUsesVersion="abl-own-typed-handle-uses/1";
    public AblTypedObjectUsesReport ReadRichTypedHandleUses(string structureResultId,string dataResultId,string includeMapId,
        AblTypedObjectUseLimits? limits=null,CancellationToken cancellation=default)
    {
        limits??=new();limits.Validate();var uses=new List<AblTypedObjectUse>();var skipped=new List<AblTypedObjectUseSkip>();var blocks=new List<string>();
        var expanded=ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation,(report,bytes,profile,mapper)=>
        {
            var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
            {
                if(!complete){blocks.Add("PROJECTED_USE_TOKENS_INCOMPLETE");return;}
                static bool Word(T t,string word)=>t.Kind=="word"&&t.Value.Equals(word,StringComparison.OrdinalIgnoreCase);
                static bool Name(T t)=>t.Kind=="word"&&AblDynamicAnalyzer.Simple(t.Value)&&!t.Value.Contains('.');
                var typed=report.TypedDeclarations!;var scopes=report.Scopes.ToDictionary(s=>s.Id,StringComparer.Ordinal);
                var objects=typed.Where(d=>d.Declaration.Kind is AblDataDeclarationKind.TempTable or AblDataDeclarationKind.Dataset)
                    .GroupBy(d=>d.ScopeId+"|"+d.Declaration.Kind+"|"+d.Declaration.Name.ToUpperInvariant(),StringComparer.Ordinal)
                    .ToDictionary(g=>g.Key,g=>g.ToList(),StringComparer.Ordinal);
                var otherTyped=typed.Where(d=>d.Declaration.Kind is not (AblDataDeclarationKind.TempTable or AblDataDeclarationKind.Dataset))
                    .GroupBy(d=>d.ScopeId+"|"+d.Declaration.Name.ToUpperInvariant(),StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.Ordinal);
                var scalarNames=report.Declarations.Select(d=>d.ScopeId+"|"+d.Declaration.Name.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
                long links=0;var observed=0;
                for(var i=0;i<tokens.Count;i++)
                {
                    cancellation.ThrowIfCancellationRequested();var explicitAssign=Word(tokens[i],"ASSIGN");
                    var implicitAssign=i+2<tokens.Count&&Name(tokens[i])&&tokens[i+1].Value=="="&&tokens[i+1].Kind!="string"&&(Word(tokens[i+2],"DATASET")||Word(tokens[i+2],"TEMP-TABLE"));
                    if(!explicitAssign&&!implicitAssign)continue;var first=i+(explicitAssign?1:0);
                    if(++observed>limits.MaxStatements){blocks.Add("TYPED_USE_STATEMENT_BUDGET");return;}
                    var end=FindIncludedStatementEnd(i,tokens.Count,j=>tokens[j].Kind==".",cancellation);
                    var statement=locate(tokens[i].Start,tokens[Math.Min(end,tokens.Count-1)].End);
                    if(end==tokens.Count||end-i>128){skipped.Add(new(statement,end==tokens.Count?"UNTERMINATED_ASSIGN":"ASSIGN_TOKEN_BUDGET"));i=end;continue;}
                    // Accept the entire statement, never a useful-looking substring.
                    if(end-first!=6||!Name(tokens[first])||tokens[first+1].Value!="="||tokens[first+1].Kind=="string"||!(Word(tokens[first+2],"TEMP-TABLE")||Word(tokens[first+2],"DATASET"))
                        ||!Name(tokens[first+3])||tokens[first+4].Kind!=":"||!Word(tokens[first+5],"HANDLE"))
                    {skipped.Add(new(statement,"OUTSIDE_OWN_HANDLE_ASSIGN_SUBSET"));i=end;continue;}
                    var owners=report.Scopes.Where(s=>s.ParentId is not null&&ContainsTypedRange(s.VirtualExtent,statement)).ToList();
                    if(owners.Count!=1){skipped.Add(new(statement,"ROUTINE_SCOPE_NOT_UNIQUE"));i=end;continue;}
                    var scope=owners[0];
                    var previous=i>0?locate(tokens[i-1].Start,tokens[i-1].End):null;
                    var boundary=i>0&&(tokens[i-1].Kind=="."||tokens[i-1].Kind==":"&&previous!.ByteOffset+previous.ByteLength==scope.VirtualHeader.ByteOffset+scope.VirtualHeader.ByteLength);
                    if(!boundary){skipped.Add(new(statement,"STATEMENT_BOUNDARY_NOT_PROVEN"));i=end;continue;}
                    var statementOrigins=mapper.MapVirtualRange(statement.ByteOffset,statement.ByteLength);
                    if(statementOrigins.Count!=1||statementOrigins[0].SourceUnitPath is null||statementOrigins[0].SourceEvidenceId is null)
                    {skipped.Add(new(statement,"STATEMENT_SPANS_SEGMENTS_OR_GENERATED_BYTES"));i=end;continue;}
                    var name=tokens[first+3].Value;var kind=Word(tokens[first+2],"DATASET")?AblDataDeclarationKind.Dataset:AblDataDeclarationKind.TempTable;
                    var nameLocation=locate(tokens[first+3].Start,tokens[first+3].End);var origins=mapper.MapVirtualRange(nameLocation.ByteOffset,nameLocation.ByteLength);
                    if(origins.Count!=1||origins[0].SourceUnitPath is null||origins[0].SourceEvidenceId is null||origins.Sum(o=>o.VirtualLength)!=nameLocation.ByteLength)
                    {skipped.Add(new(statement,"NAME_ORIGIN_NOT_PHYSICAL"));i=end;continue;}
                    var choices=objects.GetValueOrDefault(scope.ParentId+"|"+kind+"|"+name.ToUpperInvariant())??[];
                    links+=choices.Count;if(links>limits.MaxCandidateLinks||uses.Count>=limits.MaxUses){blocks.Add("TYPED_USE_OR_CANDIDATE_BUDGET");return;}
                    var localKey=scope.Id+"|"+name.ToUpperInvariant();var ownKey=scope.ParentId+"|"+name.ToUpperInvariant();
                    var interaction=otherTyped.ContainsKey(localKey)||otherTyped.ContainsKey(ownKey)||scalarNames.Contains(localKey)||scalarNames.Contains(ownKey);
                    var status=interaction?"NameInteractionUnknown":choices.Count>1?"AmbiguousOwnTypedDeclarations":choices.Count==0?"NoOwnTypedDeclaration"
                        :choices[0].Declaration.Location.ByteOffset+choices[0].Declaration.Location.ByteLength>statement.ByteOffset?"NonPriorOwnTypedDeclaration":"UniqueOwnTypedDeclarationCandidate";
                    var chosen=status=="UniqueOwnTypedDeclarationCandidate"?choices[0].Declaration.Id:null;
                    uses.Add(new(Wire.Id(RichTypedHandleUsesVersion,report.Id,nameLocation.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),kind.ToString()),name,kind.ToString(),scope.Id,
                        nameLocation,statement,status,chosen,choices.Select(d=>d.Declaration.Id).ToList(),
                        [explicitAssign?"EXPLICIT_ASSIGN_FORM":"IMPLICIT_ASSIGNMENT_FORM","EXPLICIT_KEYWORD_CATEGORY_ONLY","ASSIGNMENT_TARGET_NOT_BOUND","HANDLE_VALUE_AND_RUNTIME_NOT_EVALUATED","INHERITANCE_NOT_SEARCHED"],origins));
                    i=end;
                }
            });
            if(!lexical.Complete)blocks.Add("PROJECTED_USE_LEXICAL_INCOMPLETE");
        },extended:true,terminalFinally:true,labeledWhile:true,availableElse:true);
        blocks.AddRange(expanded.BlockReasons);if(blocks.Count>0)uses.Clear();
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(ReadExpandedAvailableElseScopes(structureResultId,dataResultId,includeMapId,cancellation).Id==expanded.Id,"Typed-use sources changed during scan.");
        return new(Wire.Id(RichTypedHandleUsesVersion,expanded.Id,Wire.Encode(uses),Wire.Encode(skipped),Wire.Encode(blocks),Wire.Encode(limits)),RichTypedHandleUsesVersion,expanded,blocks.Count==0,
            blocks,uses,skipped,limits,false,false,false,
            "Subset scan over nominal /7 for whole [ASSIGN] simple = DATASET name:HANDLE or TEMP-TABLE name:HANDLE in one physical projection slice. MaxStatements counts ASSIGN tokens and implicit handle-shaped starts, not every source statement. ScanComplete is not exhaustive discovery. Links select prior own declarations of explicit keyword category only, withholding selection for duplicates or same-name interactions. Skips are not exhaustive use discovery. No target binding, buffer/field lookup, handle value, runtime identity, inherited lookup or effective expansion verification.");
    }
}

