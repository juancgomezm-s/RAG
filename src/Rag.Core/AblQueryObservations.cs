using System.Security.Cryptography;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

public sealed record AblQueryArtifact(string File, string Sha256);
public sealed record AblQueryAnchor(string UnitPath, int SourceLine, int DebugLine);
public sealed record AblQueryCapture(string Id, int ProcessId, int ThreadId, string ExecutionId,
    string NativeUnit, string CaptureKind, AblQueryArtifact Trace, AblQueryArtifact DebugListing,
    AblQueryArtifact CompiledProgram, AblQueryAnchor PlanAnchor, AblQueryAnchor? StatisticsAnchor)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblQueryArtifact? EffectiveContext { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblQueryMapReference? MapReference { get; init; }
}
public sealed record AblQueryManifest(string Version, bool Laboratory, string SnapshotId, long Generation,
    string ProfileId, string RuntimeVersion, List<AblRuntimeSource> Sources, List<AblQueryCapture> Captures);
public sealed record AblQueryCitation(string UnitPath, string SourceSha256, long ByteOffset, int ByteLength,
    string RangeSha256, string Text);
public sealed record AblQueryObservation(string Id, string CaptureKey, string SessionKey, string ExecutionId, int ProcessId, int ThreadId,
    string CaptureKind, string QueryId, string State, long? TimesOpened, long? AblRecords, long? RecordsFromServer,
    string Table, bool StatisticsComplete, string TraceSha256, AblQueryAnchor PlanAnchor,
    AblQueryAnchor? StatisticsAnchor, string DebugSha256, string CompiledSha256, List<string> Gaps)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblQueryEffectiveProfile? EffectiveProfile { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblQueryMapAttribution? MapAttribution { get; init; }
}
public sealed record AblQueryReport(string SnapshotId, long Generation, string ProfileId, string State,
    string? SelectedCaptureId, string? RuntimeVersion, string NativeProfileState,
    List<AblQueryObservation> Captures, string ScopeStatement);

/// <summary>Bounded, read-only import of recorded single-query 11.7 laboratory captures; never executes ABL.</summary>
public static class AblQueryObservations
{
    public const string Version = "abl-query-observations/1";
    public const string Scope = "QryInfo de laboratorio, separado de RUN y del grafo estático. Una consulta dinámica, una tabla y un hilo por captura. "
        + "4GL Records conserva el contador ABL, no el total de filas que satisfacen el predicado. Records from server conserva otro contador; "
        + "en single-user son registros seleccionados por el motor. No acredita escrituras, lecturas físicas ni ausencia global. "
        + "Fuentes y DEBUG-LIST se vinculan por bytes y anclas declaradas; no autentica la compilación ni custodia. "
        + "El perfil es el de la revisión de ingesta; PROPATH y perfil nativo efectivo no fueron capturados. F2 permanece pendiente.";
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly Regex Prefix = new(@"^\[(?<stamp>[^\]]+)\] P-(?<pid>\d+) T-(?<tid>\d+) \d+ 4GL (?<type>\S+)\s*(?<body>.*)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Locator = new(@"^(?<kind>Query Plan|Query Statistics):\s+(?<unit>.+?) line (?<line>\d+)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    static bool Hash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);
    static void Require([DoesNotReturnIf(false)] bool yes, string message) => Wire.Require(yes, "QryInfo: " + message);
    static byte[] Read(string path, int cap)
    {
        Paths.NoLinks(path); Require(new FileInfo(path).Length is > 0 && new FileInfo(path).Length <= cap, "archivo fuera de presupuesto");
        var bytes = File.ReadAllBytes(path); Require(bytes.Length <= cap, "archivo cambió de tamaño"); return bytes;
    }
    static byte[] Artifact(string folder, AblQueryArtifact a)
    {
        Require(a is not null && Paths.SafeRelative(a.File) && Hash(a.Sha256), "artefacto o ruta inválidos");
        var path = Paths.Full(Path.Combine(folder, a.File)); Require(path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "artefacto fuera del expediente");
        var bytes = Read(path, 131072); Require(Sha(bytes).Equals(a.Sha256, StringComparison.OrdinalIgnoreCase), "hash de artefacto no coincide"); return bytes;
    }
    static void Unique(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject()) { Require(keys.Add(p.Name), "clave JSON duplicada"); Unique(p.Value); }
        }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var item in e.EnumerateArray()) Unique(item);
    }
    public static string ExecutionKey(byte[] trace) => Sha(Utf8.GetBytes(Utf8.GetString(trace).Split('\n')[0].TrimEnd('\r')));
    public static AblQueryReport Read(string? manifest, Snapshot snapshot, long generation, string? captureId = null, Workspace? workspace=null)
        => Load(manifest, snapshot, generation, captureId,workspace).Report;
    public static AblQueryCitation Evidence(string manifest, Snapshot snapshot, long generation, string captureId, string kind, string expectedCaptureKey,Workspace? workspace=null)
    {
        var loaded = Load(manifest, snapshot, generation, captureId,workspace);
        Require(loaded.Report.Captures.Single().CaptureKey == expectedCaptureKey, "la captura cambió; vuelva a cargar el expediente");
        Require(loaded.Evidence.TryGetValue(captureId, out var citations) && citations.ContainsKey(kind), "cita no disponible");
        return citations![kind];
    }
    sealed record Loaded(AblQueryReport Report, Dictionary<string, Dictionary<string, AblQueryCitation>> Evidence);
    static Loaded Load(string? manifest, Snapshot snapshot, long generation, string? captureId,Workspace? workspace)
    {
        AblQueryReport Report(string state, List<AblQueryObservation> captures, string? runtime = null)
            => new(snapshot.Id, generation, snapshot.Profile.Fingerprint, state, captureId, runtime, "NotCaptured", captures, Scope);
        var evidence = new Dictionary<string, Dictionary<string, AblQueryCitation>>(StringComparer.Ordinal);
        if (manifest is null) return new(Report("NotConfigured", []), evidence);
        manifest = Paths.Full(manifest); var folder = Path.GetDirectoryName(manifest)!;
        var raw = Read(manifest, 65536); using (var j = JsonDocument.Parse(raw)) Unique(j.RootElement);
        var m = Wire.Decode<AblQueryManifest>(Utf8.GetString(raw));
        Require(m.Version is Version or "abl-query-observations/2" && m.Laboratory && m.RuntimeVersion == "11.7", "versión o alcance incompatible");
        Require(m.Version!="abl-query-observations/1"||m.Captures.All(c=>c.EffectiveContext is null&&c.MapReference is null),"el contexto efectivo requiere contrato2 explícito");
        Require(m.SnapshotId == snapshot.Id && m.Generation == generation && m.ProfileId == snapshot.Profile.Fingerprint, "revisión, generación o perfil ajenos");
        Require(!snapshot.IsPartial && m.Sources is { Count: > 0 and <= 64 } && m.Captures is { Count: > 0 and <= 16 }, "inventario parcial o presupuesto inválido");
        var inventory = snapshot.Entries.Where(x => !x.IsDirectory && x.Sha256 is not null).ToDictionary(x => x.Path, StringComparer.Ordinal);
        Require(m.Sources.Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == m.Sources.Count && m.Sources.Count == inventory.Count, "inventario de fuentes incompleto o duplicado");
        var sources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var s in m.Sources)
        {
            Require(Paths.SafeRelative(s.Path) && Hash(s.Sha256) && inventory.TryGetValue(s.Path, out var item) && item.Sha256 == s.Sha256, "fuente ajena a la revisión");
            var bytes = Read(Path.Combine(snapshot.Root, s.Path), 131072); Require(Sha(bytes) == s.Sha256, "fuente cambió"); sources.Add(s.Path, bytes);
        }
        Require(m.Captures.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() == m.Captures.Count, "capturas duplicadas");
        var observations = new List<AblQueryObservation>();
        foreach (var c in m.Captures)
        {
            Require(c.Id is { Length: > 0 and <= 48 } && c.Id.All(x => char.IsAsciiLetterOrDigit(x) || x == '-'), "identidad de captura inválida");
            Require(c.ProcessId > 0 && c.ThreadId > 0 && Hash(c.ExecutionId) && Paths.SafeRelative(c.NativeUnit) && c.NativeUnit.EndsWith(".r", StringComparison.OrdinalIgnoreCase), "identidad de ejecución inválida");
            Require(c.NativeUnit.Length <= 256 && inventory.Keys.Count(p => Path.GetFileNameWithoutExtension(p).Equals(Path.GetFileNameWithoutExtension(c.NativeUnit), StringComparison.OrdinalIgnoreCase)) == 1, "nombre nativo ambiguo; no se elige entre homónimos");
            Require(c.CaptureKind is "Recorded" or "TruncatedDerivative", "tipo de captura no admitido");
            Require(c.CompiledProgram is not null && Path.GetFileName(c.CompiledProgram.File) == Path.GetFileName(c.NativeUnit), "programa compilado de otro localizador");
            var trace = Artifact(folder, c.Trace); var debug = Artifact(folder, c.DebugListing); _ = Artifact(folder, c.CompiledProgram);
            Require(ExecutionKey(trace) == c.ExecutionId, "inicio de ejecución no coincide");
            var lines = Utf8.GetString(trace).Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x.Length > 0).ToArray();
            Require(lines.Length is > 0 and <= 1000, "traza demasiado extensa");
            var parsed = lines.Select(x => Prefix.Match(x)).ToArray();
            Require(parsed.All(x => x.Success && int.TryParse(x.Groups["pid"].Value, out var p) && p == c.ProcessId && int.TryParse(x.Groups["tid"].Value, out var t) && t == c.ThreadId), "traza mezcla procesos/hilos o formato no admitido");
            Require(parsed[0].Groups["body"].Value.StartsWith("Logging level set to =", StringComparison.Ordinal), "falta inicio de captura");
            var queries = parsed.Where(x => x.Groups["type"].Value == "QRYINFO").Select(x => x.Groups["body"].Value.TrimEnd()).ToList();
            var plan = queries.Where(x => x.StartsWith("Query Plan:", StringComparison.Ordinal)).ToList();
            var stats = queries.Where(x => x.StartsWith("Query Statistics:", StringComparison.Ordinal)).ToList();
            Require(plan.Count == 1 && stats.Count <= 1 && queries.Count <= 300, "se admite una consulta por captura");
            var ids = queries.Where(x => x.StartsWith("QueryId:", StringComparison.Ordinal)).Select(x => x[8..].Trim()).ToList();
            Require(ids.Count == 1 + stats.Count && ids.Distinct(StringComparer.Ordinal).Count() == 1 && ids[0].Length is > 0 and <= 32 && ids[0].All(char.IsAsciiHexDigit), "QueryId ausente o mezclado");
            Require(queries[0] == plan[0] && queries[1] == "QueryId: " + ids[0] && (stats.Count == 0 || queries[queries.IndexOf(stats[0]) + 1] == "QueryId: " + ids[0]), "orden/identidad de bloques incompatible");
            Require(queries.Contains("Type: Dynamically Opened Query") && queries.Contains("Client Sort: N") && queries.Contains("Scrolling: Y"), "sólo consulta dinámica sin pre-pass; otros formatos no se consumen");
            var tables = queries.Where(x => x.StartsWith("Table:", StringComparison.Ordinal) && !x.Contains(" : ", StringComparison.Ordinal)).ToList();
            Require(tables.Count == 1, "se admite una tabla por consulta");
            var gaps = new List<string>(); var citations = new Dictionary<string, AblQueryCitation>();
            AblQueryCitation Anchor(string native, AblQueryAnchor anchor)
            {
                var loc = Locator.Match(native);
                Require(loc.Success && loc.Groups["unit"].Value == c.NativeUnit && int.TryParse(loc.Groups["line"].Value, out var line) && line == anchor.DebugLine, "localizador nativo/DEBUG incompatible");
                Require(sources.ContainsKey(anchor.UnitPath) && anchor.SourceLine > 0 && anchor.DebugLine > 0, "fuente del ancla ajena");
                var sourceLines = Utf8.GetString(sources[anchor.UnitPath]).Split('\n');
                Require(anchor.SourceLine <= sourceLines.Length, "línea fuente fuera de rango");
                var sourceText = sourceLines[anchor.SourceLine - 1].TrimEnd('\r');
                var debugMatches = Utf8.GetString(debug).Split('\n').Where(x => Regex.IsMatch(x, @"^\s*" + anchor.DebugLine + @"\s{3}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))).ToList();
                Require(debugMatches.Count == 1, "ancla DEBUG ausente o ambigua");
                var debugText = Regex.Replace(debugMatches[0].TrimEnd('\r'), @"^\s*\d+\s{3}", "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                Require(sourceText.Length > 0 && sourceText == debugText, "DEBUG y línea fuente no coinciden");
                return new(anchor.UnitPath, Sha(sources[anchor.UnitPath]), Utf8.GetByteCount(string.Join('\n', sourceLines.Take(anchor.SourceLine - 1))) + (anchor.SourceLine == 1 ? 0 : 1), Utf8.GetByteCount(sourceText), Sha(Utf8.GetBytes(sourceText)), sourceText);
            }
            citations["source"] = Anchor(plan[0], c.PlanAnchor);
            Require(citations["source"].Text.Contains("QUERY-PREPARE(", StringComparison.OrdinalIgnoreCase), "el ancla no identifica QUERY-PREPARE");
            Require(stats.Count == 0 ? c.StatisticsAnchor is null : c.StatisticsAnchor is not null, "falta/sobra ancla de estadísticas");
            if (stats.Count == 1)
            {
                Require(c.StatisticsAnchor!.UnitPath == c.PlanAnchor.UnitPath, "estadísticas de otra fuente");
                citations["statistics-source"] = Anchor(stats[0], c.StatisticsAnchor);
            }
            citations["debug"] = new(c.DebugListing.File, Sha(debug), 0, debug.Length, Sha(debug), Utf8.GetString(debug));
            citations["trace"] = new(c.Trace.File, Sha(trace), 0, trace.Length, Sha(trace), Utf8.GetString(trace));
            long? Number(string key)
            {
                var values = queries.Where(x => x.StartsWith(key + ":", StringComparison.Ordinal)).ToList();
                Require(values.Count <= 1, "contador duplicado"); if (values.Count == 0) return null;
                Require(long.TryParse(values[0][(key.Length + 1)..].Trim(), out var n) && n >= 0, "contador no admitido"); return n;
            }
            var opened = Number("Times opened"); var abl = Number("4GL Records"); var server = Number("Records from server");
            var lastQueryLine = Array.FindLastIndex(parsed, x => x.Groups["type"].Value == "QRYINFO");
            var finished = parsed.Skip(lastQueryLine + 1).Any(x => x.Groups["type"].Value == "4GLTRACE" && x.Groups["body"].Value == "Return from Main Block [" + c.NativeUnit + "]");
            var complete = c.CaptureKind == "Recorded" && stats.Count == 1 && opened.HasValue && abl.HasValue && server.HasValue && queries.Any(x => x.StartsWith("Select By Client:", StringComparison.Ordinal)) && finished;
            Require(!complete || opened != 0 || (abl == 0 && server == 0), "contadores incompatibles con ausencia de apertura");
            var state = !complete ? "Incomplete" : opened == 0 ? "PreparedOnly" : abl == 0 ? "OpenedClosedZeroAblRecords" : "OpenedClosedWithAblRecords";
            if (!complete) { gaps.Add("Captura incompleta: no inferir cero, cierre ni ausencia de acceso."); opened = abl = server = null; }
            AblQueryEffectiveProfile? effective=null;AblQueryMapAttribution? attribution=null;
            if(m.Version=="abl-query-observations/2"){
                Require(c.EffectiveContext is not null,"el contrato2 requiere contexto ligado a la sesión");
                effective=AblQueryEffectiveProfiles.Parse(Artifact(folder,c.EffectiveContext),Utf8.GetString(trace));
                Require(effective.BufferTable.Equals(tableName(tables[0]),StringComparison.OrdinalIgnoreCase),"buffer y tabla de la traza no coinciden; no se usa la ruta física como identidad");
                attribution=workspace?.AttributeQueryBuffer(snapshot,generation,c.PlanAnchor,c.MapReference,effective)??new("Unattributed","Mapa no disponible en este contexto de lectura.");
                gaps.Add(effective.State=="Simulated"?"SIMULACIÓN DE INGENIERÍA: este contexto no acredita una ejecución nativa ni un origen observado.":"Perfil capturado en esta sesión; no autentica servidor ni identidad empresarial.");
            }else gaps.Add("PROPATH/perfil nativo efectivo no capturados; asociación a revisión/perfil de inventario explícita.");
            var table = tables[0][6..].Trim().Replace('\\', '/').Split('/').Last();
            string tableName(string value)=>value[6..].Trim().Replace('\\','/').Split('/').Last().Split('.').Last();
            observations.Add(new(c.Id, Wire.Hash(Wire.Encode(c)), parsed[0].Groups["stamp"].Value + "/P-" + c.ProcessId + "/T-" + c.ThreadId, c.ExecutionId, c.ProcessId, c.ThreadId, c.CaptureKind, ids[0], state, opened, abl, server, effective?.BufferTable??table, complete, Sha(trace), c.PlanAnchor, c.StatisticsAnchor, Sha(debug), c.CompiledProgram.Sha256, gaps){EffectiveProfile=effective,MapAttribution=attribution});
            evidence.Add(c.Id, citations);
        }
        Require(captureId is null || observations.Any(c => c.Id == captureId), "captura ajena");
        var report=Report("Available", captureId is null ? observations : observations.Where(c => c.Id == captureId).ToList(), m.RuntimeVersion);
        if(m.Version=="abl-query-observations/2")report=report with{NativeProfileState=observations.All(x=>x.EffectiveProfile?.State=="Simulated")?"Simulated":"SessionContexts",ScopeStatement="Contextos efectivos ligados a captura y mapa exactos. Los perfiles simulados se muestran como simulación, nunca como ejecución observada. No se atribuye una base por coincidencia de tabla o ruta física. "+Scope[..Scope.IndexOf("El perfil es",StringComparison.Ordinal)]};
        return new(report, evidence);
    }
}
