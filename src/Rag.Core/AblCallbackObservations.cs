using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Rag.Core;

public sealed record AblObservedCallback(string State,string Routine,int ParentDispatchTraceLine,int NativeEntryTraceLine,
    int NativeReturnTraceLine,int NativeCallerLine,int? OriginalInvocationLine,string ParentKeyCommitment,
    int Terms,string TotalCommitment,AblRuntimeSourceCitation Body,List<AblInstanceStage> Stages,string TriggerState)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblCallbackExplanation? Explanation {get;init;}
}
public sealed record AblCallbackClaim(string Kind,string Text,AblRuntimeSourceCitation Source,List<AblInstanceStage> Stages)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblEffectiveFieldPair>? MapPairs {get;init;}
}
public sealed record AblCallbackExplanation(string State,List<AblCallbackClaim> Claims,string Boundary);

internal static class AblCallbackObservations
{
    static readonly Regex Event=new(@"\bRAGCB\s+RAGCB\|(?<value>.+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static void Need(bool v)=>Wire.Require(v,"Callback/acumulación no acreditados: cuerpo, padre, instancia, términos o retorno incompatibles.");
    static string Sha(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
    internal static List<AblObservedCallback> Read(AblObservedCall call,AblInstanceSite site,byte[] source,byte[] executed,byte[] trace,Func<string,string> identity)
    {
        var schema=call.Instance!.Dataset!.Schema;Need(schema?.State=="CompatibleNativeCompiledSchema");
        var original=Encoding.Latin1.GetString(source);string normalized="";List<AblAnalyzer.Token> sourceTokens=[];
        var normalizedTokens=new List<(int Start,int End,AblAnalyzer.Token Token)>();
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(source,"iso-8859-1",new(MaxFileBytes:65536,MaxTokens:10000),default,(tokens,_,complete)=>
        {if(complete&&!tokens.Any(t=>t.Kind is "directive" or "unsupported")){sourceTokens=tokens.ToList();var text=new StringBuilder();foreach(var token in sourceTokens){if(text.Length>0)text.Append(' ');var start=text.Length;text.Append(token.Kind=="string"?JsonSerializer.Serialize(token.Value):token.Value);normalizedTokens.Add((start,text.Length,token));}normalized=text.ToString();}});
        Need(lexical.Complete&&normalized.Length>0);
        const string name=@"[A-Za-z_][A-Za-z0-9_-]*";const string member=@"[A-Za-z_][A-Za-z0-9_-]*\.[A-Za-z_][A-Za-z0-9_-]*";
        var rule=Regex.Matches(normalized,@"PROCEDURE (?<routine>"+name+@") : DEFINE INPUT PARAMETER DATASET FOR (?<ds>"+name+@") \. DEFINE VARIABLE (?<sum>"+name+@") AS DECIMAL NO-UNDO \. (?<selection>FOR EACH (?<rows>"+name+@") WHERE (?<rowkey>"+member+@") = (?<parentkey>"+member+@") :) (?<addition>\k<sum> = \k<sum> \+ (?<value>"+member+@") \.) END \. (?<effect>(?<dest>"+member+@") = \k<sum> \.) END PROCEDURE \.",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100));
        Need(rule.Count==1);var m=rule[0];string G(string n)=>m.Groups[n].Value;
        var routine=G("routine");var rows=G("rows");var rowkey=G("rowkey");var parentkey=G("parentkey");var value=G("value");var dest=G("dest");var ds=G("ds");var sum=G("sum");
        var parent=parentkey.Split('.')[0];
        AblRuntimeSourceCitation Clause(string group){var g=m.Groups[group];var ts=normalizedTokens.Where(t=>t.Start>=g.Index&&t.End<=g.Index+g.Length).ToList();Need(ts.Count>0&&ts[0].Start==g.Index&&ts[^1].End==g.Index+g.Length);var excerpt=original[ts[0].Token.Start..ts[^1].Token.End];return new(site.Target,original.Take(ts[0].Token.Start).Count(c=>c=='\n')+1,excerpt.Count(c=>c=='\n')+1,Sha(source),Sha(Encoding.Latin1.GetBytes(excerpt)),excerpt);}
        Need(rowkey.Split('.')[0].Equals(rows,StringComparison.OrdinalIgnoreCase)&&value.Split('.')[0].Equals(rows,StringComparison.OrdinalIgnoreCase)&&dest.Split('.')[0].Equals(parent,StringComparison.OrdinalIgnoreCase));
        AblNativeField Field(string reference){var p=reference.Split('.');var buffers=schema!.Buffers.Where(b=>b.Name.Equals(p[0],StringComparison.OrdinalIgnoreCase)).ToList();Need(buffers.Count==1);var fields=buffers[0].Fields.Where(f=>f.Name.Equals(p[1],StringComparison.OrdinalIgnoreCase)&&f.Extent==0).ToList();Need(fields.Count==1);return fields[0];}
        Need(Field(value).Type=="DECIMAL"&&Field(dest).Type=="DECIMAL"&&Field(rowkey).Type==Field(parentkey).Type);
        Need(Regex.Matches(normalized,"GET-BUFFER-HANDLE \\( "+Regex.Escape(JsonSerializer.Serialize(rows))+" \\) : SET-CALLBACK-PROCEDURE \\( \"AFTER-FILL\" , "+Regex.Escape(JsonSerializer.Serialize(routine))+" , THIS-PROCEDURE \\) \\.",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(100)).Count==1);
        var actual=Encoding.Latin1.GetString(executed).Replace("\r","").Split('\n');
        string Prefix(string phase)=>"LOG-MANAGER:WRITE-MESSAGE(\"RAGCB|"+phase+"|\" + STRING(THIS-PROCEDURE) + \"|\" + STRING(DATASET "+ds+":HANDLE) + \"|\" + STRING("+parentkey+")";
        Need(actual.Count(l=>l.Trim()==Prefix("enter")+",\"RAGCB\").")==1&&actual.Count(l=>l.Trim()==Prefix("effect")+" + \"|\" + STRING("+dest+"),\"RAGCB\").")==1);
        var termLines=actual.Where(l=>l.TrimStart().StartsWith(Prefix("term"),StringComparison.Ordinal)).ToList();Need(termLines.Count==1);
        var rowToken=Regex.Match(termLines[0],Regex.Escape(Prefix("term")+" + \"|\" + STRING("+rowkey+") + \"|\" + STRING(")+"(?<field>"+member+")"+Regex.Escape(") + \"|\" + STRING("+value+") + \"|\" + STRING("+sum+"),\"RAGCB\")."),RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        Need(rowToken.Success&&rowToken.Groups["field"].Value.Split('.')[0].Equals(rows,StringComparison.OrdinalIgnoreCase));_=Field(rowToken.Groups["field"].Value);
        var rawLines=new UTF8Encoding(false,true).GetString(trace).Split('\n');var lines=rawLines.Select(l=>l.TrimEnd('\r')).ToArray();
        var entryPattern=new Regex(@"\b4GLTRACE\s+Run "+Regex.Escape(routine)+@" PERSIST \["+Regex.Escape(site.Routine)+" - "+Regex.Escape(site.Target)+@" @ -1\]$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var returnPattern=new Regex(@"\b4GLTRACE\s+Return from "+Regex.Escape(routine)+@" \["+Regex.Escape(site.Target)+@"\]$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var begin=call.Instance.Stages.Single(s=>s.Kind=="CalleeEntry").TraceLine;var end=call.Instance.Stages.Single(s=>s.Kind=="NativeReturn").TraceLine-1;
        var result=new List<AblObservedCallback>();var consumed=new HashSet<int>();
        for(int i=begin;i<end;i++)if(entryPattern.IsMatch(lines[i])){
            int nativeEntry=i;Need(i+1<end);var enter=Event.Match(lines[++i]);Need(enter.Success);var key=enter.Groups["value"].Value.Split('|');Need(key.Length==4&&key[0]=="enter"&&identity(key[1])==call.Instance.ReceiverInstance&&identity(key[2])==call.Instance.DatasetInstance);consumed.Add(i);
            decimal total=0;var terms=new HashSet<string>(StringComparer.Ordinal);var eventIndices=new List<int>{nativeEntry,i};
            while(i+1<end&&Event.Match(lines[i+1]) is {Success:true} term&&term.Groups["value"].Value.StartsWith("term|",StringComparison.Ordinal)){
                var f=term.Groups["value"].Value.Split('|');Need(f.Length==8&&f[1]==key[1]&&f[2]==key[2]&&f[3]==key[3]&&f[4]==key[3]&&terms.Count<256&&terms.Add(f[5]));
                decimal input=0,observed=0;
                Need(decimal.TryParse(f[6],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out input)&&decimal.TryParse(f[7],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out observed)&&total+input==observed);total=observed;consumed.Add(++i);eventIndices.Add(i);
            }
            Need(i+2<end);var effect=Event.Match(lines[++i]);Need(effect.Success);var output=effect.Groups["value"].Value.Split('|');Need(output.Length==5&&output[0]=="effect"&&output[1]==key[1]&&output[2]==key[2]&&output[3]==key[3]&&decimal.TryParse(output[4],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var final)&&final==total);consumed.Add(i);eventIndices.Add(i);
            Need(returnPattern.IsMatch(lines[++i]));eventIndices.Add(i);
            var headers=Enumerable.Range(0,sourceTokens.Count-2).Where(n=>sourceTokens[n].Kind=="word"&&sourceTokens[n].Value.Equals("PROCEDURE",StringComparison.OrdinalIgnoreCase)&&sourceTokens[n+1].Value==routine&&sourceTokens[n+2].Kind==":").ToList();Need(headers.Count==1);
            var closing=Enumerable.Range(headers[0]+3,sourceTokens.Count-headers[0]-5).Where(n=>sourceTokens[n].Value.Equals("END",StringComparison.OrdinalIgnoreCase)&&sourceTokens[n+1].Value.Equals("PROCEDURE",StringComparison.OrdinalIgnoreCase)&&sourceTokens[n+2].Kind==".").First();
            var first=sourceTokens[headers[0]].Start;var last=sourceTokens[closing+2].End;
            var line=original.Take(first).Count(c=>c=='\n')+1;var excerpt=original[first..last];var body=new AblRuntimeSourceCitation(site.Target,line,excerpt.Count(c=>c=='\n')+1,Sha(source),Sha(Encoding.Latin1.GetBytes(excerpt)),excerpt);
            AblInstanceStage Stage(int n){long offset=0;for(int x=0;x<n;x++)offset+=Encoding.UTF8.GetByteCount(rawLines[x])+1;return new("CallbackObserved",n+1,offset,Encoding.UTF8.GetByteCount(lines[n]),Sha(Encoding.UTF8.GetBytes(lines[n])));}
            var stages=eventIndices.Select(Stage).ToList();var operand=value.Split('.');
            var maps=schema!.SourceMaps.Where(b=>b.Buffer.Equals(operand[0],StringComparison.OrdinalIgnoreCase)).SelectMany(b=>b.Pairs).Where(p=>p.Field.Equals(operand[1],StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            var claims=new List<AblCallbackClaim>{
                new("ParentSelection",$"En esta llamada se observaron {terms.Count} términos de {rows} seleccionados con {rowkey} = {parentkey}.",Clause("selection"),stages),
                new("DirectFieldAddition",$"Cada término se sumó directamente desde {value} al acumulador {sum}.",Clause("addition"),stages),
                new("TemporaryEffect",$"El acumulado se asignó a {dest} dentro de la tabla temporal.",Clause("effect"),stages),
                new("EffectiveMap",maps.Count==1?$"El mapa efectivo de esta instancia relaciona {value} con {maps[0].SourceTable}.{maps[0].SourceField}.":$"No se acredita un origen físico único para {value}.",Clause("addition"),schema.Stages){MapPairs=maps}};
            result.Add(new("ObservedTemporaryAccumulatorWithinParent",routine,call.TraceLine,nativeEntry+1,i+1,-1,null,Wire.Hash(call.Instance.ExecutionId+"|"+key[3]),terms.Count,
                Wire.Hash(total.ToString(CultureInfo.InvariantCulture)),body,stages,"AFTER-FILL registration is source evidence; event-dispatch mechanism not inferred from registration")
                {Explanation=new("ObservedOnly; not a general rule",claims,"Síntesis determinista de esta ejecución instrumentada, no una respuesta generada en Consulta. El mapa no prueba lectura física ni el registro prueba activación. No se infieren otros pedidos, caminos o totales.")});
        }
        Need(Enumerable.Range(begin,Math.Max(0,end-begin)).Where(n=>Event.IsMatch(lines[n])).All(consumed.Contains));
        return result;
    }
}
