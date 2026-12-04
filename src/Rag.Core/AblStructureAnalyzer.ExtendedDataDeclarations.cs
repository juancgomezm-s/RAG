using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed partial class AblStructureAnalyzer
{
    private sealed partial class Parser
    {
        private bool ExtendedDataDeclaration(T[] s,string? scope,EvidenceLocation location)
        {
            var p=1;string? access=null;
            if(p<s.Length&&(Is(s[p],"PRIVATE")||Is(s[p],"PROTECTED")))access=s[p++].Value;
            if(p>=s.Length||!(Is(s[p],"TEMP-TABLE")||Is(s[p],"DATASET")))return false;
            var kind=Is(s[p++],"TEMP-TABLE")?AblDataDeclarationKind.TempTable:AblDataDeclarationKind.Dataset;
            var inClass=_stack.Count==1&&_stack[0].Kind=="CLASS"&&!_stack[0].Unknown;
            bool Reject(){Gap("STRUCT_TYPED_DATA_UNSUPPORTED","Declaracion de datos fuera de la gramatica cerrada /7 o de su ambito permitido.",location,true);return true;}
            bool Simple(int n)=>n<s.Length-1&&s[n].Kind=="word"&&Name(s[n].Value);
            if(scope!=MainScope||_stack.Count!=0&&!inClass||access is not null&&!inClass||s[^1].Kind!="."||!Simple(p))return Reject();
            var name=s[p++].Value;var id=Id("data:"+kind,name,location);var owner=inClass?_stack[0].DeclaredName:null;
            var children=new List<AblDataDeclaration>();var targets=new List<string>();var tableOptions=new List<AblDataOption>();
            void Reserve(){cancellation.ThrowIfCancellationRequested();if(1L+children.Count+_items>limits.MaxItems)throw new BudgetExceeded();}
            AblDataDeclaration Child(string childName,AblDataDeclarationKind childKind,int start,int end,List<string>? childTargets=null)
            {var span=Span(s[start..end]);return new(Id("data:"+childKind,childName,span),childName,childKind,null,owner,id,null,null,childTargets??[],span);}
            if(kind==AblDataDeclarationKind.TempTable)
            {
                if(p<s.Length-1&&Is(s[p],"NO-UNDO"))p++;
                if(p<s.Length-1&&Is(s[p],"SERIALIZE-NAME"))
                {var start=p++;if(p>=s.Length-1||s[p].Kind!="string"||!s[p].Literal)return Reject();var value=s[p++];tableOptions.Add(new("SERIALIZE-NAME",value.Value,value.Kind,Span(s[start..p])));}
                if(p<s.Length-1&&Is(s[p],"LIKE"))
                {
                    var start=p++;if(p>=s.Length-1||s[p].Kind!="word"||!AblDataAnalyzer.Name(s[p].Value))return Reject();var value=s[p++];
                    tableOptions.Add(new("LIKE",value.Value,value.Kind,Span(s[start..p])));
                    // Preserve the nominal inheritance only. Extra clauses are not
                    // accepted as a valid prefix and fields are never synthesized.
                    if(p!=s.Length-1&&!(likeFields&&Is(s[p],"FIELD")))return Reject();
                    if(p==s.Length-1){
                        Reserve();Tick();_dataDeclarations.Add(new(id,name,kind,inClass?null:scope,owner,null,null,null,[],location){Options=tableOptions});
                        Gap("STRUCT_TYPED_DATA_CONTEXT","Temp-table LIKE nominal; SERIALIZE-NAME no es identidad de BD y los campos heredados no se expanden.",location,true);return true;
                    }
                }
                if(p<s.Length-1&&Is(s[p],"BEFORE-TABLE"))
                {var start=p++;if(!Simple(p)||s[p].Value.Equals(name,StringComparison.OrdinalIgnoreCase))return Reject();var before=s[p++].Value;children.Add(Child(before,AblDataDeclarationKind.BeforeTable,start,p));Reserve();}
                var fields=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while(p<s.Length-1&&Is(s[p],"FIELD"))
                {
                    var start=p++;if(!Simple(p))return Reject();var field=s[p++].Value;
                    if(!fields.Add(field)||p>=s.Length-1)return Reject();
                    var options=new List<AblDataOption>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var fieldTargets=new List<string>();string type;
                    if(fieldLike&&Is(s[p],"LIKE"))
                    {
                        var at=p++;if(p>=s.Length-1||s[p].Kind!="word"||!AblDataAnalyzer.Name(s[p].Value))return Reject();var value=s[p++];
                        type="LIKE";fieldTargets.Add(value.Value);options.Add(new("LIKE",value.Value,value.Kind,Span(s[at..p])));seen.Add("LIKE");
                    }
                    else {if(!Is(s[p++],"AS")||!Simple(p)||!FieldTypes.Contains(s[p].Value))return Reject();type=s[p++].Value;}
                    while(p<s.Length-1&&!Is(s[p],"FIELD")&&!Is(s[p],"INDEX"))
                    {
                        cancellation.ThrowIfCancellationRequested();if(s[p].Kind!="word")return Reject();var optionStart=p;var option=s[p++].Value.ToUpperInvariant();
                        if(!seen.Add(option)||p>=s.Length-1)return Reject();var value=s[p++];
                        if(option is "LABEL" or "SERIALIZE-NAME")
                        {if(value.Kind!="string"||!value.Literal)return Reject();}
                        else if(option=="EXTENT")
                        {if(value.Kind!="word"||!int.TryParse(value.Value,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var extent)||extent is <1 or >10000)return Reject();}
                        else if(option=="INITIAL")
                        {
                            var integer=value.Kind=="word"&&value.Value.Length>0&&value.Value.All(char.IsAsciiDigit);
                            var today=Is(value,"TODAY")&&type.Equals("DATE",StringComparison.OrdinalIgnoreCase);
                            if(!(value.Kind=="string"&&value.Literal||integer||value.Value=="?"||today))return Reject();
                        }
                        else return Reject();
                        options.Add(new(option,value.Value,value.Kind,Span(s[optionStart..p])));
                    }
                    children.Add(Child(field,AblDataDeclarationKind.Field,start,p,fieldTargets) with {TypeName=type,Options=options.Count==0?null:options});Reserve();
                }
                if(fields.Count==0)return Reject();
                if(tableOptions.Any(o=>o.Kind=="LIKE")&&p!=s.Length-1)return Reject();
                var indexNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var hasPrimary=false;
                while(p<s.Length-1)
                {
                    var start=p;if(!Is(s[p++],"INDEX")||!Simple(p))return Reject();var index=s[p++].Value;
                    if(!indexNames.Add(index))return Reject();var options=new List<AblDataOption>();var flags=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if(p<s.Length-1&&(Is(s[p],"IS")||Is(s[p],"AS"))){p++;if(p>=s.Length-1||!(Is(s[p],"PRIMARY")||Is(s[p],"UNIQUE")))return Reject();}
                    while(p<s.Length-1&&(Is(s[p],"PRIMARY")||Is(s[p],"UNIQUE")))
                    {var flag=s[p++];if(!flags.Add(flag.Value))return Reject();options.Add(new(flag.Value.ToUpperInvariant(),"true","flag",Span([flag])));}
                    if(flags.Contains("PRIMARY")){if(hasPrimary)return Reject();hasPrimary=true;}
                    var indexFields=new List<AblDataIndexField>();var indexSeen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while(p<s.Length-1&&!Is(s[p],"INDEX"))
                    {
                        cancellation.ThrowIfCancellationRequested();var fieldStart=p;if(!Simple(p)||!fields.Contains(s[p].Value)||!indexSeen.Add(s[p].Value))return Reject();
                        var field=s[p++].Value;string? order=null;
                        if(p<s.Length-1&&(Is(s[p],"ASCENDING")||Is(s[p],"DESCENDING")))order=s[p++].Value.ToUpperInvariant();
                        indexFields.Add(new(field,order,Span(s[fieldStart..p])));
                        if(indexFields.Count>limits.MaxItems)throw new BudgetExceeded();
                    }
                    if(indexFields.Count==0)return Reject();
                    children.Add(Child(index,AblDataDeclarationKind.Index,start,p,indexFields.Select(f=>f.Name).ToList()) with {Options=options.Count==0?null:options,IndexFields=indexFields});Reserve();
                }
            }
            else
            {
                if(p>=s.Length-1||!Is(s[p++],"FOR"))return Reject();
                do{if(!Simple(p))return Reject();targets.Add(s[p++].Value);if(p>=s.Length-1||s[p].Kind!=",")break;p++;}while(true);
                if(targets.Count==0||targets.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=targets.Count)return Reject();
                var relationNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while(p<s.Length-1)
                {
                    var start=p;if(!Is(s[p++],"DATA-RELATION")||!Simple(p))return Reject();var relation=s[p++].Value;
                    if(!relationNames.Add(relation)||p>=s.Length-1||!Is(s[p++],"FOR")||!Simple(p))return Reject();var parent=s[p++].Value;
                    if(p>=s.Length-1||s[p++].Kind!=","||!Simple(p))return Reject();var child=s[p++].Value;
                    if(parent.Equals(child,StringComparison.OrdinalIgnoreCase)||!targets.Contains(parent,StringComparer.OrdinalIgnoreCase)||!targets.Contains(child,StringComparer.OrdinalIgnoreCase)
                        ||p>=s.Length-1||!Is(s[p++],"RELATION-FIELDS")||p>=s.Length-1||s[p++].Kind!="(")return Reject();
                    var pairs=new List<AblDataRelationPair>();var seenPairs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while(true)
                    {
                        cancellation.ThrowIfCancellationRequested();var pairStart=p;if(!Simple(p))return Reject();var parentField=s[p++].Value;
                        if(p>=s.Length-1||s[p++].Kind!=","||!Simple(p))return Reject();var childField=s[p++].Value;
                        if(!seenPairs.Add(parentField+"|"+childField))return Reject();pairs.Add(new(parentField,childField,Span(s[pairStart..p])));
                        if(pairs.Count>limits.MaxItems)throw new BudgetExceeded();
                        if(p>=s.Length-1)return Reject();if(s[p].Kind==")"){p++;break;}if(s[p++].Kind!=",")return Reject();
                    }
                    var options=new List<AblDataOption>();if(p<s.Length-1&&Is(s[p],"NESTED")){var nested=s[p++];options.Add(new("NESTED","true","flag",Span([nested])));}
                    children.Add(Child(relation,AblDataDeclarationKind.DataRelation,start,p,[parent,child]) with {RelationFields=pairs,Options=options.Count==0?null:options});Reserve();
                }
            }
            Reserve();Tick();_dataDeclarations.Add(new(id,name,kind,inClass?null:scope,owner,null,null,null,targets,location){Options=tableOptions.Count==0?null:tableOptions});
            foreach(var child in children){Tick();_dataDeclarations.Add(child);}
            Gap("STRUCT_TYPED_DATA_CONTEXT","Datos /7 tipados; opciones, indices y relaciones son sintaxis, no valores/constraints/runtime verificados.",location,true);
            return true;
        }
    }
}
