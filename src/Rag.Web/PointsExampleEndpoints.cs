using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
namespace Rag.Web;

internal static class PointsExampleEndpoints
{
    internal static void Map(WebApplication app,bool enabled)
        =>MapWithVisual(app,enabled,null);
    internal static PointsSourceReadiness MapConfiguredReader(WebApplication app,PointsExampleReader reader,PointsVisualEvidence? visual)
    {
        app.MapGet("/api/points-example/status",()=>Results.Ok(new{enabled=true,isFictional=true}));
        MapReaderRoutes(app,reader,visual);
        return PointsSourceReadiness.Unverified();
    }
    internal static PointsSourceReadiness MapWithVisual(WebApplication app,bool enabled,PointsVisualEvidence? visual)
    {
        app.MapGet("/api/points-example/status",()=>Results.Ok(new{enabled,isFictional=true}));
        if(!enabled)return PointsSourceReadiness.Disabled(); // No fixture, grants or business routes in the ordinary host.
        var connector=new SqliteFixtureRemoteConnector(includePointsExample:true);
        var reader=new PointsExampleReader(connector,new HashSet<RemoteOperation>{RemoteOperation.DataRead});
        app.Lifetime.ApplicationStopped.Register(()=>connector.DisposeAsync().AsTask().GetAwaiter().GetResult());
        MapReaderRoutes(app,reader,visual);
        return PointsSourceReadiness.ClosedSqlite(reader);
    }
    internal static void MapReaderRoutes(WebApplication app,PointsExampleReader reader,PointsVisualEvidence? visual)
    {
        PointsNameEndpoints.Map(app,reader,visual);
        app.MapGet("/points-example",async (string? customer,string? origin,string? question,HttpContext http,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if(origin?.Length>80)return Results.BadRequest("El filtro de origen admite hasta 80 caracteres.");
            try{
                if(question is not null){var response=await PointsBusinessQuestion.AnswerAsync(reader,customer??"E001",question,ct);return Results.Content(PointsBusinessPage.RenderWithVisual(response,customer??"E001",origin??"",visual?.Render(response,ct)??""),"text/html; charset=utf-8",statusCode:response.Facts is {} facts?StatusCode(facts):422);}
                var answer=await reader.ReadAsync(customer??"E001",ct);return Results.Content(PointsExamplePage.RenderFiltered(answer,false,origin??""),"text/html; charset=utf-8",statusCode:StatusCode(answer));}
            catch(ArgumentException){return Results.Content(PointsExamplePage.RenderInvalidInput(),"text/html; charset=utf-8",statusCode:400);}
            catch(RemoteDataException ex) when(ex.Code==RemoteErrorCode.PermissionDenied){return Results.StatusCode(403);}
        });
        app.MapGet("/api/points-example",async (string? customer,CancellationToken ct)=>
        {
            try{var answer=await reader.ReadAsync(customer??"E001",ct);return Results.Json(answer,statusCode:StatusCode(answer));}
            catch(ArgumentException){return Results.BadRequest("Identificador de ejemplo inválido.");}
            catch(RemoteDataException ex) when(ex.Code==RemoteErrorCode.PermissionDenied){return Results.StatusCode(403);}
        });
        app.MapGet("/api/points-example/ask",async(string? customer,string? question,CancellationToken ct)=>
        {
            try{var response=await PointsBusinessQuestion.AnswerAsync(reader,customer??"E001",question??"",ct);return Results.Json(response,statusCode:response.Facts is {} facts?StatusCode(facts):422);}
            catch(ArgumentException){return Results.BadRequest("Identificador de ejemplo inválido.");}
            catch(RemoteDataException ex) when(ex.Code==RemoteErrorCode.PermissionDenied){return Results.StatusCode(403);}
        });
    }
    internal static int StatusCode(PointsExampleAnswer answer)=>answer.Status switch{"SourceUnavailable" or "IncompleteSource" or "SourceChanged"=>503,"NotFound"=>404,_=>200};
}
