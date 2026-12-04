using Microsoft.AspNetCore.Http.Features;
using System.Text.Json;
using Rag.Core;
namespace Rag.Web;

internal static class VisualEvidenceEndpoints
{
    internal const int CaptureBodyLimit=2*1024*1024;
    internal static void MapQuery(WebApplication app,LocalWorkbench workbench,string authority,SemaphoreSlim gate)
    {
        app.MapPost("/api/search",async(SearchInput input,HttpContext http,CancellationToken cancellation)=>{
            if(input.ReviewId.HasValue&&http.Request.Headers.Origin.ToString()!="http://"+authority)return Results.StatusCode(403);
            if(!await gate.WaitAsync(0,cancellation))return Results.Json(new{error="Hay una consulta en curso. Intenta de nuevo cuando termine."},statusCode:429);
            try{return Results.Ok(await workbench.SearchWithSourcePagesAsync(input,cancellation));}finally{gate.Release();}
        });
    }
    internal static void MapReadOnly(WebApplication app,LocalWorkbench workbench)
    {
        app.MapGet("/api/evidence/{resultId}/{evidenceId}/wikipedia/figures/{figureId}",
            (string resultId,string evidenceId,string figureId,HttpContext http,CancellationToken token)=>{
                var bytes=workbench.WikipediaFigureBytes(resultId,evidenceId,figureId,token);
                http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
                return Results.File(bytes,"image/png");
            });
        app.MapGet("/api/evidence/{resultId}/{evidenceId}/figures",(string resultId,string evidenceId,string? query,CancellationToken token)=>Results.Ok(workbench.PdfFigures(resultId,evidenceId,query??"",token)));
        app.MapGet("/api/evidence/{resultId}/{evidenceId}/figures/{figureId}",(string resultId,string evidenceId,string figureId,int? sourcePage,string? sourceVersion,bool? layout,HttpContext http,CancellationToken token)=>{
            Wire.Require(!sourcePage.HasValue||layout is not true,"Localizadores visuales incompatibles.");
            Wire.Require(sourceVersion is null||sourcePage.HasValue,"La versión requiere un localizador de página.");
            var bytes=sourcePage.HasValue?workbench.SourcePageFigureBytes(resultId,evidenceId,sourcePage.Value,figureId,token,sourceVersion):workbench.PdfFigureBytes(resultId,evidenceId,figureId,token,layout??false);http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";return Results.File(bytes,"image/png");
        });
        app.MapGet("/api/evidence/{resultId}/{evidenceId}/walkthrough",(string resultId,string evidenceId,HttpContext http,CancellationToken token)=>{http.Response.Headers.CacheControl="no-store";return Results.Ok(workbench.VisualWalkthrough(resultId,evidenceId,token));});
        app.MapGet("/api/evidence/{resultId}/{evidenceId}/walkthrough/captures/{stepId}",(string resultId,string evidenceId,string stepId,HttpContext http,CancellationToken token)=>{
            var bytes=workbench.WalkthroughCaptureBytes(resultId,evidenceId,stepId,token);http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";return Results.File(bytes,"image/png");
        });
    }
    internal static void MapCaptureIngest(WebApplication app,LocalWorkbench workbench,string authority,SemaphoreSlim gate)
    {
        if(!workbench.ManagesLibrary)return;
        app.MapPost("/api/library/maintenance/walkthrough-captures",(Func<HttpContext,Task<IResult>>)(http=>IngestCapture(http,workbench,authority,gate)));
    }
    internal static async Task<IResult> IngestCapture(HttpContext http,LocalWorkbench workbench,string authority,SemaphoreSlim gate)
    {
        if(http.Request.Headers.Origin.ToString()!="http://"+authority)return Results.StatusCode(403);
        if(!http.Request.HasJsonContentType())return Results.StatusCode(415);
        if(http.Request.ContentLength>CaptureBodyLimit)return Results.StatusCode(413);
        var feature=http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if(feature is {IsReadOnly:false})feature.MaxRequestBodySize=CaptureBodyLimit;
        var token=http.RequestAborted;VisualWalkthroughIngestInput? input;
        try
        {
            // Bound chunked and in-process requests too; the host default remains 8 KiB.
            using var body=new MemoryStream();var buffer=new byte[8192];int read;
            while((read=await http.Request.Body.ReadAsync(buffer,token))>0){if(body.Length+read>CaptureBodyLimit)return Results.StatusCode(413);await body.WriteAsync(buffer.AsMemory(0,read),token);}
            input=JsonSerializer.Deserialize<VisualWalkthroughIngestInput>(body.ToArray(),Wire.Json);
        }
        catch(JsonException){return Results.BadRequest(new{error="La solicitud de capturas contiene campos desconocidos o inválidos."});}
        catch(BadHttpRequestException ex) when(ex.StatusCode==413){return Results.StatusCode(413);}
        if(input is null)return Results.BadRequest(new{error="Falta la solicitud de capturas."});
        if(!await gate.WaitAsync(0,token))return Results.Json(new{error="Hay una operación en curso. Intenta de nuevo cuando termine."},statusCode:429);
        try{return Results.Ok(workbench.IngestWalkthroughCaptures(input,token));}finally{gate.Release();}
    }
}
