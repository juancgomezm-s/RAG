using System.Text.Json;
using Rag.Core;
using Rag.Web;
var mode=args[0];var fixture=Path.GetFullPath(args[1]);
if(mode is "prepare" or "prepare-alias" or "prepare-temp-alias" or "prepare-like" or "prepare-field-like" or "prepare-like-fields" or "prepare-copy-assign" or "prepare-table-bridge" or "prepare-table-bridge-pending" or "prepare-table-identity" or "prepare-table-identity-copy"){
 var output=fixture+"-browser";
 if(!Directory.Exists(fixture)||Directory.Exists(output))throw new Exception("Existing own Core fixture and fresh sibling browser directory required");
 Directory.CreateDirectory(output);var analysis=Path.Combine(fixture,"state");var w=new Workspace(analysis);var identityCase=mode is "prepare-table-identity" or "prepare-table-identity-copy";var identityCopy=mode=="prepare-table-identity-copy";var tableBridgeCase=identityCase||mode is "prepare-table-bridge" or "prepare-table-bridge-pending";var tableBridgePending=mode=="prepare-table-bridge-pending";var tableReturnCase=mode=="prepare-copy-assign";var unit=(tableReturnCase||tableBridgeCase?w.DataUnits().Single(u=>u.Result.UnitPath==(identityCase?"callee.p":"fetch-lines.p")):w.DataUnits().Single()).Result;var snapshot=w.GetSnapshot(unit.SnapshotId);var source=Path.Combine(fixture,"source");
 var catalog=Path.Combine(output,"catalog");new ManagedCodeSources(catalog,fixture,null,null,"probe",analysis).Change(new("probe","source","Own field-copy fixture; native reference separate",true,snapshot.Profile,0,Guid.NewGuid()),default);
 var lineage=w.DataLineageResults().Single().Result;var aliasCase=mode is "prepare-alias" or "prepare-temp-alias";var explicitTempAlias=mode=="prepare-temp-alias";var likeCase=mode is "prepare-like" or "prepare-field-like" or "prepare-like-fields";var fieldLikeCase=mode=="prepare-field-like";var inheritedCase=mode=="prepare-like-fields";
 var fields=lineage.Report.Nodes.Where(n=>tableBridgeCase?n.Kind==(identityCase?"TableInstanceActual":tableBridgePending?"TableReturnCheck":"TableOutputActual"):tableReturnCase?n.Label.StartsWith("ttLines.ShippingWeight",StringComparison.Ordinal)&&n.Origin=="DataAccess":likeCase?n.Kind==(inheritedCase?"InheritedTemporarySchemaField":fieldLikeCase?"TemporaryFieldSchemaDeclaration":"TemporarySchemaDeclaration"):aliasCase?n.Kind=="DataAccess"&&n.Label.StartsWith("physical",StringComparison.Ordinal):n.Kind=="TemporaryFieldCandidate").OrderBy(n=>n.Label=="physical"?0:1).ToList();
 File.WriteAllText(Path.Combine(output,"launch.json"),Wire.Encode(new{state=catalog,scope=fixture,analysis,profile=snapshot.Profile,identityCase,identityCopy,tableReturnCase,tableBridgeCase,tableBridgePending,snapshotId=snapshot.Id,generation=w.InspectAblSnapshot("probe",source,snapshot.Id).Generation,aliasCase,explicitTempAlias,likeCase,fieldLikeCase,inheritedCase,expectMissing=lineage.Report.Nodes.Any(n=>n.Label.StartsWith("ttMissing",StringComparison.Ordinal)),expectedFields=fields.Select(f=>new{id=f.Id,label=f.Label,kind=f.Kind,type=f.TypeName,evidence=f.EvidenceIds}),lineageId=lineage.Id}));Console.WriteLine(output);return;
}
using var document=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture,"launch.json")));var x=document.RootElement;string P(string name)=>x.GetProperty(name).GetString()!;
if(mode=="revoke"){
 new ManagedCodeSources(P("state"),P("scope"),null,null,"probe",P("analysis")).Change(new("probe","source","Own field-copy fixture",false,Wire.Decode<AnalysisProfile>(x.GetProperty("profile").GetRawText()),1,Guid.NewGuid()),default);return;
}
if(mode!="edge")throw new Exception("prepare, edge or revoke");
if(!OperatingSystem.IsWindows())throw new Exception("Windows-only identity and browser QA");
var credentials=new ServiceCredentialStore(P("state"));var (a,allowed)=credentials.Issue(new("field-copy-reader",[new("code:probe","reader"),new("library:qa","reader")],1),"synthetic-test",DateTimeOffset.UtcNow);var(d,denied)=credentials.Issue(new("other-source-reader",[new("code:other","reader"),new("library:qa","reader")],1),"synthetic-test",DateTimeOffset.UtcNow);
var policy=Path.Combine(fixture,"policy.json");File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
// Resolve from the caller's canonical repository; never search unrelated folders.
var repo=Directory.GetCurrentDirectory();if(!File.Exists(Path.Combine(repo,"tests/Rag.Abl.BufferCopy.Fields.WebTests/edge.cjs")))throw new Exception("Run from repository root");
using var child=new System.Diagnostics.Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};child.StartInfo.ArgumentList.Add(Path.Combine(repo,"tests/Rag.Abl.BufferCopy.Fields.WebTests/edge.cjs"));child.StartInfo.ArgumentList.Add(fixture);
if(args.Length>2)child.StartInfo.ArgumentList.Add(args[2]);
try{child.Start();await child.StandardInput.WriteAsync(Wire.Encode(new{allowed,denied,policy}));child.StandardInput.Close();await child.WaitForExitAsync();Environment.ExitCode=child.ExitCode;}finally{credentials.Revoke(a.Id,DateTimeOffset.UtcNow);credentials.Revoke(d.Id,DateTimeOffset.UtcNow);}
