using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Rag.Core;
using Rag.Web;

var root=Path.GetFullPath(args[1]);
if(args[0]=="suite"){await Checks.Run(root);return;}
if(args[0]!="host")throw new Exception("suite or host required");
var port=int.Parse(args[2]);if(port is 5078 or 5079 or 5197)throw new Exception("Reserved port");
var role=args[3];if(role is not("operador" or "supervisor" or "ambos" or "ninguno"))throw new Exception("Synthetic reader required");
if(!Directory.Exists(Path.Combine(root,"state")))await Fixture.Seed(root);
var work=Fixture.Work(root);var b=WebApplication.CreateBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=b.Build();
app.Use(async(http,next)=>{using var scope=DocumentReaderScope.Enter(new(new HashSet<string>(role=="ambos"?["operador","supervisor"]:[role])));try{await next();}catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){if(!http.Response.HasStarted){http.Response.StatusCode=409;await http.Response.WriteAsJsonAsync(new{error="Fuente no disponible para esta versión o acceso."});}}});
app.UseStaticFiles(new StaticFileOptions{FileProvider=new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot"))});
var settings=new ProductSettings{StateDirectory=Path.Combine(root,"state")};settings.Overlay(new(){["--state"]=settings.StateDirectory});var context=new ProductContext{Workbench=work,Settings=settings,Authority="127.0.0.1:"+port,Port=port,Gate=new(1),IsAdmin=_=>false,CanContribute=_=>false,IdentityEnabled=false,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
ProductEndpoints.Map(app,context);QuerySessionEndpoints.Map(app,work,new QuerySessionStore(Path.Combine(root,"state")),context.Authority,context.Gate,_=>false);VisualEvidenceEndpoints.MapReadOnly(app,work);PdfOriginalEndpoints.Map(app,work);
app.MapGet("/api/identity",()=>new{enabled=false});
app.MapGet("/api/evidence/{result}/{evidence}",(string result,string evidence)=>work.Evidence(result,evidence,default).View);
app.MapGet("/api/evidence/{result}/{evidence}/text",(string result,string evidence,HttpContext http)=>{http.Response.Headers.CacheControl="no-store";return Results.Bytes(work.Evidence(result,evidence,default,true).Original!,"text/plain; charset=utf-8");});
// Harness controls only, loopback and synthetic: not part of the application or public API.
app.MapPost("/test/update",async()=>{await Fixture.Update(root,"2.0");return Results.Ok();});
app.MapPost("/test/revoke",()=>{Fixture.Core(work).SetDocumentLibraryAccess("walks","operador.md",false);return Results.Ok();});
await app.StartAsync();Console.WriteLine("SYNTHETIC HOST "+Environment.ProcessId);await app.WaitForShutdownAsync();

static class Fixture
{
 internal static readonly DocumentVectorSpace Space=new("synthetic-walkthrough","fixture-1",2);
 internal static Workspace Core(LocalWorkbench w)=>(Workspace)typeof(LocalWorkbench).GetField("_workspace",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(w)!;
 internal static WorkspaceStore Store(Workspace c)=>(WorkspaceStore)typeof(Workspace).GetField("_store",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(c)!;
 internal static LocalWorkbench Work(string root){var file=Path.Combine(root,"embedding.json");File.WriteAllText(file,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",Space.Model,Space.Revision,2,VerifyModel:false)));var w=new LocalWorkbench(Path.Combine(root,"state"),null,file,null,"walks",true,Path.Combine(root,"input"),null,null);typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(w,new DocumentEmbeddingConfiguration(Space,30,()=>new Constant(),()=>new("synthetic",Space.Model,new string('a',64),"Synthetic")));return w;}
 internal sealed class Constant:IDocumentEmbeddings{public DocumentVectorSpace Space=>Fixture.Space;public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> t,CancellationToken ct)=>Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> t,CancellationToken ct)=>Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public void Dispose(){}}
 // Draw a synthetic UI panel, never an external application screenshot. Different role/version/step => different pixels.
 internal static byte[] Image(string role,string version,string step){
  const int width=480,height=180;using var output=new MemoryStream();output.Write(new byte[]{137,80,78,71,13,10,26,10});
  void Chunk(string kind,byte[] bytes){Span<byte> number=stackalloc byte[4];System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number,bytes.Length);output.Write(number);var type=Encoding.ASCII.GetBytes(kind);output.Write(type);output.Write(bytes);uint crc=0xffffffff;foreach(var value in type.Concat(bytes)){crc^=value;for(var i=0;i<8;i++)crc=(crc&1)!=0?0xedb88320^(crc>>1):crc>>1;}System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(number,~crc);output.Write(number);}
  var header=new byte[13];System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header,width);System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4),height);header[8]=8;header[9]=2;Chunk("IHDR",header);
  var color=SHA256.HashData(Encoding.UTF8.GetBytes(role+version+step));using var compressed=new MemoryStream();using(var z=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionLevel.Fastest,true)){for(var y=0;y<height;y++){z.WriteByte(0);for(var x=0;x<width;x++){var bar=y<35||x>32&&x<240&&y>70&&y<86||x>32&&x<180&&y>115&&y<140;z.WriteByte(bar?color[0]:(byte)240);z.WriteByte(bar?color[1]:(byte)244);z.WriteByte(bar?color[2]:(byte)248);}}}Chunk("IDAT",compressed.ToArray());Chunk("IEND",[]);return output.ToArray();
 }
 internal static byte[] Png=>Image("operador","1.0","inicio");
 internal static string Hash=>Convert.ToHexStringLower(SHA256.HashData(Png));
 internal static VisualWalkthroughManifest Manifest(string role,string version)=>new("visual-walkthrough/1","Portal Ensayo",version,role,"Registrar solicitud ficticia","SyntheticFixture",[
  new(1,"inicio","Inicio "+role,"Abrir solicitudes","Sesión de ensayo", "formulario","FixtureDom",Convert.ToHexStringLower(SHA256.HashData(Image(role,version,"inicio")))),
  new(2,"formulario","Formulario "+role,"Guardar borrador","Datos ficticios completos","fin","FixtureDom",Convert.ToHexStringLower(SHA256.HashData(Image(role,version,"formulario")))),
  new(3,"fin","Confirmación "+role,"Revisar resultado","No implica ejecución real",null,"Unverified",null)]);
 internal static string Text(VisualWalkthroughManifest m)=>VisualWalkthroughEvidence.Header+string.Join('\n',m.Steps.Select(s=>VisualWalkthroughEvidence.StepLine(m,s)))+"\n```json\n"+Wire.Encode(m)+"\n```\n";
 internal static async Task Seed(string root){Directory.CreateDirectory(Path.Combine(root,"input"));foreach(var role in new[]{"operador","supervisor"})File.WriteAllText(Path.Combine(root,"input",role+".md"),Text(Manifest(role,"1.0")));File.WriteAllText(Path.Combine(root,"input","manual.txt"),"Viáticos: reportar gastos en cinco días. Documento ficticio sin recorrido.");await Publish(root);await Capture(root);}
 internal static async Task Publish(string root){var core=new Workspace(Path.Combine(root,"state"));await core.SyncDocumentLibraryAsync("walks",Path.Combine(root,"input"),new Constant());var l=Store(core).Read(s=>s.DocumentLibraries!["walks"]);foreach(var role in new[]{"operador","supervisor"}){var d=l.Published!.Manifest.Documents.Single(d=>d.Path==role+".md");var old=l.ReadAudiences?.GetValueOrDefault(d.ResourceId)??[];core.SetPublishedDocumentReadAudiences("walks",l.Published.Manifest.Id,d.ResourceId,old,[role]);}}
 internal static async Task Update(string root,string version){File.WriteAllText(Path.Combine(root,"input","operador.md"),Text(Manifest("operador",version)));await Publish(root);await Capture(root);}
 internal static List<CitationView> Citations(LocalWorkbench w,string role){using var scope=DocumentReaderScope.Enter(new(new HashSet<string>{role}));return w.ProductSearchAsync("¿Cómo registrar solicitud ficticia en Portal Ensayo rol "+role+"?",default).GetAwaiter().GetResult().Citations;}
 internal static Task Capture(string root){var w=Work(root);foreach(var role in new[]{"operador","supervisor"}){using var scope=DocumentReaderScope.Enter(new(new HashSet<string>{role}));var c=Citations(w,role).First();var m=VisualWalkthroughEvidence.Parse(w.Evidence(c.ResultId,c.Id,default,true).Original!)!;var captures=m.Steps.Where(s=>s.CaptureSha256 is not null).Select(s=>new VisualCaptureInput(s.Id,s.CaptureSha256!,Convert.ToBase64String(Image(role,m.ApplicationVersion,s.Id)),"SyntheticFixture")).ToList();w.IngestWalkthroughCaptures(new(c.ResultId,c.Id,captures),default);}return Task.CompletedTask;}
}
static class Checks
{
 static int count;static void Check(string name,bool pass){Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);count++;}
 static bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){return true;}}
 internal static async Task Run(string root){if(Directory.Exists(root))throw new Exception("Fresh output required");await Fixture.Seed(root);var w=Fixture.Work(root);
  CitationView first;string sessionId;var sessions=new QuerySessionStore(Path.Combine(root,"state")){EvidenceVisibility=w.QueryCitationVisibility};
  using(DocumentReaderScope.Enter(new(new HashSet<string>{"operador"}))){
   var r=await w.ProductSearchAsync("¿Cómo registrar solicitud ficticia en Portal Ensayo rol operador versión 1.0?",default);first=r.Citations.First();Check("normal-query-selects-authorized-role",r.Citations.All(c=>c.UnitPath=="operador.md"));
   var report=JsonSerializer.SerializeToElement(w.VisualWalkthrough(first.ResultId,first.Id,default),Wire.Json);Check("three-ordered-steps-and-missing-capture",report.GetProperty("steps").GetArrayLength()==3&&report.GetProperty("state").GetString()=="StepsWithMissingCaptures");
   foreach(var step in report.GetProperty("steps").EnumerateArray()){var quote=step.GetProperty("source").GetProperty("quote").GetString()!;var bytes=w.Evidence(first.ResultId,first.Id,default,true).Original!;Check("exact-source-anchor-"+step.GetProperty("id").GetString(),Encoding.UTF8.GetString(bytes.AsSpan(step.GetProperty("source").GetProperty("utf8Offset").GetInt32(),step.GetProperty("source").GetProperty("utf8Length").GetInt32()))==quote);}
   Check("authorized-image-exact-bytes",w.WalkthroughCaptureBytes(first.ResultId,first.Id,"inicio",default).SequenceEqual(Fixture.Png));
   var unknown=await w.ProductSearchAsync("Registrar solicitud ficticia Portal Ensayo rol desconocido",default);Check("unknown-role-no-other-role-text-or-metadata",unknown.Citations.Count==0&&unknown.Answer is null&&unknown.RetrievalTrace is null);
   Check("wrong-version-no-fallback",(await w.ProductSearchAsync("Registrar solicitud ficticia Portal Ensayo versión 9.0",default)).Citations.Count==0);
   var ordinary=await w.ProductSearchAsync("¿En cuántos días reportar viáticos?",default);Check("document-question-keeps-normal-citation",ordinary.Citations.Any(c=>c.UnitPath=="manual.txt")&&!ordinary.Citations.Any(c=>c.UnitPath.EndsWith(".md")));
   var s=sessions.Create("reader","Ensayo");sessionId=s.Id;sessions.BeginTurn(s.Id,"reader",false,new("request-walkthrough-0001","Registrar solicitud ficticia",null));var t=sessions.FinishTurn(s.Id,"request-walkthrough-0001","Completed",r,null);Check("history-pins-source-and-version",t.Citations.All(c=>c.SourceSha256==first.SourceSha256&&c.ContentVersionId==first.SnapshotId));var visible=w.QueryCitationVisibility();Check("history-cache-does-not-share-different-source-or-version",visible(t.Citations[0])&&!visible(t.Citations[0] with{SourceSha256=new string('f',64)})&&!visible(t.Citations[0] with{ContentVersionId=new string('f',64)}));
  }
  using(DocumentReaderScope.Enter(new(new HashSet<string>{"operador","supervisor"}))){var r=await w.ProductSearchAsync("Registrar solicitud ficticia Portal Ensayo",default);Check("ambiguous-roles-clarifies-without-citations",r.Status=="Clarification"&&r.Citations.Count==0&&r.Answer is null);Check("readonly-client-keeps-clarification",ProductAnswer.Text(r,false).Contains("Precisa"));var c=await w.ProductSearchAsync("Registrar solicitud ficticia Portal Ensayo rol supervisor",default);Check("explicit-role-selects-supervisor",c.Citations.Count>0&&c.Citations.All(c=>c.UnitPath=="supervisor.md"));}
  using(DocumentReaderScope.Enter(new(new HashSet<string>{"ninguno"}))){Check("unauthorized-query-has-no-walkthrough",!(await w.ProductSearchAsync("Registrar solicitud ficticia Portal Ensayo",default)).Citations.Any(c=>c.UnitPath.EndsWith(".md")));Check("direct-image-denied-without-audience",Reject(()=>w.WalkthroughCaptureBytes(first.ResultId,first.Id,"inicio",default)));Check("direct-report-denied-without-audience",Reject(()=>w.VisualWalkthrough(first.ResultId,first.Id,default)));}
  await Fixture.Update(root,"2.0");using(DocumentReaderScope.Enter(new(new HashSet<string>{"operador"}))){var current=Fixture.Citations(w,"operador").First();Check("version-update-has-own-source-identity",current.SourceSha256!=first.SourceSha256&&current.SnapshotId!=first.SnapshotId);Check("old-direct-image-does-not-silently-map",Reject(()=>w.WalkthroughCaptureBytes(first.ResultId,first.Id,"inicio",default)));var old=sessions.Get(sessionId,"reader",false)!.Turns[0];Check("old-history-hides-quotes-identities-and-answer",old.Withheld&&old.Citations.All(c=>c.Withheld&&c.Text==""&&c.UnitPath==""&&c.ResultId==""&&c.Id==""&&c.SourceSha256 is null));
   foreach(var change in new[]{"rename","retire","restore"}){var changed=change=="rename"?sessions.Rename(sessionId,"reader",false,new(null,"Renombrada")):sessions.Retire(sessionId,"reader",false,null,change=="retire");Check("mutation-response-redacts-"+change,changed.Turns[0].Withheld&&changed.Turns[0].Citations.All(c=>c.Withheld&&c.UnitPath==""&&c.Id==""&&c.Text==""));}
   var legacy=old with{Withheld=false,Citations=[new(first.ResultId,first.Id,first.UnitPath,null,first.Text)]};Check("legacy-history-resolves-exact-evidence-not-path",QuerySessionStore.RedactEvidence(legacy,w.QueryCitationVisibility()).Withheld);
   Fixture.Core(w).SetDocumentLibraryAccess("walks","operador.md",false);Check("revocation-blocks-new-image",Reject(()=>w.WalkthroughCaptureBytes(current.ResultId,current.Id,"inicio",default)));Check("revocation-does-not-select-other-role",!(await w.ProductSearchAsync("Registrar solicitud ficticia Portal Ensayo rol operador",default)).Citations.Any(c=>c.UnitPath.EndsWith(".md")));}
  Console.WriteLine($"RESULT {count}/{count}");
 }
}
