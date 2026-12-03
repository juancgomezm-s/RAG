using Rag.Core;
using System.Text.Json;
using System.Security.Cryptography;

var output = Path.GetFullPath(args[0]);
if (Directory.Exists(output)) throw new Exception("Use a fresh synthetic test directory");
Directory.CreateDirectory(output);
var state = Path.Combine(output, "state"); var input = Path.Combine(output, "input"); var legacyInput = Path.Combine(output, "legacy-input");
Directory.CreateDirectory(input); Directory.CreateDirectory(legacyInput);
var checks = new List<object>();
void Check(string name, bool pass) { checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(output,"checks.json"),Wire.Encode(checks)); if (!pass) throw new Exception(name); Console.WriteLine("PASS "+name); }
var workspace = new Workspace(state); workspace.Initialize(); using var provider = new SyntheticEmbeddings();
workspace.CreateExternalIndexDocumentLibrary("catalog",input);
var pristineConfigured=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
workspace.CreateExternalIndexDocumentLibrary("catalog",input);
Check("storage-mode-replay-does-not-rewrite-state",File.ReadAllBytes(Path.Combine(state,"workspace.json")).SequenceEqual(pristineConfigured));
File.WriteAllText(Path.Combine(legacyInput,"legacy.txt"),"FICTICIO LEGADO fuente independiente.");
await workspace.SyncDocumentLibraryAsync("legacy",legacyInput,provider);
var originalLegacy = Wire.Encode(new WorkspaceStore(state).Read(s=>s.DocumentLibraries!["legacy"]));
workspace.CreateExternalIndexDocumentLibrary("catalog",input);
for (var n=1;n<=32;n++) File.WriteAllText(Path.Combine(input,$"ficha{n:00}.txt"),$"FICTICIO FICHAX{n:00} dato documentado {n}.");
DocumentLibrarySyncReport? report=null;
for (var round=0;round<4;round++) {
 report=await workspace.SyncDocumentLibraryAsync("catalog",input,provider,maxDocuments:8);
 Check("bounded-ingestion-batch-"+round,report.Library.Completed<=8*(round+1)&&report.Library.Remaining==Math.Max(0,32-8*(round+1)));
}
Check("32-documents-sealed",report!.Outcome==LibrarySyncOutcome.Published&&report.Library.PublishedDocuments==32);
var library=new WorkspaceStore(state).Read(s=>s.DocumentLibraries!["catalog"]);
Check("vectors-outside-primary-state",library.Published!.Index is null&&library.Published.IndexFile is not null);
var indexPath=Path.Combine(state,"document-library/indexes/catalog",library.Published.IndexFile!.Sha256+".json");
var indexBytes=File.ReadAllBytes(indexPath);
Check("index-file-content-hash",Convert.ToHexStringLower(SHA256.HashData(indexBytes))==library.Published.IndexFile.Sha256);
var search=workspace.SearchDocumentLibraryLexical("catalog",new("FICHAX32",DocumentHybridMode.Lexical));
Check("last-document-is-searchable",search.Search!.Hits.Any(h=>h.UnitPath=="ficha32.txt"));
var evidence=search.Search.Hits.Single().Citation.Id;
Check("last-document-citation-exact",workspace.ResolveDocumentLibraryCitation("catalog",evidence).Segment.Text.Contains("dato documentado 32"));
var hybrid=await workspace.SearchDocumentLibraryAsync("catalog",new(new("FICHAX32",DocumentHybridMode.Hybrid)),provider);
Check("hybrid-and-context-beyond-eight",hybrid.Context!.Citations.Any(c=>c.Fragment.Segment.Text.Contains("FICHAX32")));
workspace=new Workspace(state);
Check("restart-keeps-publication-and-capacity",workspace.DocumentLibraryDocumentLimit("catalog")==32&&workspace.GetDocumentLibraryStatus("catalog").PublishedId==report.Library.PublishedId);
Check("restart-opens-same-citation",workspace.ResolveDocumentLibraryCitation("catalog",evidence).Document.Sha256==library.Published.Manifest.Documents.Single(d=>d.Path=="ficha32.txt").Sha256);
provider.DocumentCount=0;
var unchanged=await workspace.SyncDocumentLibraryAsync("catalog",input,provider);
Check("idempotent-no-embedding-or-rewrite",unchanged.Outcome==LibrarySyncOutcome.Unchanged&&provider.DocumentCount==0&&File.ReadAllBytes(indexPath).SequenceEqual(indexBytes));
var last=library.Published.Manifest.Documents.Single(d=>d.Path=="ficha32.txt");
workspace.SetPublishedDocumentLibraryAccess("catalog",report.Library.PublishedId!,last.ResourceId,true,false);
Check("revoked-resource-not-ranked",workspace.SearchDocumentLibraryLexical("catalog",new("FICHAX32",DocumentHybridMode.Lexical)).Search!.Hits.Count==0);
bool denied=false;try{workspace.ResolveDocumentLibraryCitation("catalog",evidence);}catch(InvalidOperationException){denied=true;}
Check("direct-citation-revocation",denied);
workspace.SetPublishedDocumentLibraryAccess("catalog",report.Library.PublishedId!,last.ResourceId,false,true);
workspace.SetPublishedDocumentReadAudiences("catalog",report.Library.PublishedId!,last.ResourceId,[],["authorized"]);
using(DocumentReaderScope.Enter(new(new HashSet<string>{"other"}))) Check("audience-filter-before-ranking",workspace.SearchDocumentLibraryLexical("catalog",new("FICHAX32",DocumentHybridMode.Lexical)).Search!.Hits.Count==0);
workspace.SetPublishedDocumentReadAudiences("catalog",report.Library.PublishedId!,last.ResourceId,["authorized"],[]);
File.WriteAllText(Path.Combine(input,"ficha33.txt"),"FICTICIO fuera de presupuesto.");
var blocked=await workspace.SyncDocumentLibraryAsync("catalog",input,provider);
Check("33rd-document-clearly-blocked",blocked.Outcome==LibrarySyncOutcome.Blocked&&blocked.Library.Blocked!.Contains("32 documentos"));
Check("over-limit-preserves-complete-publication",blocked.Library.PublishedId==report.Library.PublishedId&&blocked.Library.PublishedDocuments==32);
File.Delete(Path.Combine(input,"ficha33.txt"));
await workspace.SyncDocumentLibraryAsync("catalog",input,provider);
var badBytes=indexBytes.ToArray();badBytes[0]=(byte)'!';File.WriteAllBytes(indexPath,badBytes);
bool corrupt=false;try{workspace.SearchDocumentLibraryLexical("catalog",new("FICHAX32",DocumentHybridMode.Lexical));}catch(InvalidOperationException ex){corrupt=ex.Message.Contains("Huella");}
Check("corrupt-index-never-reported-as-empty-or-success",corrupt);
bool corruptReplay=false;try{await workspace.SyncDocumentLibraryAsync("catalog",input,provider);}catch(InvalidOperationException ex){corruptReplay=ex.Message.Contains("Huella");}
File.WriteAllBytes(indexPath,indexBytes);
Check("corrupt-index-not-an-unchanged-success",corruptReplay);
Check("valid-index-restores-read",workspace.SearchDocumentLibraryLexical("catalog",new("FICHAX32",DocumentHybridMode.Lexical)).Search!.Hits.Count==1);
Check("other-library-identical",Wire.Encode(new WorkspaceStore(state).Read(s=>s.DocumentLibraries!["legacy"]))==originalLegacy);
Check("legacy-capacity-unchanged",workspace.DocumentLibraryDocumentLimit("legacy")==8);
bool migration=false;try{workspace.CreateExternalIndexDocumentLibrary("legacy",legacyInput);}catch(InvalidOperationException ex){migration=ex.Message.Contains("no migra");}
Check("existing-library-not-migrated",migration);
var stateBeforeRejected=File.ReadAllBytes(Path.Combine(state,"workspace.json"));
bool usedState=false;try{workspace.CreateExternalIndexDocumentLibrary("second-new-id",input);}catch(InvalidOperationException ex){usedState=ex.Message.Contains("estado nuevo");}
Check("used-workspace-not-converted-under-another-id",usedState&&File.ReadAllBytes(Path.Combine(state,"workspace.json")).SequenceEqual(stateBeforeRejected));
var quotaFiles=Enumerable.Range(1,127).Select(n=>Path.Combine(Path.GetDirectoryName(indexPath)!,"qa-quota-"+n+".tmp")).ToList();
foreach(var file in quotaFiles)File.WriteAllText(file,"FICTICIO");
var firstPath=Path.Combine(input,"ficha01.txt");var firstBytes=File.ReadAllBytes(firstPath);File.WriteAllText(firstPath,"FICTICIO FICHAX01 nuevo contenido.");
bool quota=false;try{await workspace.SyncDocumentLibraryAsync("catalog",input,provider);}catch(InvalidOperationException ex){quota=ex.Message.Contains("cuota");}
Check("stored-index-quota-does-not-publish-partial",quota&&workspace.GetDocumentLibraryStatus("catalog").PublishedId==report.Library.PublishedId);
foreach(var file in quotaFiles)File.Delete(file);File.WriteAllBytes(firstPath,firstBytes);
await workspace.SyncDocumentLibraryAsync("catalog",input,provider);
for(var n=2;n<=9;n++)File.WriteAllText(Path.Combine(legacyInput,$"old{n}.txt"),"FICTICIO antiguo.");
var legacyBlocked=await workspace.SyncDocumentLibraryAsync("legacy",legacyInput,provider);
Check("legacy-nine-remains-blocked",legacyBlocked.Outcome==LibrarySyncOutcome.Blocked&&legacyBlocked.Library.PublishedDocuments==1);
Check("backup-includes-external-index",LocalWorkspaceBackup.Inspect(state).Files.Any(f=>f.RelativePath.Contains("document-library/indexes/")));
File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=checks.Count,state,synthetic=true,capacity=32,legacyCapacity=8}));
Console.WriteLine(Wire.Encode(new{passed=checks.Count}));

sealed class SyntheticEmbeddings:IDocumentEmbeddings {
 public DocumentVectorSpace Space=>new("capacity-synthetic","v1",2);public int DocumentCount;
 public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken ct){DocumentCount+=texts.Count;return Task.FromResult(texts.Select(_=>new double[]{1,0}).ToList());}
 public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts,CancellationToken ct)=>Task.FromResult(texts.Select(_=>new double[]{1,0}).ToList());
 public void Dispose(){}
}
