using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Reflection;
using Rag.Core;

internal static class DefinitionBudgetCases
{
    const string Question="¿Qué es Aurora?";
    const string Category="Aurora es un recubrimiento de ensayo.";
    internal static readonly string[] Details=["Aurora contiene pigmento azul.","Aurora incluye fibra vegetal.","Aurora tiene base acuosa."];
    internal static string Source= (Category+" "+string.Join(" ",Details)+" "+string.Concat(Enumerable.Repeat("Contexto de ensayo. ",60)))[..1020];
    internal static DocumentGeneration.PreparedSelection Prepared(int budget=6500,string? source=null,string question=Question)
    {
        source ??= Source;
        var location=new EvidenceLocation(0,Encoding.UTF8.GetByteCount(source),null);
        var hash=Wire.Hash(source);var evidence=new EvidenceRecord(Wire.Hash("own-budget-evidence"),"own-source","snapshot","profile",1,"own.md",hash,location,Support.Extraido,"Own fixture","fixture",DateTimeOffset.UnixEpoch,null,null,null,false);
        var segment=new DocumentSegment("segment",1,source,location,hash,evidence.Id);
        var cite=new DocumentContextCitation(new("corpus","own-source","snapshot","profile",1,true),new("C1","corpus","resource","own.md",segment,true,[1]),evidence);
        var input=JsonSerializer.Serialize(new{question,passages=new Dictionary<string,string>{{"C1.1",source}}});
        return new(input,[cite],Encoding.UTF8.GetByteCount(input),budget);
    }
    internal static int GroundingBytes(int count)
    {
        var instruction=(string)typeof(DocumentClaimGroundingReview).GetField("Instructions",BindingFlags.Static|BindingFlags.NonPublic)!.GetRawConstantValue()!;
        var claims=new[]{Category}.Concat(Details).Take(count).Select((t,i)=>new{id=i+1,text=t,quote=Source});
        var input=JsonSerializer.Serialize(new{question=Question,claims},new JsonSerializerOptions{Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        return Encoding.UTF8.GetByteCount(instruction)+Encoding.UTF8.GetByteCount(input);
    }
    internal static DocumentGeneration Generator(Fake transport,int budget=6500)=>new(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxOutputTokens:512,MaxPromptUtf8Bytes:budget),DocumentAnswerStyle.Synthesis,()=>transport);
    static readonly string[] GenericFacts=[Category,..Details,"Aurora es ficticia.","Aurora pertenece al ensayo."];
    internal static async Task Host(string root,int port)
    {
        var (ws,work,mode,_)=await EntityScenario.Seed(root);
        foreach(var name in new[]{"other.md","third.md"})File.Delete(Path.Combine(root,"input",name));
        File.WriteAllText(Path.Combine(root,"input/guide.md"),Source);
        await ws.SyncDocumentLibraryAsync("catalog",Path.Combine(root,"input"),new EntityScenario.Vectors());
        work.UseGeneration(new(style=>new DocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxOutputTokens:512,MaxPromptUtf8Bytes:6500),style,()=>new Fake(mode.Value=="refusal"?"reject":"supported")
            {OnDispose=f=>File.WriteAllText(Path.Combine(root,"calls-"+Guid.NewGuid().ToString("N")+".json"),Wire.Encode(f.Calls))}),()=>new("synthetic","fixture:latest",new string('a',64),"Synthetic budget fixture")));
        await EntityScenario.Host(root,port,work,mode);
    }
    internal static async Task Run(string root)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
        var fake=new Fake();using var generator=Generator(fake);
        var result=await generator.SelectAsync(Prepared(),Question,false,default);
        var diagnostic=result.Generation.GroundingBudgetRecovery;
        var measurements=new{sourceCharacters=Source.Length,sourceUtf8Bytes=Encoding.UTF8.GetByteCount(Source),budget=6500,categoryGroundingBytes=GroundingBytes(1),batchGroundingBytes=GroundingBytes(4),actualCalls=fake.Calls,diagnostic,state=result.Choice.State,retained=result.Choice.Claims?.Count??0};
        File.WriteAllText(Path.Combine(root,"measurements.json"),Wire.Encode(measurements));
        Check("fixture-crosses-only-joint-grounding-budget",GroundingBytes(1)<6500&&GroundingBytes(4)>6500&&fake.Calls.All(c=>c.Bytes<=6500));
        Check("mandatory-single-category-recheck",fake.GroundingCalls==1&&fake.Calls.Last().Items==1&&fake.Calls.Count==5);
        Check("only-reviewed-category-is-partial",result.Choice.State=="partial"&&result.Choice.Claims is {Count:1}&&result.Choice.Claims[0].Text==Category&&result.Choice.Narrative is null);
        Check("category-citation-and-full-quote-intact",result.Choice.Citations.SequenceEqual(["C1"])&&result.Choice.Claims![0].Citation=="C1"&&result.Choice.Claims[0].Quote==Source);
        Check("structured-budget-diagnostic-matches-measurements",diagnostic is {Failure:GroundingReviewFailure.PromptBudgetExceeded,ClaimCount:4,FallbackSupported:true}&&diagnostic.RequestUtf8Bytes==GroundingBytes(4)&&diagnostic.FallbackRequestUtf8Bytes==GroundingBytes(1));
        var encoded=Wire.Encode(diagnostic);Check("diagnostic-contains-no-source-question-path-or-claim",!encoded.Contains("Aurora")&&!encoded.Contains("own.md")&&!encoded.Contains("Contexto")&&!encoded.Contains("recubrimiento"));
        foreach(var mode in new[]{"reject","irrelevant","malformed"})
        {
            var f=new Fake(mode);using var g=Generator(f);var r=await g.SelectAsync(Prepared(),Question,false,default);
            Check("failed-category-recheck-abstains-"+mode,r.Choice.State=="unverified"&&r.Choice.Claims?.Count==0&&r.Choice.Citations.Count==0&&f.GroundingCalls==1&&r.Generation.GroundingBudgetRecovery?.FallbackSupported==false);
        }
        foreach(var mode in new[]{"reject","malformed"})
        {
            var f=new Fake(mode);using var g=Generator(f,16384);var r=await g.SelectAsync(Prepared(16384),Question,false,default);
            Check("joint-nonbudget-failure-does-not-retry-"+mode,r.Choice.State=="unverified"&&f.GroundingCalls==1&&f.Calls.Last().Items==4&&r.Generation.GroundingBudgetRecovery is null);
        }
        var noDetails=new Fake("no-details");using(var g=Generator(noDetails,3000))
        {var r=await g.SelectAsync(Prepared(3000),Question,false,default);Check("budget-without-added-details-does-not-retry",r.Choice.State=="unverified"&&noDetails.GroundingCalls==0&&r.Generation.GroundingBudgetRecovery is null);}
        var generic=new Fake("generic");using(var g=Generator(generic,4000))
        {
            var prepared=Prepared(4000,string.Join(" ",GenericFacts).PadRight(300,'x'),"Describe Aurora");
            var r=await g.SelectAsync(prepared,"Describe Aurora",false,default);
            File.WriteAllText(Path.Combine(root,"non-definition.json"),Wire.Encode(new{state=r.Choice.State,calls=generic.Calls}));
            Check("non-definition-over-the-joint-budget-is-reviewed-in-parts",r.Choice.State=="partial"&&r.Choice.Claims?.Count==6&&generic.GroundingCalls==2&&r.Generation.GroundingBudgetRecovery is null&&generic.Calls.All(c=>c.Bytes<=4000)&&generic.Calls.Where(c=>c.Kind=="grounding").Sum(c=>c.Items)==6);
        }
        var normal=new Fake();using(var g=Generator(normal,16384))
        {var r=await g.SelectAsync(Prepared(16384),Question,false,default);Check("normal-supported-batch-keeps-all-details",r.Choice.State=="answered"&&r.Choice.Claims?.Count==4&&normal.GroundingCalls==1&&r.Generation.GroundingBudgetRecovery is null);}
        using(var cts=new CancellationTokenSource())
        {
            var f=new Fake("cancel",cts);using var g=Generator(f);var threw=false;try{await g.SelectAsync(Prepared(),Question,false,cts.Token);}catch(OperationCanceledException){threw=true;}
            Check("cancellation-in-mandatory-recheck-propagates",threw&&f.GroundingCalls==1);
        }
        var error=new Fake("error");using(var g=Generator(error))
        {var threw=false;try{await g.SelectAsync(Prepared(),Question,false,default);}catch(InvalidOperationException e)when(e.Message=="Synthetic transport failure"){threw=true;}Check("transport-error-is-not-budget-or-success",threw&&error.GroundingCalls==1);}
        var called=false;var invalid=await DocumentClaimGroundingReview.ReviewAsync((a,b,c,d)=>{called=true;return Task.FromResult("{}");},Question,[],6500,default);
        Check("invalid-input-has-distinct-reason",invalid.Failure==GroundingReviewFailure.InvalidInput&&!called);
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,realModel=false}));Console.WriteLine($"PASS {checks.Count} definition budget checks");
    }
    internal sealed class Fake(string mode="supported", CancellationTokenSource? cancel=null):IDocumentChatTransport
    {
        internal List<Call> Calls=[];
        internal int GroundingCalls;
        internal Action<Fake>? OnDispose {get;init;}
        internal sealed record Call(string Kind,int Bytes,int Items);
        public Task<T> RunAsync<T>(Func<DocumentChat,CancellationToken,Task<T>> operation,CancellationToken token)=>operation(Chat,token);
        Task<string> Chat(string instruction,string input,JsonElement schema,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();using var doc=JsonDocument.Parse(input);var x=doc.RootElement;string kind;string output;
            if(x.TryGetProperty("passages",out _)){
                var details=x.TryGetProperty("definition",out _);kind=details?"details":"category";
                var proposed=details?(mode=="no-details"?[]:Details):mode=="generic"?GenericFacts:[Category];
                output=Wire.Encode(new{state=details?(mode=="no-details"?"insufficient":"partial"):mode=="generic"?"partial":"answered",claims=proposed.Select(t=>new{text=t,citation="C1.1"})});
            }else if(x.TryGetProperty("claims",out var claims)){
                var count=claims.GetArrayLength();var grounding=schema.GetProperty("properties").TryGetProperty("relevant",out _);kind=grounding?"grounding":"source-review";
                if(grounding)
                {
                    GroundingCalls++;Calls.Add(new(kind,Encoding.UTF8.GetByteCount(instruction)+Encoding.UTF8.GetByteCount(input),count));
                    if(mode=="cancel"){cancel!.Cancel();token.ThrowIfCancellationRequested();}
                    if(mode=="error")throw new InvalidOperationException("Synthetic transport failure");
                    if(mode=="reject")return Task.FromResult("{\"supported\":[],\"relevant\":[],\"complete\":false}");
                    if(mode=="irrelevant")return Task.FromResult("{\"supported\":[1],\"relevant\":[],\"complete\":false}");
                    if(mode=="malformed")return Task.FromResult("{}");
                    return Task.FromResult(Wire.Encode(new{supported=Enumerable.Range(1,count),relevant=Enumerable.Range(1,count),complete=true}));
                }
                output=Wire.Encode(new{supported=Enumerable.Range(1,count),coverage="complete"});
            }else{kind="narrative";output="{}";}
            Calls.Add(new(kind,Encoding.UTF8.GetByteCount(instruction)+Encoding.UTF8.GetByteCount(input),x.TryGetProperty("claims",out var c)?c.GetArrayLength():0));return Task.FromResult(output);
        }
        public void Dispose()=>OnDispose?.Invoke(this);
    }
}
