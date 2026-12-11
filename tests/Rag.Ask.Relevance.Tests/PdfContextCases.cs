using System.Reflection;
using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

// Own source and simulated extraction/chat. No claim of Docling or semantic-model quality.
internal static class PdfContextCases
{
    internal const string Question="¿Qué es Aurora?";
    internal const string PageOne="Aurora\n• Bebida de cacao.\n• En polvo.\nNubelia\n• Añade vainilla.\n• Para frío.";
    const string PageTwo="Aurora contiene avena.";
    const string Category="Aurora es una bebida de cacao.";
    static string Hash(string value)=>Wire.Hash(value);
    static DocumentContextCitation Citation(string text,int page,string version="v1",bool pdf=true)
    {
        var location=new EvidenceLocation(0,Encoding.UTF8.GetByteCount(text),null){PdfPage=pdf?page:null};
        var evidence=new EvidenceRecord(Hash("evidence-"+version+page),"own-source",version,"own-profile",1,pdf?"catalog.pdf":"fields.md",Hash(version),location,Support.Extraido,"Own PDF fixture","fixture",DateTimeOffset.UnixEpoch,null,null,null,false);
        var native=pdf?PdfBindingCases.Cite(text):null;
        var segment=new DocumentSegment("segment-"+page,1,text,location,Hash(text),evidence.Id){PdfStructure=native?.Fragment.Segment.PdfStructure};
        var cite=new DocumentContextCitation(new("own-corpus","own-source",version,"own-profile",1,true),new("C"+page,"own-corpus","own-resource",evidence.UnitPath,segment,true,[page]),evidence){SourcePdfPage=native is null?null:native.SourcePdfPage! with {Page=page}};
        return cite with {PdfSourceStamp=DocumentPdfLiteralBinding.Stamp(cite)};
    }
    internal static DocumentHybridContextReport Context(string question=Question,string? second=PageTwo,string first=PageOne,string version="v1",bool pdf=true)
    {
        var citations=new List<DocumentContextCitation>{Citation(first,1,version,pdf)};if(second is not null)citations.Add(Citation(second,2,version,pdf));
        var corpora=new List<DocumentContextCorpus>{citations[0].Corpus};
        var anchors=citations.Select((c,i)=>new DocumentContextAnchor(i+1,c.Corpus.ResultId,c.Fragment.ResourceId,c.Fragment.Segment.Id,["aurora"])).ToList();
        var context=new DocumentContextReport(corpora,["aurora"],citations.Count,citations.Count,0,1,citations.Sum(c=>Encoding.UTF8.GetByteCount(c.Fragment.Segment.Text)),false,anchors,citations.Select(c=>c.Fragment).ToList(),[],"Own synthetic context");
        var search=new DocumentHybridReport("fixture",Hash("index"),Hash(question),corpora,new("fixture","v1",2),question,DocumentHybridMode.Hybrid,"all",["aurora"],20,20,10,0,citations.Count,citations.Count,0,[],[],citations.Count,citations.Count,[],false);
        return new(search,context,citations,false,Hash("context"),0,1,24,32768);
    }
    static Dictionary<string,string> Passages(DocumentGeneration.PreparedSelection p)=>JsonDocument.Parse(p.Input).RootElement.GetProperty("passages").EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value.GetString()!);
    static DocumentGeneration Generator(Fake fake,int budget=8192)=>new(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxPromptUtf8Bytes:budget),DocumentAnswerStyle.Synthesis,()=>fake);
    internal static async Task Run(string root)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
        var checks=new List<object>();void Check(string n,bool p){checks.Add(new{name=n,pass=p});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!p)throw new Exception(n);}
        var fake=new Fake();using var g=Generator(fake);var context=Context();var prepared=g.PrepareSelection(context,default);var passages=Passages(prepared);
        File.WriteAllText(Path.Combine(root,"prepared.json"),Wire.Encode(new{prepared.Input,prepared.Utf8Bytes,citations=prepared.Citations.Select(c=>new{c.Fragment.CitationId,c.Evidence.Id,c.Evidence.SnapshotId,c.Evidence.SourceSha256,c.Evidence.Location.PdfPage})}));
        Check("RED: title and already-retrieved second page must reach generation",passages.Values.Any(x=>x.Contains("Aurora")&&x.Contains("Bebida de cacao")&&x.Contains("En polvo"))&&passages.Values.Any(x=>x==PageTwo));
        Check("neighbor-not-in-focused-page",passages.Values.All(x=>!x.Contains("Nubelia")&&!x.Contains("vainilla")&&!x.Contains("frío")));
        Check("stable-passage-to-page-identities",passages.Keys.SequenceEqual(["C1.1","C2.1"])&&prepared.Citations.SequenceEqual(context.Citations));
        Check("original-page-bytes-unmodified",context.Citations[0].Fragment.Segment.Text==PageOne&&context.Citations[0].Fragment.Segment.Sha256==Hash(PageOne));
        foreach(var title in new[]{"nubelia","- nubelia"})
        {
            var page="Aurora\n• Bebida de cacao.\n• En polvo\ncon envase azul de demostración.\n"+title+"\n• Contiene vainilla.\n• Se sirve fría.";
            var boundary=g.PrepareSelection(Context(first:page),default);File.WriteAllText(Path.Combine(root,"boundary-"+(title.StartsWith("-")?"dash":"lower")+".json"),Wire.Encode(new{boundary.Input}));
            Check("lower-or-dash-heading-does-not-borrow-neighbor-"+title,Passages(boundary)["C1.1"].Contains("con envase azul de demostración.")&&!Passages(boundary)["C1.1"].Contains("vainilla")&&!Passages(boundary)["C1.1"].Contains("nubelia"));
        }
        var punctuated=g.PrepareSelection(Context(first:PageOne.Replace("Nubelia","Nubelia.",StringComparison.Ordinal)),default);
        Check("existing-uppercase-boundary-with-punctuation-preserved",!Passages(punctuated)["C1.1"].Contains("vainilla"));
        var continuation=g.PrepareSelection(Context(first:"Aurora\n• Bebida de cacao.\n• En polvo\ncon envase azul de demostración.\n• Contiene avena.",second:null),default);
        Check("terminated-continuation-before-next-bullet-remains-in-own-block",Passages(continuation)["C1.1"].Contains("con envase azul de demostración.")&&Passages(continuation)["C1.1"].Contains("Contiene avena."));
        var single=g.PrepareSelection(Context(second:null),default);Check("page-one-alone-keeps-literal-title-and-own-bullets",Passages(single).Values.Single()=="Aurora • Bebida de cacao. • En polvo."&&single.Citations.Count==1);
        var two=g.PrepareSelection(Context(second:"Aurora\n• Contiene avena.\n• Envase de ensayo.\nNubelia\n• Contiene cobre.\n• En tabletas."),default);
        Check("two-matching-pages-both-focused-not-arbitrary-first",Passages(two).Count==2&&Passages(two).Values.All(x=>x.StartsWith("Aurora ")&&!x.Contains("Nubelia")&&!x.Contains("cobre")));
        var repeated=g.PrepareSelection(Context(second:null,first:PageOne+"\n\nAurora\n• Presentación de ensayo.\n• Envase azul."),default);
        Check("two-matching-blocks-on-one-page-have-distinct-ids",Passages(repeated).Count==2&&Passages(repeated).Keys.SequenceEqual(["C1.1","C1.2"])&&Passages(repeated)["C1.2"].Contains("Envase azul"));
        var competition=g.PrepareSelection(Context("Compara Aurora y Nubelia"),default);
        Check("comparison-keeps-competing-products-and-other-page",Passages(competition).Values.Any(x=>x.Contains("Nubelia"))&&Passages(competition).Values.Contains(PageTwo));
        var procedure=g.PrepareSelection(Context("¿Cómo puedo preparar Aurora?"),default);
        Check("procedure-keeps-normal-page-route",Passages(procedure)["C1.1"].Contains("Nubelia")&&Passages(procedure).Values.Contains(PageTwo));
        var fields=g.PrepareSelection(Context("Compara los pasajes de campo_a y los de campo_b",null,"- `campo_a`: Texto A.\n\n- `campo_b`: Texto B.\n\n- `campo_c`: No pedido.",pdf:false),default);
        Check("field-comparison-contract-retained",Passages(fields).Count==2&&Passages(fields).Values.Any(x=>x.StartsWith("- `campo_a`:"))&&Passages(fields).Values.Any(x=>x.StartsWith("- `campo_b`:"))&&Passages(fields).Values.All(x=>!x.Contains("campo_c")));
        var notNamed=g.PrepareSelection(Context("¿Qué es AuroraPlus?",null),default);
        Check("title-substring-does-not-select-wrong-entity",Passages(notNamed).Values.Single().Contains("Nubelia"));
        var changed=Context(version:"v2");var versioned=g.PrepareSelection(changed,default);
        Check("version-not-rebound-to-another-snapshot",versioned.Citations.All(c=>c.Evidence.SnapshotId=="v2")&&versioned.Citations.All(c=>!context.Citations.Any(a=>a.Evidence.Id==c.Evidence.Id)));
        var selected=await g.SelectAsync(prepared,Question,false,default);File.WriteAllText(Path.Combine(root,"selection.json"),Wire.Encode(selected.Choice));
        Check("selection-uses-category-and-second-page-detail",selected.Choice.Claims is {Count:3}&&selected.Choice.Claims.Any(c=>c.Text==PageTwo&&c.Citation=="C2"&&c.Quote==PageTwo)&&selected.Choice.Claims.Any(c=>c.Text==Category&&c.Citation=="C1"&&c.Quote==passages["C1.1"]));
        Check("detail-input-receives-both-page-identities",fake.Inputs.Any(x=>x.Contains("definition")&&x.Contains("C1.1")&&x.Contains("C2.1")));
        var neighbor=await g.SelectAsync(g.PrepareSelection(Context(second:"Nubelia contiene vainilla."),default),Question,false,default);
        Check("retrieved-neighbor-is-not-promoted-to-definition-support",neighbor.Choice.Claims is {Count:2}&&neighbor.Choice.Citations.SequenceEqual(["C1"])&&neighbor.Choice.Claims.All(c=>!c.Text.Contains("Nubelia")&&!c.Text.Contains("vainilla")));
        var large=Context(second:PageTwo+new string('x',6000));var boundedFake=new Fake();using var bounded=Generator(boundedFake,4096);var limited=bounded.PrepareSelection(large,default);
        File.WriteAllText(Path.Combine(root,"limited.json"),Wire.Encode(new{limited.Input,limited.Utf8Bytes,citations=limited.Citations.Select(c=>c.Fragment.CitationId)}));
        using(var json=JsonDocument.Parse(limited.Input))Check("budget-omission-explicit-not-delivered-citation",limited.Citations.Count==1&&Passages(limited).Keys.All(k=>k.StartsWith("C1."))&&json.RootElement.GetProperty("coverage").GetProperty("limited").GetBoolean()&&json.RootElement.GetProperty("coverage").GetProperty("promptOmissions").GetInt32()==1&&limited.Utf8Bytes<=4096);
        var report=(Task<DocumentAnswerReport>)typeof(Workspace).GetMethod("SelectDocumentAnswerAsync",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[large,bounded,CancellationToken.None])!;
        var partial=await report;Check("omitted-page-not-reported-as-model-evidence-or-complete",partial.Status!=DocumentAnswerStatus.Answered&&partial.Scope!.PromptOmissions==1&&partial.Scope.PromptEvidenceIds.SequenceEqual([large.Citations[0].Evidence.Id]));
        var excluded=context with{Context=context.Context with{TotalMatches=3,Exclusions=[new("own-corpus","own-resource","omitted-segment",true,[3],DocumentContextExclusionReason.SegmentBudget)]}};
        var excludedTask=(Task<DocumentAnswerReport>)typeof(Workspace).GetMethod("SelectDocumentAnswerAsync",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[excluded,g,CancellationToken.None])!;
        var excludedReport=await excludedTask;Check("context-exclusion-remains-partial-without-claiming-delivery",excludedReport.Status==DocumentAnswerStatus.Partial&&excludedReport.Scope!.ContextOmissions==1&&excludedReport.Scope.PromptOmissions==0&&excludedReport.Scope.PromptEvidenceIds.SequenceEqual(context.Citations.Select(c=>c.Evidence.Id)));
        var invalidFake=new Fake(true);using(var invalid=Generator(invalidFake,4096))
        {var r=await invalid.SelectAsync(invalid.PrepareSelection(large,default),Question,true,default);Check("omitted-passage-id-rejected",r.Choice.State=="unverified"&&r.Choice.Citations.Count==0);}
        using(var cancelled=new CancellationTokenSource()){cancelled.Cancel();var stopped=false;try{g.PrepareSelection(context,cancelled.Token);}catch(OperationCanceledException){stopped=true;}Check("cancelled-preparation-does-not-proceed",stopped);}
        var (workspace,work)=await Seed(Path.Combine(root,"product"));var result=await work.ProductSearchAsync(Question,default);File.WriteAllText(Path.Combine(root,"product.json"),Wire.Encode(result));
        Check("real-product-entry-keeps-both-pdf-page-citations",result.Claims is {Count:3}&&result.Citations.Select(c=>c.Page).Order().SequenceEqual(new int?[]{1,2})&&result.Answer!.Contains("avena")&&!result.Answer.Contains("vainilla"));
        workspace.SetDocumentLibraryAccess("catalog","catalog.pdf",false);var callsBeforeDenial=Fake.TotalCalls;var denied=await work.ProductSearchAsync(Question,default);
        Check("revoked-source-cannot-supply-any-page",denied.Answer is null&&denied.Citations.Count==0&&Fake.TotalCalls==callsBeforeDenial);
        var (_,legacy)=await Seed(Path.Combine(root,"legacy-without-structure"),false);var legacyResult=await legacy.ProductSearchAsync(Question,default);
        Check("legacy-without-structure-does-not-invent-carrier-binding",legacyResult.Claims!.All(c=>!c.Text.Contains("avena"))&&legacyResult.Status=="Partial");
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,ownSyntheticSource=true,simulatedExtraction=true,realModel=false,extraSearches=0}));Console.WriteLine($"PASS {checks.Count} PDF context checks");
    }
    internal static async Task<(Workspace,LocalWorkbench)> Seed(string root,bool structured=true)
    {
        if(Directory.Exists(root))throw new Exception("Fresh fixture required");var input=Path.Combine(root,"input");Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input,"catalog.pdf"),"%PDF-1.4\n% own synthetic extraction fixture\n%%EOF\n");
        var state=Path.Combine(root,"state");var ws=new Workspace(state);var vectors=new EntityScenario.Vectors();
        DocumentPdfPage Page(string text,int number)
        {
            var native=PdfBindingCases.Cite(text);var bytes=Encoding.UTF8.GetBytes(text);
            return new(number,text){StructuredBlocks=native.SourcePdfPage!.Blocks.Select(b=>new DocumentPdfBlock(b.Order,b.Kind,Encoding.UTF8.GetString(bytes,b.TextUtf8Start,b.TextUtf8Length),b.TextUtf8Start,b.TextUtf8Length,null)).ToList()};
        }
        if(structured)await ws.SyncDocumentLibraryWithExtractionAsync("catalog",input,vectors,(file,_,ct)=>Task.FromResult(new DocumentPdfReport(DocumentPdfExtraction.StructuredExtractor,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))),[Page(PageOne,1),Page(PageTwo,2)])),structuredPdf:true);
        else await ws.SyncDocumentLibraryAsync("catalog",input,vectors,(file,ct)=>Task.FromResult(new DocumentPdfReport(DocumentPdfExtraction.Extractor,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))),[new(1,PageOne),new(2,PageTwo)])));
        var profile=Path.Combine(root,"embedding.json");File.WriteAllText(profile,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",vectors.Space.Model,vectors.Space.Revision,2,VerifyModel:false)));
        var work=new LocalWorkbench(state,null,profile,null,"catalog",false,null,null,null);
        typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(work,new DocumentEmbeddingConfiguration(vectors.Space,1,()=>new EntityScenario.Vectors(),()=>new("synthetic",vectors.Space.Model,new string('a',64),"Synthetic")));
        work.UseGeneration(new(style=>new DocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxPromptUtf8Bytes:8192),style,()=>new Fake()),()=>new("synthetic","fixture:latest",new string('a',64),"Synthetic")));
        return (ws,work);
    }
    internal static async Task Host(string root,int port){var (_,work)=await Seed(root);await EntityScenario.Host(root,port,work,new(),"catalog.pdf");}
    sealed class Fake(bool invalid=false):IDocumentChatTransport
    {
        internal List<string> Inputs=[];
        internal static int TotalCalls;
        public Task<T> RunAsync<T>(Func<DocumentChat,CancellationToken,Task<T>> operation,CancellationToken ct)=>operation(Chat,ct);
        Task<string> Chat(string instructions,string input,JsonElement schema,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();Interlocked.Increment(ref TotalCalls);Inputs.Add(input);using var json=JsonDocument.Parse(input);var x=json.RootElement;
            if(x.TryGetProperty("passages",out var passages))
            {
                var question=x.GetProperty("question").GetString();if(question!=Question)return Task.FromResult("{\"state\":\"insufficient\",\"claims\":[]}");
                var p=passages.EnumerateObject().ToDictionary(v=>v.Name,v=>v.Value.GetString()!);var details=x.TryGetProperty("definition",out _);
                var own=p.FirstOrDefault(v=>v.Value.Contains("Aurora")&&v.Value.Contains("Bebida de cacao"));
                var claims=new List<object>();if(!details&&invalid)claims.Add(new{text=Category,citation="C2.1"});
                else if(!details&&own.Key is not null)claims.Add(new{text=Category,citation=own.Key});
                else if(details){if(own.Key is not null)claims.Add(new{text="Aurora se presenta en polvo.",citation=own.Key});foreach(var item in p.Where(v=>v.Value==PageTwo))claims.Add(new{text=PageTwo,citation=item.Key});}
                return Task.FromResult(Wire.Encode(new{state=claims.Count==0?"insufficient":"answered",claims}));
            }
            if(x.TryGetProperty("claims",out var list))return Task.FromResult(schema.GetProperty("properties").TryGetProperty("relevant",out _)?Wire.Encode(new{supported=Enumerable.Range(1,list.GetArrayLength()),relevant=Enumerable.Range(1,list.GetArrayLength()),complete=true}):Wire.Encode(new{supported=Enumerable.Range(1,list.GetArrayLength()),coverage="complete"}));
            return Task.FromResult("{}");
        }
        public void Dispose(){}
    }
}
