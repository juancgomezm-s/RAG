using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
namespace Rag.Web;

internal static class PointsExampleEndpoints
{
    internal static void Map(WebApplication app,bool enabled)
    {
        app.MapGet("/api/points-example/status",()=>Results.Ok(new{enabled,isFictional=true}));
        if(!enabled)return; // No fixture, grants or business routes in the ordinary host.
        var connector=new SqliteFixtureRemoteConnector(includePointsExample:true);
        var reader=new PointsExampleReader(connector,new HashSet<RemoteOperation>{RemoteOperation.DataRead});
        app.Lifetime.ApplicationStopped.Register(()=>connector.DisposeAsync().AsTask().GetAwaiter().GetResult());
        app.MapGet("/points-example",async (string? customer,string? origin,string? question,CancellationToken ct)=>
        {
            if(origin?.Length>80)return Results.BadRequest("El filtro de origen admite hasta 80 caracteres.");
            try{
                if(question is not null){var response=await PointsBusinessQuestion.AnswerAsync(reader,customer??"E001",question,ct);return Results.Content(PointsBusinessPage.Render(response,customer??"E001",origin??""),"text/html; charset=utf-8",statusCode:response.Facts is {} facts?StatusCode(facts):422);}
                var answer=await reader.ReadAsync(customer??"E001",ct);return Results.Content(PointsExamplePage.RenderFiltered(answer,false,origin??""),"text/html; charset=utf-8",statusCode:StatusCode(answer));}
            catch(ArgumentException){return Results.Content(PointsExamplePage.RenderInvalidInput(),"text/html; charset=utf-8",statusCode:400);}
        });
        app.MapGet("/api/points-example",async (string? customer,CancellationToken ct)=>
        {
            try{var answer=await reader.ReadAsync(customer??"E001",ct);return Results.Json(answer,statusCode:StatusCode(answer));}
            catch(ArgumentException){return Results.BadRequest("Identificador de ejemplo inválido.");}
        });
        app.MapGet("/api/points-example/ask",async(string? customer,string? question,CancellationToken ct)=>
        {
            try{var response=await PointsBusinessQuestion.AnswerAsync(reader,customer??"E001",question??"",ct);return Results.Json(response,statusCode:response.Facts is {} facts?StatusCode(facts):422);}
            catch(ArgumentException){return Results.BadRequest("Identificador de ejemplo inválido.");}
        });
    }
    internal static int StatusCode(PointsExampleAnswer answer)=>answer.Status switch{"SourceUnavailable"=>503,"NotFound"=>404,_=>200};
}
