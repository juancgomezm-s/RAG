using Rag.RemoteData.Contracts;
namespace Rag.RemoteData.Admin;

public sealed record ExampleFactCitation(string QueryId,string QueryFingerprint,string RowKey,string Column,object? Value)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RemoteResultProvenance? Source {get;init;}
}
public sealed record ExamplePointsMovement(long Points,string Origin,IReadOnlyList<ExampleFactCitation> Citations);
public sealed record ExampleLastOrder(string Id,string At,long AmountCents,string Currency,IReadOnlyList<ExampleFactCitation> Citations);
public sealed record PointsExampleAnswer(string Customer,bool IsFictional,long? Balance,string BalanceBasis,
    IReadOnlyList<ExamplePointsMovement> Movements,ExampleLastOrder? LastOrder,string MissingOrderReason,
    DateTimeOffset ObservedAt,string Source)
{
    public string Status { get; init; } = "Available";
    public bool? RecordFound { get; init; }
    public IReadOnlyList<ExampleFactCitation> RecordCitations { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? MovementsComplete {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string,RemoteResultProvenance>? Sources {get;init;}
}

/// <summary>Vertical de ejemplo sobre la fixture local existente; no conecta datos reales.</summary>
public sealed partial class PointsExampleReader
{
    private readonly RemoteDataDispatcher _dispatcher;
    private readonly IRemoteCatalogFingerprint _fingerprints;
    private const string LegacySource="SQLite local en memoria · ejemplo ficticio · consultas parametrizadas de solo lectura";
    private readonly string _sourceLabel=LegacySource;
    private readonly bool _requireProvenance;
    private readonly RemoteDataProfile _profile;
    private static readonly HashSet<RemoteOperation> Grants=[RemoteOperation.DataRead];
    private readonly IReadOnlySet<RemoteOperation> _callerGrants;
    public PointsExampleReader(SqliteFixtureRemoteConnector connector,IReadOnlySet<RemoteOperation>? callerGrants=null)
        :this(connector,callerGrants,null){}
    public PointsExampleReader(SqliteFixtureRemoteConnector connector,IReadOnlySet<RemoteOperation>? callerGrants,IReadOnlySet<string>? authorizedCustomers)
    {
        _fingerprints=connector;
        _authorizedCustomers=CopyCustomerScope(authorizedCustomers);
        _callerGrants=callerGrants is null?Grants:new HashSet<RemoteOperation>(callerGrants);
        var destination=new AuthorizedDestination(RemoteDatabaseFixture.Host,RemoteDatabaseFixture.Port,RemoteDatabaseFixture.Database);
        _profile=new(connector.ProviderId,destination,new("secret-ref:points-example"),new(true,true,destination.Host),Grants);
        _dispatcher=new([connector],[destination],PointsExampleCatalog.Queries,new ExampleSecret());
    }
    public PointsExampleReader(IRemoteDataConnector connector,IRemoteCatalogFingerprint fingerprints,RemoteDataProfile profile,
        IEnumerable<AuthorizedDestination> approvedDestinations,IRemoteSecretResolver secrets,IReadOnlySet<RemoteOperation> callerGrants,
        IReadOnlySet<string>? authorizedCustomers,string sourceLabel)
    {
        if(string.IsNullOrWhiteSpace(sourceLabel)||sourceLabel.Length>256||authorizedCustomers is null)throw new ArgumentException("Etiqueta de fuente y alcance explícito requeridos.");
        _fingerprints=fingerprints;_profile=profile;_sourceLabel=sourceLabel;_requireProvenance=true;
        _authorizedCustomers=CopyCustomerScope(authorizedCustomers);_callerGrants=new HashSet<RemoteOperation>(callerGrants);
        _dispatcher=new([connector],approvedDestinations,PointsExampleCatalog.Queries,secrets);
    }
    public Task<PointsExampleAnswer> ReadAsync(string customer,CancellationToken cancellation=default)
        =>ReadSelectedAsync(customer,true,true,cancellation);
    internal async Task<PointsExampleAnswer> ReadSelectedAsync(string customer,bool points,bool orders,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(customer.Length is <1 or >16 || !customer.All(char.IsAsciiLetterOrDigit))throw new ArgumentException("Identificador de ejemplo inválido.");
        if(_authorizedCustomers is not null&&!_authorizedCustomers.Contains(customer))throw new RemoteDataException(RemoteErrorCode.PermissionDenied,"Registro fuera del alcance autorizado.");
        try { return await ReadCoreAsync(customer,points,orders,cancellation); }
        catch(PointsSourceChangedException)
        {
            return Unavailable(customer) with { Status="SourceChanged", BalanceBasis="La versión o el corte cambió durante la lectura; no se mezclan datos.",
                MissingOrderReason="No se atribuye un último pedido de otra versión o corte." };
        }
        catch(RemoteDataException ex) when(ex.Code is RemoteErrorCode.ProviderFailure or RemoteErrorCode.TimedOut)
        {
            return Unavailable(customer);
        }
        catch(Exception ex) when(ex is OverflowException or FormatException or InvalidCastException or KeyNotFoundException){return Unavailable(customer);}
    }
    private PointsExampleAnswer Unavailable(string customer)=>new(customer,true,null,"Fuente no disponible; no se puede determinar el saldo.",[],null,
        "Fuente no disponible; no se puede determinar el último pedido.",DateTimeOffset.UtcNow,_sourceLabel==LegacySource?"SQLite local ficticio; lectura no completada":_sourceLabel+"; lectura no completada")
        { Status="SourceUnavailable", RecordFound=null };
    private static IReadOnlyDictionary<string,RemoteResultProvenance>? Sources(params (string Query,RemoteQueryResult Result)[] results)
    {var sources=results.Where(r=>r.Result.Provenance is not null).ToDictionary(r=>r.Query,r=>r.Result.Provenance!);return sources.Count==0?null:sources;}
    private void RequireCoherent(params RemoteQueryResult[] results)
    {
        if(!_requireProvenance&&results.All(r=>r.Provenance is null))return;
        var first=results[0].Provenance;
        if(first is null||results.Any(r=>r.Provenance is null||r.Provenance.SourceId!=first.SourceId||r.Provenance.SourceVersion!=first.SourceVersion))
            throw new PointsSourceChangedException();
    }
    private async Task<PointsExampleAnswer> ReadCoreAsync(string customer,bool readPoints,bool readOrders,CancellationToken cancellation)
    {
        var parameters=new Dictionary<string,object?>{{"customer",customer}};
        var record=await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.customer",parameters),cancellation);
        if(_requireProvenance&&record.Provenance is null)throw new RemoteDataException(RemoteErrorCode.ProviderFailure,"Falta procedencia de la fuente intercambiable.");
        if(record.Rows.Count==0&&record.Provenance?.Complete==false)
            return new(customer,true,null,"Fuente incompleta: no se pudo verificar el registro ni calcular saldo.",[],null,"Fuente incompleta; último pedido desconocido.",DateTimeOffset.UtcNow,_sourceLabel)
                {Status="IncompleteSource",RecordFound=null,Sources=Sources(("example.customer",record))};
        if(record.Rows.Count==0)
            return new(customer,true,null,"Registro no encontrado en la fuente de ejemplo; no se infiere saldo cero.",[],null,
                "No se consultan pedidos de un registro no encontrado.",DateTimeOffset.UtcNow,"SQLite local ficticio; consulta de existencia completada")
                { Status="NotFound", RecordFound=false,Source=_sourceLabel==LegacySource?"SQLite local ficticio; consulta de existencia completada":_sourceLabel,Sources=Sources(("example.customer",record)) };
        var movements=readPoints?await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.points",parameters),cancellation):null;
        var orders=readOrders?await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.last-order",parameters),cancellation):null;
        var reads=new List<(string Query,RemoteQueryResult Result)>{("example.customer",record)};
        if(movements is not null)reads.Add(("example.points",movements));
        if(orders is not null)reads.Add(("example.last-order",orders));
        RequireCoherent(reads.Select(r=>r.Result).ToArray());
        var sources=Sources(reads.ToArray());
        var movesComplete=movements?.Provenance?.Complete!=false;var ordersComplete=orders?.Provenance?.Complete!=false;
        ExampleFactCitation Cite(string query,string key,string column,object? value)=>new(query,_fingerprints.GetQueryFingerprint(query),key,column,value){Source=sources?.GetValueOrDefault(query)};
        var entries=(movements?.Rows??[]).Select(r=>
        {
            var id=Convert.ToString(r.Values["movement_id"])!;var points=Convert.ToInt64(r.Values["points"]);var origin=Convert.ToString(r.Values["origin"])!;
            return new ExamplePointsMovement(points,origin,[Cite("example.points",id,"points",points),Cite("example.points",id,"origin",origin)]);
        }).ToList();
        ExampleLastOrder? last=null;
        if(ordersComplete&&orders?.Rows.Count==1)
        {
            var row=orders.Rows[0];var id=Convert.ToString(row.Values["order_id"])!;
            last=new(id,Convert.ToString(row.Values["ordered_at"])!,Convert.ToInt64(row.Values["amount_cents"]),Convert.ToString(row.Values["currency"])!,
                row.Values.Select(p=>Cite("example.last-order",id,p.Key,p.Value)).ToList());
        }
        return new(customer,true,!readPoints||!movesComplete||entries.Count==0?null:entries.Aggregate(0L,(sum,e)=>checked(sum+e.Points)),
            !movesComplete?"Movimientos parciales: no se calcula saldo ni se infiere cero.":entries.Count==0?"Sin movimientos en la fuente de ejemplo; no se infiere saldo cero.":_sourceLabel==LegacySource?"Suma de todos los movimientos de esta fixture cerrada, no de un historial empresarial.":"Suma de movimientos declarados completos por la fuente HTTP, no de un historial empresarial acreditado.",
            entries,last,!readOrders?"":!ordersComplete?"Respuesta de pedidos incompleta; no se atribuye un último pedido.":orders!.Rows.Count==0?"No consta un pedido en esta fuente.":orders.Rows.Count>1?"Varios pedidos comparten la última fecha; no se elige uno.":"",
            DateTimeOffset.UtcNow,_sourceLabel)
            { Status=record.Provenance?.Complete==false||!movesComplete||!ordersComplete||(readPoints&&entries.Count==0)||(readOrders&&last is null)?"Partial":"Available",RecordFound=true,
                RecordCitations=[Cite("example.customer",customer,"customer_id",customer)],Sources=sources,MovementsComplete=movements?.Provenance is null?null:movesComplete };
    }
    private sealed class PointsSourceChangedException : Exception;
    private sealed class ExampleSecret:IRemoteSecretResolver
    {public ValueTask<object> ResolveAsync(SecretReference reference,CancellationToken cancellationToken){cancellationToken.ThrowIfCancellationRequested();return ValueTask.FromResult<object>("fictional-local-handle");}}
}
