using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rag.Core;
using Rag.Web;
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows identity QA requires Windows.");
await Run(args[0]);
[SupportedOSPlatform("windows")]
static async Task Run(string output) {
 var root=Path.GetFullPath(output);Directory.CreateDirectory(root);var state=Path.Combine(root,"state");new WorkspaceStore(state).Update(_=>true);
 var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),JsonSerializer.Serialize(checks));if(!pass)throw new Exception(name);Console.WriteLine("PASS "+name);}
 var canonicalState=Path.Combine(root,"canonical-state");var input=Path.Combine(root,"canonical-input");Directory.CreateDirectory(Path.Combine(input,"a"));Directory.CreateDirectory(Path.Combine(input,"b"));Directory.CreateDirectory(Path.Combine(input,"csv"));
 File.WriteAllText(Path.Combine(input,"a/nota.txt"),"PORTATIL es el texto sintético A.");File.WriteAllText(Path.Combine(input,"b/nota.txt"),"PORTATIL es el texto sintético B.");File.WriteAllText(Path.Combine(input,"csv/datos.csv"),"id,texto\n1,PORTATIL es el registro sintético CSV.\n");
 Directory.CreateDirectory(Path.Combine(input,"doc"));
 using(var zip=System.IO.Compression.ZipFile.Open(Path.Combine(input,"doc/nota.docx"),System.IO.Compression.ZipArchiveMode.Create)){
  var parts=new Dictionary<string,string>{["[Content_Types].xml"]="<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>",["_rels/.rels"]="<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument' Target='word/document.xml'/></Relationships>",["word/document.xml"]="<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>PORTATIL es el documento sintético DOCX.</w:t></w:r></w:p></w:body></w:document>"};
  foreach(var part in parts){using var writer=new StreamWriter(zip.CreateEntry(part.Key).Open(),new System.Text.UTF8Encoding(false));writer.Write(part.Value);}
 }
 var profile=Path.Combine(root,"canonical-profile.json");var profileJson=Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1","synthetic-canonical","fixture-1",2,VerifyModel:false));File.WriteAllText(profile,profileJson);
 var workspace=new Workspace(canonicalState);workspace.Initialize();using(var embeddings=new ConstantEmbeddings(DocumentInferenceProviders.Default.ReadEmbeddings(profileJson).Space))
 { for(var round=0;round<4;round++){var report=await workspace.SyncDocumentLibraryAsync("canonical",input,embeddings);if(report.Outcome==LibrarySyncOutcome.Published)break;} }
 var canonicalWork=new LocalWorkbench(canonicalState,null,profile,null,"canonical",false,null,null,null);
 var found=await canonicalWork.SearchWithSourcePagesAsync(new SearchInput("PORTATIL","lexical",null,TopK:20),default);
 File.WriteAllText(Path.Combine(root,"canonical-search.json"),Wire.Encode(found));
 Check("canonical-upload-paths-for-text-CSV-DOCX",new[]{"a/nota.txt","b/nota.txt","csv/datos.csv","doc/nota.docx"}.All(p=>found.Citations.Any(c=>c.UnitPath==p)));
 Check("canonical-citation-resolves-exact-source",found.Citations.All(c=>canonicalWork.Evidence(c.ResultId,c.Id,default).View.UnitPath==c.UnitPath));
 var policyFile=Path.Combine(root,"policy.json");File.WriteAllText(policyFile,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
 var policy=AccessPolicy.Load(policyFile);var credentials=new ServiceCredentialStore(state);var(reader,token)=credentials.Issue(new("f7-synthetic-reader",[new("library:synthetic","reader")],1),"synthetic-owner",DateTimeOffset.UtcNow);
 var work=new LocalWorkbench(state,null,profile,null,"synthetic",true,input,null,null);var settings=new ProductSettings{StateDirectory=state};settings.Overlay(new(){["--state"]=state});
 var b=WebApplication.CreateSlimBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));await using var app=b.Build();
 WindowsIdentityAccess.UseWindowsIdentity(app,policy,"library:synthetic");WindowsIdentityAccess.MapServiceCredentials(app,credentials);
 app.UseStaticFiles(new StaticFileOptions { FileProvider=new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory,"wwwroot")) });
 string authority="";
 var ctx=new ProductContext{Workbench=work,Settings=settings,Authority=authority,Port=0,Gate=new(1),IsAdmin=http=>OperatingSystem.IsWindows()&&WindowsIdentityAccess.IsAdministrator(http,policy,"library:synthetic"),CanContribute=http=>OperatingSystem.IsWindows()&&RequestIdentity.Principal(http)is{}p&&policy.RoleFor(p,"library:synthetic")>=AccessRole.Contributor,IdentityEnabled=true,Ui="product",McpEnabled=true,NetworkAuthority=null,BusinessExample=false,ActivityJournal=false};
 ProductEndpoints.Map(app,ctx);McpHttpEndpoint.Map(app,ctx);await app.StartAsync();
 var origin=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
 // GET/admin and MCP do not use the UI-origin guard; all calls still pass the real Windows/Bearer middleware.
 using var anonymous=new HttpClient{BaseAddress=new(origin)};using var readerClient=new HttpClient{BaseAddress=new(origin)};readerClient.DefaultRequestHeaders.Authorization=new("Bearer",token);
 using var admin=new HttpClient(new HttpClientHandler{UseDefaultCredentials=true,UseProxy=false}){BaseAddress=new(origin)};
 Check("anonymous-product-denied",(await anonymous.GetAsync("/api/product")).StatusCode==HttpStatusCode.Unauthorized);
 var product=await readerClient.GetAsync("/api/product");Check("reader-product-permitted",product.StatusCode==HttpStatusCode.OK);var json=JsonDocument.Parse(await product.Content.ReadAsStringAsync());Check("reader-cannot-configure",!json.RootElement.GetProperty("can").GetProperty("configure").GetBoolean());
 foreach(var route in new[]{"/api/settings","/api/connect","/api/documents"})Check("reader-admin-denied-"+route,(await readerClient.GetAsync(route)).StatusCode==HttpStatusCode.Forbidden);
 Check("windows-admin-settings-permitted",(await admin.GetAsync("/api/settings")).StatusCode==HttpStatusCode.OK);
 var(contributor,contributorToken)=credentials.Issue(new("f7-synthetic-contributor",[new("library:synthetic","contributor")],1),"synthetic-owner",DateTimeOffset.UtcNow);
 using var contributorClient=new HttpClient{BaseAddress=new(origin)};contributorClient.DefaultRequestHeaders.Authorization=new("Bearer",contributorToken);
 var contributorProduct=JsonDocument.Parse(await contributorClient.GetStringAsync("/api/product")).RootElement.GetProperty("can");
 Check("contributor-documents-without-administration",contributorProduct.GetProperty("documents").GetBoolean()&&!contributorProduct.GetProperty("configure").GetBoolean()&&!contributorProduct.GetProperty("advanced").GetBoolean());
 foreach(var route in new[]{"/api/settings","/api/connect"})Check("contributor-admin-denied-"+route,(await contributorClient.GetAsync(route)).StatusCode==HttpStatusCode.Forbidden);
 if(Environment.GetEnvironmentVariable("RAG_MENU_EDGE_QA")=="1" || Environment.GetEnvironmentVariable("RAG_FRAGMENT_EDGE_QA") is "before" or "after"){
  var start=new System.Diagnostics.ProcessStartInfo("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
  var fragment=Environment.GetEnvironmentVariable("RAG_FRAGMENT_EDGE_QA");
  start.ArgumentList.Add(Path.Combine(Directory.GetCurrentDirectory(),"tests/Rag.F7.Product.Tests/"+(fragment is "before" or "after" ? "fragment-edge.cjs" : "menu-edge.cjs")));start.ArgumentList.Add(origin);start.ArgumentList.Add(Path.Combine(root,fragment is "before" or "after" ? "fragment-edge" : "menu-edge"));
  if(fragment is "before" or "after")start.ArgumentList.Add(fragment);
  using var child=System.Diagnostics.Process.Start(start)!;
  await child.StandardInput.WriteAsync(JsonSerializer.Serialize(new{reader=token,contributor=contributorToken,administrator=(string?)null}));child.StandardInput.Close();
  var stdout=child.StandardOutput.ReadToEndAsync();var stderr=child.StandardError.ReadToEndAsync();
  using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(4));
  try{await child.WaitForExitAsync(deadline.Token);}catch{if(!child.HasExited)child.Kill(entireProcessTree:true);throw;}
  File.WriteAllText(Path.Combine(root,"menu-edge.log"),(await stdout)+(await stderr));Check("real-role-menu-Edge",child.ExitCode==0);
 }

 async Task<JsonElement> Rpc(string method,object? param=null){var response=await readerClient.PostAsJsonAsync("/mcp",new{jsonrpc="2.0",id=1,method,@params=param});Check("MCP-HTTP-reader-"+method,response.StatusCode==HttpStatusCode.OK);return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();}
 var init=await Rpc("initialize",new{protocolVersion="2025-06-18",capabilities=new{},clientInfo=new{name="f7-local-test",version="1"}});Check("MCP-HTTP-initialize-version",init.GetProperty("result").GetProperty("protocolVersion").GetString()=="2025-06-18");
 var list=await Rpc("tools/list");Check("MCP-HTTP-only-four-read-tools",list.GetProperty("result").GetProperty("tools").GetArrayLength()==4);
 var docs=await Rpc("tools/call",new{name="rag_list_documents",arguments=new{}});Check("MCP-HTTP-empty-library-honest-empty",docs.GetProperty("result").GetProperty("structuredContent").GetProperty("documents").GetArrayLength()==0);
 var unsupported=await Rpc("tools/call",new{name="admin_update",arguments=new{}});Check("MCP-HTTP-no-admin-tool",unsupported.GetProperty("result").GetProperty("isError").GetBoolean());
 Check("Windows-session-cannot-substitute-MCP-bearer",(await admin.PostAsJsonAsync("/mcp",new{jsonrpc="2.0",id=1,method="tools/list"})).StatusCode==HttpStatusCode.Unauthorized);
 Check("MCP-DELETE-not-reader-operation",AccessRouteClassifier.Classify(null,"DELETE")!=AccessRole.Reader);
 credentials.Revoke(reader.Id,DateTimeOffset.UtcNow);Check("revoked-token-denied",(await readerClient.GetAsync("/api/product")).StatusCode==HttpStatusCode.Unauthorized);
 await app.StopAsync();File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,realWindowsMiddleware=true,physicalRemote=false,closed=true}));
}

sealed class ConstantEmbeddings(DocumentVectorSpace space) : IDocumentEmbeddings {
 public DocumentVectorSpace Space=>space;
 public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken ct)=>Task.FromResult(texts.Select(_=>new double[]{1,0}).ToList());
 public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts,CancellationToken ct)=>throw new InvalidOperationException("Lexical fixture must not call inference.");
 public void Dispose(){}
}
