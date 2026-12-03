using System.Globalization;
using System.Text;

namespace Rag.RemoteData.Admin;

public sealed record PointsBusinessResponse(string Version, string Question, string Disposition,
    string Message, string[] RequestedFacts, PointsExampleAnswer? Facts);

/// <summary>Preguntas explícitas soportadas por la fixture. No resuelve SQL ni interpreta preguntas abiertas.</summary>
public static class PointsBusinessQuestion
{
    public const string Combined = "¿Cuántos puntos tengo, de dónde salen y cuál fue mi último pedido?";
    public static IReadOnlyList<string> Examples { get; } = Array.AsReadOnly(new[] {
        Combined, "¿Cuántos puntos tengo?", "¿De dónde salen mis puntos?", "¿Cuál fue mi último pedido?" });

    private static string Normalize(string value)
    {
        var text = value.Normalize(NormalizationForm.FormD);
        return string.Concat(text.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
            && !char.IsPunctuation(c) && !char.IsWhiteSpace(c))).ToLowerInvariant();
    }

    public static async Task<PointsBusinessResponse> AnswerAsync(PointsExampleReader reader,string customer,
        string question,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(question.Length is <1 or >240)
            return new("points-business/1", "", "UnsupportedQuestion", "Escribe una de las preguntas disponibles (hasta 240 caracteres).", [], null);
        var index=Examples.ToList().FindIndex(q=>Normalize(q)==Normalize(question));
        if(index<0)
            return new("points-business/1",question,"UnsupportedQuestion",
                "No puedo responder esa pregunta con las consultas de este ejemplo. Elige una pregunta disponible; no se infieren hechos faltantes.",[],null);
        string[] requested=index switch {1=>["balance"],2=>["movements"],3=>["lastOrder"],_=>["balance","movements","lastOrder"]};
        var facts=await reader.ReadSelectedAsync(customer,requested.Contains("balance")||requested.Contains("movements"),requested.Contains("lastOrder"),cancellation);
        if(!requested.Contains("balance"))facts=facts with{Balance=null,BalanceBasis=""};
        return new("points-business/1",question,facts.Status,
            "Respuesta de la fuente ficticia; el último pedido es un dato independiente del saldo.",requested,facts);
    }
}
