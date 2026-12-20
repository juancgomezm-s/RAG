using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Rag.Core;

internal sealed record AblAccumulatorClause(AblRuntimeSourceCitation Citation,long Offset,long Length);
internal sealed record AblAccumulatorForm(string Routine,string Dataset,string Rows,string RowKey,string ParentKey,
    string Value,string Destination,string Sum,string Normalized,AblAccumulatorClause Selection,
    AblAccumulatorClause Addition,AblAccumulatorClause Effect,AblAccumulatorClause Body);

// Source form only. No schema, activation, business name or runtime value is inferred here.
internal static class AblAccumulatorSource
{
    internal static AblAccumulatorForm? Read(byte[] source,string path)
    {
        if(source.Length is 0 or >65536)return null;
        var original=Encoding.Latin1.GetString(source);var text=new StringBuilder();
        var spans=new List<(int Start,int End,AblAnalyzer.Token Token)>();List<AblAnalyzer.Token> tokens=[];
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(source,"iso-8859-1",new(MaxFileBytes:65536,MaxTokens:10000),default,(ts,_,complete)=>
        {if(complete&&!ts.Any(t=>t.Kind is "directive" or "unsupported")){tokens=ts.ToList();foreach(var t in tokens){if(text.Length>0)text.Append(' ');int start=text.Length;text.Append(t.Kind=="string"?JsonSerializer.Serialize(t.Value):t.Value);spans.Add((start,text.Length,t));}}});
        if(!lexical.Complete||text.Length==0)return null;var normalized=text.ToString();
        const string name=@"[A-Za-z_][A-Za-z0-9_-]*", member=@"[A-Za-z_][A-Za-z0-9_-]*\.[A-Za-z_][A-Za-z0-9_-]*";
        var matches=Regex.Matches(normalized,@"PROCEDURE (?<routine>"+name+@") : DEFINE INPUT PARAMETER DATASET FOR (?<ds>"+name+@") \. DEFINE VARIABLE (?<sum>"+name+@") AS DECIMAL NO-UNDO \. (?<selection>FOR EACH (?<rows>"+name+@") WHERE (?<rowkey>"+member+@") = (?<parentkey>"+member+@") :) (?<addition>\k<sum> = \k<sum> \+ (?<value>"+member+@") \.) END \. (?<effect>(?<dest>"+member+@") = \k<sum> \.) END PROCEDURE \.",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        if(matches.Count!=1)return null;var m=matches[0];string G(string n)=>m.Groups[n].Value;
        var routine=G("routine");var rows=G("rows");var rowkey=G("rowkey");var parentkey=G("parentkey");var value=G("value");var dest=G("dest");
        if(!rowkey.Split('.')[0].Equals(rows,StringComparison.OrdinalIgnoreCase)||!value.Split('.')[0].Equals(rows,StringComparison.OrdinalIgnoreCase)
            ||!dest.Split('.')[0].Equals(parentkey.Split('.')[0],StringComparison.OrdinalIgnoreCase))return null;
        if(Enumerable.Range(0,Math.Max(0,tokens.Count-2)).Count(i=>tokens[i].Kind=="word"&&tokens[i].Value.Equals("PROCEDURE",StringComparison.OrdinalIgnoreCase)&&tokens[i+1].Value.Equals(routine,StringComparison.OrdinalIgnoreCase)&&tokens[i+2].Kind==":")!=1)return null;
        string Sha(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
        AblAccumulatorClause Clause(int start,int length){var ts=spans.Where(t=>t.Start>=start&&t.End<=start+length).ToList();Wire.Require(ts.Count>0&&ts[0].Start==start&&ts[^1].End==start+length,"Cláusula sin origen físico exacto.");var first=ts[0].Token.Start;var last=ts[^1].Token.End;var quote=original[first..last];return new(new(path,original.Take(first).Count(c=>c=='\n')+1,quote.Count(c=>c=='\n')+1,Sha(source),Sha(Encoding.Latin1.GetBytes(quote)),quote),first,last-first);}
        AblAccumulatorClause Group(string group){var g=m.Groups[group];return Clause(g.Index,g.Length);}
        return new(routine,G("ds"),rows,rowkey,parentkey,value,dest,G("sum"),normalized,Group("selection"),Group("addition"),Group("effect"),Clause(m.Index,m.Length));
    }
}
