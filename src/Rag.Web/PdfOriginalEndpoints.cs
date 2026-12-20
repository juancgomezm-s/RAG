using System.Net;
using System.Text.Json;
using Microsoft.Net.Http.Headers;
using Rag.Core;
namespace Rag.Web;

internal static class PdfOriginalEndpoints
{
    internal static string PageUrl(string result,string evidence,string query)=>
        $"/evidence/{Uri.EscapeDataString(result)}/{Uri.EscapeDataString(evidence)}/pdf?query={Uri.EscapeDataString(query)}";
    private static string E(object? value)=>WebUtility.HtmlEncode(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture))??"";
    internal static void Map(WebApplication app,LocalWorkbench work)
    {
        app.MapMethods("/api/evidence/{resultId}/{evidenceId}/pdf",["GET","HEAD"],
            (string resultId,string evidenceId,bool? download,HttpContext http,CancellationToken token)=>
        {
            // Authorization and revision checks run before every full, conditional or range response.
            var citation=work.Evidence(resultId,evidenceId,token,includeOriginal:true);
            Wire.Require(citation.View.Page.HasValue&&citation.View.Docx is null&&citation.View.Csv is null&&citation.View.Xlsx is null&&citation.Original is not null,"Esta cita no apunta a un PDF.");
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            if(download!=true)http.Response.Headers.ContentDisposition="inline";
            return Results.File(citation.Original,"application/pdf",fileDownloadName:download==true?"documento-citado.pdf":null,
                entityTag:new EntityTagHeaderValue('"'+citation.View.SourceSha256+'"'),enableRangeProcessing:true);
        });
        app.MapGet("/evidence/{resultId}/{evidenceId}/pdf",(string resultId,string evidenceId,string? query,HttpContext http,CancellationToken token)=>
        {
            var citation=work.Evidence(resultId,evidenceId,token).View;
            Wire.Require(citation.Page.HasValue&&citation.Docx is null&&citation.Csv is null&&citation.Xlsx is null,"Esta cita no apunta a un PDF.");
            var report=JsonSerializer.SerializeToElement(work.PdfFigures(resultId,evidenceId,query??"",token),Wire.Json);
            var figures=string.Join("",report.GetProperty("figures").EnumerateArray().Select(f=>
                $"<figure><img src='{E(f.GetProperty("imageUrl").GetString())}' alt='{E(f.GetProperty("caption").GetString())}'><figcaption>Recorte autorizado de página {E(f.GetProperty("page"))}: {E(f.GetProperty("caption").GetString())}. No es la página completa.</figcaption></figure>"));
            var raw=$"/api/evidence/{Uri.EscapeDataString(resultId)}/{Uri.EscapeDataString(evidenceId)}/pdf";
            // Metadata is revalidated too. Images and original each reauthorize their own request.
            var current=work.Evidence(resultId,evidenceId,token).View;
            Wire.Require(current.SourceSha256==citation.SourceSha256&&current.SnapshotId==citation.SnapshotId,"La cita cambió durante la lectura.");
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            return Results.Content($$"""
                <!doctype html><html lang="es"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Original PDF con fuentes</title>
                <style>body{font:17px system-ui;background:#f4f6fa;color:#17243b;margin:0}main{max-width:960px;margin:auto;padding:24px}img{max-width:100%;height:auto}a{display:inline-block;margin:8px;padding:8px}object{width:100%;height:680px;border:1px solid #8794aa}.hash{overflow-wrap:anywhere}figure{background:white;padding:16px;margin:16px 0}</style>
                <main><a href="/points-example">Volver a Puntos</a><h1>Original PDF con fuentes</h1><p>{{E(citation.UnitPath)}} · página {{E(citation.Page)}}</p>
                <p class="hash">Versión de contenido: {{E(citation.SnapshotId)}}<br>Documento SHA256: {{E(citation.SourceSha256)}}</p>
                <p>Si Edge muestra un área gris o no incrusta el PDF, descarga el original para abrirlo con un lector PDF. El recorte y su cita siguen disponibles aquí; no sustituyen el documento completo.</p>
                <a href="{{raw}}#page={{citation.Page}}">Abrir PDF en el navegador</a><a href="{{raw}}?download=true">Descargar original PDF</a>
                {{(figures.Length==0?"<p>No hay una figura pertinente disponible para esta cita.</p>":figures)}}
                <h2>Visor PDF del navegador</h2><object data="{{raw}}#page={{citation.Page}}" type="application/pdf" aria-label="PDF original, página citada"><p>El navegador no incrusta PDF. Usa Descargar original PDF.</p></object></main></html>
                ""","text/html; charset=utf-8");
        });
    }
}
