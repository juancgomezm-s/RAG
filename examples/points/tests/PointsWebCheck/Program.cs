using Microsoft.AspNetCore.Routing;
using System.Reflection;
using System.Text.Json;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh evidence root required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),JsonSerializer.Serialize(checks));if(!pass)throw new Exception(name);}
WebApplication App(bool enabled){var builder=WebApplication.CreateBuilder();builder.Configuration.Sources.Clear();var app=builder.Build();var type=Assembly.Load("Rag.Web").GetType("Rag.Web.PointsExampleEndpoints")!;type.GetMethod("Map",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[app,enabled]);return app;}
async Task<string> Get(WebApplication app,string path,string query="",Func<Task>? beforeDelivery=null,Action<int>? inspectStatus=null){
 var endpoint=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Single(e=>e.RoutePattern.RawText==path);
 var http=new DefaultHttpContext{RequestServices=app.Services};http.Request.Method="GET";http.Request.Path=path;http.Request.QueryString=new(query);using var body=new MemoryStream();http.Response.Body=body;
 await endpoint.RequestDelegate!(http);inspectStatus?.Invoke(http.Response.StatusCode);if(beforeDelivery is not null)await beforeDelivery();body.Position=0;return await new StreamReader(body).ReadToEndAsync();
}
await using var enabled=App(true);var status=await Get(enabled,"/api/points-example/status");var page=await Get(enabled,"/points-example");var answer=await Get(enabled,"/api/points-example");var missing=await Get(enabled,"/api/points-example","?customer=E002");var missingPage=await Get(enabled,"/points-example","?customer=E002");
File.WriteAllText(Path.Combine(root,"page.html"),page);File.WriteAllText(Path.Combine(root,"answer.json"),answer);File.WriteAllText(Path.Combine(root,"missing.json"),missing);
using var a=JsonDocument.Parse(answer);using var m=JsonDocument.Parse(missing);
Check("enabled-fixture",status.Contains("true"));
Check("page-with-evidence-and-return",page.Contains("1300")&&page.Contains("P102")&&page.Contains("Ver fuente de este dato")&&page.Contains("Volver a RAG"));
Check("api-values-and-citations",a.RootElement.GetProperty("balance").GetInt64()==1300&&a.RootElement.GetProperty("lastOrder").GetProperty("citations").GetArrayLength()==4&&a.RootElement.GetProperty("isFictional").GetBoolean());
Check("missing-not-zero",m.RootElement.GetProperty("balance").ValueKind==JsonValueKind.Null&&missingPage.Contains("No disponible"));
await using var disabled=App(false);Check("ordinary-host-has-no-business-route",!((IEndpointRouteBuilder)disabled).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Any(e=>e.RoutePattern.RawText=="/points-example"||e.RoutePattern.RawText=="/api/points-example"));
var home=File.ReadAllText(Path.Combine(args[1],"index.html"));Check("existing-navigation-target",home.Contains("href=\"/points-example\"")&&home.Contains("/points-example-nav.js"));
var zero=await Get(enabled,"/api/points-example","?customer=E003");using var z=JsonDocument.Parse(zero);Check("documented-zero",z.RootElement.GetProperty("balance").GetInt64()==0&&z.RootElement.GetProperty("recordFound").GetBoolean());
var empty=await Get(enabled,"/api/points-example","?customer=E004");using var e=JsonDocument.Parse(empty);Check("existing-empty-is-not-missing-record",e.RootElement.GetProperty("balance").ValueKind==JsonValueKind.Null&&e.RootElement.GetProperty("recordFound").GetBoolean());
var absent=await Get(enabled,"/api/points-example","?customer=E999");using var n=JsonDocument.Parse(absent);Check("record-not-found",n.RootElement.GetProperty("status").GetString()=="NotFound"&&!n.RootElement.GetProperty("recordFound").GetBoolean());
var connector=new SqliteFixtureRemoteConnector(includePointsExample:true);var reader=new PointsExampleReader(connector);await connector.DisposeAsync();
var unavailable=await reader.ReadAsync("E001");Check("actual-local-source-failure",unavailable.Status=="SourceUnavailable"&&unavailable.RecordFound is null&&unavailable.Balance is null&&unavailable.Movements.Count==0&&unavailable.LastOrder is null);
var assembly=Assembly.Load("Rag.Web");var httpStatus=(int)assembly.GetType("Rag.Web.PointsExampleEndpoints")!.GetMethod("StatusCode",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[unavailable])!;
var render=assembly.GetType("Rag.Web.PointsExamplePage")!.GetMethod("Render",BindingFlags.NonPublic|BindingFlags.Static)!;
var downHtml=(string)render.Invoke(null,[unavailable,false])!;File.WriteAllText(Path.Combine(root,"source-unavailable.html"),downHtml);
Check("source-failure-view-and-503",httpStatus==503&&downHtml.Contains("Fuente no disponible")&&downHtml.Contains("No se pudieron leer los movimientos"));
File.WriteAllText(Path.Combine(root,"zero.json"),zero);File.WriteAllText(Path.Combine(root,"empty.json"),empty);File.WriteAllText(Path.Combine(root,"not-found.json"),absent);File.WriteAllText(Path.Combine(root,"source-unavailable.json"),JsonSerializer.Serialize(unavailable));
// Deterministic delayed delivery, not a simulated browser or invented client-side state.
// Each navigation owns its response body; the page currently has no async card renderer.
var oldReady=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseOld=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var deliveryOrder=new List<string>();
var oldRequest=Get(enabled,"/points-example","?customer=E001",async()=>{oldReady.SetResult();await releaseOld.Task.WaitAsync(TimeSpan.FromSeconds(10));});
try
{
 await oldReady.Task.WaitAsync(TimeSpan.FromSeconds(10));
 var latest=await Get(enabled,"/points-example","?customer=E004").WaitAsync(TimeSpan.FromSeconds(10));deliveryOrder.Add("E004");
 bool EmptyPage(string html)=>html.Contains("<strong>E004</strong>")&&html.Contains("No disponible")&&!html.Contains("P102")&&!html.Contains("1300")&&!html.Contains("M01")&&!html.Contains("M02")&&!html.Contains("M03");
 Check("new-navigation-finishes-before-old-delivery",!oldRequest.IsCompleted&&EmptyPage(latest));
 releaseOld.SetResult();var late=await oldRequest.WaitAsync(TimeSpan.FromSeconds(10));deliveryOrder.Add("E001");
 Check("late-response-is-request-local",late.Contains("P102")&&late.Contains("1300")&&EmptyPage(latest));
 var repeated=await Get(enabled,"/points-example","?customer=E004");
 Check("following-navigation-has-no-old-values-or-citations",EmptyPage(repeated));
 Check("navigation-uses-documents-not-async-card-updates",latest.Contains("href='?customer=E004'")&&!latest.Contains("<script",StringComparison.OrdinalIgnoreCase));
 File.WriteAllText(Path.Combine(root,"race-latest.html"),latest);File.WriteAllText(Path.Combine(root,"race-late.html"),late);File.WriteAllText(Path.Combine(root,"race-repeated.html"),repeated);
 File.WriteAllText(Path.Combine(root,"race.json"),JsonSerializer.Serialize(new{deliveryOrder,barrier="after actual endpoint execution, before response delivery",limitation="request isolation only; browser navigation/discard semantics not verified"}));
}
finally{releaseOld.TrySetResult();await oldRequest.WaitAsync(TimeSpan.FromSeconds(10));}
Check("unavailable-has-no-stale-evidence",unavailable.RecordCitations.Count==0&&!downHtml.Contains("P102")&&!downHtml.Contains("1300")&&!downHtml.Contains("M01"));
Check("query-form-uses-existing-read-only-route",page.Contains("method='get' action='/points-example'")&&page.Contains("name='customer' value='E001'")&&page.Contains("Consultar puntos y pedido"));
var selected=await Get(enabled,"/points-example","?customer=E004");
Check("query-selection-preserved-without-previous-facts",selected.Contains("name='customer' value='E004'")&&!selected.Contains("P102")&&!selected.Contains("1300"));
int invalidStatus=0;var invalid=await Get(enabled,"/points-example","?customer=E%20001",inspectStatus:code=>invalidStatus=code);
Check("invalid-input-can-be-corrected-without-old-evidence",invalidStatus==400&&invalid.Contains("role='alert'")&&invalid.Contains("name='customer' value=''")&&!invalid.Contains("P102")&&!invalid.Contains("Ver fuente de este dato"));
int longStatus=0;await Get(enabled,"/points-example","?customer=ABCDEFGHIJKLMNOPQ",inspectStatus:code=>longStatus=code);
Check("server-enforces-length-without-browser-validation",longStatus==400);
int absentStatus=0;var absentPage=await Get(enabled,"/points-example","?customer=E999",inspectStatus:code=>absentStatus=code);
Check("not-found-remains-queryable-and-distinct-from-invalid",absentStatus==404&&absentPage.Contains("name='customer' value='E999'")&&!absentPage.Contains("role='alert'"));
File.WriteAllText(Path.Combine(root,"query-empty.html"),selected);File.WriteAllText(Path.Combine(root,"query-invalid.html"),invalid);File.WriteAllText(Path.Combine(root,"query-not-found.html"),absentPage);
var filtered=await Get(enabled,"/points-example","?customer=E001&origin=canje");
var movementList=filtered.Split("<ul class='movements'>")[1].Split("</ul>")[0];
Check("origin-filter-keeps-total-and-order",filtered.Contains(">1300</p>")&&filtered.Contains("P102")&&filtered.Contains("El saldo total y el"));
Check("origin-filter-selects-detail-and-its-citations",movementList.Contains("Canje C10")&&movementList.Contains("M02")&&!movementList.Contains("M01")&&!movementList.Contains("M03"));
var unmatched=await Get(enabled,"/points-example","?customer=E001&origin=sincoincidencias");
Check("no-matches-is-not-no-movements",unmatched.Contains("No hay coincidencias")&&unmatched.Contains(">1300</p>")&&!unmatched.Contains("No hay movimientos documentados"));
var emptyFiltered=await Get(enabled,"/points-example","?customer=E004&origin=canje");
Check("empty-customer-keeps-unknown-balance-under-filter",emptyFiltered.Contains("No hay movimientos documentados")&&!emptyFiltered.Contains("No hay coincidencias")&&!emptyFiltered.Contains("1300"));
var encoded=await Get(enabled,"/points-example","?customer=E001&origin=%3Cb%3E");
Check("filter-text-is-encoded",encoded.Contains("value='&lt;b&gt;'")&&!encoded.Contains("value='<b>'"));
int filterStatus=0;await Get(enabled,"/points-example","?customer=E001&origin="+new string('x',81),inspectStatus:code=>filterStatus=code);
Check("filter-budget-enforced",filterStatus==400);
File.WriteAllText(Path.Combine(root,"origin-filtered.html"),filtered);File.WriteAllText(Path.Combine(root,"origin-no-matches.html"),unmatched);
string Breakdown(string html)=>html.Split("<section aria-label=\"Desglose del saldo\">")[1].Split("</section>")[0];
var totals=Breakdown(page);
Check("breakdown-reconciles-signed-movements",totals.Contains("data-total='added'>1500</dd>")&&totals.Contains("data-total='deducted'>200</dd>")&&totals.Contains("data-total='net'>1300</dd>")&&totals.Contains("M01")&&totals.Contains("M02")&&totals.Contains("M03"));
Check("breakdown-independent-of-origin-filter",Breakdown(filtered)==totals&&Breakdown(unmatched)==totals);
var zeroPage=await Get(enabled,"/points-example","?customer=E003");var zeroTotals=Breakdown(zeroPage);
Check("documented-zero-has-zero-totals-and-evidence",zeroTotals.Contains("data-total='added'>0</dd>")&&zeroTotals.Contains("data-total='deducted'>0</dd>")&&zeroTotals.Contains("data-total='net'>0</dd>")&&zeroTotals.Contains("M04"));
Check("unknown-absent-and-unavailable-never-invent-zero-totals",new[]{selected,absentPage,downHtml,missingPage}.All(html=>Breakdown(html).Contains("Desglose no disponible")&&!Breakdown(html).Contains("data-total=")));
File.WriteAllText(Path.Combine(root,"breakdown-zero.html"),zeroPage);
string QuestionQuery(string customer,string question)=>"?customer="+customer+"&question="+Uri.EscapeDataString(question);
var questionPage=await Get(enabled,"/points-example",QuestionQuery("E001",PointsBusinessQuestion.Combined));
string Summary(string html)=>html.Split("<section aria-label='Respuesta de negocio'>")[1].Split("</section>")[0];
var business=Summary(questionPage);
Check("business-question-complete-answer-and-citations",business.Contains("1300 puntos")&&business.Contains("P102")&&business.Contains("150.00 MXN")&&business.Contains("M01")&&business.Contains("M02")&&business.Contains("M03")&&business.Contains("SHA256")&&business.Contains("independiente"));
var narrow=await Get(enabled,"/points-example",QuestionQuery("E001","cuantos puntos tengo"));
Check("supported-normalized-question-focuses-summary",Summary(narrow).Contains("1300 puntos")&&!Summary(narrow).Contains("P102")&&!Summary(narrow).Contains("Canje"));
var unknown=await Get(enabled,"/points-example",QuestionQuery("E004",PointsBusinessQuestion.Combined));
Check("business-question-unknown-is-not-zero",Summary(unknown).Contains("Saldo desconocido")&&!Summary(unknown).Contains("1300")&&!Summary(unknown).Contains("P102"));
var knownZero=await Get(enabled,"/points-example",QuestionQuery("E003",PointsBusinessQuestion.Combined));
Check("business-question-documented-zero",Summary(knownZero).Contains("0 puntos")&&Summary(knownZero).Contains("M04"));
int qAbsentCode=0;var qAbsent=await Get(enabled,"/points-example",QuestionQuery("E999",PointsBusinessQuestion.Combined),inspectStatus:c=>qAbsentCode=c);
Check("business-question-record-not-found",qAbsentCode==404&&Summary(qAbsent).Contains("Registro no encontrado")&&!Summary(qAbsent).Contains("SHA256"));
int unsupportedCode=0;var unsupported=await Get(enabled,"/points-example",QuestionQuery("E001","¿Por qué el último pedido produjo mi saldo?"),inspectStatus:c=>unsupportedCode=c);
Check("unsupported-causality-abstains-without-facts",unsupportedCode==422&&!unsupported.Contains("P102")&&!unsupported.Contains("1300")&&!unsupported.Contains("SHA256")&&!unsupported.Contains("Respuesta de negocio"));
var unsupportedFailure=await PointsBusinessQuestion.AnswerAsync(reader,"E001","¿Cuántos puntos tendré mañana?");
Check("unsupported-question-does-not-read-dead-source",unsupportedFailure.Disposition=="UnsupportedQuestion"&&unsupportedFailure.Facts is null);
var deadQuestion=await PointsBusinessQuestion.AnswerAsync(reader,"E001",PointsBusinessQuestion.Combined);
var businessRenderer=assembly.GetType("Rag.Web.PointsBusinessPage")!.GetMethod("Render",BindingFlags.Static|BindingFlags.NonPublic)!;
var deadQuestionHtml=(string)businessRenderer.Invoke(null,[deadQuestion,"E001",""])!;
Check("business-question-source-failure-no-prior-facts",deadQuestion.Disposition=="SourceUnavailable"&&Summary(deadQuestionHtml).Contains("Fuente no disponible")&&!deadQuestionHtml.Contains("P102")&&!deadQuestionHtml.Contains("SHA256"));
var qApi=await Get(enabled,"/api/points-example/ask",QuestionQuery("E001",PointsBusinessQuestion.Combined));using var qa=JsonDocument.Parse(qApi);
Check("question-api-contract-and-read-only-facts",qa.RootElement.GetProperty("version").GetString()=="points-business/1"&&qa.RootElement.GetProperty("facts").GetProperty("balance").GetInt64()==1300&&qa.RootElement.GetProperty("requestedFacts").GetArrayLength()==3);
var previousReady=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var previousRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var previousBusiness=Get(enabled,"/points-example",QuestionQuery("E001",PointsBusinessQuestion.Combined),async()=>{previousReady.SetResult();await previousRelease.Task.WaitAsync(TimeSpan.FromSeconds(10));});
try{await previousReady.Task.WaitAsync(TimeSpan.FromSeconds(10));var nextBusiness=await Get(enabled,"/points-example",QuestionQuery("E004",PointsBusinessQuestion.Combined));previousRelease.SetResult();await previousBusiness.WaitAsync(TimeSpan.FromSeconds(10));Check("business-question-delayed-response-isolation",!Summary(nextBusiness).Contains("P102")&&!Summary(nextBusiness).Contains("1300"));}finally{previousRelease.TrySetResult();await previousBusiness.WaitAsync(TimeSpan.FromSeconds(10));}
File.WriteAllText(Path.Combine(root,"business-answer.html"),questionPage);File.WriteAllText(Path.Combine(root,"business-unknown.html"),unknown);File.WriteAllText(Path.Combine(root,"business-unsupported.html"),unsupported);File.WriteAllText(Path.Combine(root,"business-source-down.html"),deadQuestionHtml);File.WriteAllText(Path.Combine(root,"business-api.json"),qApi);
await using var noGrantConnector=new SqliteFixtureRemoteConnector(includePointsExample:true);
var noGrantReader=new PointsExampleReader(noGrantConnector,new HashSet<RemoteOperation>());
bool denied=false;try{await PointsBusinessQuestion.AnswerAsync(noGrantReader,"E001",PointsBusinessQuestion.Combined);}catch(RemoteDataException){denied=true;}
Check("question-does-not-bypass-read-authorization",denied);
using var cancelled=new CancellationTokenSource();cancelled.Cancel();bool wasCancelled=false;
try{await PointsBusinessQuestion.AnswerAsync(noGrantReader,"E001",PointsBusinessQuestion.Combined,cancelled.Token);}catch(OperationCanceledException){wasCancelled=true;}
Check("question-cancellation-is-not-source-unavailable",wasCancelled);
var bounded=await PointsBusinessQuestion.AnswerAsync(noGrantReader,"E001",new string('x',241));
Check("question-budget-abstains-without-read",bounded.Facts is null&&bounded.Disposition=="UnsupportedQuestion");
var htmlQuestion=await Get(enabled,"/points-example",QuestionQuery("E001","<script>alert(1)</script>"));
Check("unsupported-question-is-encoded-and-has-no-evidence",!htmlQuestion.Contains("<script>")&&htmlQuestion.Contains("&lt;script&gt;")&&!htmlQuestion.Contains("SHA256"));
await enabled.StopAsync();await disabled.StopAsync();File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{checks=checks.Count,transport="actual ASP.NET endpoint delegates; no sockets; not browser E2E"}));Console.WriteLine($"PASS {checks.Count}");
