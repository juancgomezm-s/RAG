using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;
static class MigrationHost
{
 internal static ProductContext Context(LocalWorkbench work,string root,int port,Func<HttpContext,bool> admin,Func<HttpContext,bool> contribute,bool identity=false){var settings=new ProductSettings{StateDirectory=Path.Combine(root,"state")};settings.Overlay(new(){["--state"]=settings.StateDirectory});return new(){Workbench=work,Settings=settings,Authority="127.0.0.1:"+port,Port=port,Gate=new(1),IsAdmin=admin,CanContribute=contribute,IdentityEnabled=identity,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};}
 internal static async Task Run(string root,int port,string role,string? python,string? worker,bool external=false){
  if(port is 5078 or 5079 or 5197||role is not("admin" or "reader" or "admin-fault"))throw new Exception("Isolated test host only");Directory.CreateDirectory(root);Directory.CreateDirectory(Path.Combine(root,"input-one"));var w=MigrationFixture.Work(root,"one",python,worker);if(external)w.UseExternalIndexStorage();
  if(role=="admin-fault")MigrationFixture.Core(w).LibraryMigrationCheckpoint=s=>{if(s=="BeforeSeal")throw new IOException("synthetic migration fault");};
  var b=WebApplication.CreateSlimBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=b.Build();app.UseStaticFiles(new StaticFileOptions{FileProvider=new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot"))});var ctx=Context(w,root,port,_=>role!="reader",_=>role!="reader");ProductEndpoints.Map(app,ctx);
  app.MapGet("/api/identity",()=>new{enabled=false});QuerySessionEndpoints.Map(app,w,new QuerySessionStore(Path.Combine(root,"state")){Visibility=w.CitationVisibility},ctx.Authority,ctx.Gate,_=>true);
  app.MapGet("/api/evidence/{resultId}/{evidenceId}",(string resultId,string evidenceId,int? sourcePage,string? sourceVersion,CancellationToken ct)=>sourcePage.HasValue?w.SourcePageCitation(resultId,evidenceId,sourcePage.Value,ct,sourceVersion):w.Evidence(resultId,evidenceId,ct).View);
  app.MapGet("/api/evidence/{resultId}/{evidenceId}/figures",(string resultId,string evidenceId,string? query,CancellationToken ct)=>w.PdfFigures(resultId,evidenceId,query??"",ct));
  app.MapGet("/api/evidence/{resultId}/{evidenceId}/figures/{figureId}",(string resultId,string evidenceId,string figureId,int? sourcePage,string? sourceVersion,bool? layout,CancellationToken ct)=>Results.File(sourcePage.HasValue?w.SourcePageFigureBytes(resultId,evidenceId,sourcePage.Value,figureId,ct,sourceVersion):w.PdfFigureBytes(resultId,evidenceId,figureId,ct,layout==true),"image/png"));PdfOriginalEndpoints.Map(app,w);
  await app.StartAsync();File.WriteAllText(Path.Combine(root,"host.ready.json"),Wire.Encode(new{pid=Environment.ProcessId,origin="http://127.0.0.1:"+port,role}));await app.WaitForShutdownAsync();
 }
}
