using System.Security.Cryptography;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

public sealed record AblLaboratoryAnchor(string Caller, int NativeLine, int OriginalLine,
    AblQueryArtifact DebugListing, AblQueryArtifact Preprocess);
public sealed record AblLaboratorySession(string Id, int ThreadId, string ExecutionId, List<AblLaboratoryAnchor> Anchors);
public sealed record AblLaboratoryRunPacket(string Version, AblQueryArtifact NativeManifest,
    AblQueryArtifact Receipt, AblQueryArtifact Hashes, List<AblLaboratorySession> Sessions);

// Host-configured, bounded import. It verifies a pinned local laboratory dossier; it is not
// a signed attestation, an execution service, or database identity/production authorization.
public static class AblLaboratoryRuns
{
    public const string Version = "abl-laboratory-runs/1";
    public const string NativeVersion = "abl-runtime-laboratory/1";
    public const string CompilerSha256 = "42220641518b1ef139a2a9b47231aa1da3af197197305d23199afdd5fcff8a96";
    public const string Scope = "Laboratorio Sports2000 instalado, programas construidos, OpenEdge 11.7 -RO -1 según recibo local fijado. " +
        "Destino y retorno observados sólo en la sesión seleccionada; no demuestran efectos de negocio, escritura, lecturas físicas, identidad efectiva de una base ni cobertura global. " +
        "La incógnita estática se conserva. Las líneas nativas son expandidas; sólo un ancla DEBUG-LIST/PREPROCESS verificada habilita la cita original. " +
        "Huellas y contexto comprueban integridad, no autentican al custodio del recibo. Sin equivalencia con producción, PASOE/TAS ni aceptación F2.";
    static readonly UTF8Encoding Utf8 = new(false, true);
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    static bool Hash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);
    static void Need([DoesNotReturnIf(false)] bool yes) => Wire.Require(yes, "Expediente RUN de laboratorio incompatible: recibo, sesión, huellas, contexto o ancla no verificables.");
    static void Unique(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in e.EnumerateObject()) { Need(names.Add(p.Name)); Unique(p.Value); }
        }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var v in e.EnumerateArray()) Unique(v);
    }
    static T Decode<T>(byte[] b) { using var j = JsonDocument.Parse(b); Unique(j.RootElement); return Wire.Decode<T>(Utf8.GetString(b)); }
    static byte[] Artifact(string folder, AblQueryArtifact a, int cap = 131072)
    {
        Need(a is not null && Paths.SafeRelative(a.File) && !a.File.Contains(':') && Hash(a.Sha256));
        var path = Paths.Full(Path.Combine(folder, a!.File)); Need(Paths.Within(path, folder) && path != folder);
        Paths.NoLinks(path); var f = new FileInfo(path);
        Need(f.Exists && (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.Length is > 0 && f.Length <= cap);
        var bytes = File.ReadAllBytes(path); Need(bytes.Length <= cap && Sha(bytes).Equals(a.Sha256, StringComparison.OrdinalIgnoreCase)); return bytes;
    }
    sealed record Receipt(string Version, string Root, string Source, string Programs, string ExeSha256, string FileVersion,
        string NativePropath, List<ProcessReceipt> Processes, bool Live5079Touched, bool AcceptsF2, string Status,
        string DirectOracleComparison, string EmptyControl);
    sealed record ProcessReceipt(string Label, int Pid, int Exit, bool Closed, List<string> Arguments);
    sealed record FileHash(string File, string Sha256);

    internal static AblRuntimeReport Read(string file, byte[] bytes, Snapshot snapshot, long generation, string? runId)
    {
        var folder = Path.GetDirectoryName(file)!;
        var packet = Decode<AblLaboratoryRunPacket>(bytes);
        Need(packet.Version == Version && packet.Sessions is { Count: > 0 and <= 8 }
            && packet.NativeManifest is not null && !packet.NativeManifest.File.Contains('/'));
        var nativeBytes = Artifact(folder, packet.NativeManifest, 65536);
        var m = Decode<AblRuntimeManifest>(nativeBytes);
        var receipt = Decode<Receipt>(Artifact(folder, packet.Receipt, 65536));
        var hashes = Decode<List<FileHash>>(Artifact(folder, packet.Hashes, 65536));
        Need(receipt.Version == "sports-examples-lab/1" && receipt.Status == "Passed" && receipt.DirectOracleComparison == "Passed" && receipt.EmptyControl == "Passed" && !receipt.Live5079Touched && !receipt.AcceptsF2
            && receipt.Source == "installed Sports2000" && receipt.Programs == "constructed read-only adaptations; no copied business code"
            && receipt.FileVersion == "11.7.0.1388" && receipt.ExeSha256.Equals(CompilerSha256, StringComparison.OrdinalIgnoreCase));
        Need(Path.IsPathFullyQualified(receipt.Root) && m.NativeSourceRoot == Path.Combine(receipt.Root, "source")
            && m.NativePropath is { Length: > 0 and <= 8192 } && receipt.NativePropath is { Length: > 0 and <= 8192 }
            && m.Version == NativeVersion && m.RuntimeVersion == "11.7"
            && m.Synthetic && m.SnapshotId == snapshot.Id && m.Generation == generation && m.ProfileId == snapshot.Profile.Fingerprint
            && !snapshot.IsPartial && m.Runs is { Count: > 0 and <= 8 } && m.Sources is { Count: > 0 and <= 64 });
        var propath = m.NativePropath.Split(',');
        // OpenEdge expands the configured tty entry into installed .pl libraries and
        // appends installation directories. The receipt records the requested PROPATH;
        // the pinned markers record the effective one. Never silently equate them.
        var requested = receipt.NativePropath.Split(',');
        Need(requested.Length == 5 && requested[0] == m.NativeSourceRoot && requested[1] == Path.Combine(m.NativeSourceRoot,"inc")
            && requested[2] == Path.Combine(receipt.Root,"capture") && Path.IsPathFullyQualified(requested[3])
            && Path.GetFileName(requested[3]) == "tty" && requested[4] == Path.Combine(requested[3],"netlib.pl")
            && propath.Length is >= 5 and <= 64 && propath.Take(3).SequenceEqual(requested.Take(3)));
        var installation = Path.GetDirectoryName(requested[3])!;
        Need(propath.Skip(3).All(p => Path.IsPathFullyQualified(p) && Paths.Within(p,installation)));
        var next = 0; foreach (var p in propath) if (next < requested.Length && p == requested[next]) next++;
        Need(next == requested.Length);
        Need(snapshot.Profile.ProPath is { Count: > 0 } && propath.Length >= snapshot.Profile.ProPath.Count);
        for (var i = 0; i < snapshot.Profile.ProPath.Count; i++)
        {
            var p = snapshot.Profile.ProPath[i]; Need(p == "." || Paths.SafeRelative(p));
            Need(Paths.Full(propath[i]) == Paths.Full(p == "." ? m.NativeSourceRoot : Path.Combine(m.NativeSourceRoot, p)));
        }
        Need(hashes is { Count: > 0 and <= 256 } && hashes.All(h => Paths.SafeRelative(h.File.Replace('\\', '/')) && Hash(h.Sha256)));
        Need(hashes.Select(h => h.File.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).Count() == hashes.Count);
        var inventory = hashes.ToDictionary(h => h.File.Replace('\\', '/'), h => h.Sha256.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);
        void Pinned(string relative, string sha) => Need(inventory.TryGetValue(relative.Replace('\\', '/'), out var h) && h.Equals(sha, StringComparison.OrdinalIgnoreCase));
        foreach (var s in m.Sources)
        {
            Need(Paths.SafeRelative(s.Path) && !s.Path.Contains(':') && snapshot.Entries.Any(e => !e.IsDirectory && e.Path == s.Path && e.Sha256 == s.Sha256));
            Pinned("source/" + s.Path, s.Sha256);
            _ = Artifact(snapshot.Root, new(s.Path, s.Sha256), 65536);
        }
        Need(receipt.Processes is { Count: > 0 and <= 16 } && receipt.Processes.All(p => p.Pid > 0 && p.Closed && p.Exit == 0)
            && receipt.Processes.Select(p => p.Label).Distinct().Count() == receipt.Processes.Count
            && packet.Sessions.Select(s => s.Id).Distinct().Count() == packet.Sessions.Count
            && packet.Sessions.Select(s => s.ExecutionId).Distinct().Count() == packet.Sessions.Count
            && packet.Sessions.Count == m.Runs.Count);
        var anchors = new Dictionary<string, List<AblLaboratoryAnchor>>(StringComparer.Ordinal);
        foreach (var run in m.Runs)
        {
            Need(run.Id is "lines" or "empty" && run.EntryUnitPath is not null && m.Sources.Any(s => s.Path == run.EntryUnitPath));
            var session = packet.Sessions.SingleOrDefault(s => s.Id == run.Id); Need(session is not null && session.ThreadId > 0 && Hash(session.ExecutionId));
            var process = receipt.Processes.SingleOrDefault(p => p.Label == run.Id); Need(process is not null && process.Pid == run.ProcessId);
            var expected = new[] { "-b", "-basekey", "INI", "-ininame", Path.Combine(receipt.Root, "capture", "isolated.ini"),
                "-pf", Path.Combine(receipt.Root, "capture", "isolated.pf"), "-T", Path.Combine(receipt.Root, "capture", "temp"),
                "-db", Path.Combine(receipt.Root, "db", "sports2000"), "-ld", "sports2000", "-RO", "-1", "-p", run.EntryUnitPath!,
                "-param", run.Id, "-clientlog", Path.Combine(receipt.Root, "capture", run.Id + ".trace.log"),
                "-logginglevel", "3", "-logentrytypes", "4GLTrace:3,QryInfo:4,4GLMessages" };
            Need(process!.Arguments.SequenceEqual(expected));
            Need(run.TraceFile == "capture/" + run.Id + ".trace.log" && run.MarkerFile == "capture/markers-" + run.Id + ".txt");
            Pinned(run.TraceFile, run.TraceSha256); Pinned(run.MarkerFile, run.MarkerSha256);
            var trace = Artifact(folder, new(run.TraceFile, run.TraceSha256));
            var marker = Artifact(folder, new(run.MarkerFile, run.MarkerSha256), 16384);
            Need(AblQueryObservations.ExecutionKey(trace) == session!.ExecutionId);
            var traceLines = Utf8.GetString(trace).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            Need(traceLines.Length is > 0 and <= 1000 && traceLines[0].Contains("Logging level set to =", StringComparison.Ordinal));
            foreach (var line in traceLines)
            {
                var id = Regex.Match(line, @"^\[[^\]]+\] P-(\d+) T-(\d+) \d+ 4GL ", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                Need(id.Success && int.TryParse(id.Groups[1].Value, out var pid) && pid == run.ProcessId
                    && int.TryParse(id.Groups[2].Value, out var tid) && tid == session.ThreadId);
                var target = Regex.Match(line, @"4GLTRACE\s+Run\s+([^\s""\[]+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                if (target.Success) Need(Paths.SafeRelative(target.Groups[1].Value) && !target.Groups[1].Value.Contains(':'));
            }
            var markerLines = Utf8.GetString(marker).Replace("\r", "").Split('\n');
            foreach (var pair in new[] { "NUM-DBS=1", "END-NUM-DBS=1", "COMPLETE=YES", "PROVERSION=11.7", "PROPATH=" + m.NativePropath })
                Need(markerLines.Count(l => l.StartsWith(pair[..(pair.IndexOf('=') + 1)], StringComparison.Ordinal)) == 1 && markerLines.Contains(pair));
            Need(session.Anchors is { Count: <= 64 } && session.Anchors.Select(a => (a.Caller, a.NativeLine)).Distinct().Count() == session.Anchors.Count);
            anchors[run.Id] = session.Anchors;
            foreach (var a in session.Anchors)
            {
                Need(a.Caller == run.EntryUnitPath && a.NativeLine is > 0 and <= 100000 && a.OriginalLine is > 0 and <= 100000
                    && a.DebugListing.File == "capture/" + a.Caller + ".debug" && a.Preprocess.File == "capture/" + a.Caller + ".pre");
                Pinned(a.DebugListing.File, a.DebugListing.Sha256); Pinned(a.Preprocess.File, a.Preprocess.Sha256);
                var debug = Utf8.GetString(Artifact(folder, a.DebugListing));
                var pre = Utf8.GetString(Artifact(folder, a.Preprocess));
                var original = File.ReadAllLines(Path.Combine(snapshot.Root, a.Caller), Utf8);
                Need(a.OriginalLine <= original.Length);
                var text = original[a.OriginalLine - 1];
                var matches = debug.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => Regex.IsMatch(l, @"^\s*" + a.NativeLine + @"\s{3}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))).ToArray();
                Need(text.TrimStart().StartsWith("RUN ", StringComparison.OrdinalIgnoreCase) && original.Count(l => l == text) == 1
                    && matches.Length == 1 && Regex.Replace(matches[0], @"^\s*\d+\s{3}", "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)) == text
                    && pre.Split('\n').Count(l => l.TrimEnd('\r') == text) == 1);
                Need(traceLines.Count(l => l.Contains("[Main Block - " + a.Caller + " @ " + a.NativeLine + "]", StringComparison.Ordinal)) == 1);
            }
        }
        // The original reader's zero-DB branch remains unchanged; this branch is reachable
        // only after the separately versioned receipt, artifacts and sessions were validated.
        var report = AblRuntimeObservations.ReadNativeBytes(Path.Combine(folder, packet.NativeManifest.File), nativeBytes, snapshot, generation, runId, verifiedLaboratory: true);
        return report with { ScopeStatement = Scope, LaboratoryReceiptSha256 = packet.Receipt.Sha256,
            Runs = report.Runs.Select(r => r with { State = r.Calls.Any(c => !anchors[r.Id].Any(a => a.Caller == c.Caller && a.NativeLine == c.CallerLine)) ? "Partial" : r.State, Calls = r.Calls.Select(c =>
            {
                var a = anchors[r.Id].SingleOrDefault(a => a.Caller == c.Caller && a.NativeLine == c.CallerLine);
                return c with { SourceAnchorState = a is null ? "NotConfirmed" : "DebugPreprocessVerified", OriginalCallerLine = a?.OriginalLine };
            }).ToList(), Gaps = r.Gaps.Concat(r.Calls.Where(c => !anchors[r.Id].Any(a => a.Caller == c.Caller && a.NativeLine == c.CallerLine))
                .Select(_ => "Llamada observada sin ancla original acreditada; no se enlaza una línea expandida como fuente.")).Distinct().ToList() }).ToList() };
    }
}
