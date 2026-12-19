using System.Text.Json;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string n,bool pass){checks.Add(new{name=n,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(n);}
AnalysisProfile Profile(string? mode,params string[] paths){var p=new AnalysisProfile{Name="Own path policy fixture",LanguageVersion="11.7",EncodingName="utf-8",ProPath=paths.ToList(),Defines=new()};if(mode is not null)typeof(AnalysisProfile).GetProperty("IncludePathComparison")?.SetValue(p,mode);return p;}
InventoryEntry FileEntry(string p,EntryState state=EntryState.Incluida)=>new(p,false,1,new string('a',64),state,null,null);
(string? Target,AblBinding Binding) Bind(AnalysisProfile profile,string target,InventoryEntry[] entries,AblReferenceKind kind=AblReferenceKind.Include)=>Workspace.Bind(new Snapshot{Profile=profile,Entries=entries.ToList()},new(kind,target,new(0,10,null),false),entries.Where(e=>e.State==EntryState.Incluida).Select(e=>e.Path));
var windows=Profile("windows-ascii-ignore-case","a","b");var inventory=new[]{FileEntry("a/selection.i"),FileEntry("b/selection.i")};var unique=Bind(windows,"selection.I",inventory);
File.WriteAllText(Path.Combine(root,"baseline.json"),Wire.Encode(new{unique.Target,unique.Binding,policyAvailable=typeof(AnalysisProfile).GetProperty("IncludePathComparison") is not null}));
if(args.Length>1&&args[1]=="baseline"){Check("RED-declared-windows-include-policy-resolves-unique-case",unique.Target=="a/selection.i"&&unique.Binding==AblBinding.CandidateInInventory);return;}
Check("windows-policy-present-and-first-entry",unique.Target=="a/selection.i"&&unique.Binding==AblBinding.CandidateInInventory);
Check("reverse-order-selects-other-source",Bind(Profile("windows-ascii-ignore-case","b","a"),"selection.I",inventory).Target=="b/selection.i");
Check("prefix-case-resolves-to-original-path",Bind(Profile("windows-ascii-ignore-case","A","B"),"SELECTION.I",inventory).Target=="a/selection.i");
var ambiguous=new[]{FileEntry("a/Foo.i"),FileEntry("a/foo.i"),FileEntry("b/Foo.i")};var amb=Bind(windows,"Foo.i",ambiguous);Check("case-collision-not-even-exact-preferred",amb.Target is null&&amb.Binding.ToString()=="Ambiguous");
var blocked=new[]{FileEntry("a/selection.i",EntryState.Excluida),FileEntry("b/selection.i")};Check("excluded-first-entry-no-fall-through",Bind(windows,"SELECTION.I",blocked).Binding==AblBinding.Unsupported);
foreach(var state in new[]{EntryState.Inaccesible,EntryState.Inestable})Check(state+"-first-entry-no-fall-through",Bind(windows,"selection.I",[FileEntry("a/selection.i",state),FileEntry("b/selection.i")]).Binding==AblBinding.Unsupported);
Check("explicit-sensitive-profile-does-not-fold",Bind(Profile("ordinal","a","b"),"selection.I",inventory).Binding==AblBinding.Missing);
Check("legacy-unspecified-policy-stays-exact",Bind(Profile(null,"a","b"),"selection.I",inventory).Binding==AblBinding.Missing);
Check("sensitive-profile-can-distinguish-case",Bind(Profile("ordinal","a","b"),"Foo.i",ambiguous).Target=="a/Foo.i");
Check("run-resolution-not-expanded",Bind(windows,"selection.I",inventory,AblReferenceKind.RunExternal).Binding==AblBinding.Missing);
Check("escape-still-rejected",Bind(windows,"../selection.I",inventory).Binding==AblBinding.OutsideScope);
Check("non-ascii-outside-verified-windows-subset",Bind(windows,"caf\u00e9.i",[FileEntry("a/caf\u00e9.i")]).Binding==AblBinding.Unsupported);
Check("unknown-propath-still-unknown",Bind(windows with{ProPath=null},"selection.I",inventory).Binding==AblBinding.UnknownProPath);
var legacy=Profile(null,"a","b");var oldFingerprint=Wire.Hash(Wire.Encode(new{legacy.Name,legacy.LanguageVersion,legacy.EncodingName,legacy.SchemaVersion,legacy.ProPath,Defines=legacy.Defines?.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new[]{x.Key,x.Value}).ToArray()}));
Check("legacy-profile-fingerprint-unchanged",legacy.Fingerprint==oldFingerprint&&!Wire.Encode(legacy).Contains("includePathComparison",StringComparison.Ordinal));
Check("policy-pinned-in-profile-identity",windows.Fingerprint!=legacy.Fingerprint&&windows.Fingerprint!=Profile("ordinal","a","b").Fingerprint);
bool invalid=false;try{_=Profile("guess","a").Fingerprint;}catch(InvalidOperationException){invalid=true;}Check("unrecognized-policy-rejected",invalid);
if(args.Length>1){using var doc=JsonDocument.Parse(File.ReadAllBytes(args[1]));var payload=doc.RootElement.GetProperty("payload").GetString()!;Check("old-envelope-hash",Wire.Hash(payload)==doc.RootElement.GetProperty("sha256").GetString());var state=Wire.Decode<WorkspaceState>(payload);var before=Wire.Encode(state);WorkspaceStore.Validate(state);Check("old-state-not-reinterpreted",Wire.Encode(state)==before&&state.Snapshots.Values.All(s=>typeof(AnalysisProfile).GetProperty("IncludePathComparison")!.GetValue(s.Profile) is null));
 var source=state.Snapshots.Values.Single();var raw=System.IO.File.ReadAllBytes(Path.Combine(source.Root,"OrderEntity.p"));Check("original-reference-and-path-retained",System.Text.Encoding.Latin1.GetString(raw).Contains("{dsOrderTT.I}",StringComparison.Ordinal)&&source.Entries.Any(e=>e.Path=="dsOrderTT.i"));
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,native=false,scope="Explicit Windows ASCII include policy; not filesystem discovery or runtime execution",acceptsF2=false}));
