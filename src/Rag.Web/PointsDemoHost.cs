using System.Net;
using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
namespace Rag.Web;

internal sealed record PointsDemoOptions(string Version,string Mode,string Root,int Port,string Role,int MaxRunMinutes,string RunId);
internal static class PointsDemoHost
{
    internal const string Marker="points-demo-synthetic-only/1";
    internal static PointsDemoOptions Load(string config)
    {
        var options=Wire.Decode<PointsDemoOptions>(File.ReadAllText(config));
        var root=Path.GetFullPath(options.Root);
        var temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        Wire.Require(options.Version=="points-demo/1"&&options.Mode=="synthetic-http-memory"&&options.Port is 5194 or 5195&&options.Role is "cliente" or "supervisor"
            &&options.MaxRunMinutes is >=1 and <=20&&Guid.TryParse(options.RunId,out _),"Configuración demo explícita inválida.");
        Wire.Require(root.StartsWith(temp,StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(root).StartsWith("rag-points-pilot-",StringComparison.Ordinal)
            &&Path.GetFullPath(config).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"El piloto requiere su raíz desechable local; no usa datos del usuario.");
        Paths.NoLinks(root);Wire.Require(File.ReadAllText(Path.Combine(root,"demo.marker"))==Marker,"Falta el marcador de demo sintética.");
        return options with{Root=root};
    }
    internal static void Prepare(string config)
    {
        var o=Load(config);var profile=Path.Combine(o.Root,"qa","profile.json");
        var embedding=Wire.Decode<DocumentEmbeddingProfile>(File.ReadAllText(profile));
        Wire.Require(embedding.Model=="points-visual:fixture","Solo se admite el perfil ficticio preparado.");
        using var connector=new PointsHttpReadConnector(PointsDemoHttpSource.Endpoint,"http-points-synthetic");
        foreach(var role in new[]{"cliente","supervisor"})
        {
            var roleRoot=Path.Combine(o.Root,"qa",role);var prior=Wire.Decode<PointsVisualLinks>(File.ReadAllText(Path.Combine(roleRoot,"links.json")));
            var links=prior with{Links=prior.Links.Select(l=>l with{QueryFingerprint=connector.GetQueryFingerprint("example.points")}).ToList()};
            var output=Path.Combine(roleRoot,"http-links.json");Wire.Require(!File.Exists(output),"La preparación requiere una raíz nueva; no se reescriben vínculos.");
            File.WriteAllText(output,Wire.Encode(links),new UTF8Encoding(false));
        }
        Console.WriteLine("DEMO_PREPARED synthetic-http-memory; no sockets, no models");
    }
    internal static async Task<WebApplication> Build(string config)
    {
        var o=Load(config);var qa=Path.Combine(o.Root,"qa");var role=Path.Combine(qa,o.Role);var authority=$"127.0.0.1:{o.Port}";
        var work=new LocalWorkbench(Path.Combine(role,"state"),null,Path.Combine(qa,"profile.json"),null,"pointsvisual",false,null,null,null);
        var links=PointsVisualEvidence.Load(Path.Combine(role,"http-links.json"),work);
        var source=new PointsDemoHttpSource(Path.Combine(o.Root,"http-bodies"));
        var connector=new PointsHttpReadConnector(PointsDemoHttpSource.Endpoint,"http-points-synthetic",source.Transport());
        var reader=connector.CreateReader(new HashSet<RemoteOperation>{RemoteOperation.DataRead},new HashSet<string>{"E001","E003","E004","E005","E006","E777"});
        var builder=WebApplication.CreateBuilder();builder.Configuration.Sources.Clear();builder.WebHost.ConfigureKestrel(k=>{k.Listen(IPAddress.Loopback,o.Port);k.Limits.MaxRequestBodySize=8192;});
        var app=builder.Build();
        app.Use(async(http,next)=>
        {
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            if(http.Request.Host.ToString()!=authority){http.Response.StatusCode=403;return;}
            try{await next();}catch(InvalidOperationException ex){http.Response.StatusCode=409;await http.Response.WriteAsJsonAsync(new{error=ex.Message});}
        });
        PointsExampleEndpoints.MapConfiguredReader(app,reader,links);VisualEvidenceEndpoints.MapReadOnly(app,work);
        app.MapGet("/api/demo/status",()=>Results.Ok(new{mode=o.Mode,runId=o.RunId,role=o.Role,version=source.State.Current.Version,bind="127.0.0.1",port=o.Port,isFictional=true,provider="HTTP en memoria; sin red ni credenciales"}));
        app.MapPost("/api/demo/source/advance",async(HttpContext http)=>
        {
            if(http.Request.Headers.Origin.ToString()!="http://"+authority)return Results.StatusCode(403);
            if(!http.Request.HasJsonContentType()||http.Request.ContentLength>16)return Results.BadRequest();
            using var payload=await JsonDocument.ParseAsync(http.Request.Body,cancellationToken:http.RequestAborted);
            if(payload.RootElement.ValueKind!=JsonValueKind.Object||payload.RootElement.EnumerateObject().Any())return Results.BadRequest();
            source.State.Current=PointsDemoDataset.Second();return Results.Ok(new{version=source.State.Current.Version,isFictional=true});
        });
        PdfOriginalEndpoints.Map(app,work);
        app.MapGet("/api/evidence/{resultId}/{evidenceId}/text",(string resultId,string evidenceId,CancellationToken ct)=>
        {var evidence=work.Evidence(resultId,evidenceId,ct,true);Wire.Require(evidence.View.Page is null,"La cita no identifica texto.");return Results.Text(new UTF8Encoding(false,true).GetString(evidence.Original!),"text/plain; charset=utf-8");});
        app.MapGet("/",()=>Results.Content(Home(o),"text/html; charset=utf-8"));
        app.Lifetime.ApplicationStopped.Register(()=>{connector.Dispose();source.DisposeAsync().AsTask().GetAwaiter().GetResult();});
        await Task.CompletedTask;return app;
    }
    internal static async Task Run(string config)
    {
        var o=Load(config);await using var app=await Build(config);using var lifetime=new CancellationTokenSource(TimeSpan.FromMinutes(o.MaxRunMinutes));
        Console.WriteLine($"POINTS_DEMO http://127.0.0.1:{o.Port}/ RUN={o.RunId} ROOT={o.Root}");
        try{await app.RunAsync(lifetime.Token);}catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
    }
    private static string Home(PointsDemoOptions options)=>$$"""
    <!doctype html><html lang="es"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Piloto Puntos — demo sintética</title>
    <style>body{font:17px system-ui;background:#f4f6fa;color:#17243b}main{max-width:850px;margin:40px auto;padding:24px}section{background:white;padding:24px;border-radius:12px;margin:18px 0}a,button{display:inline-block;padding:12px;margin:8px}input{max-width:100%}</style>
    <main><h1>Piloto local de Puntos</h1><p><strong>Solo datos sintéticos. No son datos del usuario.</strong> Proveedor HTTP en memoria; no conecta servicios externos ni modelos.</p>
    <section><h2>Consultar con fuentes</h2><a href="/points-example">Puntos por nombre o ID</a><a href="/points-example/by-name">Consultar Juan Carlos con figura y recorrido</a><p>Rol documental: {{WebUtility.HtmlEncode(options.Role)}}. Las imágenes del recorrido son sintéticas y sus transiciones no verificadas.</p></section>
    <section><h2>Cambiar la fuente sintética</h2><p id="version">Cargando versión…</p><button id="advance" type="button">Avanzar fuente a r2 (1550 puntos / P103)</button><p>Después vuelve a consultar: la respuesta anterior permanece como una observación de r1, sin actualización automática.</p></section>
    <p>Escucha exclusiva en 127.0.0.1:{{options.Port}}; cierre automático en {{options.MaxRunMinutes}} minutos. Para detener, usa Stop-Demo.ps1 con este config.</p></main>
    <script>async function status(){const r=await fetch('/api/demo/status',{cache:'no-store'});const s=await r.json();document.getElementById('version').textContent='Versión actual: '+s.version;}document.getElementById('advance').onclick=async()=>{const r=await fetch('/api/demo/source/advance',{method:'POST',headers:{'Content-Type':'application/json'},body:'{}'});if(!r.ok){document.getElementById('version').textContent='No se pudo cambiar la fuente: '+r.status;return;}await status();};status();</script></html>
    """;
}
