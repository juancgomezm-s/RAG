using Rag.Web;

// Host mínimo del candidato aislado. No abre archivos de negocio ni conecta fuentes externas.
var enabled=false;
var port=5192;
for(var i=0;i<args.Length;i+=2)
{
    if(i+1>=args.Length)throw new ArgumentException("Usa --fixture points y/o --port entre 5100 y 5199.");
    if(args[i]=="--fixture" && args[i+1]=="points")enabled=true;
    else if(args[i]=="--port" && int.TryParse(args[i+1],out var selected) && selected is >=5100 and <=5199)port=selected;
    else throw new ArgumentException("Opción no admitida para este ejemplo ficticio.");
}
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
builder.Configuration.Sources.Clear();
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
var app=builder.Build();
app.Use(async(context,next)=>
{
    if(context.Request.Host.Value!=$"127.0.0.1:{port}"){context.Response.StatusCode=400;return;}
    context.Response.Headers.CacheControl="no-store";
    await next(context);
});
app.UseStaticFiles();
app.MapGet("/",()=>Results.Redirect("/index.html"));
PointsExampleEndpoints.Map(app,enabled);
await app.RunAsync();
