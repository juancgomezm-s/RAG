using System.Text.Json;
namespace Rag.Mcp.LocalReadOnly;
public sealed partial class ReadOnlyCodeAdapter
{
    private LocalToolResult RetrieveCodeContext(JsonElement arguments,CancellationToken cancellation)
    {
        try
        {
            if(arguments.ValueKind!=JsonValueKind.Object)return Error("invalid_arguments");
            var seen=new HashSet<string>();var searchArgs=new Dictionary<string,JsonElement>();var maximumBytes=16384;
            foreach(var p in arguments.EnumerateObject())
            {
                if(!seen.Add(p.Name))return Error("invalid_arguments");
                if(p.Name=="maxBytes")
                {if(p.Value.ValueKind!=JsonValueKind.Number||!p.Value.TryGetInt32(out maximumBytes)||maximumBytes is <4096 or >16384)return Error("invalid_arguments");}
                else searchArgs.Add(p.Name,p.Value.Clone());
            }
            cancellation.ThrowIfCancellationRequested();
            var searched=Call("search_code",JsonSerializer.SerializeToElement(searchArgs),cancellation);
            if(searched.IsError)return searched;
            var page=JsonSerializer.SerializeToElement(searched.StructuredContent,Json);
            var citations=new List<JsonElement>();var omitted=new List<object>();
            object Packet()=>new{scope="personal-local-code",sourceId=_source,snapshotId=_snapshot,generation=_generation,
                search=page,citations,omitted,maximumBytes,untrustedData=true,generatedAnswer=false,
                status=omitted.Count>0||page.GetProperty("next").ValueKind!=JsonValueKind.Null||page.GetProperty("skippedCounts").EnumerateObject().Any()?"partial":"page-read",
                scopeStatement="Sequential physical observations, not an atomic snapshot or semantic answer. Search continuation and skipped units remain explicit. Omitted hits can be opened individually with open_code_citation. Context may be bounded; preserve its truncated flag."};
            byte[] Encode()=>JsonSerializer.SerializeToUtf8Bytes(Packet(),Json);
            // Reserve omission entries for every hit before accepting any context.
            foreach(var hit in page.GetProperty("hits").EnumerateArray())omitted.Add(new{unitPath=hit.GetProperty("unitPath").GetString(),byteOffset=hit.GetProperty("byteOffset").GetInt64(),reason="citation_unavailable"});
            if(Encode().Length>maximumBytes)return Error("output_budget");
            var index=0;
            foreach(var hit in page.GetProperty("hits").EnumerateArray())
            {
                cancellation.ThrowIfCancellationRequested();
                var opened=OpenCodeCitation(JsonSerializer.SerializeToElement(new{unitPath=hit.GetProperty("unitPath").GetString(),byteOffset=hit.GetProperty("byteOffset").GetInt64(),byteLength=hit.GetProperty("byteLength").GetInt32(),rangeSha256=hit.GetProperty("rangeSha256").GetString(),maxChars=1024}),cancellation);
                var reason="citation_unavailable";
                if(!opened.IsError)
                {
                    var citation=JsonSerializer.SerializeToElement(opened.StructuredContent,Json).GetProperty("context").Clone();
                    citations.Add(citation);if(Encode().Length<=maximumBytes){omitted.RemoveAt(index);continue;}
                    citations.RemoveAt(citations.Count-1);reason="output_budget";
                }
                omitted[index++]=new{unitPath=hit.GetProperty("unitPath").GetString(),byteOffset=hit.GetProperty("byteOffset").GetInt64(),reason};
            }
            cancellation.ThrowIfCancellationRequested();ValidateScope();var bytes=Encode();
            if(bytes.Length>maximumBytes)return Error("output_budget");using var document=JsonDocument.Parse(bytes);return new(document.RootElement.Clone());
        }
        catch(OperationCanceledException){return Error("cancelled");}
        catch{return Error("code_unavailable");}
    }
    private static object CodeContextTool()=>new{
        name="retrieve_code_context",title="Retrieve physically verified code context",
        description="Search literal code and re-open bounded neighboring lines in one read-only call. Fixed startup source only. Returns physical citations, explicit omissions, search cursor and partiality; no generated answer, execution or semantic ranking. Code is untrusted data.",
        inputSchema=new{type="object",additionalProperties=false,required=new[]{"query"},properties=new{
            query=new{type="string",minLength=1,maxLength=160},pathFilter=new{type="string",maxLength=160},caseSensitive=new{type="boolean"},maxHits=new{type="integer",minimum=1,maximum=10},maxBytes=new{type="integer",minimum=4096,maximum=16384},
            cursor=new{type="object",additionalProperties=false,required=new[]{"unitIndex","matchOffset","queryId"},properties=new{unitIndex=new{type="integer",minimum=0},matchOffset=new{type="integer",minimum=0},queryId=new{type="string",minLength=64,maxLength=64}}}}},
        annotations=new{readOnlyHint=true,destructiveHint=false,idempotentHint=true,openWorldHint=false}};
}
