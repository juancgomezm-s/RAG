using System.Net;
using Rag.RemoteData.Admin;
namespace Rag.Web;

internal static class PointsNamePage
{
    private static string E(object? value)=>WebUtility.HtmlEncode(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture))??"";
    internal static string Form(string question)=>"<section aria-label='Consulta por nombre'><h2>Consultar por nombre, sin conocer el identificador</h2><p>Solo coincidencias exactas tras normalizar tildes, mayúsculas y espacios. Los homónimos requieren aclaración.</p><form method='get' action='/points-example/by-name'><label for='named-question'>Pregunta de ejemplo</label><input id='named-question' name='question' maxlength='240' style='max-width:100%;box-sizing:border-box' size='65' required value='"+E(question)+"'><button type='submit'>Consultar por nombre con fuentes</button></form></section>";
    internal static string Render(PointsNamedResponse response,string visualHtml)
    {
        if(response.Business is {} business&&response.Identity is {} identity)
        {
            var sources=string.Join("",identity.Citations.Select(c=>$"<p>{E(c.QueryId)} · fila {E(c.RowKey)} · {E(c.Column)} = {E(c.Value)} · SHA256 {E(c.QueryFingerprint)}{PointsBusinessPage.Source(c)}</p>"));
            var header=$"<section aria-label='Identidad resuelta'><h2>{E(identity.Name)}</h2><p>{E(identity.Reference)}</p><p>{E(response.Message)}</p><details><summary>Fuente de la coincidencia por nombre</summary>{sources}</details></section>";
            return PointsBusinessPage.RenderWithVisual(business,identity.Customer,"",visualHtml)
                .Replace("<main>","<main>"+header,StringComparison.Ordinal)
                .Replace(Form(PointsNameQuestion.Example),Form(response.Question),StringComparison.Ordinal);
        }
        var choices=response.Choices.Count==0?"":$"<form method='get' action='/points-example/by-name'><input type='hidden' name='question' value='{E(response.Question)}'><label for='choice'>¿A cuál referencia de ejemplo te refieres?</label><select style='max-width:100%' id='choice' name='choice' required><option value=''>Elige una referencia</option>"+string.Join("",response.Choices.Select(c=>$"<option value='{E(c.Customer)}'>{E(c.Name)} · {E(c.Reference)}</option>"))+"</select><button type='submit'>Confirmar referencia</button></form>";
        return "<!doctype html><html lang='es'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>Consulta por nombre — ejemplo ficticio</title><main><p><strong>Ejemplo ficticio; no son clientes reales.</strong></p><a href='/points-example'>Volver a Puntos</a><h1>Consulta por nombre</h1><p role='status'>"+E(response.Message)+"</p>"+choices+Form(response.Question)+"</main></html>";
    }
}
