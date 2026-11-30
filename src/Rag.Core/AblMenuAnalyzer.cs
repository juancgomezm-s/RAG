using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

internal sealed class AblMenuAnalyzer(Snapshot snapshot,List<InventoryEntry> inventory,AblMenuLimits limits,CancellationToken cancellation)
{
    public const string Version="abl-menu/1";
    internal List<MenuDeclaration> Nodes {get;}=[];
    internal List<MenuCandidateEdge> Edges {get;}=[];
    internal List<MenuCoverageGap> Gaps {get;}=[];
    private bool Full => Nodes.Count+Edges.Count>=limits.MaxItems;
    private static bool Is(T t,string word)=>t.Kind=="word" && t.Value.Equals(word,StringComparison.OrdinalIgnoreCase);
    private static bool Name(T t)=>t.Kind=="word" && t.Value.Length is >0 and <=128 && (char.IsLetter(t.Value[0])||t.Value[0]=='_') && t.Value.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-');
    private List<string> Candidates(string? target)
    {
        if(target is null)return [];
        var path=target.Replace('\\','/');
        if(!Paths.SafeRelative(path)||path.Any(c=>":{}&*?".Contains(c)))return [];
        return inventory.Where(e=>e.Path.Equals(path,StringComparison.OrdinalIgnoreCase)||e.Path.EndsWith("/"+path,StringComparison.OrdinalIgnoreCase))
            .Select(e=>e.Path).Distinct().Order(StringComparer.Ordinal).Take(limits.MaxItems+1).ToList();
    }
    internal void Read(InventoryEntry entry)
    {
        if(Full){Gaps.Add(new("ITEM_BUDGET",entry.Path,null,null));return;}
        var local=new List<MenuDeclaration>();
        var parents=new Dictionary<string,string>();
        var handlers=new List<(string Id,string Item,string? Menu,EvidenceLocation Header,EvidenceLocation Body)>();
        MenuCitation Cite(EvidenceLocation loc)=>new(entry.Path,entry.Sha256!,loc);
        void Gap(string code,string? target,EvidenceLocation? loc)
        {
            if(Gaps.Count>=limits.MaxItems)return;
            Gaps.Add(Gaps.Count==limits.MaxItems-1 ? new("GAP_BUDGET",entry.Path,null,null)
                : new(code,entry.Path,target,loc is null?null:Cite(loc)));
        }
        var draft=new AblAnalyzer().AnalyzeWithTokens(snapshot,entry,new(MaxFileBytes:limits.MaxFileBytes,MaxTokens:100000,MaxReferences:limits.MaxItems),cancellation,
            (raw,locate,complete)=>
            {
                // Include arguments and directive text are never parsed as local declarations.
                var ts=new List<T>(); int brace=0;
                if(raw.Any(t=>t.Kind=="directive"))Gap("PREPROCESSOR_ACTIVITY_UNKNOWN",null,null);
                foreach(var t in raw)
                {
                    if(t.Kind=="{"){brace++;continue;}
                    if(t.Kind=="}"){brace--;continue;}
                    if(brace>0||t.Kind=="directive")continue;
                    ts.Add(t);
                }
                EvidenceLocation Span(int a,int b)=>locate(ts[a].Start,ts[b-1].End);
                int End(int a){while(a<ts.Count && ts[a].Kind!=".")a++;return a;}
                MenuDeclaration Add(string kind,string name,string? label,int a,int b)
                {
                    var span=Span(a,b);var node=new MenuDeclaration(Wire.Id(Version,entry.Path,kind,span.ByteOffset.ToString()),kind,name,label,Cite(span));
                    Nodes.Add(node);local.Add(node);return node;
                }
                for(var i=0;i<ts.Count;i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(Full){Gap("ITEM_BUDGET",null,null);break;}
                    if(Is(ts[i],"DEFINE") && i+2<ts.Count && (Is(ts[i+1],"MENU")||Is(ts[i+1],"SUB-MENU")) && Name(ts[i+2]))
                    {
                        var end=End(i);if(end==ts.Count){Gap("MENU_UNTERMINATED",ts[i+2].Value,Span(i,end));break;}
                        var parent=Add(Is(ts[i+1],"MENU")?"Menu":"SubMenu",ts[i+2].Value,null,i,i+3);
                        for(var j=i+3;j+1<end;j++)
                        {
                            if(Full){Gap("ITEM_BUDGET",null,null);break;}
                            if(!(Is(ts[j],"MENU-ITEM")||Is(ts[j],"SUB-MENU"))||!Name(ts[j+1]))continue;
                            string? label=null;var last=j+2;
                            if(last+1<end && Is(ts[last],"LABEL") && ts[last+1].Kind=="string" && ts[last+1].Literal){label=ts[last+1].Value;last+=2;}
                            var node=Add(Is(ts[j],"MENU-ITEM")?"MenuItem":"SubMenuReference",ts[j+1].Value,label,j,last);
                            parents[node.Id]=parent.Name;
                            if(!Full)Edges.Add(new("Contains",parent.Id,node.Id,node.Name,"TextualCandidate",[],[parent.Citation,node.Citation]));
                            j=last-1;
                        }
                        i=end;continue;
                    }
                    if(!Is(ts[i],"ON")||i+3>=ts.Count||!Is(ts[i+1],"CHOOSE")||!Is(ts[i+2],"OF"))continue;
                    var p=i+3;if(Is(ts[p],"MENU-ITEM"))p++;
                    if(p>=ts.Count||!Name(ts[p])){Gap("HANDLER_UNSUPPORTED",null,Span(i,Math.Min(ts.Count,p+1)));continue;}
                    var item=ts[p++].Value;string? menu=null;
                    if(p+2<ts.Count && Is(ts[p],"IN") && Is(ts[p+1],"MENU") && Name(ts[p+2])){menu=ts[p+2].Value;p+=3;}
                    if(p>=ts.Count)continue;
                    var bodyStart=p;int endBody;
                    if(Is(ts[p],"DO") && p+1<ts.Count && ts[p+1].Kind==":")
                    {
                        int depth=1;endBody=p+2;
                        for(;endBody<ts.Count;endBody++)
                        {
                            var t=ts[endBody];
                            if(Is(t,"ON")||Is(t,"PROCEDURE")||Is(t,"FUNCTION"))break;
                            if(Is(t,"DO")||Is(t,"REPEAT")||Is(t,"FOR"))
                            {
                                var k=endBody+1;while(k<ts.Count && ts[k].Kind is not ":" and not ".")k++;
                                if(k<ts.Count && ts[k].Kind==":")depth++;
                            }
                            if(Is(t,"END")){depth--;if(depth==0)break;}
                        }
                        if(endBody>=ts.Count||!Is(ts[endBody],"END")||endBody+1>=ts.Count||ts[endBody+1].Kind!=".")
                        {Gap("HANDLER_SCOPE_UNKNOWN",item,Span(i,Math.Min(endBody+1,ts.Count)));continue;}
                        endBody+=2;
                    }
                    else if(Is(ts[p],"RUN")){endBody=End(p);if(endBody==ts.Count){Gap("HANDLER_SCOPE_UNKNOWN",item,Span(i,endBody));continue;}endBody++;}
                    else {Gap("HANDLER_UNSUPPORTED",item,Span(i,p+1));continue;}
                    var handler=Add("Handler",item,null,i,bodyStart+1);
                    handlers.Add((handler.Id,item,menu,Span(i,bodyStart+1),Span(bodyStart,endBody)));
                    i=endBody-1;
                }
            });
        cancellation.ThrowIfCancellationRequested();
        if(!draft.Complete)Gap("LEXICAL_PARTIAL",null,null);
        foreach(var d in draft.Diagnostics.Where(d=>d.Code is "SOURCE_CHANGED" or "SOURCE_IO" or "BYTE_BUDGET" or "ENCODING_INVALID")) Gap(d.Code,null,d.Location);
        foreach(var r in draft.References)
        {
            if(r.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor)
                Gap(r.Kind==AblReferenceKind.Include?(Candidates(r.Target).Count==0?"INCLUDE_MISSING_IN_INVENTORY":"INCLUDE_NOT_EXPANDED"):"PREPROCESSOR_UNRESOLVED",r.Target,r.Location);
        }
        foreach(var h in handlers)
        {
            var matches=local.Where(n=>n.Kind=="MenuItem" && n.Name.Equals(h.Item,StringComparison.OrdinalIgnoreCase)
                && (h.Menu is null||parents[n.Id].Equals(h.Menu,StringComparison.OrdinalIgnoreCase))).ToList();
            if(matches.Count!=1)Gap(matches.Count==0?"MENU_ITEM_NOT_DECLARED":"MENU_ITEM_AMBIGUOUS",h.Item,h.Header);
            foreach(var n in matches)
                if(!Full)Edges.Add(new("Handles",n.Id,h.Id,h.Item,matches.Count==1?"TextualCandidate":"Ambiguous",[],[n.Citation,Cite(h.Header)]));
            foreach(var r in draft.References.Where(r=>r.Location.ByteOffset>=h.Body.ByteOffset && r.Location.ByteOffset+r.Location.ByteLength<=h.Body.ByteOffset+h.Body.ByteLength))
            {
                if(Full){Gap("ITEM_BUDGET",null,null);break;}
                if(r.Kind==AblReferenceKind.RunExternal)
                {
                    var candidates=Candidates(r.Target);var state=candidates.Count>1?"AmbiguousInventoryCandidates":candidates.Count==1?"InventoryCandidateOnly":"NoCandidateInInventory";
                    Edges.Add(new("RunsLiteral",h.Id,null,r.Target,state,candidates,[Cite(h.Header),Cite(r.Location)]));
                    if(candidates.Count!=1)Gap(state,r.Target,r.Location);
                }
                else if(r.Kind is AblReferenceKind.Dynamic or AblReferenceKind.RunUnbound)Gap("RUN_UNRESOLVED",r.Target,r.Location);
            }
        }
        foreach(var n in local.Where(n=>n.Kind=="SubMenuReference"))
        {
            var defs=local.Where(d=>d.Kind=="SubMenu"&&d.Name.Equals(n.Name,StringComparison.OrdinalIgnoreCase)).ToList();
            if(defs.Count!=1)Gap(defs.Count==0?"SUBMENU_DEFINITION_MISSING":"SUBMENU_AMBIGUOUS",n.Name,n.Citation.Location);
            foreach(var d in defs)if(!Full)Edges.Add(new("ReferencesSubMenu",n.Id,d.Id,n.Name,defs.Count==1?"TextualCandidate":"Ambiguous",[],[n.Citation,d.Citation]));
        }
        if(snapshot.Profile.ProPath is null)Gap("EFFECTIVE_PROPATH_UNKNOWN",null,null);
    }
}
