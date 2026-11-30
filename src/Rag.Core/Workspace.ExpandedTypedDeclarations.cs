namespace Rag.Core;

public sealed record AblTypedNominalTarget(string Name,string ExpectedKind,string Status,List<string> CandidateDeclarationIds);
public sealed record AblExpandedTypedDeclaration(string Id,AblDataDeclaration Declaration,string ScopeId,string Status,
    List<string> SameKindScopeDeclarationIds,List<AblTypedNominalTarget> Targets,List<AblProjectedControlOriginSlice> Origins);

public sealed partial class Workspace
{
    private static bool TypedContextCertificate(AblStructureDraft structure,AblDiagnostic diagnostic,bool extended=false)
    {
        if(!structure.Complete||diagnostic.Code!="STRUCT_TYPED_DATA_CONTEXT"||diagnostic.Location is null||structure.DataDeclarations is null)return false;
        var matches=structure.DataDeclarations.Where(d=>d.ParentId is null&&d.Location==diagnostic.Location).ToList();
        if(matches.Count!=1)return false;
        var declaration=matches[0];
        if(declaration.Kind==AblDataDeclarationKind.TempTable)
        {
            var fields=structure.DataDeclarations.Where(d=>d.ParentId==declaration.Id).ToList();
            return fields.Any(f=>f.Kind==AblDataDeclarationKind.Field)&&fields.All(f=>(f.Kind==AblDataDeclarationKind.Field&&f.TypeName is not null
                ||extended&&f.Kind is AblDataDeclarationKind.BeforeTable or AblDataDeclarationKind.Index)&&ContainsTypedRange(declaration.Location,f.Location));
        }
        return declaration.Kind==AblDataDeclarationKind.Dataset?declaration.TargetNames.Count>0
            :declaration.ScopeId is not null&&structure.Routines.Count(r=>r.Id==declaration.ScopeId&&ContainsTypedRange(r.Header,declaration.Location))==1;
    }
    private static bool ContainsTypedRange(EvidenceLocation outer,EvidenceLocation inner)
        => inner.ByteOffset>=outer.ByteOffset&&inner.ByteLength<=outer.ByteLength&&inner.ByteOffset-outer.ByteOffset<=outer.ByteLength-inner.ByteLength;

    private static List<AblExpandedTypedDeclaration>? BuildExpandedTypedDeclarations(AblStructureDraft structure,
        List<AblExpandedNominalScope> scopes,Dictionary<string,string> routineScopes,AblProjectedControlAnalysis mapper,CancellationToken cancellation,string version=ExpandedTypedNominalVersion)
    {
        if(structure.DataDeclarations is null)return null;
        var declarations=structure.DataDeclarations;var byId=declarations.ToDictionary(d=>d.Id,StringComparer.Ordinal);
        var byScopeId=scopes.ToDictionary(s=>s.Id,StringComparer.Ordinal);var assignments=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var d in declarations.Where(d=>d.ParentId is null))
        {
            cancellation.ThrowIfCancellationRequested();
            if(d.Kind is AblDataDeclarationKind.TempTable or AblDataDeclarationKind.Dataset)
            {
                var owners=scopes.Where(s=>s.Kind=="Class"&&s.Name==d.DeclaringClass&&ContainsTypedRange(s.VirtualExtent,d.Location)).ToList();
                if(owners.Count!=1||d.ScopeId is not null)return null;
                assignments.Add(d.Id,owners[0].Id);
            }
            else
            {
                if(d.ScopeId is null||!routineScopes.TryGetValue(d.ScopeId,out var scopeId)||!byScopeId.TryGetValue(scopeId,out var owner)
                    ||owner.ParentId is null||!ContainsTypedRange(owner.VirtualHeader,d.Location)
                    ||byScopeId[owner.ParentId].Name!=d.DeclaringClass)return null;
                assignments.Add(d.Id,scopeId);
            }
        }
        foreach(var d in declarations.Where(d=>d.ParentId is not null))
        {
            cancellation.ThrowIfCancellationRequested();
            if(d.ParentId is null||!byId.TryGetValue(d.ParentId,out var parent)||parent.Kind!=(d.Kind==AblDataDeclarationKind.DataRelation?AblDataDeclarationKind.Dataset:AblDataDeclarationKind.TempTable)
                ||!assignments.TryGetValue(parent.Id,out var owner)||!ContainsTypedRange(parent.Location,d.Location)||d.DeclaringClass!=parent.DeclaringClass)return null;
            assignments.Add(d.Id,owner);
        }
        // This index intentionally uses declaration kind, not a guessed ABL namespace.
        string Key(AblDataDeclaration d)=>assignments[d.Id]+"|"+d.Kind+"|"+(d.ParentId??"")+"|"+d.Name.ToUpperInvariant();
        var groups=declarations.GroupBy(Key,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Select(d=>d.Id).ToList(),StringComparer.Ordinal);
        var objects=declarations.Where(d=>d.Kind is AblDataDeclarationKind.TempTable or AblDataDeclarationKind.Dataset)
            .GroupBy(d=>assignments[d.Id]+"|"+d.Kind+"|"+d.Name.ToUpperInvariant(),StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToList(),StringComparer.Ordinal);
        var fields=declarations.Where(d=>d.Kind==AblDataDeclarationKind.Field).GroupBy(d=>d.ParentId+"|"+d.Name.ToUpperInvariant(),StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToList(),StringComparer.Ordinal);
        long budget=0;var result=new List<AblExpandedTypedDeclaration>();
        foreach(var d in declarations)
        {
            cancellation.ThrowIfCancellationRequested();var scope=byScopeId[assignments[d.Id]];var same=groups[Key(d)];
            budget+=same.Count;if(budget>20000)return null;
            var targetRelations=new List<AblTypedNominalTarget>();
            foreach(var target in d.TargetNames)
            {
                cancellation.ThrowIfCancellationRequested();
                var expected=d.Kind==AblDataDeclarationKind.Index?AblDataDeclarationKind.Field:d.Kind==AblDataDeclarationKind.DatasetParameter?AblDataDeclarationKind.Dataset:AblDataDeclarationKind.TempTable;
                var owner=scope.ParentId??scope.Id;
                var matches=d.Kind==AblDataDeclarationKind.Index?fields.GetValueOrDefault(d.ParentId+"|"+target.ToUpperInvariant())??[]:objects.GetValueOrDefault(owner+"|"+expected+"|"+target.ToUpperInvariant())??[];
                budget+=matches.Count+1;if(budget>20000)return null;
                var prior=matches.Where(m=>m.Location.ByteOffset+m.Location.ByteLength<=d.Location.ByteOffset).ToList();
                var status=matches.Count>1?"AmbiguousSameClassSyntax":matches.Count==0?"NoSameClassSyntaxCandidate"
                    :prior.Count==0?"NonPriorSyntaxCandidate":"UniquePriorSameClassSyntaxCandidate";
                // Database buffers, inherited objects and access compatibility are deliberately not resolved.
                targetRelations.Add(new(target,expected.ToString(),status,matches.Select(m=>m.Id).ToList()));
            }
            var origins=mapper.MapVirtualRange(d.Location.ByteOffset,d.Location.ByteLength);
            if(origins.Sum(o=>o.VirtualLength)!=d.Location.ByteLength||origins.Count==0)return null;
                result.Add(new(Wire.Id(version,scope.Id,d.Id),d,scope.Id,
                same.Count>1?"AmbiguousSameKindScopeSyntax":d.Kind==AblDataDeclarationKind.Field?"FieldOfExplicitTableSyntax":"OwnedTypedSyntaxOnly",
                same.ToList(),targetRelations,origins));
        }
        return result;
    }
}
