using Rag.RemoteData.Admin;
using System.Net;
namespace Rag.Web;
internal static class PointsExamplePage {
private static string QueryForm(string customer)=>$"<form method='get' action='/points-example'><label for='customer'>Identificador de cliente ficticio</label> <input id='customer' name='customer' value='{WebUtility.HtmlEncode(customer)}' required maxlength='16' pattern='[A-Za-z0-9]{{1,16}}' aria-describedby='customer-help'> <button type='submit'>Consultar puntos y pedido</button><p id='customer-help'>De 1 a 16 letras o números ASCII, respetando mayúsculas. Solo fuente ficticia.</p></form>";
internal static string RenderInvalidInput()=>"<!doctype html><html lang='es'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>Consulta de puntos — identificador inválido</title><main><a href='/'>Volver a RAG</a><h1>Consulta de puntos — ejemplo ficticio</h1><p role='alert'>Identificador inválido. Escribe de 1 a 16 letras o números ASCII. No se muestran datos de otra consulta.</p>"+QueryForm("")+"</main></html>";
internal static string Render(PointsExampleAnswer a,bool standalone=false)
    =>RenderFiltered(a,standalone,"");
internal static string RenderFiltered(PointsExampleAnswer a,bool standalone,string origin)
{
    origin=origin.Trim();
    if(origin.Length>80)throw new ArgumentException("El filtro admite hasta 80 caracteres.");
    var selected=a.Movements.Where(m=>m.Origin.Contains(origin,StringComparison.OrdinalIgnoreCase)).ToList();
    string E(object? value)=>WebUtility.HtmlEncode(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture))??"";
    string Citations(IEnumerable<ExampleFactCitation> citations)=>"<details><summary>Ver fuente de este dato</summary>"+string.Join("",citations.Select(c=>$"<p><strong>{E(c.QueryId)}</strong> · fila {E(c.RowKey)} · {E(c.Column)} = {E(c.Value)}<br><small>Consulta SHA256: {E(c.QueryFingerprint)}</small>{PointsBusinessPage.Source(c)}</p>"))+"</details>";
    var movements=a.Status is "SourceUnavailable" or "IncompleteSource"?"<p>No se pudieron leer los movimientos.</p>":a.Status=="NotFound"?"<p>No se consultaron movimientos: registro no encontrado.</p>":a.MovementsComplete==false&&a.Movements.Count==0?"<p>Respuesta de movimientos incompleta; no se puede afirmar ausencia.</p>":a.Movements.Count==0?"<p>No hay movimientos documentados. No se calcula un saldo.</p>":"<ul class='movements'>"+string.Join("",selected.Select(m=>$"<li><strong>{(m.Points>=0?"+":"")}{E(m.Points)} puntos</strong> · {E(m.Origin)}{Citations(m.Citations)}</li>"))+"</ul>";
    if(a.MovementsComplete==false&&a.Movements.Count>0)movements="<p>Movimientos parciales; el saldo no se calcula.</p>"+movements;
    if(a.Movements.Count>0 && selected.Count==0)movements="<p>No hay coincidencias con este origen; el saldo total no cambia.</p>";
    var filter=standalone?"":$"<form method='get' action='/points-example'><input type='hidden' name='customer' value='{E(a.Customer)}'><label for='origin'>Buscar texto en el origen de movimientos</label> <input id='origin' name='origin' maxlength='80' value='{E(origin)}'> <button type='submit'>Filtrar movimientos</button> <a href='/points-example?customer={E(a.Customer)}'>Ver todos</a></form><p>El filtro solo cambia el detalle de movimientos. El saldo total y el último pedido se mantienen.</p>";
    var order=a.LastOrder is {} o?$"<p class='value'>{E(o.Id)}</p><p>{E(o.At)} · {E((o.AmountCents/100m).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture))} {E(o.Currency)}</p>{Citations(o.Citations)}":$"<p>{E(a.MissingOrderReason)}</p>";
    var nav=string.Join(" ",new[]{"E001","E002","E003","E004","E999"}.Select(id=>$"<a href='{(standalone?id+".html":"/points-example?customer="+id)}'>{id}</a>"));
    var status=a.Status switch { "IncompleteSource"=>"Fuente incompleta: no se pudo verificar el registro.", "SourceUnavailable"=>"Fuente no disponible: no se pueden determinar los datos.", "NotFound"=>"Registro no encontrado en esta fuente de ejemplo.", "Partial"=>"Registro encontrado; algunos datos no están documentados.", _=>"Registro encontrado; datos de la fuente de ejemplo." };
    var breakdown="<p>Desglose no disponible: no hay un saldo documentado en esta consulta.</p>";
    if(a.Balance is not null && a.Movements.Count>0)
    {
        var added=a.Movements.Where(m=>m.Points>0).Sum(m=>(decimal)m.Points);
        var deducted=a.Movements.Where(m=>m.Points<0).Sum(m=>-(decimal)m.Points);
        breakdown=$"<dl><dt>Puntos sumados</dt><dd data-total='added'>{E(added)}</dd><dt>Puntos descontados</dt><dd data-total='deducted'>{E(deducted)}</dd><dt>Saldo neto</dt><dd data-total='net'>{E(a.Balance)}</dd></dl><p>{E(added)} − {E(deducted)} = {E(a.Balance)} puntos. Totales de todos los movimientos de esta muestra, sin aplicar el filtro de origen.</p><p>Sumados y descontados se clasifican por el signo del movimiento; no se infiere el motivo del negocio. Los movimientos de cero no aumentan ni descuentan puntos.</p>"+Citations(a.Movements.SelectMany(m=>m.Citations.Where(c=>c.Column=="points")));
    }
    return $$"""
    <!doctype html><html lang="es"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Puntos y último pedido · Ejemplo RAG</title>
    <style>body{font:16px system-ui;background:#f4f6fa;color:#17243b;margin:0}main{max-width:850px;margin:40px auto;padding:24px}h1{font-size:32px}h2{font-size:21px}.badge{background:#fff0c6;padding:12px;border-radius:8px}.grid{display:grid;grid-template-columns:1fr 1fr;gap:18px}section{background:white;border:1px solid #dbe1eb;padding:24px;border-radius:14px;margin:18px 0}.value{font-size:36px;font-weight:700;margin:12px 0}details{font-size:14px;margin:12px 0;color:#384d68;overflow-wrap:anywhere}summary{cursor:pointer;color:#1854a0}.movements{padding-left:20px}.movements li{margin:18px 0}nav a{display:inline-block;padding:10px 16px;background:white;border:1px solid #b6c7e2;border-radius:8px;color:#184e99;margin:6px}small{font-size:12px}@media(max-width:600px){.grid{grid-template-columns:1fr}main{margin:12px auto;padding:16px} }</style>
    <main><p class="badge"><strong>Ejemplo ficticio.</strong> {{E(a.Source)}}. No son datos de clientes reales.</p>
    <a href="/">← Volver a RAG</a><h1>¿Cuántos puntos tengo, de dónde salen y cuál fue mi último pedido?</h1><p>Cliente de ejemplo <strong>{{E(a.Customer)}}</strong></p><nav aria-label="Clientes ficticios">{{nav}}</nav>
    {{(standalone?"":PointsNamePage.Form(PointsNameQuestion.Example))}}
    {{(standalone?"":QueryForm(a.Customer))}}
    {{(standalone?"":PointsBusinessPage.Form(a.Customer,PointsBusinessQuestion.Combined))}}
    <p role="status">{{E(status)}}</p>{{Citations(a.RecordCitations)}}<div class="grid"><section><h2>Saldo de puntos</h2><p class="value">{{(a.Balance is {} balance?E(balance):"No disponible")}}</p><p>{{E(a.BalanceBasis)}}</p>{{(a.Balance is not null?Citations(a.Movements.SelectMany(m=>m.Citations.Where(c=>c.Column=="points"))):"")}}</section>
    <section><h2>Último pedido</h2>{{order}}<p>Dato independiente: no se deduce que este pedido haya generado el saldo.</p></section></div><section><h2>De dónde salen los puntos</h2>{{filter}}{{movements}}</section>
    <section aria-label="Desglose del saldo"><h2>Cómo se compone el saldo</h2>{{breakdown}}</section>
    <footer><p>{{E(a.Source)}}</p>{{PointsBusinessPage.Sources(a)}}<small>Consulta observada: {{E(a.ObservedAt.ToString("O"))}}. El saldo se calcula solo con esta muestra completa. Sin embeddings ni inferencia de hechos faltantes.</small></footer></main></html>
    """;
}

}
