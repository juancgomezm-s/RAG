using System.Text;
using System.Diagnostics;
using System.Text.Json;
using Rag.Core;

if (args[0] == "cold") {
    var save = args[1].StartsWith("save-", StringComparison.Ordinal);
    var directory = args[2];
    if (save) {
        directory = args[3] + "-state"; Directory.CreateDirectory(directory);
        File.Copy(Path.Combine(args[2], "workspace.json"), Path.Combine(directory, "workspace.json"));
    }
    var before = GC.GetTotalAllocatedBytes(true);
    if (args[1] == "save-reference") {
        var value = new WorkspaceStore(directory).Read(s => s); value.Revision++;
        WorkspaceStore.Validate(value);
        var payload = Wire.Encode(value);
        File.WriteAllBytes(Path.Combine(directory, "workspace.json"), Encoding.UTF8.GetBytes(
            Wire.Encode(new TestEnvelope(1, Wire.Hash(payload), payload))));
    } else if (args[1] == "save-current") new WorkspaceStore(directory).Update(s => true);
    else if (args[1] == "reference") {
        using var stream = File.OpenRead(Path.Combine(args[2], "workspace.json"));
        var e = JsonSerializer.Deserialize<TestEnvelope>(stream, Wire.Json)!;
        Wire.Require(e.FormatVersion == 1 && Wire.Hash(e.Payload) == e.Sha256, "Invalid envelope");
        WorkspaceStore.Validate(Wire.Decode<WorkspaceState>(e.Payload));
    } else WorkspaceStore.OpenReadOnly(args[2]).Read(s => s.Revision);
    var allocated = GC.GetTotalAllocatedBytes(true) - before;
    File.WriteAllText(args[3], Wire.Encode(new { allocated, pid = Environment.ProcessId }));
    return;
}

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
// Este control mide el lector del manifiesto único; el catálogo por filas tiene su propia batería.
var single = workspace.PreviewDocumentLibraryCatalog("synthetic", rollback: true);
workspace.ApplyDocumentLibraryCatalog("synthetic", single.PreviewId!, true, rollback: true);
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
    File.WriteAllBytes(file, original); corrupt(); var bytes = File.ReadAllBytes(file); var rejected = 0;
    foreach (var read in new Action[] { () => WorkspaceStore.OpenReadOnly(statePath).Read(s => s.Revision), LegacyRead }) {
        try { read(); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or JsonException) { rejected++; }
    }
    Check(name, rejected == 2 && File.ReadAllBytes(file).SequenceEqual(bytes));
}
Check("same-state-and-identities", new WorkspaceStore(statePath).Read(Wire.Encode) == expected);
foreach (var encoding in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) }) {
    File.WriteAllText(file, text, encoding);
    Check("existing-BOM-encoding-" + encoding.CodePage, WorkspaceStore.OpenReadOnly(statePath).Read(Wire.Encode) == expected);
}
var literalPayload = envelope.Payload.Replace("\\u00F1", "ñ", StringComparison.Ordinal);
Check("fixture-has-multibyte-title", literalPayload != envelope.Payload);
File.WriteAllText(file, Wire.Encode(envelope with { Payload = literalPayload, Sha256 = Wire.Hash(literalPayload) }));
Check("literal-multibyte-payload-keeps-state", WorkspaceStore.OpenReadOnly(statePath).Read(Wire.Encode) == expected);
Reject("invalid-surrogate-rejected-by-both-readers", () => {
    var payload = envelope.Payload.Replace("\\u00F1", "\\uD800", StringComparison.Ordinal);
    File.WriteAllText(file, Wire.Encode(envelope with { Payload = payload, Sha256 = Wire.Hash(payload) }));
});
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
var revision = WorkspaceStore.OpenReadOnly(statePath).Read(s => s.Revision);
new WorkspaceStore(statePath).Update(s => s.Revision);
LegacyRead();
var written = Wire.Decode<TestEnvelope>(File.ReadAllText(file));
Check("new-save-keeps-reference-reader-and-format", written.FormatVersion == 1
    && Wire.Decode<WorkspaceState>(written.Payload).Revision == revision + 1);
File.WriteAllBytes(file, original);
foreach (var raw in new[] { "{}", "\"\\\n\r\t\0<>&+", new string('x', 8191) + "🧪año\u2028\"\\",
    new string('y', 65535) + "🧪中文" + new string('z', 17000) }) {
    using var payload = new WorkspaceStore.StatePayload();
    var utf8 = Encoding.UTF8.GetBytes(raw); payload.Write(utf8); payload.Seal();
    using var target = new MemoryStream(); var digest = WorkspaceStore.WriteEnvelope(payload, target);
    var expectedEnvelope = Encoding.UTF8.GetBytes(Wire.Encode(new TestEnvelope(1, Wire.Hash(raw), raw)));
    Check("chunked-UTF8-and-UTF16-boundaries-" + utf8.Length, target.ToArray().SequenceEqual(expectedEnvelope)
        && digest == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(expectedEnvelope)).ToLowerInvariant());
}
using (var payload = new WorkspaceStore.StatePayload(10)) {
    payload.Write("abc"u8); var denied = false;
    try { payload.Write(new byte[8]); } catch (InvalidOperationException) { denied = true; }
    payload.Seal(); Check("payload-budget-before-partial-append", denied && payload.Length == 3 && payload.Digest == Wire.Hash("abc"));
}
using (var target = new MemoryStream()) {
    using var output = new WorkspaceStore.EnvelopeOutput(target, 10); output.Write("abc"u8); var denied = false;
    try { output.Write(new byte[8]); } catch (InvalidOperationException) { denied = true; }
    Check("escaped-envelope-budget-before-partial-write", denied && target.Length == 3 && output.Length == 3);
}
if (OperatingSystem.IsWindows()) {
    WorkspaceWriteDiagnostic? diagnostic = null;
    using (var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) {
        try { new WorkspaceStore(statePath).Update(s => true); }
        catch (WorkspaceWriteException error) { diagnostic = error.Diagnostic; }
    }
    Check("move-failure-preserves-state-and-honest-diagnostic", diagnostic is { Retried: false }
        && File.ReadAllBytes(file).SequenceEqual(original) && diagnostic.Temporary.Sha256 == diagnostic.ExpectedEnvelopeSha256
        && diagnostic.Outcome == "DifferentDestinationBytesPresent");
    new WorkspaceStore(statePath).Update(s => true);
    Check("explicit-retry-after-confirmed-move-failure", new WorkspaceStore(statePath).Read(s => s.Revision) == revision + 1);
    File.WriteAllBytes(file, original);
}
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
async Task<long> ColdRead(string mode) {
    var report = Path.Combine(root, "cold-" + mode + ".json");
    var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
    foreach (var arg in new[] { typeof(Program).Assembly.Location, "cold", mode, statePath, report }) start.ArgumentList.Add(arg);
    var allowed = new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "PATH", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "ProgramFiles", "ProgramFiles(x86)" };
    var environment = allowed.Select(key => (key, value: Environment.GetEnvironmentVariable(key))).ToList();
    start.Environment.Clear();
    foreach (var item in environment) if (item.value is not null) start.Environment[item.key] = item.value;
    using var child = Process.Start(start)!;
    try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
    finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
    Check("cold-" + mode + "-process-closed", child.ExitCode == 0);
    using var result = JsonDocument.Parse(File.ReadAllText(report));
    return result.RootElement.GetProperty("allocated").GetInt64();
}
var coldReference = await ColdRead("reference"); var coldCurrent = await ColdRead("current");
File.WriteAllText(Path.Combine(root, "cold-comparison.json"), Wire.Encode(new { coldReference, coldCurrent,
    ratio = (double)coldCurrent / coldReference, method = "fresh processes; no forced GC; same valid snapshot" }));
Check("cold-read-avoids-transcoding-buffer", coldCurrent < coldReference * .93);
var saveReference = await ColdRead("save-reference"); var saveCurrent = await ColdRead("save-current");
Check("streamed-save-keeps-exact-envelope-bytes", File.ReadAllBytes(Path.Combine(root, "cold-save-reference.json-state", "workspace.json"))
    .SequenceEqual(File.ReadAllBytes(Path.Combine(root, "cold-save-current.json-state", "workspace.json"))));
File.WriteAllText(Path.Combine(root, "save-comparison.json"), Wire.Encode(new { saveReference, saveCurrent,
    ratio = (double)saveCurrent / saveReference, method = "fresh processes, identical valid state and revision; no forced GC" }));
Check("save-avoids-full-envelope-buffers", saveCurrent < saveReference * .9);
File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = checks.Count, synthetic = true }));
record TestEnvelope(int FormatVersion, string Sha256, string Payload);
