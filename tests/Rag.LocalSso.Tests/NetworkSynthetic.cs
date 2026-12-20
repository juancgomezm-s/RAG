using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rag.Web;

internal static class NetworkSynthetic
{
    // Uses an ephemeral loopback TLS listener, never a LAN interface or installed trust root.
    [SupportedOSPlatform("windows")]
    public static async Task Run(string policyFile, string sid, Action<string,bool> check)
    {
        using var rootKey=RSA.Create(2048);
        var rootRequest=new CertificateRequest("CN=RAG synthetic test CA",rootKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        using var root=rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(20));
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddDnsName("localhost");request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid("1.3.6.1.5.5.7.3.1")},true));
        using var signed=request.Create(root,DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(15),RandomNumberGenerator.GetBytes(16));
        using var keyed=signed.CopyWithPrivateKey(key);
        // Schannel requires a temporary user key container; no PersistKeySet or trust installation.
        using var certificate=X509CertificateLoader.LoadPkcs12(keyed.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.UserKeySet);
        var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0,l=>l.UseHttps(certificate)));
        await using var app=builder.Build();NetworkExposure? exposure=null;
        const string canonical="127.0.0.1:5188";
        app.Use(async (context,next)=>{
            if(exposure is null||!exposure.IsNetworkRequest(context)||exposure.Admit(context,canonical)is not null||!LocalRequestBoundary.Admit(context,canonical,true)){context.Response.StatusCode=403;return;}
            await next();
        });
        var policy=AccessPolicy.Load(policyFile);WindowsIdentityAccess.UseWindowsIdentity(app,policy,"library:sso-fixture");WindowsIdentityAccess.MapIdentity(app,policy,"library:sso-fixture");
        app.MapGet("/api/synthetic",()=>Results.Ok(new{source="synthetic",amount=0,currency="MXN"}));
        await app.StartAsync();
        var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var port=new Uri(address).Port;
        exposure=new NetworkExposure{Address=IPAddress.Loopback,Port=port,PublicAuthority="localhost:"+port,AllowedClients=[IpRange.Parse("127.0.0.1/32")],Certificate=certificate};
        HttpClient Client(bool identity, bool scopedTrust=true)=>new(new SocketsHttpHandler{
            UseProxy=false,AllowAutoRedirect=false,Credentials=identity?CredentialCache.DefaultNetworkCredentials:null,
            SslOptions=new SslClientAuthenticationOptions{CertificateChainPolicy=scopedTrust?new X509ChainPolicy{
                TrustMode=X509ChainTrustMode.CustomRootTrust,CustomTrustStore={root},RevocationMode=X509RevocationMode.NoCheck
            }:null}
        }){BaseAddress=new("https://localhost:"+port),Timeout=TimeSpan.FromSeconds(8)};
        try{
            using var anonymous=Client(false);using var windows=Client(true);
            using(var r=await anonymous.GetAsync("/api/synthetic"))check("TLS-anonymous-401",r.StatusCode==HttpStatusCode.Unauthorized);
            using(var r=await windows.GetAsync("/api/identity")){using var body=JsonDocument.Parse(await r.Content.ReadAsStringAsync());check("TLS-real-Windows-SSPI-same-SID",r.IsSuccessStatusCode&&body.RootElement.GetProperty("sid").GetString()==sid);}
            using(var r=await windows.GetAsync("/api/synthetic"))check("TLS-authorized-synthetic-read",r.IsSuccessStatusCode&&(await r.Content.ReadAsStringAsync()).Contains("synthetic",StringComparison.Ordinal));
            // HttpClient derives SNI from an overridden Host and rejects earlier for name mismatch.
            // Keep validated SNI localhost and send the negative HTTP Host over that TLS connection.
            using(var socket=new TcpClient()){
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await socket.ConnectAsync(IPAddress.Loopback,port,deadline.Token);
                using var stream=new SslStream(socket.GetStream());
                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="localhost",CertificateChainPolicy=new X509ChainPolicy{TrustMode=X509ChainTrustMode.CustomRootTrust,CustomTrustStore={root},RevocationMode=X509RevocationMode.NoCheck}},deadline.Token);
                var bytes=System.Text.Encoding.ASCII.GetBytes("GET /api/synthetic HTTP/1.1\r\nHost: other.example:"+port+"\r\nConnection: close\r\n\r\n");await stream.WriteAsync(bytes,deadline.Token);
                using var reader=new StreamReader(stream);check("TLS-other-Host-denied-before-auth",(await reader.ReadLineAsync(deadline.Token))?.StartsWith("HTTP/1.1 403 ",StringComparison.Ordinal)==true);
            }
            using(var r=new HttpRequestMessage(HttpMethod.Get,"/api/synthetic")){r.Headers.Add("Origin","http://localhost:"+port);using var response=await anonymous.SendAsync(r);check("TLS-http-Origin-denied",response.StatusCode==HttpStatusCode.Forbidden);}
            using(var r=new HttpRequestMessage(HttpMethod.Get,"/api/synthetic")){r.Headers.Add("X-Windows-Sid",sid);r.Headers.Add("X-Forwarded-User",sid);using var response=await anonymous.SendAsync(r);check("TLS-identity-headers-not-trusted",response.StatusCode==HttpStatusCode.Unauthorized);}
            using(var untrusted=Client(false,false)){var denied=false;try{await untrusted.GetAsync("/api/synthetic");}catch(HttpRequestException){denied=true;}check("TLS-untrusted-chain-denied",denied);}
            using(var valid=Client(false)){var denied=false;try{await valid.GetAsync("https://127.0.0.1:"+port+"/api/synthetic");}catch(HttpRequestException){denied=true;}check("TLS-wrong-certificate-name-denied",denied);}
            DefaultHttpContext Incoming(string remote,string scheme="https",string host="localhost"){
                var h=new DefaultHttpContext();h.Request.Scheme=scheme;h.Request.Host=new HostString(host,port);h.Connection.LocalIpAddress=IPAddress.Loopback;h.Connection.LocalPort=port;h.Connection.RemoteIpAddress=IPAddress.Parse(remote);return h;
            }
            check("network-other-client-denied",exposure.Admit(Incoming("192.0.2.20"),canonical)=="client");
            check("network-no-plain-HTTP",exposure.Admit(Incoming("127.0.0.1","http"),canonical)=="https");
            var good=Incoming("127.0.0.1");good.Request.Headers.Origin="https://localhost:"+port;check("network-matching-TLS-origin-preserves-downstream-guard",exposure.Admit(good,canonical)is null&&LocalRequestBoundary.Admit(good,canonical,true));
        }finally{await app.StopAsync();}
    }
}
