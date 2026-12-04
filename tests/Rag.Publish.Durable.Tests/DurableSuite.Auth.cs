using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

static partial class DurableSuite
{
 [SupportedOSPlatform("windows")]
 static async Task Auth(string output){
  var root=Path.Combine(output,"Windows-access");var source=await Seed(root);using var child=Spawn(root,"BeforeSync",true);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
  var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var id=core.ReadDocumentLibraryPublishJob("control")!.Id;
  var policyFile=Path.Combine(root,"policy.json");File.WriteAllText(policyFile,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));var policy=AccessPolicy.Load(policyFile);
  var credentials=new ServiceCredentialStore(Path.Combine(root,"state"));var(reader,readerToken)=credentials.Issue(new("synthetic-reader",[new("library:control","reader")],1),"synthetic-owner",DateTimeOffset.UtcNow);var(contributor,token)=credentials.Issue(new("synthetic-contributor",[new("library:control","contributor")],1),"synthetic-owner",DateTimeOffset.UtcNow);
  var b=WebApplication.CreateSlimBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));await using var app=b.Build();WindowsIdentityAccess.UseWindowsIdentity(app,policy,"library:control");
  var settings=new ProductSettings{StateDirectory=Path.Combine(root,"state")};settings.Overlay(new(){["--state"]=settings.StateDirectory});
  var ctx=new ProductContext{Workbench=work,Settings=settings,Authority="",Port=0,Gate=new(1),IsAdmin=http=>WindowsIdentityAccess.IsAdministrator(http,policy,"library:control"),CanContribute=http=>RequestIdentity.Principal(http)is{}p&&policy.RoleFor(p,"library:control")>=AccessRole.Contributor,IdentityEnabled=true,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
  // Authority is immutable. Reserve the URL before mapping the production origin guards.
  await app.StartAsync();var origin=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
  // Restart route construction on an explicit free port rather than altering origin guards.
  await app.StopAsync();
  var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,new Uri(origin).Port));await using var host=builder.Build();WindowsIdentityAccess.UseWindowsIdentity(host,policy,"library:control");
  var context=new ProductContext{Workbench=work,Settings=settings,Authority=new Uri(origin).Authority,Port=new Uri(origin).Port,Gate=ctx.Gate,IsAdmin=ctx.IsAdmin,CanContribute=ctx.CanContribute,IdentityEnabled=true,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};WindowsIdentityAccess.MapServiceCredentials(host,credentials);ProductEndpoints.Map(host,context);await host.StartAsync();
  using var anonymous=new HttpClient{BaseAddress=new(origin)};using var read=new HttpClient{BaseAddress=new(origin)};read.DefaultRequestHeaders.Authorization=new("Bearer",readerToken);read.DefaultRequestHeaders.Add("Origin",origin);using var contribute=new HttpClient{BaseAddress=new(origin)};contribute.DefaultRequestHeaders.Authorization=new("Bearer",token);contribute.DefaultRequestHeaders.Add("Origin",origin);using var admin=new HttpClient(new HttpClientHandler{UseDefaultCredentials=true,UseProxy=false}){BaseAddress=new(origin)};admin.DefaultRequestHeaders.Add("Origin",origin);
  foreach(var path in new[]{"/api/documents/publish/status","/api/documents/publish/resume","/api/documents/publish/cancel"}){
   using var response=path.EndsWith("status",StringComparison.Ordinal)?await anonymous.GetAsync(path):await anonymous.PostAsJsonAsync(path,new{job=id});Check("anonymous-cannot-read-or-control-job-"+path,(int)response.StatusCode is 401 or 403);
   using var denied=path.EndsWith("status",StringComparison.Ordinal)?await read.GetAsync(path):await read.PostAsJsonAsync(path,new{job=id});Check("reader-cannot-read-or-control-job-"+path,denied.StatusCode==HttpStatusCode.Forbidden);
  }
  Check("contributor-can-read-own-library-job-status",(await contribute.GetAsync("/api/documents/publish/status")).StatusCode==HttpStatusCode.OK);
  foreach(var action in new[]{"resume","cancel"})Check("contributor-cannot-replay-original-admin-grant-"+action,(await contribute.PostAsJsonAsync("/api/documents/publish/"+action,new{job=id})).StatusCode==HttpStatusCode.Forbidden);
  admin.DefaultRequestHeaders.Remove("Origin");Check("resume-requires-original-origin-CSRF-guard",(await admin.PostAsJsonAsync("/api/documents/publish/resume",new{job=id})).StatusCode==HttpStatusCode.Forbidden);admin.DefaultRequestHeaders.Add("Origin",origin);
  Check("wrong-job-cannot-select-another-cut",(await admin.PostAsJsonAsync("/api/documents/publish/resume",new{job=Guid.NewGuid()})).StatusCode==HttpStatusCode.Conflict);
  Check("client-cannot-replace-stored-visibility-option",(await admin.PostAsJsonAsync("/api/documents/publish/resume",new{job=id,visible=false})).StatusCode==HttpStatusCode.BadRequest);
  credentials.Revoke(contributor.Id,DateTimeOffset.UtcNow);Check("revoked-service-credential-rejected",(await contribute.PostAsJsonAsync("/api/documents/publish/resume",new{job=id})).StatusCode==HttpStatusCode.Unauthorized);
  Check("current-Windows-administrator-can-resume",(await admin.PostAsJsonAsync("/api/documents/publish/resume",new{job=id})).StatusCode==HttpStatusCode.OK);Check("authorized-resume-keeps-same-job",(await Terminal(work)).GetProperty("state").GetString()=="Done"&&core.ReadDocumentLibraryPublishJob("control")!.Id==id);
  File.WriteAllText(Path.Combine(source,"hidden-next.txt"),"FICTICIO futuro documento sin conceder visibilidad.");work.ProductPublishCheckpoint=stage=>{if(stage=="BeforeSync")throw new IOException("Synthetic interruption");};await Start(work,false);await Terminal(work);work.ProductPublishCheckpoint=null;var hidden=core.ReadDocumentLibraryPublishJob("control")!;
  var(_,nextToken)=credentials.Issue(new("synthetic-current-contributor",[new("library:control","contributor")],1),"synthetic-owner",DateTimeOffset.UtcNow);contribute.DefaultRequestHeaders.Authorization=new("Bearer",nextToken);
  Check("contributor-can-resume-original-unchecked-option",(await contribute.PostAsJsonAsync("/api/documents/publish/resume",new{job=hidden.Id})).StatusCode==HttpStatusCode.OK&&(await Terminal(work)).GetProperty("state").GetString()=="Done"&&!core.GetDocumentLibraryAdministration("control")!.Documents.Single(d=>d.Document.Path=="hidden-next.txt").Allowed);
  await host.StopAsync();WindowsIdentityAccess.ServiceCredentials=null;
 }
}
