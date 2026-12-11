using System.Text;
using System.Text.Json;
using Rag.Core;
internal static class PdfBindingCases
{
    internal static DocumentContextCitation Cite(string text,string version="v1")
    {
        var local=new List<DocumentPdfSegmentBlock>();var original=new List<DocumentPdfBlockSpan>();var offset=0;var order=0;
        foreach(var line in text.Split('\n')){var count=Encoding.UTF8.GetByteCount(line);local.Add(new(order,"other",offset,count,null));original.Add(new(order,"other",offset,count,null));order++;offset+=count+1;}
        var location=new EvidenceLocation(0,Encoding.UTF8.GetByteCount(text),null){PdfPage=2};
        var evidence=new EvidenceRecord(Wire.Hash(version+text),"own-source",version,"own-profile",1,"catalog.pdf",Wire.Hash("pdf"+version),location,Support.Extraido,"Own PDF","fixture",DateTimeOffset.UnixEpoch,null,null,null,false);
        var segment=new DocumentSegment("seg",1,text,location,Wire.Hash(text),evidence.Id){PdfStructure=new(0,local)};
        var cite=new DocumentContextCitation(new("own-corpus","own-source",version,"own-profile",1,true),new("C2","own-corpus","own-resource","catalog.pdf",segment,true,[1]),evidence){SourcePdfPage=new(2,original)};
        return cite with {PdfSourceStamp=DocumentPdfLiteralBinding.Stamp(cite)};
    }
    internal static async Task Run(string root)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);var rows=new List<object>();
        void Check(string n,bool pass){rows.Add(new{name=n,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(rows));if(!pass)throw new Exception(n);}
        DocumentPdfLiteralBinding.Result Bind(string claim,string source)=>DocumentPdfLiteralBinding.Resolve(new(claim,"C2",string.Join(' ',source.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))),Cite(source));
        foreach(var name in new[]{"Aurora","Nacarina","Lago Verde"})
        {
            var positive=Bind(name+" contiene avena.",name+"\n"+name+" contiene avena.");
            Check("native-label-not-a-second-entity-"+name,positive.Bound&&positive.Quote==name+" contiene avena.");
            Check("exclusive-variant-not-base-"+name,!Bind(name+" contiene avena.","Solo "+name+" Plus contiene avena.").Bound);
            Check("shared-owners-"+name,Bind(name+" contiene avena.",name+"\n"+name+" y "+name+" Plus contienen avena.").Bound);
            Check("alias-explicit-"+name,Bind(name+" contiene avena.",name+" es el nombre abreviado de "+name+" Plus.\n"+name+" Plus contiene avena.").Bound);
            Check("cooccurrence-not-property-"+name,!Bind(name+" contiene avena.",name+" y "+name+" Plus se presentan en polvo; solo "+name+" Plus contiene avena.").Bound);
        }
        Check("negation-not-positive",!Bind("Aurora contiene avena.","Aurora no contiene avena.").Bound);
        Check("absent-not-zero",!Bind("Aurora contiene avena.","Aurora contiene cacao.").Bound);
        Check("format-distinct",!Bind("Aurora en barra contiene avena.","Aurora en polvo contiene avena.").Bound);
        Check("ambiguous-or",!Bind("Aurora contiene avena.","Aurora o Aurora Plus contiene avena.").Bound);
        Check("conditional-unknown",!Bind("Aurora contiene avena.","Si corresponde, Aurora contiene avena.").Bound);
        Check("unknown-wrapped-block",!Bind("Aurora contiene avena.","Aurora contiene\nno se confirma avena.").Bound);
        Check("conflicting-polarity",!Bind("Aurora contiene avena.","Aurora contiene avena. Aurora no contiene avena.").Bound);
        Check("conflicting-exclusive",!Bind("Aurora contiene avena.","Aurora y Aurora Plus contienen avena; solo Aurora Plus contiene avena.").Bound);
        Check("alias-not-assumed",!Bind("Aurora contiene avena.","Aurora Plus contiene avena. Aurora contiene cacao.").Bound);
        var cite=Cite("Aurora\nAurora contiene avena.");var claim=new DocumentAnswerClaim("Aurora contiene avena.","C2","Aurora Aurora contiene avena.");
        var bound=DocumentPdfLiteralBinding.Resolve(claim,cite);var span=bound.Evidence!;
        Check("literal-offsets",Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(cite.Fragment.Segment.Text),span.Clause.Utf8Start,span.Clause.Utf8Length)==bound.Quote);
        Check("identity-version-page",span.SnapshotId=="v1"&&span.SourceSha256==cite.Evidence.SourceSha256&&span.Page==2&&span.EvidenceId==cite.Evidence.Id);
        Check("partial-page-no-binding",!DocumentPdfLiteralBinding.Resolve(claim,cite with {Fragment=cite.Fragment with {Segment=cite.Fragment.Segment with {PdfStructure=cite.Fragment.Segment.PdfStructure! with {PageTextUtf8Start=1}}}}).Bound);
        Check("mutated-bytes-no-binding",!DocumentPdfLiteralBinding.Resolve(claim,cite with {Fragment=cite.Fragment with {Segment=cite.Fragment.Segment with {Text="OTHER"}}}).Bound);
        Check("no-structure-fails-closed",DocumentPdfLiteralBinding.Resolve(claim,cite with {SourcePdfPage=null}) is {Applicable:true,Bound:false});
        Check("outside-prepared-no-binding",!DocumentPdfLiteralBinding.Resolve(claim with {Quote="Aurora"},cite).Bound);
        Check("profile-changed-no-binding",!DocumentPdfLiteralBinding.Resolve(claim,cite with {Corpus=cite.Corpus with {ProfileId="different"}}).Bound);
        Check("snapshot-changed-no-binding",!DocumentPdfLiteralBinding.Resolve(claim,cite with {Evidence=cite.Evidence with {SnapshotId="different"}}).Bound);
        Check("source-hash-changed-no-binding",!DocumentPdfLiteralBinding.Resolve(claim,cite with {Evidence=cite.Evidence with {SourceSha256=Wire.Hash("changed")}}).Bound);
        var fromWire=Wire.Decode<DocumentContextCitation>(Wire.Encode(cite));
        Check("wire-roundtrip-cannot-assert-source-authority",DocumentPdfLiteralBinding.Resolve(claim,fromWire) is {Applicable:true,Bound:false,State:"UnknownStructure"});
        Check("no-protocol-migration",!Wire.Encode(cite).Contains("sourcePdfPage")&&!Wire.Encode(claim with {PdfSourceBinding=span}).Contains("pdfSourceBinding"));
        foreach(var source in new[]{"Aurora\nAurora contiene avena.","Aurora es el nombre abreviado de Aurora Plus.\nAurora Plus contiene avena.","Aurora y Aurora Plus contienen avena."})
        {
            var fake=new Forced();using var generator=new DocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxPromptUtf8Bytes:8192),DocumentAnswerStyle.Synthesis,()=>fake);
            var result=await generator.SelectAsync(generator.PrepareSelection(PdfContextCases.Context(second:source),default),PdfContextCases.Question,false,default);
            Check("pipeline-explicit-carrier-"+Wire.Hash(source)[..8],result.Choice.Claims is {Count:2}&&result.Choice.Claims[1].PdfSourceBinding is not null&&fake.GroundingCalls==1&&fake.FinalQuotes.Contains(result.Choice.Claims[1].Quote));
        }
        foreach(var source in new[]{"Solo Aurora Plus contiene avena.","Aurora y Aurora Plus se presentan en polvo; solo Aurora Plus contiene avena.","Aurora o Aurora Plus contiene avena.","Aurora no contiene avena.","Aurora en polvo contiene avena."})
        {
            var fake=new Forced();using var generator=new DocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxPromptUtf8Bytes:8192),DocumentAnswerStyle.Synthesis,()=>fake);
            var result=await generator.SelectAsync(generator.PrepareSelection(PdfContextCases.Context(second:source),default),PdfContextCases.Question,false,default);
            Check("pipeline-overtrusting-draft-cannot-transfer-"+Wire.Hash(source)[..8],result.Choice.State=="partial"&&result.Choice.Claims is {Count:1}&&fake.GroundingCalls==1&&fake.FinalQuotes.All(q=>!q.Contains("avena")));
        }
        foreach(var mode in new[]{"reject","malformed","irrelevant","cancel"})
        {
            using var cancellation=new CancellationTokenSource();var fake=new Forced(mode,cancellation);using var generator=new DocumentGeneration(new("http://127.0.0.1:1","fixture:latest",new string('a',64),MaxPromptUtf8Bytes:8192),DocumentAnswerStyle.Synthesis,()=>fake);
            var cancelled=false;DocumentGeneration.Selection? choice=null;
            try{choice=(await generator.SelectAsync(generator.PrepareSelection(PdfContextCases.Context(),default),PdfContextCases.Question,false,cancellation.Token)).Choice;}catch(OperationCanceledException){cancelled=true;}
            Check("binding-never-bypasses-semantic-review-"+mode,mode=="cancel"?cancelled&&fake.GroundingCalls==1:choice?.Claims?.Count==0&&choice?.State=="unverified"&&fake.GroundingCalls<=2);
        }
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=rows.Count,synthetic=true,modelCalls=0}));Console.WriteLine("PASS "+rows.Count+" PDF carrier binding checks");await Task.CompletedTask;
    }
    sealed class Forced(string mode="supported",CancellationTokenSource? cancel=null):IDocumentChatTransport
    {
        internal int GroundingCalls;internal List<string> FinalQuotes=[];
        public Task<T> RunAsync<T>(Func<DocumentChat,CancellationToken,Task<T>> operation,CancellationToken token)=>operation(Chat,token);
        Task<string> Chat(string instruction,string input,JsonElement schema,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();using var doc=JsonDocument.Parse(input);var x=doc.RootElement;
            if(x.TryGetProperty("passages",out var passages))
            {
                var detail=x.TryGetProperty("definition",out _);var key=passages.EnumerateObject().First(p=>p.Name.StartsWith(detail?"C2.":"C1.")).Name;
                return Task.FromResult(Wire.Encode(new{state="answered",claims=new[]{new{text=detail?"Aurora contiene avena.":"Aurora es una bebida de cacao.",citation=key}}}));
            }
            if(x.TryGetProperty("claims",out var claims))
            {
                var grounding=schema.GetProperty("properties").TryGetProperty("relevant",out _);var ids=Enumerable.Range(1,claims.GetArrayLength()).ToArray();
                if(!grounding)return Task.FromResult(Wire.Encode(new{supported=ids,coverage="complete"}));
                GroundingCalls++;FinalQuotes=claims.EnumerateArray().Select(c=>c.GetProperty("quote").GetString()!).ToList();
                if(mode=="cancel"){cancel!.Cancel();token.ThrowIfCancellationRequested();}
                if(mode=="malformed")return Task.FromResult("{}");
                return Task.FromResult(Wire.Encode(new{supported=mode=="reject"?[]:ids,relevant=mode=="irrelevant"?[]:ids,complete=mode=="supported"}));
            }
            return Task.FromResult("{}");
        }
        public void Dispose(){}
    }

}
