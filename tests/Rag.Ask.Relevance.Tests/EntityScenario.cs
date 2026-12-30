using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Rag.Core;
using Rag.Web;

static class EntityScenario
{
    internal sealed class Mode { public string Value="working"; public int Calls; public List<string> Inputs=[]; }
    const string Detail="Su presentación contiene 20 sobres de ensayo.";
    const string Fact="Luminara es una bebida ficticia de cacao.";
    const string Source="Cola de otro apartado de ensayo.\nNo es una ficha del producto consultado.\nLUMINARA®\nLuminara es una bebida ficticia de cacao.\nSu\npresentación\ncontiene\n20 sobres\nde ensayo.\n- Uso: demostración\n- Origen: laboratorio\n\nNUBELIA®\nNubelia es otro producto ficticio y contiene 99 tabletas.\n";
    static readonly DocumentVectorSpace Space=new("synthetic-entity-support","fixture-1",2);
    internal static async Task Run(string[] args)
    {
        var root=Path.GetFullPath(args[1]);var (ws,work,mode,state)=await Seed(root,args[0]=="entity-indexed");
        typeof(LocalWorkbench).GetField("_generator",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(work,new DocumentGenerationConfiguration(style=>new DocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('b',64),TimeoutSeconds:10,MaxOutputTokens:512,MaxPromptUtf8Bytes:8192),style,()=>new Chat(mode)),()=>new("synthetic","fixture:latest",new string('b',64),"Synthetic")));
        if(args[0]=="entity-host"){await Host(root,int.Parse(args[2]),work,mode);return;}
        var checks=new List<object>();void Check(string n,bool pass){checks.Add(new{name=n,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+n);if(!pass)throw new Exception(n);}
        var result=await work.ProductSearchAsync("¿Qué es Luminara?",default);
        File.WriteAllText(Path.Combine(root,"answer.json"),Wire.Encode(result));File.WriteAllText(Path.Combine(root,"model-inputs.json"),Wire.Encode(mode.Inputs));
        Check("one-supported-generated-answer-not-three-passages",result.Answer==Fact&&result.Citations.Count==1&&result.Citations[0].UnitPath=="guide.md");
        Check("synthesis-reads-only-passages-that-name-the-product",mode.Inputs.Any(i=>i.Contains("passages")&&i.Contains("Nubelia",StringComparison.OrdinalIgnoreCase))&&mode.Inputs.All(i=>!i.Contains("mecanismo ficticio")&&!i.Contains("Neblina")));
        Check("mixed-first-passage-and-other-results-not-promoted-to-support",!result.Answer!.Contains("Nubelia")&&!result.Answer.Contains("99")&&result.Claims is {Count:1}&&result.Claims[0].Quote.Contains(Fact,StringComparison.Ordinal)&&!result.Claims[0].Quote.Contains("Nubelia")&&!result.Claims[0].Quote.Contains("engranaje"));
        mode.Value="mixed";var mixed=await work.ProductSearchAsync("Describe Luminara",default);Check("review-excludes-claims-from-mixed-passage-and-other-results",mixed.Answer==Fact&&mixed.Citations.Count==1&&mixed.Claims is {Count:1});mode.Value="overfull";var overfull=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("definition-rejects-overfull-provider-draft",overfull.Answer is null);mode.Value="misbound";var misbound=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("definition-rejects-wrong-entity-passage",misbound.Answer is null);mode.Value="generic";var beforeGeneric=mode.Calls;var generic=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("generic-notice-is-rejected-before-detail-selection",generic.Answer is null&&mode.Calls==beforeGeneric+1);mode.Value="details";var detailed=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("definition-keeps-independent-detail-with-own-literal-quote",detailed.Claims is {Count:2}&&detailed.Answer!.Contains(Detail)&&detailed.Claims.Any(c=>c.Quote.Contains(Detail)));
        mode.Value="overdetails";var oversizedDetails=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("over-budget-detail-batch-preserves-reviewed-definition",oversizedDetails.Answer==Fact&&oversizedDetails.Claims is {Count:1});
        mode.Value="duplicate";var duplicate=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("detail-paraphrase-with-terminal-punctuation-not-repeated",duplicate.Claims is {Count:2}&&duplicate.Claims.Count(c=>c.Text.TrimEnd('.')==Fact.TrimEnd('.'))==1);mode.Value="dropcategory";var restored=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("details-cannot-displace-independently-grounded-definition",restored.Answer!.Contains(Fact)&&restored.Answer.Contains(Detail)&&restored.Claims is {Count:2});mode.Value="badquote";var corrupt=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("invalid-details-review-preserves-only-verified-definition",corrupt.Claims is {Count:1}&&!corrupt.Answer!.Contains("20"));mode.Value="working";
        Check("raw-source-and-full-evidence-unchanged",work.Evidence(result.Citations[0].ResultId,result.Citations[0].Id,default).View.Text==Source);
        var store=new QuerySessionStore(state){EvidenceVisibility=work.QueryCitationVisibility};var session=store.Create("reader","Own synthetic query");store.BeginTurn(session.Id,"reader",false,new("entity-request-0001","¿Qué es Luminara?",null));var turn=store.FinishTurn(session.Id,"entity-request-0001","Completed",result,null);var preview=turn.Citations[0].Preview!;
        Check("focused-preview-keeps-name-not-previous-or-next-product",preview.Text.StartsWith("LUMINARA®",StringComparison.Ordinal)&&!preview.Text.Contains("NUBELIA")&&!preview.Text.Contains("Cola de otro"));
        Check("preview-is-literal-subrange-not-source-rewrite",Source.Contains(preview.Text,StringComparison.Ordinal)&&preview.PrefixOmitted&&preview.SuffixOmitted);
        var windows="## Inicio\r\nOtro texto.\r\n\r\n## Luminara\r\nDato\r\nverificable.\r\n\r\n## Siguiente\r\nNo unir.";
        var focused=PassagePreviews.Create(windows,"Luminara","guide.md")!;
        Check("CRLF-heading-boundaries-retain-a-literal-excerpt",focused.Text.StartsWith("## Luminara",StringComparison.Ordinal)&&!focused.Text.Contains("Siguiente")&&windows.Contains(focused.Text,StringComparison.Ordinal));
        var code="```abl\n  FIND FIRST Customer.\n```";Check("preview-preserves-code-and-non-document-formats",PassagePreviews.Create(code,"Customer","guide.md")!.Text==code&&PassagePreviews.Create("a,b\n1,2","a","data.csv") is null);
        await OllamaDiagnosticCases.Run(work,Check);
        foreach(var stateMode in new[]{"offline","timeout","mismatch","invalid","refusal"}){
            mode.Value=stateMode;var r=await work.ProductSearchAsync("¿Qué es Luminara?",default);File.WriteAllText(Path.Combine(root,stateMode+".json"),Wire.Encode(r));
            Check(stateMode+"-safe-supported-backup-without-answer",r.Answer is null&&r.Citations.Count==1&&r.Citations[0].UnitPath=="guide.md");
            if(stateMode!="refusal")Check(stateMode+"-diagnosis-not-secret-exception",r.Reason=="InferenceUnavailable"&&!r.Message.Contains("canary-secret")&&!r.Message.Contains("http://")&&r.Message.Contains(stateMode=="offline"?"no responde":stateMode=="timeout"?"agotó":stateMode=="mismatch"?"huella":"no válida"));
            else Check("refusal-is-not-a-provider-outage",r.Reason!="InferenceUnavailable");
        }
        mode.Value="working";var recovered=await work.ProductSearchAsync("¿Qué es Luminara?",default);Check("recovery-produces-answer-again",recovered.Answer==Fact);
        var advanced=await work.SearchWithSourcePagesAsync(new("¿Qué es Luminara?","hybrid",null),default);Check("advanced-retrieval-retains-original-ranking-contract",advanced.Citations.Count==3);
        Check("multi-topic-and-negation-not-narrowed",DocumentQuerySupport.SingleContentTerm("Luminara y Neblina") is null&&DocumentQuerySupport.SingleContentTerm("Luminara no") is null&&DocumentQuerySupport.SingleContentTerm("¿Qué dice el manual de Luminara?") is null);
        Check("accents-not-conflated",DocumentQuerySupport.SingleContentTerm("¿Qué es año?")=="año"&&DocumentQuerySupport.SingleContentTerm("¿Qué es ano?")=="ano");
        var none=await work.ProductSearchAsync("ZZXQVP planeta distante",default);Check("unknown-not-generated-from-nearest-documents",none.Answer is null&&none.Citations.All(c=>c.QueryWordMatch==false));
        var synonym=await work.ProductSearchAsync("Coche",default);Check("single-term-without-literal-anchor-keeps-semantic-candidates",synonym.Answer is null&&synonym.Citations.Count==3&&synonym.Citations.All(c=>c.QueryWordMatch==false));
        mode.Value="refusal";File.WriteAllText(Path.Combine(root,"input/conflict.md"),"# Contraste\nQué es Luminara: otra descripción ficticia incompatible; no hay conciliación.\n");await ws.SyncDocumentLibraryAsync("catalog",Path.Combine(root,"input"),new Vectors());
        var conflict=await work.ProductSearchAsync("¿Qué es Luminara?",default);File.WriteAllText(Path.Combine(root,"conflict.json"),Wire.Encode(conflict));Check("multiple-literal-supports-not-arbitrarily-reduced-to-first",conflict.Answer is null&&conflict.Citations.Any(c=>c.UnitPath=="guide.md")&&conflict.Citations.Any(c=>c.UnitPath=="conflict.md"));
        mode.Value="working";
        ws.SetDocumentLibraryAccess("catalog","guide.md",false);var denied=await work.ProductSearchAsync("Luminara",default);Check("revoked-source-not-in-response-or-preview",denied.Citations.All(c=>c.UnitPath!="guide.md")&&denied.Answer is null);
        Check("revoked-saved-preview-and-answer-withheld",store.Get(session.Id,"reader",false)!.Turns[0].Withheld);
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,realModel=false,calls=mode.Calls}));
    }
    internal static async Task<(Workspace,LocalWorkbench,Mode,string)> Seed(string root,bool indexed=false)
    {
if(Directory.Exists(root))throw new Exception("Fresh fixture required");
        var source=Path.Combine(root,"input");Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source,"guide.md"),Source);
        File.WriteAllText(Path.Combine(source,"other.md"),"# Otro tema\nQué es el engranaje: un mecanismo ficticio sin relación con la bebida.\n");
        File.WriteAllText(Path.Combine(source,"third.md"),"# Otro producto\nQué es el producto Neblina: información de otra ficha ficticia.\n");
        var state=Path.Combine(root,"state");var ws=new Workspace(state);if(indexed)ws.RegisterIndexedDocumentLibrary("catalog",source);await ws.SyncDocumentLibraryAsync("catalog",source,new Vectors());
        var profile=Path.Combine(root,"embedding.json");File.WriteAllText(profile,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",Space.Model,Space.Revision,2,VerifyModel:false)));
        var mode=new Mode();var work=new LocalWorkbench(state,null,profile,null,"catalog",false,null,null,null);
        typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(work,new DocumentEmbeddingConfiguration(Space,1,()=>new Vectors(),()=>new("synthetic",Space.Model,new string('a',64),"Synthetic")));
        return (ws,work,mode,state);
    }
    internal static async Task Baseline(string[] args)
    {
        var root=Path.GetFullPath(args[1]);var (_,work,_,_)=await Seed(root);
        var old=await work.ProductSearchAsync("¿Qué es Luminara?",default);File.WriteAllText(Path.Combine(root,"baseline.json"),Wire.Encode(old));
        if(old.Citations.Count!=1)throw new Exception("RED: irrelevant passages are presented beside the sole entity support");
    }
    internal sealed class Vectors:IDocumentEmbeddings { public DocumentVectorSpace Space=>EntityScenario.Space;public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> t,CancellationToken c)=>Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> t,CancellationToken c)=>EmbedDocumentsAsync(t,c);public void Dispose(){} }
    sealed class Chat(Mode mode):IDocumentChatTransport
    {
        public Task<T> RunAsync<T>(Func<DocumentChat,CancellationToken,Task<T>> op,CancellationToken c)=>op((instructions,input,schema,ct)=>{
            mode.Calls++;mode.Inputs.Add(input);
            if(mode.Value is "offline" or "timeout" or "mismatch" or "invalid")throw new DocumentInferenceException(mode.Value switch{"offline"=>"ProviderUnavailable","timeout"=>"ProviderTimeout","mismatch"=>"ModelIdentityRejected",_=>"InvalidProviderResponse"},"fixture","canary-secret http://private.invalid");
            using var d=JsonDocument.Parse(input);var x=d.RootElement;
            if(x.TryGetProperty("passages",out var passages)){
                var p=passages.EnumerateObject().FirstOrDefault(p=>p.Value.GetString()?.Contains(Fact)==true);
                if(mode.Value=="refusal"||p.Name is null||!x.GetProperty("question").GetString()!.Contains("Luminara",StringComparison.OrdinalIgnoreCase))return Task.FromResult("{\"state\":\"insufficient\",\"claims\":[]}");
                // The passages about something else are not in the context: a misbound claim talks about another entity and cites this one.
                var proposed=new List<object>{new{text=mode.Value=="generic"?"Luminara es un producto que no es un medicamento.":mode.Value=="misbound"?"El engranaje es un mecanismo ficticio.":Fact,citation=p.Name}};
                if(x.TryGetProperty("definition",out _)){proposed.Clear();if(mode.Value=="overdetails")for(var i=0;i<6;i++)proposed.Add(new{text=Detail,citation=p.Name});if(mode.Value=="duplicate"){proposed.Add(new{text=Fact.TrimEnd('.'),citation=p.Name});proposed.Add(new{text=Detail,citation=p.Name});}if(mode.Value is "details" or "badquote" or "dropcategory")proposed.Add(new{text=Detail,citation=p.Name});return Task.FromResult(Wire.Encode(new{state=proposed.Count>0?"partial":"insufficient",claims=proposed}));}
                if(mode.Value is "mixed" or "overfull"){
                    var within=passages.EnumerateObject().First(i=>i.Value.GetString()!.Contains("Nubelia es otro"));
                    proposed.Add(new{text="Nubelia es otro producto ficticio y contiene 99 tabletas.",citation=within.Name});
                    proposed.Add(new{text="El engranaje es un mecanismo ficticio.",citation=p.Name});
                }
                if(mode.Value=="overfull"){proposed.Add(new{text=Fact,citation=p.Name});proposed.Add(new{text=Fact,citation=p.Name});}
                return Task.FromResult(Wire.Encode(new{state="answered",claims=proposed}));
            }
            if(x.TryGetProperty("claims",out var claims)){
                var list=claims.EnumerateArray().Where(i=>(i.GetProperty("text").GetString()!.TrimEnd('.')==Fact.TrimEnd('.') || i.GetProperty("text").GetString()==Detail)).ToList();
                if(mode.Value=="dropcategory"&&list.Count>1&&schema.GetProperty("properties").TryGetProperty("relevant",out _))return Task.FromResult(Wire.Encode(new{supported=new[]{2},relevant=new[]{2},complete=false}));
                if(schema.GetProperty("properties").TryGetProperty("relevant",out _))return Task.FromResult(Wire.Encode(new{supported=list.Select(i=>i.GetProperty("id").GetInt32()),relevant=list.Select(i=>i.GetProperty("id").GetInt32()),complete=list.Count>0}));
                if(mode.Value=="badquote"&&list.Any(i=>i.GetProperty("text").GetString()==Detail))return Task.FromResult("{\"supported\":[{\"id\":1,\"evidence\":\"Presentación de veinte sobres.\"}],\"coverage\":\"complete\"}");
                var objects=schema.GetProperty("properties").GetProperty("supported").GetProperty("items").GetProperty("type").GetString()=="object";
                return Task.FromResult(objects?Wire.Encode(new{supported=list.Select(i=>new{id=i.GetProperty("id").GetInt32(),evidence=i.GetProperty("whole").GetBoolean()?"":i.GetProperty("text").GetString()==Detail?(mode.Value=="badquote"?"Presentación de veinte sobres.":Detail):Fact}),coverage=list.Count>0?"complete":"none"}):Wire.Encode(new{supported=list.Select(i=>i.GetProperty("id").GetInt32()),coverage=list.Count>0?"complete":"none"}));
            }
            return Task.FromResult("{\"state\":\"insufficient\",\"claims\":[]}");
        },c);
        public void Dispose(){}
    }
    internal static async Task Host(string root,int port,LocalWorkbench work,Mode mode,string revokePath="guide.md")
    {
        if(port is 5078 or 5079 or 5197 or 11434)throw new Exception("Reserved port");var b=WebApplication.CreateBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=b.Build();
        app.Use(async(h,next)=>{using var s=DocumentReaderScope.Enter(new(new HashSet<string>{"reader"}));try{await next();}catch(InvalidOperationException){h.Response.StatusCode=409;await h.Response.WriteAsJsonAsync(new{error="Fuente no disponible."});}});
        app.UseStaticFiles(new StaticFileOptions{FileProvider=new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot"))});
        var state=Path.Combine(root,"state");var settings=new ProductSettings{StateDirectory=state};settings.Overlay(new(){["--state"]=state});var ctx=new ProductContext{Workbench=work,Settings=settings,Authority="127.0.0.1:"+port,Port=port,Gate=new(1),IsAdmin=_=>false,CanContribute=_=>false,IdentityEnabled=false,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
        ProductEndpoints.Map(app,ctx);QuerySessionEndpoints.Map(app,work,new QuerySessionStore(state),ctx.Authority,ctx.Gate,_=>false);VisualEvidenceEndpoints.MapReadOnly(app,work);app.MapGet("/api/identity",()=>new{enabled=false});app.MapGet("/api/evidence/{r}/{e}",(string r,string e)=>work.Evidence(r,e,default).View);
        app.MapPost("/test/mode/{value}",(string value)=>{if(value is not ("working" or "offline" or "refusal"))return Results.BadRequest();mode.Value=value;return Results.Ok();});
        app.MapPost("/test/revoke",()=>{new Workspace(state).SetDocumentLibraryAccess("catalog",revokePath,false);return Results.Ok();});await app.RunAsync();
    }
}
