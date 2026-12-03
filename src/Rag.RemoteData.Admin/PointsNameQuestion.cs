using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Rag.RemoteData.Contracts;
namespace Rag.RemoteData.Admin;

public sealed record PointsNameMatch(string Customer,string Name,string Reference,IReadOnlyList<ExampleFactCitation> Citations);
public sealed record PointsNameLookup(string Status,IReadOnlyList<PointsNameMatch> Matches);
public sealed record PointsNamedResponse(string Version,string Question,string Disposition,string Message,
    IReadOnlyList<PointsNameMatch> Choices,PointsNameMatch? Identity,PointsBusinessResponse? Business);

public sealed partial class PointsExampleReader
{
    private readonly HashSet<string>? _authorizedCustomers;
    private static HashSet<string>? CopyCustomerScope(IReadOnlySet<string>? scope)
    {
        if(scope is null)return null;
        if(scope.Count>PointsExampleCatalog.NameScopeLimit||scope.Any(id=>id.Length is <1 or >16||!id.All(char.IsAsciiLetterOrDigit)))throw new ArgumentException("Alcance de fixture inválido.");
        return new(scope,StringComparer.Ordinal);
    }
    public static string NameKey(string name)
    {
        var folded=string.Concat(name.Normalize(NormalizationForm.FormD).Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        return string.Join(" ",folded.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    }
    public async Task<PointsNameLookup> FindByNameAsync(string name,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(name.Length is <1 or >80)throw new ArgumentException("Nombre fuera de presupuesto.");
        var key=NameKey(name);
        if(key.Length==0||key.Any(c=>!char.IsLetter(c)&&c is not(' ' or '-' or '\'')))throw new ArgumentException("Nombre no admitido.");
        var allowed=(_authorizedCustomers??new HashSet<string>(PointsExampleCatalog.CustomerIds,StringComparer.Ordinal)).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        var parameters=new Dictionary<string,object?>{{"name",key}};
        for(var n=0;n<PointsExampleCatalog.NameScopeLimit;n++)parameters["scope"+n]=n<allowed.Length?allowed[n]:"";
        try
        {
            var result=await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.customer-name",parameters),cancellation);
            if(_requireProvenance&&result.Provenance is null)throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Falta procedencia del lookup.");
            if(result.Provenance?.Complete==false)return new("IncompleteSource",[]);
            var matches=result.Rows.Select(r=>{
                string S(string field)=>Convert.ToString(r.Values[field],CultureInfo.InvariantCulture)!;
                var id=S("customer_id");var fingerprint=_fingerprints.GetQueryFingerprint("example.customer-name");
                return new PointsNameMatch(id,S("display_name"),S("reference"),[new("example.customer-name",fingerprint,id,"display_name",S("display_name")){Source=result.Provenance},new("example.customer-name",fingerprint,id,"reference",S("reference")){Source=result.Provenance}]);
            }).ToArray();
            return new(matches.Length==0?"NotFound":"Matches",matches);
        }
        catch(RemoteDataException ex) when(ex.Code is RemoteErrorCode.ProviderFailure or RemoteErrorCode.TimedOut){return new("SourceUnavailable",[]);}
    }
}

/// <summary>One explicit Spanish question shape; no fuzzy identity matching, LLM or generated SQL.</summary>
public static class PointsNameQuestion
{
    public const string Example="¿Cuántos puntos tiene Juan Carlos, cómo los consiguió y cuál fue su último pedido?";
    public static async Task<PointsNamedResponse> AnswerAsync(PointsExampleReader reader,string question,string? choice=null,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        PointsNamedResponse No(string state,string message,IReadOnlyList<PointsNameMatch>? choices=null)=>new("points-name/1",question,state,message,choices??[],null,null);
        if(question.Length is <1 or >240)return No("UnsupportedQuestion","Escribe la pregunta disponible, hasta 240 caracteres.");
        if(choice is {Length:>16})return No("InvalidSelection","La selección no tiene una forma admitida.");
        var normalized=PointsExampleReader.NameKey(question).Trim('¿','?',' ');
        var match=Regex.Match(normalized,@"^cuantos puntos tiene (?<name>[^,]+),\s*como los consiguio y cual fue su ultimo pedido$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        if(!match.Success)return No("UnsupportedQuestion","Usa: ¿Cuántos puntos tiene NOMBRE, cómo los consiguió y cuál fue su último pedido? No se infieren otras preguntas.");
        var name=match.Groups["name"].Value.Trim();
        if(name.Length is <1 or >80||name.Any(c=>!char.IsLetter(c)&&c is not(' ' or '-' or '\'')))return No("UnsupportedQuestion","El nombre no tiene una forma admitida.");
        var found=await reader.FindByNameAsync(name,cancellation);
        if(found.Status=="SourceUnavailable")return No("SourceUnavailable","Fuente no disponible: no se puede resolver el nombre ni determinar cifras.");
        if(found.Status=="IncompleteSource")return No("IncompleteSource","Fuente incompleta: no se puede confirmar una coincidencia única ni atribuir cifras.");
        if(found.Matches.Count==0)return No("NotFound","No hay una coincidencia exacta disponible en el alcance autorizado. No se atribuyen saldos ni pedidos.");
        var selected=choice is null?(found.Matches.Count==1?found.Matches[0]:null):found.Matches.SingleOrDefault(m=>m.Customer==choice);
        if(choice is not null&&selected is null)return No("InvalidSelection","La selección ya no está disponible para esta pregunta en el alcance autorizado. Consulta de nuevo.");
        if(selected is null)return No("NeedsClarification","Hay varias coincidencias autorizadas. Elige la referencia de ejemplo; no se muestran cifras hasta aclarar.",found.Matches);
        var business=await PointsBusinessQuestion.AnswerAsync(reader,selected.Customer,PointsBusinessQuestion.Combined,cancellation);
        if(business.Disposition=="SourceChanged")return No("SourceChanged","La versión o el corte cambió durante la lectura; consulta de nuevo. No se atribuyen cifras de cortes distintos.");
        var identitySource=selected.Citations.FirstOrDefault()?.Source;
        var dataSource=business.Facts?.Sources?.GetValueOrDefault("example.customer")
            ??business.Facts?.RecordCitations.FirstOrDefault()?.Source;
        if(identitySource is not null&&dataSource is not null&&(identitySource.SourceId!=dataSource.SourceId||identitySource.SourceVersion!=dataSource.SourceVersion))
            return No("SourceChanged","La fuente cambió durante la resolución; consulta de nuevo. No se mezclan identidad y datos de versiones distintas.");
        return new("points-name/1",question,business.Disposition,"Identidad resuelta con la fuente ficticia. Los orígenes son declaraciones de movimientos, no una inferencia causal.",[],selected,business);
    }
}
