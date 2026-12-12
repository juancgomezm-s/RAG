using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Rag.Core;
using Rag.Web;

var mode=args[0];var root=Path.GetFullPath(args[1]);
if(mode=="original-version"){await SourcePageVersionChecks.Run(root);return;}
if(!Directory.Exists(root)){await Fixture.Seed(root);if(args.ElementAtOrDefault(4)=="large")SourcePageVersionChecks.UseLargeOriginal(root);}
if(mode=="suite"){await Checks.Run(root);return;}
if(mode!="host")throw new Exception("suite or host required");
var port=int.Parse(args[2]);if(port is 5078 or 5079 or 5197)throw new Exception("Reserved port");
var work=Fixture.Work(root,args[3]);var b=WebApplication.CreateBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=b.Build();
app.Use(async(http,next)=>{using var scope=DocumentReaderScope.Enter(new(new HashSet<string>{"reader"}));try{await next();}catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){if(!http.Response.HasStarted){http.Response.StatusCode=409;await http.Response.WriteAsJsonAsync(new{error="Fuente no disponible para esta versión o acceso."});}}});
app.UseStaticFiles(new StaticFileOptions{FileProvider=new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot"))});
var settings=new ProductSettings{StateDirectory=Path.Combine(root,"state")};settings.Overlay(new(){["--state"]=settings.StateDirectory});var context=new ProductContext{Workbench=work,Settings=settings,Authority="127.0.0.1:"+port,Port=port,Gate=new(1),IsAdmin=_=>false,CanContribute=_=>false,IdentityEnabled=false,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
ProductEndpoints.Map(app,context);QuerySessionEndpoints.Map(app,work,new QuerySessionStore(Path.Combine(root,"state")),context.Authority,context.Gate,_=>false);VisualEvidenceEndpoints.MapReadOnly(app,work);
app.MapGet("/api/identity",()=>new{enabled=false});
app.MapGet("/api/evidence/{resultId}/{evidenceId}",(string resultId,string evidenceId,int? sourcePage,string? sourceVersion,CancellationToken ct)=>Results.Ok(sourcePage.HasValue?work.SourcePageCitation(resultId,evidenceId,sourcePage.Value,ct,sourceVersion):work.Evidence(resultId,evidenceId,ct).View));
// These mutation controls only exist in this synthetic test executable.
app.MapPost("/test/revoke",()=>{new Workspace(Path.Combine(root,"state")).SetDocumentLibraryAccess("cards","catalogo.md",false);return Results.Ok();});
app.MapPost("/test/version",()=>{Fixture.Version(root,work);return Results.Ok();});
await app.StartAsync();Console.WriteLine("SYNTHETIC HOST "+Environment.ProcessId);await app.WaitForShutdownAsync();

static class Fixture
{
 internal static readonly DocumentVectorSpace Space=new("synthetic-ask-pdf","fixture-1",2);
 internal static string Hash(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
 internal static byte[] Png
 {
  get
  {
   const int width=240,height=180;using var output=new MemoryStream();output.Write(new byte[]{137,80,78,71,13,10,26,10});
   void Chunk(string kind,byte[] bytes){Span<byte> number=stackalloc byte[4];System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number,bytes.Length);output.Write(number);var type=Encoding.ASCII.GetBytes(kind);output.Write(type);output.Write(bytes);uint crc=0xffffffff;foreach(var value in type.Concat(bytes)){crc^=value;for(var i=0;i<8;i++)crc=(crc&1)!=0?0xedb88320^(crc>>1):crc>>1;}System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(number,~crc);output.Write(number);}
   var header=new byte[13];System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header,width);System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4),height);header[8]=8;header[9]=2;Chunk("IHDR",header);
   using var compressed=new MemoryStream();using(var z=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionLevel.Fastest,true)){for(var y=0;y<height;y++){z.WriteByte(0);for(var x=0;x<width;x++){var bottle=x>80&&x<160&&y>45&&y<160;var cap=x>90&&x<150&&y>25&&y<=45;z.WriteByte(bottle?(byte)190:cap?(byte)35:(byte)247);z.WriteByte(bottle?(byte)35:cap?(byte)45:(byte)249);z.WriteByte(bottle?(byte)65:cap?(byte)70:(byte)252);}}}Chunk("IDAT",compressed.ToArray());Chunk("IEND",[]);return output.ToArray();
  }
 }
 internal static async Task Seed(string root){Directory.CreateDirectory(Path.Combine(root,"input"));Directory.CreateDirectory(Path.Combine(root,"proof"));
  var text="# Catálogo ficticio\nLuminara\nPresentación: 30 cápsulas\nDescripción: producto de ensayo local.\n\nNubelia\nPresentación: 12 tabletas\nDescripción: ficha sin ilustración.\n";File.WriteAllText(Path.Combine(root,"input/catalogo.md"),text,new UTF8Encoding(false));
  File.WriteAllBytes(Path.Combine(root,"proof/figure.png"),Png);File.WriteAllBytes(Path.Combine(root,"proof/original.pdf"),Pdf("v1"));
  var w=new Workspace(Path.Combine(root,"state"));await w.SyncDocumentLibraryAsync("cards",Path.Combine(root,"input"),new Constant(false));
  var l=new WorkspaceStore(Path.Combine(root,"state")).Read(s=>s.DocumentLibraries!["cards"]);var d=l.Published!.Manifest.Documents.Single();var resource=w.ReadPublishedLibraryResource("cards",l.Published.Manifest.Id,d.ResourceId,d.Sha256,default);var segment=resource.Segments.First();
  var pages=new List<SourcePageBinding>();foreach(var (name,page,value) in new[]{("Luminara",4,"30 cápsulas"),("Nubelia",5,"12 tabletas")}){
   var start=text.IndexOf(name,StringComparison.Ordinal);var end=text.IndexOf("\n\n",start,StringComparison.Ordinal);if(end<0)end=text.Length;var range=Encoding.UTF8.GetBytes(text[start..end]);var offset=Encoding.UTF8.GetByteCount(text.AsSpan(0,start));var field=Encoding.UTF8.GetByteCount(text.AsSpan(start,text.IndexOf(value,start,StringComparison.Ordinal)-start));
   pages.Add(new(page,name,[name],d.Path,d.Sha256,offset,range.Length,Hash(range),page==4?[new("exact","proof/figure.png",Hash(Png),[0,0,100,100],"visually-corroborated-local")]:[],l.Published.Manifest.Id,segment.EvidenceId){Fields=[new("Presentación",field,Encoding.UTF8.GetByteCount(value),Hash(Encoding.UTF8.GetBytes(value)))]});
  }
  File.WriteAllText(Path.Combine(root,"pages.json"),Wire.Encode(new SourcePageConfiguration("derived-pdf-page-evidence/3","cards","proof/original.pdf","catalogo-sintetico.pdf",Hash(File.ReadAllBytes(Path.Combine(root,"proof/original.pdf"))),pages){LexicalOnly=false}));
  File.WriteAllText(Path.Combine(root,"embedding.json"),Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",Space.Model,Space.Revision,2,VerifyModel:false)));
 }
 internal static byte[] Pdf(string version){var b=new StringBuilder("%PDF-1.4\n% synthetic "+version+"\n");var offsets=new List<int>{0};void Obj(int n,string body){offsets.Add(Encoding.ASCII.GetByteCount(b.ToString()));b.Append($"{n} 0 obj\n{body}\nendobj\n");}Obj(1,"<< /Type /Catalog /Pages 2 0 R >>");Obj(2,"<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R 6 0 R 7 0 R] /Count 5 >>");for(var n=3;n<=7;n++)Obj(n,"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << >> >>");var x=Encoding.ASCII.GetByteCount(b.ToString());b.Append("xref\n0 8\n0000000000 65535 f \n");foreach(var offset in offsets.Skip(1))b.Append(offset.ToString("D10")+" 00000 n \n");b.Append($"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{x}\n%%EOF\n");return Encoding.ASCII.GetBytes(b.ToString());}
 internal static LocalWorkbench Work(string root,string mode){var w=new LocalWorkbench(Path.Combine(root,"state"),null,Path.Combine(root,"embedding.json"),null,"cards",true,Path.Combine(root,"input"),null,null);typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(w,new DocumentEmbeddingConfiguration(Space,1,()=>new Constant(mode=="offline"),()=>new("synthetic",Space.Model,new string('a',64),"Synthetic")));
  if(mode!="lexical")typeof(LocalWorkbench).GetField("_generator",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(w,new DocumentGenerationConfiguration(style=>mode=="offline"?throw new InvalidOperationException("Synthetic generation unavailable"):new DocumentGeneration(new("http://127.0.0.1:1","synthetic",new string('b',64)),style,()=>new Chat()),()=>new("synthetic","synthetic",new string('b',64),"Synthetic")));
  var pages=Path.Combine(root,"pages.json");
  if(mode=="bare"){var config=Wire.Decode<SourcePageConfiguration>(File.ReadAllText(pages));pages=Path.Combine(root,"pages-bare.json");File.WriteAllText(pages,Wire.Encode(config with{Pages=config.Pages.Select(p=>p with{Fields=[]}).ToList()}));}
  w.ConfigureSourcePages(pages);return w;}
 internal static void Version(string root,LocalWorkbench work){File.WriteAllBytes(Path.Combine(root,"proof/original.pdf"),Pdf("v2"));var f=Path.Combine(root,"pages.json");var config=Wire.Decode<SourcePageConfiguration>(File.ReadAllText(f));File.WriteAllText(f,Wire.Encode(config with{OriginalSha256=Hash(File.ReadAllBytes(Path.Combine(root,"proof/original.pdf")))}));work.ConfigureSourcePages(f);}
 internal sealed class Constant(bool fail):IDocumentEmbeddings{public DocumentVectorSpace Space=>Fixture.Space;public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> t,CancellationToken ct)=>Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> t,CancellationToken ct)=>fail?throw new InvalidOperationException("Synthetic embeddings unavailable"):Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public void Dispose(){}}
 internal sealed class Chat:IDocumentChatTransport{public Task<T> RunAsync<T>(Func<DocumentChat,CancellationToken,Task<T>> operation,CancellationToken ct)=>operation((instructions,input,schema,token)=>Task.FromResult("{\"state\":\"insufficient\",\"claims\":[]}"),ct);public void Dispose(){}}
}
static class Checks
{
 internal static async Task Run(string root){var rows=new List<object>();void Check(string n,bool p){rows.Add(new{name=n,pass=p});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(rows));if(!p)throw new Exception(n);Console.WriteLine("PASS "+n);}
  var w=Fixture.Work(root,"lexical");var result=await w.ProductSearchAsync("¿Qué es Luminara?",default);Check("retrieval-has-exact-page-card",result.SourcePage?.Origin?.Page==4&&result.SourcePage.Figures?.Count==1);
  var sessions=new QuerySessionStore(Path.Combine(root,"state")){EvidenceVisibility=w.QueryCitationVisibility};var s=sessions.Create("reader","Synthetic");sessions.BeginTurn(s.Id,"reader",false,new("request-pdf-0001","¿Qué es Luminara?",null));var t=sessions.FinishTurn(s.Id,"request-pdf-0001","Completed",result,null);var json=JsonSerializer.SerializeToElement(t,Wire.Json);Check("saved-turn-keeps-page-card",json.TryGetProperty("sourcePage",out var card)&&card.ValueKind==JsonValueKind.Object);
  var pinned=t.Citations.First();var visible=w.QueryCitationVisibility();Check("history-cache-does-not-mix-page-locators",visible(pinned)&&!visible(pinned with{SourcePage=pinned.SourcePage! with{Page=5}}));
  Check("wrong-original-version-rejected",Reject(()=>w.SourcePageFigureBytes(pinned.ResultId,pinned.Id,4,"exact",default,new string('f',64))));
  using(var stop=new CancellationTokenSource()){stop.Cancel();var cancelled=false;try{await Fixture.Work(root,"offline").ProductSearchAsync("Luminara",stop.Token);}catch(OperationCanceledException){cancelled=true;}Check("cancellation-not-converted-to-evidence-success",cancelled);}
  var off=await Fixture.Work(root,"offline").ProductSearchAsync("¿Qué es Luminara?",default);Check("provider-outage-keeps-retrieval-without-answer",off.Answer is null&&off.Mode=="lexical"&&off.SourcePage?.Figures?.Count==1&&off.Citations.Count>0);
  var normal=await Fixture.Work(root,"working").ProductSearchAsync("What is Luminara?",default);Check("working-simulated-provider-abstention-keeps-card",normal.Answer is null&&normal.SourcePage?.Origin?.Page==4);
  var empty=await w.ProductSearchAsync("Nubelia",default);Check("page-without-figure-does-not-borrow-other-page",empty.SourcePage?.Origin?.Page==5&&empty.SourcePage.Figures?.Count==0);
  var bare=Fixture.Work(root,"bare");var pictureOnly=await bare.ProductSearchAsync("Luminara",default);Check("verified-photo-does-not-require-a-separate-literal-card",pictureOnly.SourcePage is {Fields.Count:0,Figures.Count:1});
  var noCard=await bare.ProductSearchAsync("Nubelia",default);Check("no-photo-no-fields-still-keeps-authorized-citation",noCard.SourcePage is {Fields.Count:0,Figures.Count:0}&&noCard.Citations.Count>0);
  var none=await w.ProductSearchAsync("Producto desconocido XYZ",default);Check("unknown-name-no-invented-card",none.SourcePage?.Citation is null);
  var old=Wire.Decode<SourcePageConfiguration>(File.ReadAllText(Path.Combine(root,"pages.json")));Fixture.Version(root,w);var history=sessions.Get(s.Id,"reader",false)!.Turns[0];Check("changed-original-version-withholds-saved-card",history.Withheld&&!JsonSerializer.SerializeToElement(history,Wire.Json).TryGetProperty("sourcePage",out _));
  new Workspace(Path.Combine(root,"state")).SetDocumentLibraryAccess("cards","catalogo.md",false);var denied=await w.ProductSearchAsync("Luminara",default);Check("revocation-no-card-or-citations",denied.Citations.Count==0&&denied.SourcePage?.Citation is null);
  File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=rows.Count,synthetic=true}));
 }
 static bool Reject(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
}
