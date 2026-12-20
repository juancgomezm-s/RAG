using System.Security.Cryptography;
using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblDatasetDeclarationOrigin(string Root,string ProjectionSha256,string Dataset,
    List<string> Tables,List<AblProjectedControlOriginSlice> Origins);

public sealed partial class Workspace
{
    internal AblDatasetDeclarationOrigin? ObservedDatasetDeclaration(string mapId,string root,string dataset)
    {
        byte[]? bytes=null;
        var a=AnalyzeProfileIncludeControlCore(mapId,root,new(MaxFileBytes:65536,MaxTokens:10000),new(MaxNodes:5000,MaxEdges:10000),default,(b,_)=>bytes=b);
        if(!a.Complete||!a.ProjectionComplete||bytes is null)return null;
        List<T> ts=[];List<EvidenceLocation> locations=[];
        var d=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,"iso-8859-1",new(MaxFileBytes:65536,MaxTokens:10000),default,(tokens,loc,complete)=>{if(complete){ts=tokens.ToList();locations=ts.Select(t=>loc(t.Start,t.End)).ToList();}});
        if(!d.Complete||ts.Any(t=>t.Kind is "directive" or "unsupported"))return null;
        bool Word(int i,string value)=>i<ts.Count&&ts[i].Kind=="word"&&ts[i].Value.Equals(value,StringComparison.OrdinalIgnoreCase);
        var starts=Enumerable.Range(0,ts.Count).Where(i=>Word(i,"DEFINE")&&Word(i+1,"DATASET")&&Word(i+2,dataset)).ToList();
        if(starts.Count!=1)return null;var start=starts[0];if(!Word(start+3,"FOR"))return null;
        int end=start+4;var tables=new List<string>();
        for(;;){if(end>=ts.Count||ts[end].Kind!="word"||!AblDynamicAnalyzer.Simple(ts[end].Value))return null;tables.Add(ts[end++].Value);if(end>=ts.Count)return null;if(ts[end].Kind!=",")break;end++;}
        if(tables.Count is <1 or >16||tables.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=tables.Count)return null;
        while(end<ts.Count&&ts[end].Kind!=".")end++;if(end==ts.Count)return null;
        var module=a.VirtualControl.Nodes.Single(n=>n.Kind=="Module");
        bool Global(int offset)=>a.VirtualControl.Nodes.Any(n=>n.Kind=="Statement"&&n.ScopeId==module.Id&&n.Header?.ByteOffset==locations[offset].ByteOffset);
        if(!Global(start))return null;
        var ranges=new List<(int Start,int End)>{(start,end)};
        foreach(var table in tables){var definitions=Enumerable.Range(0,ts.Count).Where(i=>Word(i,"DEFINE")&&Word(i+1,"TEMP-TABLE")&&Word(i+2,table)).ToList();
            if(definitions.Count!=1||!Global(definitions[0]))return null;var s=definitions[0];var e=s;while(e<ts.Count&&ts[e].Kind!=".")e++;if(e==ts.Count)return null;ranges.Add((s,e));}
        var origins=ranges.SelectMany(r=>a.MapVirtualRange(locations[r.Start].ByteOffset,locations[r.End].ByteOffset+locations[r.End].ByteLength-locations[r.Start].ByteOffset)).ToList();
        if(origins.Any(o=>o.Kind!="Source"||o.SourceUnitPath is null||o.SourceSha256 is null||o.SourceByteOffset is null))return null;
        return new(root,Convert.ToHexStringLower(SHA256.HashData(bytes)),dataset,tables,origins);
    }
}
