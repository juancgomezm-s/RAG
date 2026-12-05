using System.Net;
using System.Net.Http.Json;
using System.Security.Principal;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;
static partial class MigrationSuite
{
 [SupportedOSPlatform("windows")]
 static async Task Auth(string output){
  var root=Path.Combine(output,"permissions");await MigrationFixture.Seed(root);var work=MigrationFixture.Work(root,"one");
  var file=Path.Combine(root,"policy.json");File.WriteAllText(file,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));var policy=AccessPolicy.Load(file);
  var credentials=new ServiceCredentialStore(Path.Combine(root,"state"));var(_,readerToken)=credentials.Issue(new("test-reader",[new("library:one","reader")],1),"test-owner",DateTimeOffset.UtcNow);var(_,contributorToken)=credentials.Issue(new("test-contributor",[new("library:one","contributor")],1),"test-owner",DateTimeOffset.UtcNow);
  var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();var origin="http://127.0.0.1:"+port;
  var builder=WebApplication.CreateSlimBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));await using var app=builder.Build();WindowsIdentityAccess.UseWindowsIdentity(app,policy,"library:one");WindowsIdentityAccess.MapServiceCredentials(app,credentials);
  ProductEndpoints.Map(app,MigrationHost.Context(work,root,port,h=>WindowsIdentityAccess.IsAdministrator(h,policy,"library:one"),h=>RequestIdentity.Principal(h)is{} p&&policy.RoleFor(p,"library:one")>=AccessRole.Contributor,true));
  await app.StartAsync();try{
   using var admin=new HttpClient(new HttpClientHandler{UseDefaultCredentials=true}){BaseAddress=new(origin)};admin.DefaultRequestHeaders.Add("Origin",origin);
   using var reader=new HttpClient{BaseAddress=new(origin)};reader.DefaultRequestHeaders.Authorization=new("Bearer",readerToken);reader.DefaultRequestHeaders.Add("Origin",origin);
   using var contributor=new HttpClient{BaseAddress=new(origin)};contributor.DefaultRequestHeaders.Authorization=new("Bearer",contributorToken);contributor.DefaultRequestHeaders.Add("Origin",origin);
   using var anonymous=new HttpClient{BaseAddress=new(origin)};
   Check("anonymous-cannot-read-migration",(await anonymous.GetAsync("/api/library-migration")).StatusCode==HttpStatusCode.Unauthorized);
   Check("anonymous-cannot-preview-compaction",(await anonymous.PostAsJsonAsync("/api/library-compaction/preview",new{library="one"})).StatusCode==HttpStatusCode.Unauthorized);
   Check("anonymous-cannot-plan-generation",(await anonymous.PostAsJsonAsync("/api/library-compaction/generation/plan",new{library="one"})).StatusCode==HttpStatusCode.Unauthorized);
   Check("anonymous-cannot-review-generations",(await anonymous.PostAsJsonAsync("/api/library-compaction/generation/review",new{library="one"})).StatusCode==HttpStatusCode.Unauthorized);
   foreach(var entry in new[]{("reader",reader),("contributor",contributor)}){
    foreach(var action in new[]{"plan","apply","rollback","review","references","batch-plan"})Check(entry.Item1+"-cannot-operate-generation-"+action,(await entry.Item2.PostAsJsonAsync("/api/library-compaction/generation/"+action,new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
    Check(entry.Item1+"-cannot-preview-compaction",(await entry.Item2.PostAsJsonAsync("/api/library-compaction/preview",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
    Check(entry.Item1+"-cannot-preview-retention",(await entry.Item2.PostAsJsonAsync("/api/library-retention/preview",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
    foreach(var action in new[]{"plan","apply","rollback"})Check(entry.Item1+"-cannot-operate-retention-"+action,(await entry.Item2.PostAsJsonAsync("/api/library-retention/"+action,new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
    Check(entry.Item1+"-cannot-read-migration",(await entry.Item2.GetAsync("/api/library-migration")).StatusCode==HttpStatusCode.Forbidden);
    foreach(var suffix in new[]{"/preview","/apply","/rollback/preview","/rollback/apply"})Check(entry.Item1+"-denied-"+suffix,(await entry.Item2.PostAsJsonAsync("/api/library-migration"+suffix,new{library="one",confirm=true})).StatusCode==HttpStatusCode.Forbidden);
   }
   var view=await admin.PostAsJsonAsync("/api/library-migration/preview",new{library="one"});Check("Windows-admin-can-review",view.IsSuccessStatusCode);var preview=await view.Content.ReadFromJsonAsync<LibraryIndexMigrationPreview>(Wire.Json);
   Check("API-preview-no-secret-paths",!(await view.Content.ReadAsStringAsync()).Contains(root));
   Check("unknown-client-state-rejected",(await admin.PostAsJsonAsync("/api/library-migration/apply",new{library="one",previewId=preview!.PreviewId,confirm=true,destination="client-controlled"})).StatusCode==HttpStatusCode.BadRequest);
   Check("explicit-confirmation-required-in-API",(await admin.PostAsJsonAsync("/api/library-migration/apply",new{library="one",previewId=preview!.PreviewId})).StatusCode==HttpStatusCode.BadRequest);
   Check("Windows-admin-can-preview-retention",(await admin.PostAsJsonAsync("/api/library-retention/preview",new{library="one",keepHistoricalVersions=1})).IsSuccessStatusCode);
   Check("Windows-admin-can-measure-compaction",(await admin.PostAsJsonAsync("/api/library-compaction/preview",new{library="one"})).IsSuccessStatusCode);
   Check("Windows-admin-can-review-generation-blockers",(await admin.PostAsJsonAsync("/api/library-compaction/generation/plan",new{library="one"})).IsSuccessStatusCode);
   Check("Windows-admin-can-review-generation-inventory",(await admin.PostAsJsonAsync("/api/library-compaction/generation/review",new{library="one"})).IsSuccessStatusCode);
   Check("anonymous-cannot-review-managed-references",(await anonymous.PostAsJsonAsync("/api/library-compaction/generation/references",new{library="one"})).StatusCode==HttpStatusCode.Unauthorized);
   Check("Windows-admin-can-review-managed-references",(await admin.PostAsJsonAsync("/api/library-compaction/generation/references",new{library="one"})).IsSuccessStatusCode);
   Check("anonymous-cannot-review-batch",(await anonymous.PostAsJsonAsync("/api/library-compaction/generation/batch-plan",new{library="one"})).StatusCode==HttpStatusCode.Unauthorized);
   Check("Windows-admin-can-review-blocked-batch",(await admin.PostAsJsonAsync("/api/library-compaction/generation/batch-plan",new{library="one"})).IsSuccessStatusCode);
   Check("batch-rejects-client-path-or-participants",(await admin.PostAsJsonAsync("/api/library-compaction/generation/batch-plan",new{library="one",participants=new[]{"declared-safe"}})).StatusCode==HttpStatusCode.BadRequest);
   Check("references-reject-client-path",(await admin.PostAsJsonAsync("/api/library-compaction/generation/references",new{library="one",path="client-controlled"})).StatusCode==HttpStatusCode.BadRequest);
   Check("references-reject-other-library",(await admin.PostAsJsonAsync("/api/library-compaction/generation/references",new{library="two"})).StatusCode==HttpStatusCode.Conflict);
   Check("generation-review-rejects-client-path",(await admin.PostAsJsonAsync("/api/library-compaction/generation/review",new{library="one",path="client-controlled"})).StatusCode==HttpStatusCode.BadRequest);
   Check("generation-has-no-retirement-route",(await admin.PostAsJsonAsync("/api/library-compaction/generation/retire",new{library="one",confirm=true})).StatusCode==HttpStatusCode.NotFound);
   Check("generation-rejects-client-file",(await admin.PostAsJsonAsync("/api/library-compaction/generation/plan",new{library="one",file="client-controlled"})).StatusCode==HttpStatusCode.BadRequest);
   Check("generation-apply-needs-confirmation",(await admin.PostAsJsonAsync("/api/library-compaction/generation/apply",new{library="one"})).StatusCode==HttpStatusCode.BadRequest);
   Check("generation-rollback-needs-confirmation",(await admin.PostAsJsonAsync("/api/library-compaction/generation/rollback",new{library="one"})).StatusCode==HttpStatusCode.BadRequest);
   Check("compaction-rejects-client-path",(await admin.PostAsJsonAsync("/api/library-compaction/preview",new{library="one",path="client-controlled"})).StatusCode==HttpStatusCode.BadRequest);
   Check("compaction-rejects-other-library",(await admin.PostAsJsonAsync("/api/library-compaction/preview",new{library="two"})).StatusCode==HttpStatusCode.Conflict);
   Check("compaction-has-no-apply-route",(await admin.PostAsJsonAsync("/api/library-compaction/apply",new{library="one",confirm=true})).StatusCode==HttpStatusCode.NotFound);
   Check("retention-input-rejects-unrecognized-action",(await admin.PostAsJsonAsync("/api/library-retention/preview",new{library="one",delete=true})).StatusCode==HttpStatusCode.BadRequest);
   Check("retention-rejects-other-library",(await admin.PostAsJsonAsync("/api/library-retention/preview",new{library="two"})).StatusCode==HttpStatusCode.Conflict);
   Check("retention-apply-requires-separate-confirmation",(await admin.PostAsJsonAsync("/api/library-retention/apply",new{library="one"})).StatusCode==HttpStatusCode.BadRequest);
   Check("retention-rollback-requires-separate-confirmation",(await admin.PostAsJsonAsync("/api/library-retention/rollback",new{library="one"})).StatusCode==HttpStatusCode.BadRequest);
   admin.DefaultRequestHeaders.Remove("Origin");admin.DefaultRequestHeaders.Add("Origin","http://invalid.test");
   Check("retention-cross-origin-denied",(await admin.PostAsJsonAsync("/api/library-retention/preview",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
   Check("compaction-cross-origin-denied",(await admin.PostAsJsonAsync("/api/library-compaction/preview",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
   Check("generation-cross-origin-denied",(await admin.PostAsJsonAsync("/api/library-compaction/generation/plan",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
   Check("generation-review-cross-origin-denied",(await admin.PostAsJsonAsync("/api/library-compaction/generation/review",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
   Check("references-cross-origin-denied",(await admin.PostAsJsonAsync("/api/library-compaction/generation/references",new{library="one"})).StatusCode==HttpStatusCode.Forbidden);
   admin.DefaultRequestHeaders.Remove("Origin");admin.DefaultRequestHeaders.Add("Origin",origin);
   admin.DefaultRequestHeaders.Remove("Origin");admin.DefaultRequestHeaders.Add("Origin","http://invalid.test");Check("cross-origin-migration-denied",(await admin.PostAsJsonAsync("/api/library-migration/apply",new{library="one",previewId=preview!.PreviewId,confirm=true})).StatusCode==HttpStatusCode.Forbidden);admin.DefaultRequestHeaders.Remove("Origin");admin.DefaultRequestHeaders.Add("Origin",origin);
   Check("cannot-migrate-other-library-by-client-ID",(await admin.PostAsJsonAsync("/api/library-migration/apply",new{library="two",previewId=preview!.PreviewId,confirm=true})).StatusCode==HttpStatusCode.Conflict);
   Check("Windows-admin-apply",(await admin.PostAsJsonAsync("/api/library-migration/apply",new{library="one",previewId=preview!.PreviewId,confirm=true})).IsSuccessStatusCode);
  }finally{await app.StopAsync();WindowsIdentityAccess.ServiceCredentials=null;}
 }
}
