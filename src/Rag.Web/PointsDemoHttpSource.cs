using Microsoft.AspNetCore.Routing;
using Rag.RemoteData.Admin;
using System.Text.Json;
using System.Security.Cryptography;
using System.Net;

namespace Rag.Web;

internal sealed record PointsDemoPerson(string Id,string Name,string Reference);
internal sealed record PointsDemoMovement(string Id,string Customer,long Points,string Origin);
internal sealed record PointsDemoOrder(string Id,string Customer,string At,long Cents,string Currency);
internal sealed record PointsDemoDataset(string Version,PointsDemoPerson[] People,PointsDemoMovement[] Movements,PointsDemoOrder[] Orders)
{
    internal static PointsDemoDataset First()=>new("r1",[new("E001","Juan Carlos","Cuenta principal HTTP"),new("E003","Cero Documentado","Cuenta cero HTTP"),new("E004","Sin Movimientos","Cuenta vacía HTTP"),new("E005","Alex Ríos","Cuenta Norte"),new("E006","Alex Ríos","Cuenta Sur"),new("E777","Lucía Torres","Solo existe en la fuente HTTP")],
        [new("M01","E001",1200,"Pedido P100"),new("M02","E001",-200,"Canje C10"),new("M03","E001",300,"Pedido P102"),new("M04","E003",0,"Saldo inicial declarado"),new("H77","E777",77,"Fuente HTTP independiente")],
        [new("P100","E001","2026-11-10T10:00:00Z",60000,"MXN"),new("P102","E001","2026-11-20T12:30:00Z",15000,"MXN"),new("H777","E777","2026-11-21T12:00:00Z",7700,"MXN")]);
    internal static PointsDemoDataset Second(){var d=First();return d with{Version="r2",Movements=[..d.Movements,new("M05","E001",250,"Campaña ficticia K11")],Orders=[..d.Orders,new("P103","E001","2026-11-25T10:00:00Z",9900,"MXN")]};}
}
internal sealed class PointsDemoSourceState
{
    internal PointsDemoDataset Current=PointsDemoDataset.First();
    internal HashSet<string> Allowed=["E001","E003","E004","E005","E006","E777"];
    internal string? PartialQuery,EmptyQuery,HangQuery,FlipAfterQuery,FailQuery;
    internal string Mode="Ready";
    internal TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Reset(){Current=PointsDemoDataset.First();Allowed=["E001","E003","E004","E005","E006","E777"];PartialQuery=EmptyQuery=HangQuery=FlipAfterQuery=FailQuery=null;Mode="Ready";Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);}
}
internal sealed class PointsDemoHttpSource:IAsyncDisposable
{
    internal static readonly Uri Endpoint=new("https://points.synthetic.test/points/query");
    internal readonly PointsDemoSourceState State=new();
    internal readonly List<object> Requests=[];
    internal readonly List<string> ResponseHashes=[];
    private readonly WebApplication _app;
    private readonly RequestDelegate _read;
    private readonly string _evidence;
    private int _sequence;
    internal PointsDemoHttpSource(string evidence)
    {
        _evidence=evidence;Directory.CreateDirectory(evidence);var builder=WebApplication.CreateBuilder();builder.Configuration.Sources.Clear();_app=builder.Build();
        _app.MapPost(PointsHttpReadConnector.Path,async(HttpContext http,CancellationToken ct)=>
        {
            var request=await JsonSerializer.DeserializeAsync<PointsHttpRequest>(http.Request.Body,PointsHttpReadConnector.Json,ct)??throw new Exception("Missing synthetic request");
            Requests.Add(new{uri=http.Request.Scheme+"://"+http.Request.Host+http.Request.Path,method=http.Request.Method,request.QueryId,authorization=http.Request.Headers.Authorization.ToString(),cookie=http.Request.Headers.Cookie.ToString()});
            if(State.Mode=="Down"||State.FailQuery==request.QueryId)return Results.StatusCode(503);
            if(State.Mode=="Forbidden")return Results.StatusCode(403);
            if(State.Mode=="Redirect")return Results.Redirect("https://other.synthetic.test/never-follow");
            if(State.HangQuery==request.QueryId){State.Entered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}
            var snapshot=State.Current;var rows=new List<Dictionary<string,JsonElement>>();
            Dictionary<string,JsonElement> Row(object value)=>JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(JsonSerializer.Serialize(value))!;
            string P(string key)=>request.Parameters[key].GetString()!;
            if(request.QueryId=="example.customer-name")
            {
                var scope=request.Parameters.Where(p=>p.Key.StartsWith("scope",StringComparison.Ordinal)).Select(p=>p.Value.GetString()).ToHashSet();
                rows=snapshot.People.Where(p=>State.Allowed.Contains(p.Id)&&scope.Contains(p.Id)&&PointsExampleReader.NameKey(p.Name)==P("name")).Select(p=>Row(new{customer_id=p.Id,display_name=p.Name,reference=p.Reference})).ToList();
                if(State.Mode=="WrongScope")rows=[Row(new{customer_id="E006",display_name="Alex Ríos",reference="Cuenta Sur"})];
            }
            else
            {
                var customer=P("customer");if(!State.Allowed.Contains(customer)&&snapshot.People.Any(p=>p.Id==customer))return Results.StatusCode(403);
                rows=request.QueryId switch
                {
                    "example.customer"=>snapshot.People.Where(p=>p.Id==customer).Select(p=>Row(new{customer_id=p.Id})).ToList(),
                    "example.points"=>snapshot.Movements.Where(m=>m.Customer==customer).Select(m=>Row(new{movement_id=m.Id,points=m.Points,origin=m.Origin})).ToList(),
                    "example.last-order"=>snapshot.Orders.Where(o=>o.Customer==customer&&o.At==snapshot.Orders.Where(x=>x.Customer==customer).Select(x=>x.At).DefaultIfEmpty("").Max(StringComparer.Ordinal)).Select(o=>Row(new{order_id=o.Id,ordered_at=o.At,amount_cents=o.Cents,currency=o.Currency})).ToList(),
                    _=>throw new Exception("Unapproved test operation")
                };
            }
            if(State.EmptyQuery==request.QueryId)rows=[];
            if(State.PartialQuery==request.QueryId)rows=rows.Take(1).ToList();
            if(State.Mode=="BadNumber"&&request.QueryId=="example.points"&&rows.Count>0)rows[0]["points"]=JsonSerializer.SerializeToElement("not-a-number");
            var response=new PointsHttpResponse(PointsHttpReadConnector.Contract,State.Mode=="WrongRequest"?"different-request":request.RequestId,request.QueryId,
                State.Mode=="WrongSource"?"other-source":"http-points-synthetic",snapshot.Version,State.Mode!="RealData",State.PartialQuery!=request.QueryId,rows);
            if(State.FlipAfterQuery==request.QueryId){State.Current=PointsDemoDataset.Second();State.FlipAfterQuery=null;}
            return Results.Json(response,PointsHttpReadConnector.Json);
        });
        _read=((IEndpointRouteBuilder)_app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Single().RequestDelegate!;
    }
    internal HttpMessageHandler Transport()=>new TransportHandler(this);
    public ValueTask DisposeAsync()=>_app.DisposeAsync();
    private sealed class TransportHandler(PointsDemoHttpSource owner):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri!=Endpoint||request.Method!=HttpMethod.Post)throw new Exception("Unexpected endpoint: no network fallback");
            var http=new DefaultHttpContext{RequestServices=owner._app.Services};http.Request.Method=request.Method.Method;http.Request.Scheme="https";http.Request.Host=new(Endpoint.Host);http.Request.Path=Endpoint.AbsolutePath;http.RequestAborted=ct;
            using var input=new MemoryStream(await request.Content!.ReadAsByteArrayAsync(ct));http.Request.Body=input;http.Request.ContentType="application/json";http.Request.ContentLength=input.Length;
            foreach(var header in request.Headers)http.Request.Headers[header.Key]=string.Join(",",header.Value);
            using var output=new MemoryStream();http.Response.Body=output;await owner._read(http);
            var bytes=output.ToArray();var sequence=Interlocked.Increment(ref owner._sequence);File.WriteAllBytes(System.IO.Path.Combine(owner._evidence,sequence.ToString("D4")+".body"),bytes);
            owner.ResponseHashes.Add(Convert.ToHexStringLower(SHA256.HashData(bytes)));
            var response=new HttpResponseMessage((HttpStatusCode)http.Response.StatusCode){Content=new ByteArrayContent(bytes),RequestMessage=request};
            if(http.Response.ContentType is {} type)response.Content.Headers.ContentType=System.Net.Http.Headers.MediaTypeHeaderValue.Parse(type);
            if(http.Response.Headers.Location.Count>0)response.Headers.Location=new(http.Response.Headers.Location.ToString());
            return response;
        }
    }
}
