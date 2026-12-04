using System.Text;
using Rag.Core;
var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string n,bool pass){checks.Add(new{name=n,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+n);if(!pass)throw new Exception(n);}
const string head="CLASS ScopeProbe:\nDEFINE TEMP-TABLE ttDraft NO-UNDO FIELD Amount AS INTEGER.\nMETHOD PUBLIC VOID First():\nIF TRUE THEN DO:\nEND.\n";
const string tail="\nEND METHOD.\nMETHOD PUBLIC VOID Second():\nEND METHOD.\nEND CLASS.\n";
AblStructureDraft Analyze(string name,string text){var source=Path.Combine(root,name,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"ScopeProbe.cls"),text,new UTF8Encoding(false));var w=new Workspace(Path.Combine(root,name,"state"));var snap=w.Scan(source,"scope",new AnalysisProfile{Name="Synthetic scope",LanguageVersion="11.7",EncodingName="utf-8",ProPath=["."],Defines=new()},[".cls"]).Snapshot;var entry=snap.Entries.Single(e=>e.Path=="ScopeProbe.cls");var draft=new AblStructureAnalyzer().Analyze(snap,entry);File.WriteAllText(Path.Combine(root,name,"structure.json"),Wire.Encode(draft));return draft;}
foreach(var word in new[]{"EACH","FIRST","LAST"}){var a=Analyze(word.ToLowerInvariant(),head+"ELSE FOR "+word+" ttDraft:\nASSIGN ttDraft.Amount = 1.\nEND."+tail);Check("else-for-"+word+"-does-not-close-method",a.Complete&&a.Routines.Count==2&&a.Routines.All(r=>r.Closed)&&!a.Diagnostics.Any(d=>d.Code is "STRUCT_ROUTINE_END" or "STRUCT_END_MISMATCH"));}
var nested=Analyze("nested",head+"ELSE FOR EACH ttDraft:\nFOR EACH ttDraft:\nEND.\nEND."+tail);Check("nested-loops-preserve-following-method",nested.Complete&&nested.Routines.All(r=>r.Closed));
var mismatch=Analyze("mismatch",head+"ELSE FOR EACH ttDraft:\nEND METHOD.\nEND CLASS.");Check("mismatched-explicit-end-is-still-rejected",!mismatch.Complete);
var missing=Analyze("missing",head+"ELSE FOR EACH ttDraft:\nEND METHOD."+tail);Check("missing-loop-end-is-still-rejected",!missing.Complete);
var invalid=Analyze("invalid",head+"ELSE FOR ttDraft:\nEND."+tail);Check("unsupported-else-for-does-not-create-data-reference",!invalid.LocalBindingSafe&&invalid.DataReferences.Count==0);
var reference=Analyze("member",head+"ELSE report:Write()."+tail);Check("member-colon-not-treated-as-loop-header",reference.Complete&&reference.Routines.Count==2&&reference.Routines.All(r=>r.Closed));
var conditional=Analyze("else-if",head+"ELSE IF FALSE THEN DO:\nEND."+tail);Check("existing-else-if-do-block-preserved",conditional.Complete&&conditional.Routines.All(r=>r.Closed));
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,runtimeObserved=false}));
