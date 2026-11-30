using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
namespace Rag.Web;

internal static class PointsNameEndpoints
{
    internal static int Status(PointsNamedResponse response)=>response.Disposition switch
    {"SourceUnavailable" or "IncompleteSource" or "SourceChanged"=>503,"NotFound"=>404,"UnsupportedQuestion"=>422,"InvalidSelection"=>409,_=>200};
    internal static void Map(WebApplication app,PointsExampleReader reader,PointsVisualEvidence? visual)
    {
        app.MapGet("/points-example/by-name",async(string? question,string? choice,HttpContext http,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if(http.Request.Query.ContainsKey("customer"))return Results.Content(PointsNamePage.Render(new("points-name/1","","UnsupportedQuestion","La consulta por nombre no acepta un identificador. Vuelve a Puntos para consultar por ID.",[],null,null),""),"text/html; charset=utf-8",statusCode:400);
            try
            {
                var response=await PointsNameQuestion.AnswerAsync(reader,question??PointsNameQuestion.Example,choice,ct);
                return Results.Content(PointsNamePage.Render(response,response.Business is {} b?visual?.Render(b,ct)??"":""),"text/html; charset=utf-8",statusCode:Status(response));
            }
            catch(ArgumentException){return Results.Content(PointsNamePage.Render(new("points-name/1","","UnsupportedQuestion","Pregunta o selección inválida.",[],null,null),""),"text/html; charset=utf-8",statusCode:400);}
            catch(RemoteDataException ex) when(ex.Code==RemoteErrorCode.PermissionDenied){return Results.StatusCode(403);}
        });
        app.MapGet("/api/points-example/by-name",async(string? question,string? choice,HttpContext http,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if(http.Request.Query.ContainsKey("customer"))return Results.BadRequest("La consulta por nombre no acepta customer; usa la ruta por ID.");
            try{var response=await PointsNameQuestion.AnswerAsync(reader,question??"",choice,ct);return Results.Json(response,statusCode:Status(response));}
            catch(ArgumentException){return Results.BadRequest("Pregunta o selección inválida.");}
            catch(RemoteDataException ex) when(ex.Code==RemoteErrorCode.PermissionDenied){return Results.StatusCode(403);}
        });
    }
}
