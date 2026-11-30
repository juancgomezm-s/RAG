using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.RemoteData.Contracts;
namespace Rag.RemoteData.Admin;

public sealed record PointsHttpRequest(string Version,string RequestId,string QueryId,Dictionary<string,JsonElement> Parameters);
public sealed record PointsHttpResponse(string Version,string RequestId,string QueryId,string SourceId,string SourceVersion,
    bool IsFictional,bool Complete,List<Dictionary<string,JsonElement>> Rows);

/// <summary>Four approved Puntos read operations at one trusted HTTPS endpoint. This candidate accepts synthetic data only.</summary>
public sealed class PointsHttpReadConnector:IRemoteDataConnector,IRemoteCatalogFingerprint,IDisposable
{
    public const string Contract="points-http/1";
    public const string Path="/points/query";
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly string _sourceId;
    public string ProviderId=>"points.http.readonly";
    public AuthorizedDestination Destination {get;}
    public PointsHttpReadConnector(Uri endpoint,string sourceId,HttpMessageHandler? transport=null)
    {
        if(!endpoint.IsAbsoluteUri||endpoint.Scheme!="https"||endpoint.AbsolutePath!=Path||endpoint.UserInfo.Length!=0||endpoint.Query.Length!=0||endpoint.Fragment.Length!=0
            ||sourceId.Length is <1 or >100||sourceId.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not('.' or '-' or '_')))throw new ArgumentException("Endpoint HTTPS fijo e identidad de fuente requeridos.");
        _endpoint=endpoint;_sourceId=sourceId;Destination=new(endpoint.Host,endpoint.Port,"points");
        _client=new(transport??new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
    }
    public string GetQueryFingerprint(string queryId)
    {
        var query=PointsExampleCatalog.Commands.SingleOrDefault(c=>c.QueryId==queryId)??throw new RemoteDataException(RemoteErrorCode.QueryNotAllowed,"Operación no aprobada.");
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{contract=Contract,endpoint=_endpoint.AbsoluteUri,source=_sourceId,query.QueryId,query.Parameters})));
    }
    public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(options.Destination!=Destination)throw new RemoteDataException(RemoteErrorCode.DestinationNotAllowed,"Destino distinto del configurado.");
        if(!options.Tls.IsAcceptable||options.Tls.ExpectedServerName!=_endpoint.Host)throw new RemoteDataException(RemoteErrorCode.InvalidProfile,"Perfil TLS requerido.");
        return ValueTask.FromResult<IRemoteDataSession>(new Session(this));
    }
    public PointsExampleReader CreateReader(IReadOnlySet<RemoteOperation> callerGrants,IReadOnlySet<string> authorizedCustomers)
    {
        var profile=new RemoteDataProfile(ProviderId,Destination,new("secret-ref:points-http-no-credential"),new(true,true,_endpoint.Host),new HashSet<RemoteOperation>{RemoteOperation.DataRead});
        return new(this,this,profile,[Destination],new NoCredentials(),callerGrants,authorizedCustomers,"HTTP sintético de solo lectura; versión y cobertura declaradas por la fuente");
    }
    public void Dispose()=>_client.Dispose();
    private sealed class NoCredentials:IRemoteSecretResolver
    {public ValueTask<object> ResolveAsync(SecretReference reference,CancellationToken ct){ct.ThrowIfCancellationRequested();return ValueTask.FromResult<object>(new object());}}
    private sealed class Session(PointsHttpReadConnector owner):IRemoteDataSession
    {
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public async ValueTask<RemoteQueryResult> ExecuteAsync(string queryId,IReadOnlyDictionary<string,object?> parameters,int maxRows,int maxBytes,CancellationToken ct)
        {
            _=owner.GetQueryFingerprint(queryId);
            var definition=PointsExampleCatalog.Commands.Single(c=>c.QueryId==queryId);
            if(parameters.Count!=definition.Parameters.Count||definition.Parameters.Any(p=>!parameters.TryGetValue(p.Name,out var v)||v is not string s||s.Length>p.MaxLength))throw new RemoteDataException(RemoteErrorCode.InvalidParameters,"Parámetros no aprobados.");
            if(maxRows is <1 or >100||maxBytes is <2 or >32768)throw new RemoteDataException(RemoteErrorCode.LimitExceeded,"Presupuesto fuera del contrato.");
            var request=new PointsHttpRequest(Contract,Guid.NewGuid().ToString("N"),queryId,parameters.ToDictionary(p=>p.Key,p=>JsonSerializer.SerializeToElement(p.Value,Json)));
            using var message=new HttpRequestMessage(HttpMethod.Post,owner._endpoint){Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(request,Json))};
            message.Content.Headers.ContentType=new("application/json");
            using var reply=await owner._client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,ct);
            if(reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new RemoteDataException(RemoteErrorCode.PermissionDenied,"Lectura no autorizada por la fuente.");
            if(!reply.IsSuccessStatusCode||reply.Content.Headers.ContentType?.MediaType!="application/json")throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Respuesta de fuente no disponible.");
            using var data=new MemoryStream();await using var stream=await reply.Content.ReadAsStreamAsync(ct);var buffer=new byte[8192];int count;
            while((count=await stream.ReadAsync(buffer,ct))>0){if(data.Length+count>maxBytes+4096)throw new RemoteDataException(RemoteErrorCode.LimitExceeded,"Respuesta fuera de presupuesto.");await data.WriteAsync(buffer.AsMemory(0,count),ct);}
            var bytes=data.ToArray();PointsHttpResponse result;
            try{result=JsonSerializer.Deserialize<PointsHttpResponse>(bytes,Json)??throw new JsonException();}
            catch(JsonException){throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Contrato de fuente inválido.");}
            if(result.Version!=Contract||result.RequestId!=request.RequestId||result.QueryId!=queryId||result.SourceId!=owner._sourceId||!result.IsFictional
                ||result.SourceVersion is not {Length:>0 and <=128}||result.SourceVersion.Any(char.IsControl)||result.Rows is null||result.Rows.Count>maxRows)throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Procedencia o cobertura no verificable.");
            var rows=ValidateRows(queryId,parameters,result.Rows);
            return new(rows,bytes.Length){Provenance=new(result.SourceId,result.SourceVersion,Convert.ToHexStringLower(SHA256.HashData(bytes)),result.Complete)};
        }
    }
    private static IReadOnlyList<RemoteRow> ValidateRows(string query,IReadOnlyDictionary<string,object?> parameters,List<Dictionary<string,JsonElement>> input)
    {
        string[] columns=query switch{"example.customer"=>["customer_id"],"example.points"=>["movement_id","points","origin"],"example.last-order"=>["order_id","ordered_at","amount_cents","currency"],"example.customer-name"=>["customer_id","display_name","reference"],_=>throw new RemoteDataException(RemoteErrorCode.QueryNotAllowed,"Operación no aprobada.")};
        var rows=new List<RemoteRow>();var ids=new HashSet<string>();DateTimeOffset? orderDate=null;
        foreach(var row in input)
        {
            if(row is null||row.Count!=columns.Length||columns.Any(c=>!row.ContainsKey(c)))throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Proyección de fuente incompleta.");
            var values=new Dictionary<string,object?>();
            foreach(var column in columns)
            {
                var value=row[column];
                if(column is "points" or "amount_cents")
                {if(!value.TryGetInt64(out var n))throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Cifra no documentada.");values[column]=n;}
                else
                {if(value.ValueKind!=JsonValueKind.String||value.GetString() is not {Length:>0 and <=512} text)throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Valor de fuente no admitido.");values[column]=text;}
            }
            var id=(string)values[columns[0]]!;
            if(id.Length>64||id.Any(char.IsControl))throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Identidad de fila no admitida.");
            if(!ids.Add(id))throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Identidad de fila duplicada.");
            if(query=="example.customer"&&(input.Count>1||id!=(string)parameters["customer"]!))throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Registro ajeno a la consulta.");
            if(query=="example.customer-name"&&(!parameters.Where(p=>p.Key.StartsWith("scope",StringComparison.Ordinal)).Any(p=>Equals(p.Value,id))||PointsExampleReader.NameKey((string)values["display_name"]!)!=(string)parameters["name"]!))throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Coincidencia fuera del alcance solicitado.");
            if(query=="example.last-order")
            {
                if(!DateTimeOffset.TryParse((string)values["ordered_at"]!,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var date)||orderDate.HasValue&&orderDate.Value!=date)throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Fecha de último pedido no verificable.");
                orderDate=date;
            }
            rows.Add(new(values));
        }
        return rows;
    }
}
