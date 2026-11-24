using Rag.RemoteData.Contracts;
namespace Rag.RemoteData.Admin;

public sealed record ExampleFactCitation(string QueryId,string QueryFingerprint,string RowKey,string Column,object? Value);
public sealed record ExamplePointsMovement(long Points,string Origin,IReadOnlyList<ExampleFactCitation> Citations);
public sealed record ExampleLastOrder(string Id,string At,long AmountCents,string Currency,IReadOnlyList<ExampleFactCitation> Citations);
public sealed record PointsExampleAnswer(string Customer,bool IsFictional,long? Balance,string BalanceBasis,
    IReadOnlyList<ExamplePointsMovement> Movements,ExampleLastOrder? LastOrder,string MissingOrderReason,
    DateTimeOffset ObservedAt,string Source)
{
    public string Status { get; init; } = "Available";
    public bool? RecordFound { get; init; }
    public IReadOnlyList<ExampleFactCitation> RecordCitations { get; init; } = [];
}

/// <summary>Vertical de ejemplo sobre la fixture local existente; no conecta datos reales.</summary>
public sealed class PointsExampleReader
{
    private readonly RemoteDataDispatcher _dispatcher;
    private readonly SqliteFixtureRemoteConnector _connector;
    private readonly RemoteDataProfile _profile;
    private static readonly HashSet<RemoteOperation> Grants=[RemoteOperation.DataRead];
    private readonly IReadOnlySet<RemoteOperation> _callerGrants;
    public PointsExampleReader(SqliteFixtureRemoteConnector connector,IReadOnlySet<RemoteOperation>? callerGrants=null)
    {
        _connector=connector;
        _callerGrants=callerGrants is null?Grants:new HashSet<RemoteOperation>(callerGrants);
        var destination=new AuthorizedDestination(RemoteDatabaseFixture.Host,RemoteDatabaseFixture.Port,RemoteDatabaseFixture.Database);
        _profile=new(connector.ProviderId,destination,new("secret-ref:points-example"),new(true,true,destination.Host),Grants);
        _dispatcher=new([connector],[destination],PointsExampleCatalog.Queries,new ExampleSecret());
    }
    public async Task<PointsExampleAnswer> ReadAsync(string customer,CancellationToken cancellation=default)
    {
        if(customer.Length is <1 or >16 || !customer.All(char.IsAsciiLetterOrDigit))throw new ArgumentException("Identificador de ejemplo inválido.");
        try { return await ReadCoreAsync(customer,cancellation); }
        catch(RemoteDataException ex) when(ex.Code is RemoteErrorCode.ProviderFailure or RemoteErrorCode.TimedOut)
        {
            return new(customer,true,null,"Fuente no disponible; no se puede determinar el saldo.",[],null,
                "Fuente no disponible; no se puede determinar el último pedido.",DateTimeOffset.UtcNow,"SQLite local ficticio; lectura no completada")
                { Status="SourceUnavailable", RecordFound=null };
        }
    }
    private async Task<PointsExampleAnswer> ReadCoreAsync(string customer,CancellationToken cancellation)
    {
        var parameters=new Dictionary<string,object?>{{"customer",customer}};
        var record=await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.customer",parameters),cancellation);
        if(record.Rows.Count==0)
            return new(customer,true,null,"Registro no encontrado en la fuente de ejemplo; no se infiere saldo cero.",[],null,
                "No se consultan pedidos de un registro no encontrado.",DateTimeOffset.UtcNow,"SQLite local ficticio; consulta de existencia completada")
                { Status="NotFound", RecordFound=false };
        var movements=await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.points",parameters),cancellation);
        var orders=await _dispatcher.ExecuteAsync(_profile,_callerGrants,new("example.last-order",parameters),cancellation);
        ExampleFactCitation Cite(string query,string key,string column,object? value)=>new(query,_connector.GetQueryFingerprint(query),key,column,value);
        var entries=movements.Rows.Select(r=>
        {
            var id=Convert.ToString(r.Values["movement_id"])!;var points=Convert.ToInt64(r.Values["points"]);var origin=Convert.ToString(r.Values["origin"])!;
            return new ExamplePointsMovement(points,origin,[Cite("example.points",id,"points",points),Cite("example.points",id,"origin",origin)]);
        }).ToList();
        ExampleLastOrder? last=null;
        if(orders.Rows.Count==1)
        {
            var row=orders.Rows[0];var id=Convert.ToString(row.Values["order_id"])!;
            last=new(id,Convert.ToString(row.Values["ordered_at"])!,Convert.ToInt64(row.Values["amount_cents"]),Convert.ToString(row.Values["currency"])!,
                row.Values.Select(p=>Cite("example.last-order",id,p.Key,p.Value)).ToList());
        }
        return new(customer,true,entries.Count==0?null:entries.Aggregate(0L,(sum,e)=>checked(sum+e.Points)),
            entries.Count==0?"Sin movimientos en la fuente de ejemplo; no se infiere saldo cero.":"Suma de todos los movimientos de esta fixture cerrada, no de un historial empresarial.",
            entries,last,orders.Rows.Count==0?"No consta un pedido en esta fuente.":orders.Rows.Count>1?"Varios pedidos comparten la última fecha; no se elige uno.":"",
            DateTimeOffset.UtcNow,"SQLite local en memoria · ejemplo ficticio · consultas parametrizadas de solo lectura")
            { Status=entries.Count==0||last is null?"Partial":"Available",RecordFound=true,
                RecordCitations=[Cite("example.customer",customer,"customer_id",customer)] };
    }
    private sealed class ExampleSecret:IRemoteSecretResolver
    {public ValueTask<object> ResolveAsync(SecretReference reference,CancellationToken cancellationToken){cancellationToken.ThrowIfCancellationRequested();return ValueTask.FromResult<object>("fictional-local-handle");}}
}
