using System.Text;
using Rag.Core;

var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new ArgumentException("Use a fresh synthetic output directory.");
Directory.CreateDirectory(root);
var input = Path.Combine(root, "input"); Directory.CreateDirectory(input);
var paths = Enumerable.Range(0, 1000).Select(i => $"ficticio-{i:0000}.txt").ToList();
foreach (var path in paths) File.WriteAllText(Path.Combine(input, path), "FICTICIO: año, café, \"texto\" y \\.");
var statePath = Path.Combine(root, "state"); var workspace = new Workspace(statePath);
workspace.RegisterIndexedDocumentLibrary("synthetic", input);
var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Año sintético");
workspace.ApplyDocumentMaintenance("synthetic", input, register,
    workspace.PreviewDocumentMaintenance("synthetic", input, register).Id);
workspace.AddDocumentMaintenanceBatch("synthetic", input, 1, Guid.NewGuid(), paths);
var file = Path.Combine(statePath, "workspace.json");
var original = File.ReadAllBytes(file); var text = File.ReadAllText(file);
var envelope = Wire.Decode<TestEnvelope>(text);
var expected = Wire.Encode(Wire.Decode<WorkspaceState>(envelope.Payload));
var checks = new List<object>();
void Check(string name, bool pass) {
    checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(checks));
    Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name);
}
void Reject(string name, Action corrupt) {
    File.WriteAllBytes(file, original); corrupt(); var bytes = File.ReadAllBytes(file); var denied = false;
    try { WorkspaceStore.OpenReadOnly(statePath).Read(s => s.Revision); }
    catch (Exception e) when (e is InvalidOperationException or InvalidDataException) { denied = true; }
    Check(name, denied && File.ReadAllBytes(file).SequenceEqual(bytes));
}
Check("same-state-and-identities", new WorkspaceStore(statePath).Read(Wire.Encode) == expected);
foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) }) {
    File.WriteAllText(file, text, encoding);
    Check("existing-BOM-encoding-" + encoding.CodePage, WorkspaceStore.OpenReadOnly(statePath).Read(Wire.Encode) == expected);
}
Reject("checksum-still-rejected", () => File.WriteAllText(file, Wire.Encode(envelope with { Sha256 = new string('0', 64) })));
Reject("envelope-version-still-rejected", () => File.WriteAllText(file, Wire.Encode(envelope with { FormatVersion = 2 })));
Reject("unknown-envelope-property-rejected", () => File.WriteAllText(file, text.Insert(1, "\"unexpected\":1,")));
Reject("unknown-payload-property-rejected", () => {
    var payload = envelope.Payload.Insert(1, "\"unexpected\":1,");
    File.WriteAllText(file, Wire.Encode(envelope with { Payload = payload, Sha256 = Wire.Hash(payload) }));
});
Reject("validated-state-still-rejected", () => {
    var state = Wire.Decode<WorkspaceState>(envelope.Payload); state.FormatVersion = 2;
    var payload = Wire.Encode(state); File.WriteAllText(file, Wire.Encode(envelope with { Payload = payload, Sha256 = Wire.Hash(payload) }));
});
Reject("truncated-state-preserved", () => File.WriteAllText(file, text[..(text.Length / 2)]));
Reject("null-envelope-rejected", () => File.WriteAllText(file, "null"));
Reject("second-JSON-value-rejected", () => File.WriteAllText(file, text + "{}"));
File.WriteAllBytes(file, original);
using (var oversized = new FileStream(file, FileMode.Open, FileAccess.Write)) oversized.SetLength(128L * 1024 * 1024 + 1);
var tooLarge = false;
try { new WorkspaceStore(statePath).Read(s => s.Revision); } catch (InvalidOperationException) { tooLarge = true; }
Check("size-limit-before-deserialization", tooLarge && new FileInfo(file).Length == 128L * 1024 * 1024 + 1);
File.WriteAllBytes(file, original);
var store = new WorkspaceStore(statePath); store.BeforeStateReplace = _ => throw new IOException("synthetic pre-replace failure");
try { store.Update(s => { s.Revision++; return true; }); } catch (IOException) { }
Check("failed-save-preserves-prior-state", File.ReadAllBytes(file).SequenceEqual(original));
long Allocated(Action action) {
    action(); var before = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < 3; i++) action();
    return (GC.GetAllocatedBytesForCurrentThread() - before) / 3;
}
void LegacyRead() {
    var e = Wire.Decode<TestEnvelope>(File.ReadAllText(file, Encoding.UTF8));
    Wire.Require(e.FormatVersion == 1 && Wire.Hash(e.Payload) == e.Sha256, "Invalid envelope");
    WorkspaceStore.Validate(Wire.Decode<WorkspaceState>(e.Payload));
}
var legacy = Allocated(LegacyRead);
var actual = Allocated(() => WorkspaceStore.OpenReadOnly(statePath).Read(s => s.Revision));
File.WriteAllText(Path.Combine(root, "allocations.json"), Wire.Encode(new { documents = paths.Count,
    stateBytes = original.Length, legacyBytesPerRead = legacy, actualBytesPerRead = actual, ratio = (double)actual / legacy,
    method = "warmed synchronous thread allocations, three reads; no timing or forced GC assertion" }));
Check("read-allocations-at-most-80-percent-of-legacy", actual <= legacy * .8);
Check("read-only-does-not-rewrite-state", File.ReadAllBytes(file).SequenceEqual(original));
File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = checks.Count, synthetic = true }));
record TestEnvelope(int FormatVersion, string Sha256, string Payload);
