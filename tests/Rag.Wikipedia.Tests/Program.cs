using Rag.Core;
using Rag.Web;

if (args[0] == "capture-suite") { await CaptureCases.Run(Path.GetFullPath(args[1])); return; }
if (args[0] == "host") { await TestHost.Run(Path.GetFullPath(args[1]), int.Parse(args[2]), args.Length > 3 ? Path.GetFullPath(args[3]) : null); return; }
if (args[0] == "figure-host") { await TestHost.Run(Path.GetFullPath(args[1]), int.Parse(args[2]), args.Length > 3 ? Path.GetFullPath(args[3]) : null, true); return; }
if (args[0] == "import-host") { await ImportHost.Run(Path.GetFullPath(args[1]), int.Parse(args[2]), args.ElementAtOrDefault(3)); return; }
if (args[0] == "import-suite") { await ImportCases.Run(Path.GetFullPath(args[1])); return; }
if (args[0] == "figures") { await FigureCases.Run(Path.GetFullPath(args[1])); return; }
if (args[0] == "real-figures") { await RealCapture.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), true); return; }
if (args[0] == "real") { await RealCapture.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2])); return; }
var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new Exception("New synthetic output required");
Directory.CreateDirectory(root);
var rows = new List<object>(); var failures = 0;
void Check(string name, bool pass) { rows.Add(new { name, pass }); if (!pass) failures++; Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}"); }
void Reject(string name, Action action) { try { action(); Check(name, false); } catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException or KeyNotFoundException) { Check(name, true); } }
var p = Fixture.Prepare(Path.Combine(root, "v1"));
var manifest = Path.Combine(root, "v1", "prepared", "wikipedia.json");
var source = Path.Combine(root, "input"); Directory.CreateDirectory(source);
foreach (var file in Directory.GetFiles(Path.Combine(root, "v1", "prepared", "documents"))) File.Copy(file, Path.Combine(source, Path.GetFileName(file)));
var core = new Workspace(Path.Combine(root, "state"));
await core.SyncDocumentLibraryAsync("water", source, new Fixture.Constant());
var work = Fixture.Work(root, "water");
var result = await work.ProductSearchAsync("evaporación", default);
var cite = result.Citations.First(c => c.Text.Contains("evaporación"));
Check("unsealed-document-has-no-native-origin", work.Evidence(cite.ResultId, cite.Id, default).View.Wikipedia is null);
var seal = core.SealWikipediaEvidence("water", manifest);
Check("seal-idempotent", seal == core.SealWikipediaEvidence("water", manifest));
var evidence = work.Evidence(cite.ResultId, cite.Id, default).View;
Check("native-origin-exact-publication-section-and-text", evidence.Wikipedia is { OldId: 101, Section: "Proceso_del_agua", Language: "es-ES" } && evidence.Wikipedia.TextSha256 == evidence.SourceSha256);
Check("local-link-preserved-no-fake-pdf-page", evidence.Link == cite.Link && evidence.Page is null && evidence.Wikipedia!.Url == "https://es.wikipedia.org/w/index.php?oldid=101#Proceso_del_agua");
Check("adjacent-section-not-in-passage", !evidence.Text.Contains("Sin imagen disponible"));
Check("origin-not-persisted-in-query-turn", !Wire.Encode(result.Citations).Contains("es.wikipedia.org"));
var noFigure = (await work.ProductSearchAsync("Sin imagen disponible", default)).Citations.First(c => c.Text.Contains("Sin imagen disponible"));
Check("section-without-figure-has-native-citation-no-image", work.Evidence(noFigure.ResultId, noFigure.Id, default).View.Wikipedia?.Section == "Otra_sección" && result.SourcePage is null);
Reject("unknown-library-cannot-resolve-seal", () => core.ResolveWikipediaOrigin("other", cite.ResultId, cite.Id));
Reject("wrong-publication-rejected", () => core.ResolveWikipediaOrigin("water", new string('c', 64), cite.Id));
core.SetDocumentLibraryAccess("water", evidence.UnitPath, false);
Reject("revoked-direct-origin-rejected", () => core.ResolveWikipediaOrigin("water", cite.ResultId, cite.Id));
Reject("revoked-evidence-no-metadata", () => work.Evidence(cite.ResultId, cite.Id, default));
core.SetDocumentLibraryAccess("water", evidence.UnitPath, true);
Check("restored-access-same-seal", work.Evidence(cite.ResultId, cite.Id, default).View.Wikipedia?.OldId == 101);
var resourceId = core.DocumentLibraryDocuments("water").Single(d => d.Path == evidence.UnitPath).ResourceId;
core.SetPublishedDocumentReadAudiences("water", cite.ResultId, resourceId, [], ["curator"]);
using (DocumentReaderScope.Enter(new(new HashSet<string> { "reader" })))
    Reject("other-role-cannot-read-native-metadata", () => work.Evidence(cite.ResultId, cite.Id, default));
using (DocumentReaderScope.Enter(new(new HashSet<string> { "curator" })))
    Check("authorized-role-gets-frozen-origin", work.Evidence(cite.ResultId, cite.Id, default).View.Wikipedia?.OldId == 101);
core.SetPublishedDocumentReadAudiences("water", cite.ResultId, resourceId, ["curator"], []);
var rewrittenRoot = Path.Combine(root, "same-oldid-new-bytes"); Directory.CreateDirectory(rewrittenRoot);
var rewrittenRaw = File.ReadAllText(Path.Combine(root, "v1", "capture.json")) + " ";
File.WriteAllText(Path.Combine(rewrittenRoot, "capture.json"), rewrittenRaw);
var rewrittenPackage = Wire.Decode<WikipediaCapturePackage>(File.ReadAllText(Path.Combine(root, "v1", "package.json")));
rewrittenPackage = rewrittenPackage with { Articles = [rewrittenPackage.Articles[0] with { Sha256 = Wire.Hash(rewrittenRaw) }] };
File.WriteAllText(Path.Combine(rewrittenRoot, "package.json"), Wire.Encode(rewrittenPackage));
WikipediaOffline.Prepare(Path.Combine(rewrittenRoot, "package.json"), Path.Combine(rewrittenRoot, "prepared"));
Reject("same-oldid-rehashed-capture-cannot-rebind-publication", () => core.SealWikipediaEvidence("water", Path.Combine(rewrittenRoot, "prepared", "wikipedia.json")));
var sealFile = Path.Combine(root, "state", "document-library", "wikipedia-evidence", seal + ".json");
var originalSeal = File.ReadAllBytes(sealFile); File.AppendAllText(sealFile, " ");
Reject("sidecar-tamper-rejected-not-ignored", () => work.Evidence(cite.ResultId, cite.Id, default)); File.WriteAllBytes(sealFile, originalSeal);
var raw = Path.Combine(root, "v1", "prepared", "captures", p.Sections[0].CaptureSha256 + ".json");
var beforeRaw = File.ReadAllBytes(raw); File.AppendAllText(raw, " ");
Reject("same-oldid-altered-capture-rejected", () => core.SealWikipediaEvidence("water", manifest)); File.WriteAllBytes(raw, beforeRaw);
var beforeManifest = File.ReadAllText(manifest);
File.WriteAllText(manifest, beforeManifest.Replace("Proceso_del_agua", "Otra_sección"));
Reject("cross-section-metadata-rejected", () => core.SealWikipediaEvidence("water", manifest)); File.WriteAllText(manifest, beforeManifest);
var packageFile = Path.Combine(root, "v1", "package.json"); var package = Wire.Decode<WikipediaCapturePackage>(File.ReadAllText(packageFile));
void BadPackage(string name, WikipediaCapturePackage value) { var file = Path.Combine(root, name + ".json"); File.WriteAllText(file, Wire.Encode(value)); Reject(name, () => WikipediaOffline.Prepare(file, Path.Combine(root, name))); }
BadPackage("path-escape-rejected", package with { Articles = [package.Articles[0] with { File = "../v1/capture.json" }] });
// Use original capture path for content negatives; the package root is deliberately different.
var localArticle = package.Articles[0] with { File = "v1/capture.json" };
BadPackage("script-heading-is-not-section", package with { Articles = [localArticle with { Anchors = ["Falsa"] }] });
BadPackage("unknown-anchor-rejected", package with { Articles = [localArticle with { Anchors = ["Ausente"] }] });
BadPackage("wrong-revision-rejected", package with { Articles = [localArticle with { OldId = 999 }] });
BadPackage("unknown-license-rejected", package with { Articles = [localArticle with { License = "unknown" }] });
var p2 = Fixture.Prepare(Path.Combine(root, "v2"), 102, "condensación");
foreach (var file in Directory.GetFiles(Path.Combine(root, "v2", "prepared", "documents"))) File.Copy(file, Path.Combine(source, Path.GetFileName(file)), true);
await core.SyncDocumentLibraryAsync("water", source, new Fixture.Constant());
core.SealWikipediaEvidence("water", Path.Combine(root, "v2", "prepared", "wikipedia.json"));
var updated = (await work.ProductSearchAsync("condensación", default)).Citations.First(c => c.Text.Contains("condensación"));
Check("new-revision-own-citation", work.Evidence(updated.ResultId, updated.Id, default).View.Wikipedia?.OldId == 102);
Reject("old-version-does-not-silently-open-new", () => work.Evidence(cite.ResultId, cite.Id, default));
Reject("new-publication-old-manifest-rejected", () => core.SealWikipediaEvidence("water", manifest));
var output = new StringWriter(); var error = new StringWriter();
Check("CLI-offline-prepare", Rag.Cli.Program.Run(["documents", "wikipedia", "prepare", "--package", packageFile, "--output", Path.Combine(root, "cli-prepared")], output, error) == 0);
output = new(); error = new();
Check("CLI-explicit-seal", Rag.Cli.Program.Run(["documents", "library", "seal-wikipedia", "--state", Path.Combine(root, "state"), "--library", "water", "--manifest", Path.Combine(root, "v2", "prepared", "wikipedia.json")], output, error) == 0);
AnchorCases.Run(Path.Combine(root, "anchor-cases"), Check);
File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(rows));
File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = rows.Count - failures, total = rows.Count, failures, synthetic = true, network = false }));
if (failures > 0) Environment.ExitCode = 1;
