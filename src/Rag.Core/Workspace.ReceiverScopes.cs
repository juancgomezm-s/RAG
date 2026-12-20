using System.Security.Cryptography;
using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblReceiverScopeBinding(string Name,EvidenceLocation UseLocation,string ScopeId,string DeclarationId,
    EvidenceLocation DeclarationLocation,List<AblProjectedControlOriginSlice> DeclarationOrigins,List<AblProjectedControlOriginSlice> UseOrigins);
public sealed record AblReceiverScopeInput(string Version,string IncludeMapId,string RootId,string RootPath,string SnapshotId,string ProfileId,
    long Generation,string ProjectionSha256,List<AblReceiverScopeBinding> Bindings,List<string> Reasons,bool RuntimeVerified);

public sealed partial class Workspace
{
    // A partial *published* include map permits the v3 consumer to preserve the old
    // unknown dynamic analysis. It never authorizes scope binding for an incomplete root.
    private static bool ReceiverScopeAllowsPartialDependency(WorkspaceState state,WorkItem task,string dependency)
        =>task.Kind==AblDynamicAnalyzer.ExtractKind&&state.Tasks[dependency].State==WorkState.Parcial
            &&state.IncludeProfilePreprocessing is {} includes&&includes.Maps.Values.Any(m=>m.TaskId==dependency&&m.Attempt==state.Tasks[dependency].Attempts
                &&m.SnapshotId==task.SnapshotId&&m.ProfileId==task.ProfileId&&m.Generation==task.Generation&&CurrentProfileIncludeMap(state,m));
    internal AblReceiverScopeInput ReadReceiverScopes(string includeMapId,AblStructureResult structure,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var selected=_store.Read(s=>{var m=RequireProfileIncludeMap(s,includeMapId);Wire.Require(m.SnapshotId==structure.SnapshotId&&m.ProfileId==structure.ProfileId&&m.Generation==structure.Generation,"Ambito de receptor de otro perfil.");return(Map:m,Snapshot:s.Snapshots[m.SnapshotId]);});
        if(!selected.Map.Projection.Roots.Any(r=>r.UnitPath==structure.UnitPath))return new("abl-receiver-scopes/1",includeMapId,"",structure.UnitPath,structure.SnapshotId,structure.ProfileId,structure.Generation,"",[],["RECEIVER_NO_PROFILE_ROOT"],false);
        byte[]? bytes=null;var limits=new AblLimits(MaxFileBytes:1024*1024,MaxTokens:25000);
        var control=AnalyzeProfileIncludeControlCore(includeMapId,structure.UnitPath,limits,new(MaxNodes:5000,MaxEdges:10000),cancellation,(b,_)=>bytes=b);
        cancellation.ThrowIfCancellationRequested();
        var reasons=new List<string>();var bindings=new List<AblReceiverScopeBinding>();
        AblReceiverScopeInput Result()=>new("abl-receiver-scopes/1",includeMapId,control.RootId,structure.UnitPath,structure.SnapshotId,structure.ProfileId,structure.Generation,
            bytes is null?"":Convert.ToHexStringLower(SHA256.HashData(bytes)),bindings,reasons,false);
        if(selected.Snapshot.Profile.Unknowns().Count>0){reasons.Add("RECEIVER_PROFILE_UNKNOWN");return Result();}
        if(selected.Snapshot.Profile.LanguageVersion!="11.7"){reasons.Add("RECEIVER_LANGUAGE_OUTSIDE_NATIVE_SUBSET");return Result();}
        if(!control.Complete||!control.ProjectionComplete||bytes is null){reasons.Add("RECEIVER_INCLUDE_PROJECTION_INCOMPLETE");return Result();}
        if(control.Origins.Any(o=>o.Kind is not("Source" or "GeneratedSpace")&&o.SourceUnitPath is null))
        {reasons.Add("RECEIVER_NONPHYSICAL_SUBSTITUTION");return Result();}
        List<T> tokens=[];List<EvidenceLocation> locations=[];
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,selected.Snapshot.Profile.EncodingName,limits,cancellation,(ts,locate,complete)=>{if(complete){tokens=ts.ToList();locations=ts.Select(t=>locate(t.Start,t.End)).ToList();}});
        if(!lexical.Complete){reasons.Add("RECEIVER_TOKEN_BUDGET_OR_INCOMPLETE");return Result();}
        var nodes=control.VirtualControl.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);var module=nodes.Values.Single(n=>n.Kind=="Module");
        var statements=nodes.Values.Where(n=>n.Kind=="Statement"&&n.Header is not null).ToList();
        bool Is(int i,string name)=>tokens[i].Kind=="word"&&tokens[i].Value.Equals(name,StringComparison.OrdinalIgnoreCase);
        var starts=locations.Select((l,i)=>(l,i)).ToDictionary(x=>x.l.ByteOffset,x=>x.i);
        List<int> Parts(AblControlNode n){if(!starts.TryGetValue(n.Header!.ByteOffset,out var start))return [];var p=new List<int>();for(var i=start;i<tokens.Count&&locations[i].ByteOffset<n.Header.ByteOffset+n.Header.ByteLength;i++){if(p.Count>=256)return [];p.Add(i);}return p;}
        var parts=statements.ToDictionary(n=>n.Id,Parts,StringComparer.Ordinal);
        if(parts.Values.Any(p=>p.Count==0)){reasons.Add("RECEIVER_STATEMENT_TOKEN_BUDGET");return Result();}
        bool Physical(List<AblProjectedControlOriginSlice> slices,string path,EvidenceLocation location)=>slices.Count==1&&slices[0].SourceUnitPath==path&&slices[0].SourceByteOffset==location.ByteOffset&&slices[0].VirtualLength==location.ByteLength&&slices[0].SourceSha256==structure.SourceSha256;
        var sites=0;
        foreach(var call in structure.Analysis.Calls.Where(c=>c.Kind==AblCallKind.Run))
        {
            cancellation.ThrowIfCancellationRequested();if(++sites>64){bindings.Clear();reasons.Add("RECEIVER_BINDING_BUDGET");break;}
            var candidates=statements.Where(n=>n.Symbol=="RUN"&&Physical(control.MapVirtualRange(n.Header!.ByteOffset,n.Header.ByteLength),structure.UnitPath,call.Location)).ToList();
            if(candidates.Count!=1)continue;var use=candidates[0];var p=parts[use.Id];
            if(p.Count<5||!Is(p[0],"RUN")||!Is(p[2],"IN")||tokens[p[3]].Kind!="word"||!tokens[p[3]].Value.All(char.IsAscii)||!AblDynamicAnalyzer.Simple(tokens[p[3]].Value))continue;
            var name=tokens[p[3]].Value;var scope=use.ScopeId is {} scopeId?nodes.GetValueOrDefault(scopeId):null;
            if(scope is null||scope.Kind is not("Module" or "Procedure")||scope.Kind!="Module"&&scope.ParentId!=module.Id){reasons.Add("RECEIVER_SCOPE_OUTSIDE_SUBSET");continue;}
            if(scope.Kind=="Procedure"){var headerParts=Parts(scope);if(headerParts.Count!=3||!Is(headerParts[0],"PROCEDURE")||tokens[headerParts[2]].Kind!=":"){reasons.Add("RECEIVER_ROUTINE_HEADER_OUTSIDE_SUBSET");continue;}}
            var scopedDeclarations=new List<AblControlNode>();var unsupported=false;
            foreach(var statement in statements)
            {
                var d=parts[statement.Id];
                // Do not turn an unclassified declaration/namespace collision into absence.
                cancellation.ThrowIfCancellationRequested();if(!d.Any(i=>Is(i,name)))continue;
                if(!tokens[d[0]].Value.StartsWith("DEF",StringComparison.OrdinalIgnoreCase))continue;
                if(d.Count==7&&Is(d[0],"DEFINE")&&Is(d[1],"VARIABLE")&&Is(d[2],name)&&Is(d[3],"AS")&&Is(d[4],"HANDLE")&&Is(d[5],"NO-UNDO")&&tokens[d[6]].Kind==".")scopedDeclarations.Add(statement);
                else {unsupported=true;break;}
            }
            if(unsupported){reasons.Add("RECEIVER_DECLARATION_OR_NAMESPACE_UNCLASSIFIED");continue;}
            var locals=scopedDeclarations.Where(n=>n.ScopeId==scope.Id).ToList();var choices=locals.Count>0?locals:scopedDeclarations.Where(n=>n.ScopeId==module.Id).ToList();
            if(choices.Count!=1||scopedDeclarations.Count!=1||choices[0].ScopeId!=module.Id||choices[0].ParentId!=module.Id){reasons.Add("RECEIVER_LOCAL_SHADOW_OR_AMBIGUOUS");continue;}
            var declaration=choices[0];var sourceDeclarations=structure.Analysis.Declarations.Where(d=>d.Kind==AblDeclarationKind.Variable&&d.DetailsComplete&&d.ScopeId==AblStructureAnalyzer.MainScope&&d.Name.Equals(name,StringComparison.OrdinalIgnoreCase)
                &&Physical(control.MapVirtualRange(declaration.Header!.ByteOffset,declaration.Header.ByteLength),structure.UnitPath,d.Location)).ToList();
            if(sourceDeclarations.Count!=1){reasons.Add("RECEIVER_DECLARATION_NOT_ONE_PHYSICAL_ROOT");continue;}
            string? sourceScope=AblStructureAnalyzer.MainScope;
            if(scope.Kind!="Module")
            {
                var matches=structure.Analysis.Routines.Where(r=>r.Closed&&r.IsDefinition&&r.Name.Equals(scope.Symbol,StringComparison.OrdinalIgnoreCase)&&r.Body is not null
                    &&Physical(control.MapVirtualRange(scope.Header!.ByteOffset,scope.Header.ByteLength),structure.UnitPath,r.Header)).ToList();
                if(matches.Count!=1){reasons.Add("RECEIVER_ROUTINE_NOT_ONE_PHYSICAL_ROOT");continue;}sourceScope=matches[0].Id;
            }
            var useOrigins=control.MapVirtualRange(locations[p[3]].ByteOffset,locations[p[3]].ByteLength);
            if(useOrigins.Count!=1||useOrigins[0].SourceUnitPath!=structure.UnitPath||useOrigins[0].SourceByteOffset is not {} offset){reasons.Add("RECEIVER_USE_NOT_PHYSICAL");continue;}
            var sourceDeclaration=sourceDeclarations[0];if(sourceDeclaration.Location.ByteOffset>=offset){reasons.Add("RECEIVER_NONPRIOR_DECLARATION");continue;}
            bindings.Add(new(name,new(offset,locations[p[3]].ByteLength,null),sourceScope,sourceDeclaration.Id,sourceDeclaration.Location,
                control.MapVirtualRange(declaration.Header!.ByteOffset,declaration.Header.ByteLength),useOrigins));
        }
        var confirmed=AnalyzeProfileIncludeControl(includeMapId,structure.UnitPath,limits,new(MaxNodes:5000,MaxEdges:10000),cancellation);
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(Wire.Encode(confirmed)==Wire.Encode(control),"Cambio la fuente al vincular ambito de receptor.");
        return Result();
    }
}
