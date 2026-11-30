using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblTypedObjectUseLimits(int MaxStatements=2000,int MaxUses=5000,int MaxCandidateLinks=10000)
{
    public void Validate()=>Wire.Require(MaxStatements is >=1 and <=5000&&MaxUses is >=1 and <=10000&&MaxCandidateLinks is >=1 and <=20000,"Typed use budgets out of range.");
}
public sealed record AblTypedObjectUse(string Id,string Name,string ObjectKind,string ScopeId,EvidenceLocation VirtualName,
    EvidenceLocation VirtualStatement,string Status,string? DeclarationId,List<string> CandidateDeclarationIds,
    List<string> Reasons,List<AblProjectedControlOriginSlice> Origins);
public sealed record AblTypedObjectUseSkip(EvidenceLocation VirtualStatement,string Reason);
public sealed record AblTypedObjectUsesReport(string Id,string Version,AblExpandedNominalReport Expanded,bool ScanComplete,
    List<string> BlockReasons,List<AblTypedObjectUse> Uses,List<AblTypedObjectUseSkip> SkippedStatements,AblTypedObjectUseLimits Limits,
    bool EffectiveBindingVerified,bool RuntimeVerified,bool InheritanceSearched,string ScopeStatement);

public sealed partial class Workspace
{
    public const string TypedObjectUsesVersion="abl-explicit-object-uses/1";
    public AblTypedObjectUsesReport ReadExplicitTypedObjectUses(string structureResultId,string dataResultId,string includeMapId,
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
                    cancellation.ThrowIfCancellationRequested();if(!Word(tokens[i],"ASSIGN"))continue;
                    if(++observed>limits.MaxStatements){blocks.Add("TYPED_USE_STATEMENT_BUDGET");return;}
                    var end=FindIncludedStatementEnd(i,tokens.Count,j=>tokens[j].Kind==".",cancellation);
                    var statement=locate(tokens[i].Start,tokens[Math.Min(end,tokens.Count-1)].End);
                    if(end==tokens.Count||end-i>128){skipped.Add(new(statement,end==tokens.Count?"UNTERMINATED_ASSIGN":"ASSIGN_TOKEN_BUDGET"));i=end;continue;}
                    // Accept the entire statement, never a useful-looking substring.
                    if(end-i!=7||!Name(tokens[i+1])||tokens[i+2].Value!="="||!(Word(tokens[i+3],"TEMP-TABLE")||Word(tokens[i+3],"DATASET"))
                        ||!Name(tokens[i+4])||tokens[i+5].Kind!=":"||!Word(tokens[i+6],"HANDLE"))
                    {skipped.Add(new(statement,"OUTSIDE_EXPLICIT_HANDLE_ASSIGN_SUBSET"));i=end;continue;}
                    var owners=report.Scopes.Where(s=>s.ParentId is not null&&ContainsTypedRange(s.VirtualExtent,statement)).ToList();
                    if(owners.Count!=1){skipped.Add(new(statement,"ROUTINE_SCOPE_NOT_UNIQUE"));i=end;continue;}
                    var scope=owners[0];
                    var previous=i>0?locate(tokens[i-1].Start,tokens[i-1].End):null;
                    var boundary=i>0&&(tokens[i-1].Kind=="."||tokens[i-1].Kind==":"&&previous!.ByteOffset+previous.ByteLength==scope.VirtualHeader.ByteOffset+scope.VirtualHeader.ByteLength);
                    if(!boundary){skipped.Add(new(statement,"STATEMENT_BOUNDARY_NOT_PROVEN"));i=end;continue;}
                    var statementOrigins=mapper.MapVirtualRange(statement.ByteOffset,statement.ByteLength);
                    if(statementOrigins.Count!=1||statementOrigins[0].SourceUnitPath is null||statementOrigins[0].SourceEvidenceId is null)
                    {skipped.Add(new(statement,"STATEMENT_SPANS_SEGMENTS_OR_GENERATED_BYTES"));i=end;continue;}
                    var name=tokens[i+4].Value;var kind=Word(tokens[i+3],"DATASET")?AblDataDeclarationKind.Dataset:AblDataDeclarationKind.TempTable;
                    var nameLocation=locate(tokens[i+4].Start,tokens[i+4].End);var origins=mapper.MapVirtualRange(nameLocation.ByteOffset,nameLocation.ByteLength);
                    if(origins.Count!=1||origins[0].SourceUnitPath is null||origins[0].SourceEvidenceId is null||origins.Sum(o=>o.VirtualLength)!=nameLocation.ByteLength)
                    {skipped.Add(new(statement,"NAME_ORIGIN_NOT_PHYSICAL"));i=end;continue;}
                    var choices=objects.GetValueOrDefault(scope.ParentId+"|"+kind+"|"+name.ToUpperInvariant())??[];
                    links+=choices.Count;if(links>limits.MaxCandidateLinks||uses.Count>=limits.MaxUses){blocks.Add("TYPED_USE_OR_CANDIDATE_BUDGET");return;}
                    var localKey=scope.Id+"|"+name.ToUpperInvariant();var ownKey=scope.ParentId+"|"+name.ToUpperInvariant();
                    var interaction=otherTyped.ContainsKey(localKey)||otherTyped.ContainsKey(ownKey)||scalarNames.Contains(localKey)||scalarNames.Contains(ownKey);
                    var status=interaction?"NameInteractionUnknown":choices.Count>1?"AmbiguousOwnTypedDeclarations":choices.Count==0?"NoOwnTypedDeclaration"
                        :choices[0].Declaration.Location.ByteOffset+choices[0].Declaration.Location.ByteLength>statement.ByteOffset?"NonPriorOwnTypedDeclaration":"UniqueOwnTypedDeclarationCandidate";
                    var chosen=status=="UniqueOwnTypedDeclarationCandidate"?choices[0].Declaration.Id:null;
                    uses.Add(new(Wire.Id(TypedObjectUsesVersion,report.Id,nameLocation.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),kind.ToString()),name,kind.ToString(),scope.Id,
                        nameLocation,statement,status,chosen,choices.Select(d=>d.Declaration.Id).ToList(),
                        ["EXPLICIT_KEYWORD_CATEGORY_ONLY","ASSIGNMENT_TARGET_NOT_BOUND","HANDLE_VALUE_AND_RUNTIME_NOT_EVALUATED","INHERITANCE_NOT_SEARCHED"],origins));
                    i=end;
                }
            });
            if(!lexical.Complete)blocks.Add("PROJECTED_USE_LEXICAL_INCOMPLETE");
        });
        blocks.AddRange(expanded.BlockReasons);if(blocks.Count>0)uses.Clear();
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(ReadExpandedTypedScopes(structureResultId,dataResultId,includeMapId,cancellation).Id==expanded.Id,"Typed-use sources changed during scan.");
        return new(Wire.Id(TypedObjectUsesVersion,expanded.Id,Wire.Encode(uses),Wire.Encode(skipped),Wire.Encode(blocks),Wire.Encode(limits)),TypedObjectUsesVersion,expanded,blocks.Count==0,
            blocks,uses,skipped,limits,false,false,false,
            "Candidate references only for whole ASSIGN simple = DATASET name:HANDLE or TEMP-TABLE name:HANDLE statements in one physical projection slice. Links select prior own declarations of explicit keyword category only, withholding selection for duplicates or same-name interactions. Skips are not exhaustive use discovery. No target binding, buffer/field lookup, handle value, runtime identity, inherited lookup or effective expansion verification.");
    }
}
