using System.Net;
using System.Text.Json;
using Rag.Core;
using Rag.RemoteData.Admin;
namespace Rag.Web;

// Operator-declared links for the fictional example only. No semantic search can create a link.
internal sealed record PointsVisualLink(string Rule,string Fact,string QueryFingerprint,string Kind,
    string PublicationId,string EvidenceId,string SourceSha256,string ContentVersionId,string Query);
internal sealed record PointsVisualLinks(string Version,List<PointsVisualLink> Links);
internal sealed class PointsVisualEvidence(LocalWorkbench workbench,PointsVisualLinks links)
{
    internal const string SignedRule="points-example/signed-movements/1";
    internal static PointsVisualEvidence Load(string path,LocalWorkbench workbench)
    {
        path=Paths.Full(path);Paths.NoLinks(path);
        Wire.Require(new FileInfo(path).Length<=32768,"Vínculos visuales fuera de presupuesto.");
        var links=Wire.Decode<PointsVisualLinks>(File.ReadAllText(path));
        bool Hash(string? v)=>v is {Length:64}&&v.All(char.IsAsciiHexDigit);
        Wire.Require(links.Version=="points-visual-links/1"&&links.Links is {Count:<=4},"Contrato de vínculos visuales no admitido.");
        foreach(var link in links.Links)
            Wire.Require(link is not null&&link.Rule==SignedRule&&link.Fact is "balance" or "movements"
                &&link.Kind is "PdfFigure" or "Walkthrough"&&Hash(link.QueryFingerprint)&&Hash(link.PublicationId)
                &&Hash(link.EvidenceId)&&Hash(link.SourceSha256)&&Hash(link.ContentVersionId)
                &&link.Query is {Length:>0 and <=160}&&!link.Query.Any(char.IsControl),"Vínculo visual inválido.");
        return new(workbench,links);
    }
    private static string E(object? value)=>WebUtility.HtmlEncode(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture))??"";
    private static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    private static string S(JsonElement value,string key)=>value.GetProperty(key).GetString()??"";
    private static string Source(JsonElement value)=>$"<details><summary>Versión y procedencia visual</summary><p>Versión: {E(S(value,"contentVersionId"))}</p><p>Documento SHA256: {E(S(value,"sourceSha256"))}</p></details>";
    internal string Render(PointsBusinessResponse response,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();var parts=new List<string>();
        if(response.Version=="points-business/1"&&response.Facts is {IsFictional:true,RecordFound:true,Balance:not null} facts)
        foreach(var link in links.Links.Where(l=>response.RequestedFacts.Contains(l.Fact)
            &&facts.Movements.SelectMany(m=>m.Citations).Any(c=>c.QueryId=="example.points"&&c.Column=="points"&&c.QueryFingerprint==l.QueryFingerprint)))
        {
            try
            {
                var citation=workbench.Evidence(link.PublicationId,link.EvidenceId,cancellation).View;
                if(citation.SourceSha256!=link.SourceSha256||citation.SnapshotId!=link.ContentVersionId)continue;
                string media;
                if(link.Kind=="PdfFigure")
                {
                    var report=Json(workbench.PdfFigures(link.PublicationId,link.EvidenceId,link.Query,cancellation));
                    var figures=report.GetProperty("figures").EnumerateArray().Take(4).ToArray();if(figures.Length==0)continue;
                    media=string.Join("",figures.Select(f=>$"<figure><img loading='lazy' style='max-width:100%;height:auto' src='{E(S(f,"imageUrl"))}' alt='{E(S(f,"caption"))}'><figcaption>{E(citation.UnitPath)} · página {E(f.GetProperty("page"))} · {E(S(f,"caption"))}</figcaption><a href='{E(PdfOriginalEndpoints.PageUrl(link.PublicationId,link.EvidenceId,link.Query))}'>Abrir página original y alternativas</a> <a href='{E(S(f,"originalUrl"))}'>PDF directo</a>{Source(f)}<p>Figura SHA256: {E(S(f,"figureSha256"))}</p></figure>"));
                }
                else
                {
                    var report=Json(workbench.VisualWalkthrough(link.PublicationId,link.EvidenceId,cancellation));
                    if(S(report,"state")=="NotWalkthrough")continue;
                    media=$"<p>{E(S(report,"application"))} · versión {E(S(report,"applicationVersion"))} · rol documentado: {E(S(report,"role"))}</p>"+Source(report)+"<ol>";
                    foreach(var step in report.GetProperty("steps").EnumerateArray())
                    {
                        var source=step.GetProperty("source");
                        var image=S(step,"imageState")=="Available"?$"<img loading='lazy' style='max-width:100%;height:auto' src='{E(S(step,"imageUrl"))}' alt='{E(S(step,"screen"))}'>":"<p>Sin captura disponible; el paso documentado se conserva.</p>";
                        media+=$"<li><strong>{E(S(step,"screen"))}</strong> · {E(S(step,"action"))}<p>Condición: {E(S(step,"condition"))}</p><p>Verificación según la fuente: {E(S(step,"verification"))}; destino: {E(S(step,"nextId"))}</p><p>{(S(step,"captureKind")=="SyntheticFixture"?"Imagen sintética de ensayo; no es captura de navegador.":"Captura autorizada según registro de fuente.")}</p>{image}<details><summary>Cita del paso</summary><blockquote>{E(S(source,"quote"))}</blockquote><p>Línea {E(source.GetProperty("line"))} · UTF-8 {E(source.GetProperty("utf8Offset"))}, longitud {E(source.GetProperty("utf8Length"))} · SHA256 {E(S(source,"sha256"))}</p></details></li>";
                    }
                    media+=$"</ol><a href='{E(S(report,"originalUrl"))}'>Abrir registro original</a>";
                }
                // Revalidate after reading metadata too; image routes perform their own authorization.
                var current=workbench.Evidence(link.PublicationId,link.EvidenceId,cancellation).View;
                if(current.SourceSha256!=link.SourceSha256||current.SnapshotId!=link.ContentVersionId)continue;
                parts.Add($"<article><p>Vínculo explícito declarado: {E(link.Rule)} · dato: {E(link.Fact)}</p>{media}</article>");
            }
            catch(InvalidOperationException){/* Unavailable, stale or revoked: reveal no source metadata. */}
            catch(IOException){/* Optional media failure must not replace documented business facts. */}
            catch(UnauthorizedAccessException){/* No filesystem or source permission is widened. */}
            catch(JsonException){/* Corrupt optional media is unavailable, never a substitute for facts. */}
        }
        return "<section aria-label='Apoyo visual de la regla'><h2>Apoyo visual de la regla</h2><p>Explica la regla declarada. Una ilustración no es fuente del saldo; las cifras conservan las citas de movimientos y el pedido es independiente.</p>"
            +(parts.Count==0?"<p>No hay apoyo visual explícito, vigente y autorizado para los datos solicitados.</p>":string.Join("",parts))+"</section>";
    }
}
