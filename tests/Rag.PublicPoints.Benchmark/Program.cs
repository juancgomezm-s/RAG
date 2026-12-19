using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rag.Core;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
using Rag.Web;

var mode=args[0];var frozen=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);
if(Directory.Exists(output))throw new Exception("Fresh output required");Directory.CreateDirectory(output);
var input=PublicInput.Open(frozen);var dataset=PublicInput.Dataset(input); // No reference/expected file is read by this producer or serve mode.
await using var source=new PointsDemoHttpSource(Path.Combine(output,"transport"));source.State.Current=dataset;source.State.Allowed=dataset.People.Select(p=>p.Id).ToHashSet();
using var connector=new PointsHttpReadConnector(PointsDemoHttpSource.Endpoint,"http-points-synthetic",source.Transport());
var reader=connector.CreateReader(new HashSet<RemoteOperation>{RemoteOperation.DataRead},source.State.Allowed);
if(mode=="verify"){
 var checks=new List<object>();void Check(string n,bool ok){checks.Add(new{name=n,pass=ok});File.WriteAllText(Path.Combine(output,"checks.json"),Wire.Encode(checks));if(!ok)throw new Exception(n);}
 // Oracle is consumed only by the comparison, after the independent raw-input producer was constructed.
 using var seal=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(frozen,"seal.json")));if(PublicInput.Hash(Path.Combine(frozen,"expected.json"))!=seal.RootElement.GetProperty("referenceSha256").GetString())throw new Exception("Frozen reference changed");
 using var expected=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(frozen,"expected.json")));
 var results=new List<object>();
 foreach(var row in expected.RootElement.GetProperty("cases").EnumerateArray()){
  var q=PublicInput.Question(row.GetProperty("name").GetString()!);var answer=await PointsNameQuestion.AnswerAsync(reader,q);
  File.WriteAllText(Path.Combine(output,row.GetProperty("id").GetString()+"-answer.json"),Wire.Encode(answer));
  var facts=answer.Business?.Facts;var last=row.GetProperty("last");
  Check(row.GetProperty("id").GetString()+"-exact-points",answer.Disposition is "Available" or "Partial"&&facts?.Balance==row.GetProperty("points").GetInt64());
  Check(row.GetProperty("id").GetString()+"-exact-last-order",last.ValueKind==JsonValueKind.Null?facts!.LastOrder is null:facts!.LastOrder?.Id==last.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture)&&facts.LastOrder.At.StartsWith(last.GetProperty("date").GetString()+"T",StringComparison.Ordinal)&&facts.LastOrder.AmountCents==row.GetProperty("nominalCents").GetInt64());
  Check(row.GetProperty("id").GetString()+"-version-and-citations",facts!.Sources!.Values.All(p=>p.SourceVersion==dataset.Version)&&facts.Movements.All(m=>m.Citations.Count==2)&&answer.Identity!.Citations.Count>0);
  results.Add(new{question=q,answer});
 }
 var calls=source.Requests.Count;var denied=connector.CreateReader(new HashSet<RemoteOperation>(),source.State.Allowed);bool refused=false;
 try{await PointsNameQuestion.AnswerAsync(denied,PublicInput.Question(dataset.People[0].Name));}catch(RemoteDataException e)when(e.Code==RemoteErrorCode.PermissionDenied){refused=true;}
 Check("no-grant-no-provider",refused&&source.Requests.Count==calls);
 source.State.PartialQuery="example.points";var partial=await PointsNameQuestion.AnswerAsync(reader,PublicInput.Question(dataset.People[0].Name));source.State.PartialQuery=null;
 Check("incomplete-not-zero",partial.Business?.Facts is{Balance:null});
 source.State.FlipAfterQuery="example.points";var changed=await PointsNameQuestion.AnswerAsync(reader,PublicInput.Question(dataset.People[0].Name));source.State.Current=dataset;
 Check("cut-change-no-mixed-result",changed.Disposition=="SourceChanged"&&changed.Business is null);
 source.State.Mode="BadNumber";var invalid=await PointsNameQuestion.AnswerAsync(reader,PublicInput.Question(dataset.People[0].Name));source.State.Mode="Ready";
 Check("invalid-number-not-zero",invalid.Disposition=="SourceUnavailable"&&invalid.Business?.Facts?.Balance is null);
 source.State.FailQuery="example.points";var unavailable=await PointsNameQuestion.AnswerAsync(reader,PublicInput.Question(dataset.People[0].Name));source.State.FailQuery=null;
 Check("unavailable-not-zero",unavailable.Disposition=="SourceUnavailable"&&unavailable.Business?.Facts?.Balance is null);
 var noScope=connector.CreateReader(new HashSet<RemoteOperation>{RemoteOperation.DataRead},new HashSet<string>());
 var outside=await PointsNameQuestion.AnswerAsync(noScope,PublicInput.Question(dataset.People[0].Name));Check("outside-scope-no-identity-or-figures",outside.Disposition=="NotFound"&&outside.Identity is null&&outside.Business is null);
 source.State.Mode="WrongSource";var wrong=await PointsNameQuestion.AnswerAsync(reader,PublicInput.Question(dataset.People[0].Name));source.State.Mode="Ready";
 Check("unrecognized-source-rejected",wrong.Disposition=="SourceUnavailable"&&wrong.Business is null);
 var analysis=Path.Combine(output,"lineage");var src=Path.Combine(analysis,"source");Directory.CreateDirectory(src);
 File.Copy(Path.Combine(frozen,"last-order.p"),Path.Combine(src,"last-order.p"));File.Copy(Path.Combine(frozen,"schema.df"),Path.Combine(src,"schema.df"));
 var w=new Workspace(Path.Combine(analysis,"state"));w.Scan(src,"public",new AnalysisProfile{Name="Pinned public benchmark",LanguageVersion="11.7",EncodingName="iso-8859-1",SchemaVersion=PublicInput.Hash(Path.Combine(frozen,"schema.df")),ProPath=["."],Defines=new()},[".p",".df"]);
 var run=w.RunData("public",["schema.df"],maxTasks:1000);Check("lineage-data-analysis-complete",run.MapState=="Resuelta");var data=w.DataMaps().Single().Result;w.RunModules("public",maxTasks:1000);var modules=w.ModuleMaps().Single().Result;
 var types=w.PrepareSchemaTypes(data.Id,modules.ValueMapId,new("public"));w.RunSchemaTypes(types.Id);var plan=w.PrepareDataLineage(w.SchemaTypeResults(types.Id).Single().Result.Id,modules.Id,new("public"));w.RunDataLineage(plan.Id);var lineage=w.DataLineageResults(plan.Id).Single().Result;
 Check("physical-Order-static-read-not-execution",lineage.Report.Edges.Any(e=>e.Kind=="SchemaRecordReadCandidate")&&!lineage.Report.Edges.Any(e=>e.Kind.Contains("WriteCandidate")||e.Kind.Contains("Observed")));
 var evidence=lineage.Report.Nodes.Where(n=>n.Kind=="DataAccess").SelectMany(n=>n.EvidenceIds).Distinct().ToList();var unit=w.DataUnits().Single().Result;
 var quotes=w.ReadAblEvidenceBatch("public",src,unit.SnapshotId,evidence);Check("native-original-source-citation",unit.SourceSha256==PublicInput.Hash(Path.Combine(frozen,"last-order.p"))&&quotes.Any(q=>q.Text?.Contains("FOR EACH selected")==true));
 File.WriteAllText(Path.Combine(output,"answers.json"),Wire.Encode(results));File.WriteAllText(Path.Combine(output,"lineage.json"),Wire.Encode(lineage));File.WriteAllText(Path.Combine(output,"original-quotes.json"),Wire.Encode(quotes));
 File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=checks.Count,cases=results.Count,modelCalls=0,rawInputOnlyForProducer=true,officialOdooExecuted=false,acceptsF2=false}));return;
}
if(mode!="serve")throw new Exception("verify or serve");
var repo=Directory.GetCurrentDirectory();new WorkspaceStore(Path.Combine(output,"state")).Update(_=>true);var work=new LocalWorkbench(Path.Combine(output,"state"),null,null,null,null,false,null,null,null);
var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{WebRootPath=Path.Combine(repo,"src/Rag.Web/wwwroot")});builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
await using var app=builder.Build();app.Use(async(http,next)=>{var authority=http.Request.Host.Value??"";if(http.Connection.RemoteIpAddress is not{} ip||!IPAddress.IsLoopback(ip)||!authority.StartsWith("127.0.0.1:",StringComparison.Ordinal)||http.Request.Headers.Origin is{Count:>0} origin&&origin!="http://"+authority||http.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site"){http.Response.StatusCode=403;return;}http.Response.Headers.CacheControl="no-store";await next();});
app.UseDefaultFiles();app.UseStaticFiles();app.MapGet("/release-info.json",()=>new{qaOnly=true,publicBenchmark=true});app.MapGet("/api/workspace",()=>work.Overview());app.MapGet("/api/identity",()=>new{enabled=false});app.MapGet("/api/document-knowledge",()=>new{enabled=false});PointsExampleEndpoints.MapConfiguredReader(app,reader,null);
await app.StartAsync();File.WriteAllText(Path.Combine(output,"origin.txt"),app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10));try{await app.WaitForShutdownAsync(timeout.Token);}catch(OperationCanceledException)when(timeout.IsCancellationRequested){}

static class PublicInput{
 internal static string Hash(string p)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));
 internal static JsonElement Open(string root){using var seal=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"seal.json")));var s=seal.RootElement;
  foreach(var (file,key) in new[]{("input.json","inputSha256"),("last-order.p","ablSha256"),("schema.df","schemaSha256")})if(Hash(Path.Combine(root,file))!=s.GetProperty(key).GetString())throw new Exception("Sealed input changed");
  foreach(var source in s.GetProperty("sources").EnumerateArray())if(Hash(Path.Combine(root,source.GetProperty("file").GetString()!))!=source.GetProperty("sha256").GetString())throw new Exception("Pinned source changed");
  using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"input.json")));if(!doc.RootElement.GetProperty("synthetic").GetBoolean())throw new Exception("Known lab input required");return doc.RootElement.Clone();}
 internal static string Question(string name)=>"\u00bfCu\u00e1ntos puntos tiene "+name+", c\u00f3mo los consigui\u00f3 y cu\u00e1l fue su \u00faltimo pedido?";
 static decimal D(JsonElement e,string key)=>decimal.Parse(e.GetProperty(key).GetString()!,CultureInfo.InvariantCulture);
 internal static PointsDemoDataset Dataset(JsonElement input){
  var people=new List<PointsDemoPerson>();var moves=new List<PointsDemoMovement>();var orders=new List<PointsDemoOrder>();
  var rawOrders=input.GetProperty("orders").EnumerateArray().OrderByDescending(o=>o.GetProperty("date").GetString(),StringComparer.Ordinal).ThenByDescending(o=>o.GetProperty("id").GetInt32()).ToList();var last=rawOrders.First();
  foreach(var c in input.GetProperty("cases").EnumerateArray()){
   var id=c.GetProperty("id").GetString()!;people.Add(new(id,c.GetProperty("name").GetString()!,"Public benchmark; nominal Qty*Price USD, not invoiced total"));var seq=0;
   foreach(var purchase in c.GetProperty("purchases").EnumerateArray()){
    var lines=purchase.EnumerateArray().Where(l=>l.GetProperty("product").GetString()=="A").ToList();var qty=lines.Sum(l=>D(l,"quantity"));var net=lines.Sum(l=>D(l,"quantity")*D(l,"price"));var tax=lines.Sum(l=>D(l,"tax"));decimal points=0;
    if(lines.Count>0&&qty>=D(c,"minimumQty")&&net+(c.GetProperty("taxMode").GetString()=="incl"?tax:0)>=D(c,"minimumAmount")){
     var factor=c.GetProperty("mode").GetString() switch{"order"=>1m,"unit"=>qty,"money"=>net+tax,_=>throw new Exception("Unsupported public subset")};points=decimal.Floor(D(c,"grant")*factor*100)/100;}
    if(points!=decimal.Truncate(points))throw new Exception("Fractional points outside consumer subset");moves.Add(new(id+"M"+(++seq),id,checked((long)points),"Odoo18 public rule "+c.GetProperty("mode").GetString()+"; benchmark purchase "+seq+"; doc "+input.GetProperty("docRevision").GetString()![..12]));
   }
   if(seq==0)moves.Add(new(id+"Z",id,0,"Complete empty purchase set; public benchmark"));
   if(!c.GetProperty("noSportsOrders").GetBoolean()){
    var n=last.GetProperty("id").GetInt32();var amount=input.GetProperty("lines").EnumerateArray().Where(l=>l.GetProperty("order").GetInt32()==n).Sum(l=>D(l,"quantity")*D(l,"price"));
    orders.Add(new(n.ToString(CultureInfo.InvariantCulture),id,last.GetProperty("date").GetString()+"T00:00:00Z",checked((long)(amount*100)),"USD"));
   }
  }
  return new("public-doc-"+input.GetProperty("docRevision").GetString()![..12]+"-input-"+Wire.Hash(input.GetRawText())[..24],people.ToArray(),moves.ToArray(),orders.ToArray());
 }
}
