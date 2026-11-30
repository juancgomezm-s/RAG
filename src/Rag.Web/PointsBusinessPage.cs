using System.Globalization;
using System.Net;
using Rag.RemoteData.Admin;
namespace Rag.Web;

internal static class PointsBusinessPage
{
    private static string E(object? value)=>WebUtility.HtmlEncode(Convert.ToString(value,CultureInfo.InvariantCulture))??"";
    internal static string Source(ExampleFactCitation citation)=>citation.Source is {} source?Proof(source):"";
    private static string Proof(Rag.RemoteData.Contracts.RemoteResultProvenance source)=>$"<small>Fuente declarada: {E(source.SourceId)} · versión {E(source.SourceVersion)} · respuesta SHA256 {E(source.ResponseSha256)} · cobertura declarada {(source.Complete?"completa":"parcial")}</small>";
    internal static string Sources(PointsExampleAnswer answer)=>answer.Sources is not {} sources?"":"<details><summary>Respuestas de la fuente externa</summary>"+string.Join("",sources.Select(s=>"<p>"+E(s.Key)+" · "+Proof(s.Value)+"</p>"))+"</details>";
    internal static string Form(string customer,string question)=>$"<section aria-label='Pregunta de negocio'><h2>Pregunta sobre este cliente ficticio</h2><p>Este ejemplo reconoce estas cuatro preguntas, con o sin tildes y signos. Los datos faltantes permanecen desconocidos.</p><form method='get' action='/points-example'><input type='hidden' name='customer' value='{E(customer)}'><label for='question'>Pregunta disponible</label><input id='question' name='question' list='business-questions' maxlength='240' size='45' value='{E(question)}' required><datalist id='business-questions'>"+string.Join("",PointsBusinessQuestion.Examples.Select(q=>$"<option value='{E(q)}'></option>"))+"</datalist><button type='submit'>Responder con fuentes</button></form></section>";

    internal static string Render(PointsBusinessResponse response,string customer,string origin)
        =>RenderWithVisual(response,customer,origin,"");
    internal static string RenderWithVisual(PointsBusinessResponse response,string customer,string origin,string visualHtml)
    {
        if(response.Facts is not {} facts)
            return "<!doctype html><html lang='es'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>Pregunta sin soporte — ejemplo ficticio</title><main><a href='/points-example'>Volver a Puntos</a><h1>Ejemplo ficticio</h1><p role='status'>"+E(response.Message)+"</p>"+Form(customer,response.Question)+"</main></html>";
        string Cite(IEnumerable<ExampleFactCitation> citations)=>"<details><summary>Fuentes de esta respuesta</summary>"+string.Join("",citations.Select(c=>$"<p>{E(c.QueryId)} · fila {E(c.RowKey)} · {E(c.Column)} = {E(c.Value)}<br>SHA256 {E(c.QueryFingerprint)}{Source(c)}</p>"))+"</details>";
        var paragraphs=new List<string>();var evidence=new List<ExampleFactCitation>();
        if(facts.Status=="SourceUnavailable") paragraphs.Add("Fuente no disponible: no puedo determinar saldo, movimientos ni último pedido.");
        else if(facts.Status=="IncompleteSource") paragraphs.Add("Fuente incompleta: no se pudo verificar el registro ni determinar sus cifras.");
        else if(facts.Status=="NotFound") paragraphs.Add("Registro no encontrado: no puedo atribuir saldo, movimientos ni pedidos a este cliente.");
        else
        {
            evidence.AddRange(facts.RecordCitations);
            if(response.RequestedFacts.Contains("balance"))
            {
                paragraphs.Add(facts.Balance is {} b?$"Saldo documentado: {b.ToString(CultureInfo.InvariantCulture)} puntos.":facts.MovementsComplete==false?"Saldo desconocido: movimientos parciales; no se suman ni se infiere cero.":"Saldo desconocido: no hay movimientos documentados; no se infiere cero.");
                if(facts.Balance is not null)evidence.AddRange(facts.Movements.SelectMany(m=>m.Citations.Where(c=>c.Column=="points")));
            }
            if(response.RequestedFacts.Contains("movements"))
            {
                if(facts.MovementsComplete==false)paragraphs.Add("Movimientos recibidos parcialmente; no acreditan el historial completo.");
                paragraphs.Add(facts.Movements.Count==0?facts.MovementsComplete==false?"Fuente incompleta; no se afirma ausencia de movimientos.":"No hay movimientos documentados.":"Movimientos documentados: "+string.Join("; ",facts.Movements.Select(m=>$"{m.Points.ToString(CultureInfo.InvariantCulture)} puntos ({m.Origin})"))+".");
                evidence.AddRange(facts.Movements.SelectMany(m=>m.Citations));
            }
            if(response.RequestedFacts.Contains("lastOrder"))
            {
                paragraphs.Add(facts.LastOrder is {} o?$"Último pedido documentado: {o.Id}, {o.At}, {(o.AmountCents/100m).ToString("0.00",CultureInfo.InvariantCulture)} {o.Currency}.":facts.MissingOrderReason);
                if(facts.LastOrder is {} order)evidence.AddRange(order.Citations);
            }
        }
        var summary="<section aria-label='Respuesta de negocio'><h2>Respuesta con fuentes</h2>"+string.Join("",paragraphs.Select(p=>"<p>"+E(p)+"</p>"))+"<p>"+E(response.Message)+"</p>"+(evidence.Count>0?Cite(evidence.Distinct()):"")+"</section>";
        return PointsExamplePage.RenderFiltered(facts,false,origin)
            .Replace(Form(customer,PointsBusinessQuestion.Combined),Form(customer,response.Question),StringComparison.Ordinal)
            .Replace("<section aria-label='Pregunta de negocio'>",summary+visualHtml+"<section aria-label='Pregunta de negocio'>",StringComparison.Ordinal);
    }
}
