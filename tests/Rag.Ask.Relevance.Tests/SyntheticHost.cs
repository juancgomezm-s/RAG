using System.Net;
using System.Reflection;
using Microsoft.Extensions.FileProviders;
using Rag.Core;
using Rag.Web;

static class SyntheticHost
{
    internal static async Task Run(string root,int port)
    {
        if(port is 5078 or 5079 or 5197||Directory.Exists(root))throw new Exception("New synthetic root and own port required");
        var input=Path.Combine(root,"input");Directory.CreateDirectory(input);var state=Path.Combine(root,"state");
        File.WriteAllText(Path.Combine(input,"water.md"),"# Agua\nEl agua cambia de estado mediante evaporación. La evaporación requiere energía.\n");
        await new Workspace(state).SyncDocumentLibraryAsync("water",input,new Constant());
        var profile=Path.Combine(root,"embeddings.json");File.WriteAllText(profile,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",Constant.VectorSpace.Model,Constant.VectorSpace.Revision,2,VerifyModel:false)));
        var offline=false;var work=new LocalWorkbench(state,null,profile,null,"water",false,null,null,null);
        typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(work,new DocumentEmbeddingConfiguration(Constant.VectorSpace,1,()=>new Constant(offline),()=>new("synthetic",Constant.VectorSpace.Model,new string('a',64),"Synthetic")));
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=builder.Build();
        app.Use(async(http,next)=>{using var scope=DocumentReaderScope.Enter(new(new HashSet<string>{"reader"}));try{await next();}catch(Exception e)when(e is InvalidOperationException or IOException){http.Response.StatusCode=409;await http.Response.WriteAsJsonAsync(new{error="Fuente no disponible para esta versión o acceso."});}});
        app.UseStaticFiles(new StaticFileOptions{FileProvider=new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot"))});
        var settings=new ProductSettings{StateDirectory=state};settings.Overlay(new(){["--state"]=state});
        var context=new ProductContext{Workbench=work,Settings=settings,Authority="127.0.0.1:"+port,Port=port,Gate=new(1),IsAdmin=_=>false,CanContribute=_=>false,IdentityEnabled=false,Ui="product",McpEnabled=false,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
        ProductEndpoints.Map(app,context);QuerySessionEndpoints.Map(app,work,new QuerySessionStore(state),context.Authority,context.Gate,_=>false);VisualEvidenceEndpoints.MapReadOnly(app,work);
        app.MapGet("/api/identity",()=>new{enabled=false});
        app.MapGet("/api/evidence/{result}/{evidence}",(string result,string evidence)=>work.Evidence(result,evidence,default).View);
        // Only this synthetic test executable exposes control routes. They are never part of Rag.Web.
        app.MapPost("/test/offline",()=>{offline=true;return Results.Ok();});
        app.MapPost("/test/recover",()=>{offline=false;return Results.Ok();});
        app.MapPost("/test/revoke",()=>{new Workspace(state).SetDocumentLibraryAccess("water","water.md",false);return Results.Ok();});
        await app.RunAsync();
    }
}
