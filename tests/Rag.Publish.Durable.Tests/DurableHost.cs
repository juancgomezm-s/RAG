using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Rag.Core;
using Rag.Web;

static class DurableHost
{
 internal static async Task Run(string root,int port,string barrier,string? python,string? worker){
  if(port is 5078 or 5079 or 5197||barrier is not ("AfterSeal" or "none"))throw new Exception("Isolated host only");
  Directory.CreateDirectory(root);var source=Path.Combine(root,"input");Directory.CreateDirectory(source);
  var state=Path.Combine(root,"state");var core=new Workspace(state);core.RegisterIndexedDocumentLibrary("durable",source);
  var work=Fixture.Work(root,"durable",source,python,worker);
  Fixture.Core(work).ProductPublishCheckpoint=stage=>{if(stage!=barrier)return;File.WriteAllText(Path.Combine(root,"sealed.ready"),Wire.Encode(new{pid=Environment.ProcessId,stage,job=core.ReadDocumentLibraryPublishJob("durable")!.Id}));using var signal=new ManualResetEventSlim();signal.Wait(TimeSpan.FromSeconds(90));throw new Exception("QA parent must terminate own host at barrier");};
  var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=builder.Build();
  app.UseStaticFiles(new Microsoft.AspNetCore.Builder.StaticFileOptions{FileProvider=new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot"))});
  var settings=new ProductSettings{StateDirectory=state};settings.Overlay(new(){["--state"]=state});
  var ctx=new ProductContext{Workbench=work,Settings=settings,Authority="127.0.0.1:"+port,Port=port,Gate=new(1),
    IsAdmin=_=>true,CanContribute=_=>true,IdentityEnabled=false,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
  ProductEndpoints.Map(app,ctx);
  QuerySessionEndpoints.Map(app,work,new QuerySessionStore(state){Visibility=work.CitationVisibility},ctx.Authority,ctx.Gate,_=>true);
  // Read-only evidence endpoints use the production handlers, not fixture responses.
  app.MapGet("/api/evidence/{resultId}/{evidenceId}",(string resultId,string evidenceId,CancellationToken ct)=>work.Evidence(resultId,evidenceId,ct).View);
  app.MapGet("/api/evidence/{resultId}/{evidenceId}/figures",(string resultId,string evidenceId,string? query,CancellationToken ct)=>work.PdfFigures(resultId,evidenceId,query??"",ct));
  app.MapGet("/api/evidence/{resultId}/{evidenceId}/figures/{figureId}",(string resultId,string evidenceId,string figureId,bool? layout,CancellationToken ct)=>Microsoft.AspNetCore.Http.Results.File(work.PdfFigureBytes(resultId,evidenceId,figureId,ct,layout==true),"image/png"));
  PdfOriginalEndpoints.Map(app,work);
  await app.StartAsync();File.WriteAllText(Path.Combine(root,"host.ready.json"),Wire.Encode(new{pid=Environment.ProcessId,origin=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(),synthetic=true}));
  await app.WaitForShutdownAsync();
 }
}
