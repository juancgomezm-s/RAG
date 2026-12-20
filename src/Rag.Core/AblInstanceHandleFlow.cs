using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblInstanceHandleHop(string CallId,string RoutineId,EvidenceLocation Location);
public sealed record AblInstanceHandleFact(string Id,string CallId,string ReceiverExpressionId,string DeclarationId,
    EvidenceLocation DeclarationLocation,string CreationCallId,EvidenceLocation CreationLocation,string ReferenceName,
    List<AblInstanceHandleHop> InvocationPath);
public sealed record AblInstanceHandleFlow(string Version,bool ScanComplete,int Steps,List<AblInstanceHandleFact> Facts,
    List<AblDiagnostic> Diagnostics,bool RuntimeVerified);

// Potential source contexts, not values, closed-world entry coverage, or AVM instance identities.
internal static class AblInstanceHandleFlowAnalyzer
{
    internal const string Version="abl-instance-handle-flow/1";
    private sealed record Instruction(string Kind,string Scope,AblLocalCall? Call,AblDeclaration? Declaration,
        string? Variable,string? Reference,EvidenceLocation Location,AblDynamicCall? Receiver=null);
    private sealed class Outside(string code,EvidenceLocation? location=null):Exception(code){public string Code=code;public EvidenceLocation? Location=location;}
    internal static AblInstanceHandleFlow Analyze(Snapshot snapshot,AblStructureResult structure,AblDynamicDraft draft,
        IReadOnlyList<T> tokens,Func<int,int,EvidenceLocation> locate,CancellationToken cancellation)
    {
        var facts=new List<AblInstanceHandleFact>();var steps=0;
        AblInstanceHandleFlow Stop(string code,EvidenceLocation? l=null)=>new(Version,false,steps,[],[new(code,
            "No se propaga un origen de handle sin alcance, recorrido local literal y estado sustentados; conservado Unknown.",l)],false);
        if(!draft.Calls.Any(c=>c.Kind=="RunHandle"))return new(Version,true,0,[],[],false);
        if(!structure.Analysis.Complete||!structure.Analysis.LocalBindingSafe||snapshot.Profile.Unknowns().Count>0)
            return Stop("HANDLE_FLOW_SCOPE_OR_PREPROCESSOR_UNPROVEN");
        bool Is(int i,string value)=>tokens[i].Kind=="word"&&tokens[i].Value.Equals(value,StringComparison.OrdinalIgnoreCase);
        bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        EvidenceLocation Range(int a,int b)=>locate(tokens[a].Start,tokens[b-1].End);
        var instructions=new List<Instruction>();var routines=structure.Analysis.Routines;
        try
        {
            var scope=AblStructureAnalyzer.MainScope;
            for(var i=0;i<tokens.Count;)
            {
                cancellation.ThrowIfCancellationRequested();if(instructions.Count>=256)throw new Outside("HANDLE_FLOW_STATEMENT_BUDGET");
                if(i+2<tokens.Count&&Is(i,"PROCEDURE")&&tokens[i+2].Kind==":")
                {
                    var matches=routines.Where(r=>r.Header.ByteOffset==Range(i,i+3).ByteOffset&&r.IsDefinition&&r.Closed&&r.Kind==AblRoutineKind.Procedure).ToList();
                    if(scope!=AblStructureAnalyzer.MainScope||matches.Count!=1)throw new Outside("HANDLE_FLOW_ROUTINE_SCOPE_UNPROVEN",Range(i,i+3));
                    scope=matches[0].Id;i+=3;continue;
                }
                if(i+2<tokens.Count&&Is(i,"END")&&Is(i+1,"PROCEDURE")&&tokens[i+2].Kind==".")
                {if(scope==AblStructureAnalyzer.MainScope)throw new Outside("HANDLE_FLOW_UNMATCHED_END",Range(i,i+3));scope=AblStructureAnalyzer.MainScope;i+=3;continue;}
                var end=i;while(end<tokens.Count&&tokens[end].Kind!="."&&end-i<32)end++;
                if(end==tokens.Count||tokens[end].Kind!=".")throw new Outside("HANDLE_FLOW_STATEMENT_OUTSIDE_SUBSET");
                var count=end-i+1;var range=Range(i,end+1);
                if(count==7&&Is(i,"DEFINE")&&Is(i+1,"VARIABLE")&&Is(i+3,"AS")&&Is(i+4,"HANDLE")&&Is(i+5,"NO-UNDO"))
                {
                    var declarations=structure.Analysis.Declarations.Where(d=>d.Location==range&&d.ScopeId==scope&&d.Kind==AblDeclarationKind.Variable&&d.DetailsComplete&&Same(d.TypeName,"HANDLE")).ToList();
                    if(declarations.Count!=1)throw new Outside("HANDLE_FLOW_DECLARATION_UNPROVEN",range);
                    instructions.Add(new("Declaration",scope,null,declarations[0],declarations[0].Name,null,range));
                }
                else if(Is(i,"RUN"))
                {
                    var calls=structure.Analysis.Calls.Where(c=>c.Kind==AblCallKind.Run&&c.Location==range&&c.ScopeId==scope).ToList();
                    if(calls.Count!=1)throw new Outside("HANDLE_FLOW_CALL_SCOPE_UNPROVEN",range);var call=calls[0];
                    if(count==6&&Is(i+2,"PERSISTENT")&&Is(i+3,"SET")&&tokens[i+1].Kind is "word" or "string")
                    {
                        var reference=AblDynamicAnalyzer.Reference(snapshot,new HashSet<string>(),tokens[i+1].Value);
                        if(scope!=AblStructureAnalyzer.MainScope||reference.Kind!="File"||tokens[i+1].Kind=="string"&&!tokens[i+1].Literal)
                            throw new Outside("HANDLE_FLOW_INITIALIZATION_NOT_PROVEN_IN_MAIN",range);
                        instructions.Add(new("Creation",scope,call,null,tokens[i+4].Value,reference.Name,range));
                    }
                    else if(count==3&&call.Binding==AblLocalBinding.UniqueLocalDefinition&&call.RoutineId is not null)
                        instructions.Add(new("Local",scope,call,null,null,null,range));
                    else if(count==5&&Is(i+2,"IN"))
                    {
                        var uses=draft.Calls.Where(c=>c.Kind=="RunHandle"&&c.Location==range&&c.ReceiverExpressionId is not null).ToList();
                        if(uses.Count!=1)throw new Outside("HANDLE_FLOW_RECEIVER_CALL_UNPROVEN",range);
                        instructions.Add(new("Use",scope,call,null,tokens[i+3].Value,null,range,uses[0]));
                    }
                    else throw new Outside("HANDLE_FLOW_CALL_OR_ESCAPE_OUTSIDE_SUBSET",range);
                }
                else throw new Outside("HANDLE_FLOW_STATE_OR_EFFECT_NOT_PROVEN",range);
                i=end+1;
            }
            if(scope!=AblStructureAnalyzer.MainScope)throw new Outside("HANDLE_FLOW_ROUTINE_UNCLOSED");
            var creations=instructions.Where(x=>x.Kind=="Creation").ToList();
            foreach(var creation in creations)
            {
                var ds=structure.Analysis.Declarations.Where(d=>Same(d.Name,creation.Variable)).ToList();
                if(ds.Count!=1||ds[0].ScopeId!=AblStructureAnalyzer.MainScope||ds[0].Kind!=AblDeclarationKind.Variable
                    ||ds[0].Location.ByteOffset>=creation.Location.ByteOffset||creations.Count(x=>Same(x.Variable,creation.Variable))!=1)
                    throw new Outside("HANDLE_FLOW_REINITIALIZATION_SHADOW_OR_OWNERSHIP_UNPROVEN",creation.Location);
            }
            var environment=new Dictionary<string,Instruction>(StringComparer.OrdinalIgnoreCase);var visitedUses=new HashSet<string>(StringComparer.Ordinal);
            void Walk(string current,List<AblInstanceHandleHop> path,HashSet<string> active)
            {
                if(path.Count>8||!active.Add(current))throw new Outside("HANDLE_FLOW_DEPTH_OR_RECURSION_LIMIT");
                foreach(var instruction in instructions.Where(x=>x.Scope==current))
                {
                    cancellation.ThrowIfCancellationRequested();if(++steps>256)throw new Outside("HANDLE_FLOW_STEP_BUDGET");
                    if(instruction.Kind=="Declaration")continue;
                    if(instruction.Kind=="Creation"){environment[instruction.Variable!]=instruction;continue;}
                    if(instruction.Kind=="Local")
                    {var call=instruction.Call!;Walk(call.RoutineId!,path.Append(new(call.Id,call.RoutineId!,call.Location)).ToList(),active);continue;}
                    var use=instruction.Receiver!;visitedUses.Add(use.Id);
                    if(!environment.TryGetValue(instruction.Variable!,out var origin))throw new Outside("HANDLE_FLOW_UNINITIALIZED_OR_ORDER_UNPROVEN",instruction.Location);
                    var expression=draft.Expressions.Single(x=>x.Id==use.ReceiverExpressionId);
                    var declaration=structure.Analysis.Declarations.Single(x=>Same(x.Name,instruction.Variable));
                    if(expression.DeclarationId!=declaration.Id||expression.ScopeId!=instruction.Scope)throw new Outside("HANDLE_FLOW_INSTANCE_VARIABLE_BINDING_UNPROVEN",instruction.Location);
                    if(facts.Count>=64)throw new Outside("HANDLE_FLOW_FACT_BUDGET");
                    facts.Add(new(Wire.Id(Version,use.Id,origin.Call!.Id,Wire.Encode(path)),use.Id,use.ReceiverExpressionId!,declaration.Id,declaration.Location,
                        origin.Call.Id,origin.Location,origin.Reference!,path.ToList()));
                    // Callee code can alter validity/lifetime or re-enter the owner. No absence of effects is assumed.
                    environment.Clear();
                }
                active.Remove(current);
            }
            Walk(AblStructureAnalyzer.MainScope,[],new(StringComparer.Ordinal));
            if(draft.Calls.Where(c=>c.Kind=="RunHandle").Any(c=>!visitedUses.Contains(c.Id)))throw new Outside("HANDLE_FLOW_NO_STATIC_ORDERED_ENTRY_TO_ROUTINE");
            return new(Version,true,steps,facts,[new("HANDLE_FLOW_MAY_CONTEXT_ONLY",
                "Recorrido local literal condicionado a finalizacion normal. Entradas externas, orden runtime, identidad y efectos no acreditados.")],false);
        }
        catch(Outside e){return Stop(e.Code,e.Location);}
    }
}
