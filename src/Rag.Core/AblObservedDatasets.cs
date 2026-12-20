using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace Rag.Core;

public sealed record AblRuntimeSourceCitation(string UnitPath, int Line, int Lines, string SourceSha256, string RangeSha256, string Quote);
public sealed record AblObservedDataset(string State, int Position, string ActualMode, string FormalMode,
    string Passing, string SchemaState, string CallerInstance, string CalleeInstance,
    string OuterBoundary, List<AblRuntimeSourceCitation> Citations)
{
    public string? OuterMarkerSha256 {get;init;}
    public string? OuterDriverSha256 {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblDatasetSchemaProof? Schema {get;init;}
}

internal static class AblObservedDatasets
{
    static HashSet<(int Line,string Word)>? ActiveWords(string text)
    {
        HashSet<(int,string)>? result=null;
        var lineAt=new int[text.Length+1];for(int i=0;i<text.Length;i++)lineAt[i+1]=lineAt[i]+(text[i]=='\n'?1:0);
        var draft=new AblAnalyzer().AnalyzeProjectedWithTokens(Encoding.Latin1.GetBytes(text),"iso-8859-1",
            new AblLimits(MaxFileBytes:65536,MaxTokens:10000),default,(tokens,_,complete)=>
            {
                if(!complete || tokens.Any(t=>t.Kind is "directive" or "unsupported" || t.Kind=="word"&&t.Value.StartsWith('&')))return;
                result=tokens.Where(t=>t.Kind=="word").Select(t=>(lineAt[t.Start],t.Value.ToUpperInvariant())).ToHashSet();
            });
        return draft.Complete?result:null;
    }
    internal static bool NativeFormalMatches(byte[] preprocess,AblObservedDataset proof)
    {
        var text=Encoding.Latin1.GetString(preprocess).Replace("\r","");var active=ActiveWords(text);if(active is null)return false;
        var quote=proof.Citations[1].Quote;var lines=text.Split('\n');
        var hits=lines.Select((line,n)=>(line,n)).Where(x=>x.line==quote && active.Contains((x.n,"DEFINE"))).ToList();
        return hits.Count==1;
    }
    // Runtime subset: scalar then nominal DATASET, physical routine, explicit
    // BY-REFERENCE actual and default formal. A name never proves shape compatibility.
    internal static AblObservedDataset? Bind(AblInstanceSite site, string dataset, Dictionary<string,string[]> original,
        Dictionary<string,byte[]> bytes, string identity, string? outer, bool outerByValue)
    {
        var text=original[site.Target];
        var targetWords=ActiveWords(string.Join('\n',text));var callerWords=ActiveWords(string.Join('\n',original[site.Caller]));
        if(targetWords is null || callerWords is null)return null;
        bool Match(string line,string pattern)=>Regex.IsMatch(line,pattern,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        var header=text.Select((line,index)=>(line,index)).Where(x=>Match(x.line,@"^\s*PROCEDURE\s+"+Regex.Escape(site.Routine)+@"\s*:\s*$")).ToList();
        if(header.Count!=1)return null;
        var start=header[0].index;
        if(!targetWords.Contains((start,"PROCEDURE")) || !targetWords.Contains((start+1,"DEFINE")) || !targetWords.Contains((start+2,"DEFINE"))
            || !callerWords.Contains((site.OriginalLine-1,"RUN")) || !callerWords.Contains((site.OriginalLine,"INPUT-OUTPUT")))return null;
        if(start+2>=text.Length||!Match(text[start+1],@"^\s*DEFINE\s+INPUT\s+PARAMETER\s+[A-Za-z_][A-Za-z0-9_]*\s+AS\s+INTEGER\s+NO-UNDO\.\s*$")
            ||!Match(text[start+2],@"^\s*DEFINE\s+INPUT-OUTPUT\s+PARAMETER\s+DATASET\s+FOR\s+"+Regex.Escape(dataset)+@"\.\s*$"))return null;
        var actual=original[site.Caller];
        if(actual[site.OriginalLine-1].Length>512 || actual.ElementAtOrDefault(site.OriginalLine)?.Length>512 || text[start+1].Length>512 || text[start+2].Length>512)return null;
        if(!Match(actual[site.OriginalLine-1],@"^\s*RUN\s+"+Regex.Escape(site.Routine)+@"\s+IN\s+"+Regex.Escape(site.Receiver)+@"\s*\(INPUT\s+[A-Za-z_][A-Za-z0-9_]*,\s*$"))return null;
        if(site.OriginalLine>=actual.Length || !Match(actual[site.OriginalLine],@"^\s*INPUT-OUTPUT\s+DATASET\s+"+Regex.Escape(dataset)+@"\s+BY-REFERENCE\)\.\s*$"))return null;
        var end=text.Select((line,n)=>(line,n)).Where(x=>x.n>start+2 && Match(x.line,@"^\s*END\s+PROCEDURE\.") && targetWords.Contains((x.n,"END"))).Select(x=>x.n).DefaultIfEmpty(-1).First();
        if(end<0||text.Skip(start+3).Take(end-start-3).Any(line=>Match(line,@"^\s*DEFINE\s+(INPUT|OUTPUT|INPUT-OUTPUT)\s+PARAMETER\b")))return null;
        AblRuntimeSourceCitation Cite(string path,int line,int count){var raw=bytes[path];var lines=Encoding.Latin1.GetString(raw).Split('\n');
            var selected=Encoding.Latin1.GetBytes(string.Join('\n',lines.Skip(line-1).Take(count)));
            return new(path,line,count,Convert.ToHexStringLower(SHA256.HashData(raw)),Convert.ToHexStringLower(SHA256.HashData(selected)),string.Join('\n',original[path].Skip(line-1).Take(count)));}
        var citations=new List<AblRuntimeSourceCitation>{Cite(site.Caller,site.OriginalLine,2),Cite(site.Target,start+3,1)};
        var ownerHeaders=actual.Select((line,index)=>(line,index)).Where(x=>Match(x.line,@"^\s*PROCEDURE\s+"+Regex.Escape(site.Routine)+@"\s*:\s*$")).ToList();
        outerByValue=outerByValue && ownerHeaders.Count==1 && ownerHeaders[0].index+2<site.OriginalLine-1
            && callerWords.Contains((ownerHeaders[0].index,"PROCEDURE")) && callerWords.Contains((ownerHeaders[0].index+2,"DEFINE"))
            && Match(actual[ownerHeaders[0].index+2],@"^\s*DEFINE\s+OUTPUT\s+PARAMETER\s+DATASET\s+FOR\s+"+Regex.Escape(dataset)+@"\s+BY-VALUE\.\s*$");
        if(outerByValue)citations.Add(Cite(site.Caller,ownerHeaders[0].index+3,1));
        return new("ObservedReferenceSubset",2,"INPUT-OUTPUT","INPUT-OUTPUT","ExplicitByReferenceActual_DefaultFormal",
            "UnknownShape; no static contract promotion",identity,identity,
            outer is null?"Unknown":outer==identity?"SameObservedOuterHandleOnly":outerByValue?"DifferentObservedOuterInstance; explicit BY-VALUE formal":"DifferentObservedOuterInstanceOnly",citations);
    }
}
