using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Rag.Core;
using Rag.Web;
using RagWindowsSetup;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Requires Windows SSPI.");
var output = Path.GetFullPath(args[0]);
if(Directory.Exists(output))throw new ArgumentException("Fresh evidence directory required.");
Directory.CreateDirectory(output);
var baseline = args.Contains("baseline");
var checks = new List<object>();
void Check(string name, bool pass) {
    checks.Add(new { name, pass });
    File.WriteAllText(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(checks));
    if (!pass) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
if(!baseline){
    DefaultHttpContext Incoming(string host="localhost:5188", string? origin=null, string remote="127.0.0.1", string local="127.0.0.1") {
        var h=new DefaultHttpContext();h.Connection.LocalPort=5188;h.Connection.LocalIpAddress=IPAddress.Parse(local);h.Connection.RemoteIpAddress=IPAddress.Parse(remote);h.Request.Host=new HostString(host);if(origin is not null)h.Request.Headers.Origin=origin;return h;
    }
    var alias=Incoming(origin:"http://localhost:5188");Check("unit-alias-canonicalizes-only-after-admission",LocalRequestBoundary.Admit(alias,"127.0.0.1:5188",false)&&alias.Request.Host.Value=="127.0.0.1:5188"&&alias.Request.Headers.Origin=="http://127.0.0.1:5188");
    foreach(var h in new[]{Incoming(remote:"192.0.2.20"),Incoming(local:"192.0.2.10"),Incoming(origin:"http://127.0.0.1:5188"),Incoming(host:"localhost.:5188"),Incoming(host:"localhost:5189"),Incoming(host:"localhost:05188"),Incoming(host:"[::1]:5188")})Check("unit-reject-"+checks.Count,!LocalRequestBoundary.Admit(h,"127.0.0.1:5188",false));
    var rejected=Incoming(origin:"http://other.example");Check("unit-denial-does-not-normalize",!LocalRequestBoundary.Admit(rejected,"127.0.0.1:5188",false)&&rejected.Request.Host.Value=="localhost:5188"&&rejected.Request.Headers.Origin=="http://other.example");
    Check("unit-network-cannot-use-local-alias",!LocalRequestBoundary.Admit(Incoming(),"127.0.0.1:5188",true));
    var forwarded=Incoming(remote:"192.0.2.20");forwarded.Request.Headers["X-Forwarded-For"]="127.0.0.1";forwarded.Request.Headers["Forwarded"]="for=127.0.0.1;host=localhost:5188";
    Check("unit-forwarded-address-not-trusted",!LocalRequestBoundary.Admit(forwarded,"127.0.0.1:5188",false));
}
var data = Path.Combine(output, "runtime");
Directory.CreateDirectory(data);
var state = Path.Combine(data, "state");
new Workspace(state).Initialize();
var source = Path.Combine(data, "source"); Directory.CreateDirectory(source);
var policy = Path.Combine(data, "policy.json");
using var identity = WindowsIdentity.GetCurrent();
var sid = identity.User!.Value;
File.WriteAllText(policy, JsonSerializer.Serialize(new { version="access-policy/1", grants=new[]{new {principal=sid,role="administrator",space="*"}}}));
var policyHash = SHA256.HashData(File.ReadAllBytes(policy));
var provider=Path.Combine(data,"provider.json");
File.WriteAllText(provider,JsonSerializer.Serialize(new {provider="openai-compatible",endpoint="http://127.0.0.1:1",model="synthetic-sso",modelRevision="fixture-1",dimensions=2,verifyModel=false,remote=false}));
var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
var dll = Path.GetFullPath(args[1]);
var start = new ProcessStartInfo("dotnet") { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true, WorkingDirectory=Path.GetDirectoryName(dll)! };
start.ArgumentList.Add(dll);
foreach (var a in new[]{"--state",state,"--source",source,"--library","sso-fixture","--provider",provider,"--manage-library","true","--ui","product","--identity","windows","--access-policy",policy,"--port",port.ToString(System.Globalization.CultureInfo.InvariantCulture)}) start.ArgumentList.Add(a);
foreach(var key in start.Environment.Keys.Where(k=> k.StartsWith("RAG_",StringComparison.OrdinalIgnoreCase)||k.StartsWith("ASPNETCORE_",StringComparison.OrdinalIgnoreCase)||k.EndsWith("_PROXY",StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
start.Environment["DOTNET_gcServer"]="0";
using var process=Process.Start(start)!;
var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
using var anonymous = new HttpClient(new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(6)};
using var windows = new HttpClient(new HttpClientHandler {UseDefaultCredentials=true,UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(8)};
var ip=$"http://127.0.0.1:{port}"; var local=$"http://localhost:{port}";
try {
    HttpResponseMessage? ready=null;
    for(var i=0;i<100;i++) { if(process.HasExited)throw new Exception("Host stopped: "+await stderr);try{ready=await anonymous.GetAsync(ip+"/api/identity");break;}catch(HttpRequestException){await Task.Delay(100);} }
    Check("canonical-anonymous-401-Negotiate",ready?.StatusCode==HttpStatusCode.Unauthorized&&ready.Headers.WwwAuthenticate.Any(h=>h.Scheme=="Negotiate"));
    using var localAnon=await anonymous.GetAsync(local+"/api/identity");
    Check(baseline?"red-localhost-403-before-auth":"localhost-anonymous-401-Negotiate",baseline?localAnon.StatusCode==HttpStatusCode.Forbidden:localAnon.StatusCode==HttpStatusCode.Unauthorized&&localAnon.Headers.WwwAuthenticate.Any(h=>h.Scheme=="Negotiate"));
    async Task<bool> Sso(string origin) {
        using var r=await windows.GetAsync(origin+"/api/identity");
        if(r.StatusCode!=HttpStatusCode.OK)return false;
        using var doc=JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("sid").GetString()==sid&&doc.RootElement.GetProperty("enabled").GetBoolean();
    }
    Check("real-SSPI-current-SID-canonical",await Sso(ip));
    if(!baseline){
        using(var health=LocalHealthClient.Create(port)){
            for(var probe=0;probe<3;probe++){
                var elapsed=Stopwatch.StartNew();using var healthIdentity=await health.GetAsync(local+"/api/identity");
                using var body=JsonDocument.Parse(await healthIdentity.Content.ReadAsStringAsync());
                Check("launcher-IPv4-localhost-SSPI-"+probe,healthIdentity.IsSuccessStatusCode&&body.RootElement.GetProperty("sid").GetString()==sid);
                Console.WriteLine("METRIC health-localhost-ms "+elapsed.ElapsedMilliseconds);
            }
        }
        foreach(var destination in new[]{"http://127.0.0.1:"+port,"http://localhost:"+(port+1),"http://other.example:"+port,"https://localhost:"+port}){
            using var health=LocalHealthClient.Create(port);var denied=false;try{await health.GetAsync(destination+"/api/identity");}catch(HttpRequestException){denied=true;}
            Check("launcher-client-rejects-other-destination-"+checks.Count,denied);
        }
        Check("real-SSPI-current-SID-localhost",await Sso(local));
        using var page=await windows.GetAsync(local+"/ask.html");Check("real-authenticated-Preguntar-page",page.StatusCode==HttpStatusCode.OK&&(await page.Content.ReadAsStringAsync()).Contains("ask-root",StringComparison.Ordinal));
        using var request=new HttpRequestMessage(HttpMethod.Post,local+"/api/sessions"){Content=JsonContent.Create(new {title="SSO synthetic"})};request.Headers.Add("Origin",local);request.Headers.Add("Sec-Fetch-Site","same-origin");
        using var posted=await windows.SendAsync(request);Check("same-origin-POST-reaches-session-endpoint",posted.IsSuccessStatusCode);
        foreach(var host in new[]{"localhost.evil:"+port,"localhost.:"+port,"127.0.0.2:"+port,"localhost:"+(port+1),"untrusted.example:"+port}){
            using var r=new HttpRequestMessage(HttpMethod.Get,ip+"/api/identity");r.Headers.Host=host;
            using var response=await anonymous.SendAsync(r);Check("reject-host-"+host.Split(':')[0],response.StatusCode==HttpStatusCode.Forbidden&&!response.Headers.WwwAuthenticate.Any());
        }
        foreach(var pair in new[]{(local,ip),(ip,local),(local,"null"),(local,"https://localhost:"+port)}){
            using var r=new HttpRequestMessage(HttpMethod.Get,pair.Item1+"/api/identity");r.Headers.Add("Origin",pair.Item2);
            using var response=await anonymous.SendAsync(r);Check("cross-origin-denied-"+checks.Count,response.StatusCode==HttpStatusCode.Forbidden);
        }
        using(var r=new HttpRequestMessage(HttpMethod.Get,local+"/api/identity")){r.Headers.Add("Sec-Fetch-Site","same-site");using var response=await anonymous.SendAsync(r);Check("same-site-denied",response.StatusCode==HttpStatusCode.Forbidden);}
        using(var r=new HttpRequestMessage(HttpMethod.Get,local+"/api/identity")){r.Headers.Authorization=new("Bearer","not-a-service-credential");using var response=await anonymous.SendAsync(r);Check("invalid-bearer-does-not-fall-back-to-Windows",response.StatusCode==HttpStatusCode.Unauthorized);}
    }
    Check("SID-policy-bytes-preserved",policyHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(policy))));
    if(!baseline)await NetworkSynthetic.Run(policy,sid,Check);
    File.WriteAllText(Path.Combine(output,"endpoint.json"),JsonSerializer.Serialize(new {origin=local,processId=process.Id,baseline}));
    if(args.Contains("edge")){
        var edge=new ProcessStartInfo("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        edge.ArgumentList.Add(Path.GetFullPath(args[2]));edge.ArgumentList.Add(local);edge.ArgumentList.Add(Path.Combine(output,"edge"));
        using var browser=Process.Start(edge)!;await browser.StandardInput.WriteAsync(sid);browser.StandardInput.Close();var read=browser.StandardOutput.ReadToEndAsync();var errors=browser.StandardError.ReadToEndAsync();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(65));try{await browser.WaitForExitAsync(deadline.Token);}catch{if(!browser.HasExited)browser.Kill(true);throw;}
        File.WriteAllText(Path.Combine(output,"edge.log"),(await read)+(await errors));Check("normal-Edge-SSO-without-policy-or-auth-allowlist",browser.ExitCode==0);
    }
    File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new {passed=checks.Count,baseline,realWindowsSspi=true,identityOutput="SID equality only; no names or authentication blobs",port,productionTouched=false}));
} finally {
    if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();
    // Logs contain no request auth headers. Only preserve them on host failure, not the SID-bearing policy.
    if(process.ExitCode is not (0 or -1))File.WriteAllText(Path.Combine(output,"host.log"),(await stdout)+(await stderr));
    File.WriteAllText(Path.Combine(output,"closed.json"),JsonSerializer.Serialize(new {closed=process.HasExited}));
}
