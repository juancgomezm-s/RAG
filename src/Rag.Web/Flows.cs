using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Rag.Core;

namespace Rag.Web;

// F5 UX-H7: flujos inspeccionables. UX-031 (nodos, conexiones y raíz con validación estructural localizable), UX-032 (parámetros
// según el esquema efectivo de cada tipo de nodo, con campos anidados y referencias; lo desconocido se rechaza), UX-033 (prueba con
// pregunta, intento, etapas, evidencias y eventos; una transmisión cortada no se presenta como final) y UX-044 (solicitudes de dato
// intermedio por identificador, esquema y caducidad; lo tardío, duplicado o ajeno se rechaza y el abandono cierra con desenlace).
// Los nodos solo usan capacidades reales del servidor: recuperación de la biblioteca y respuesta extractiva, sin modelos nuevos.
internal sealed record FlowNodeUi(double? X = null, double? Y = null);
internal sealed record FlowNode(string? Id, string? Type, JsonElement? Params = null, FlowNodeUi? Ui = null);
internal sealed record FlowConnection(string? From, string? To);
internal sealed record FlowDefinition(string? Root, List<FlowNode>? Nodes, List<FlowConnection>? Connections);
internal sealed record FlowDiagnostic(string Path, string Code, string Message, string? NodeId = null, int? Connection = null);
internal sealed record FlowVersion(int Version, FlowDefinition Definition, string Sha256, string PublishedBy, DateTimeOffset PublishedUtc);
internal sealed record FlowRecord(string Id, string Name, long Revision, FlowDefinition Draft, List<FlowVersion> Versions, string CreatedBy,
    DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);
internal sealed class FlowState
{
    public int Format { get; set; } = 1;
    public List<FlowRecord> Items { get; set; } = [];
}
internal sealed record FlowPort(string Name, string Type, bool Required = true);
internal sealed record FlowNodeType(string Type, string Title, string Description, bool Root, List<FlowPort> Inputs, List<FlowPort> Outputs, JsonElement Params);
internal sealed record FlowEvidence(string Id, string UnitPath, int? Page, string Text);
internal sealed record FlowFeedback(string FeedbackId, string NodeId, string Prompt, string Kind, List<string> Options, DateTimeOffset ExpiresUtc);
internal sealed record FlowEvent(int Seq, DateTimeOffset AtUtc, string Kind, string? NodeId, string Message, object? Data);

internal sealed record FlowCreateInput(string? Name, FlowDefinition? Definition);
internal sealed record FlowUpdateInput(long? ExpectedRevision, string? Name, FlowDefinition? Definition);
internal sealed record FlowValidateInput(FlowDefinition? Definition);
internal sealed record FlowRunInput(string? RequestId, string? Question, bool Draft = false);
internal sealed record FlowFeedbackInput(string? FeedbackId, string? Value);
internal sealed record FlowEmptyInput();

internal static class FlowSchema
{
    /// <summary>Tipos de nodo y sus esquemas de parámetros. La interfaz los recibe tal cual y valida con las mismas reglas.</summary>
    public const string RegistryJson = """
    {
      "definitions": {
        "ventana": { "type": "object", "title": "Ventanas de candidatos", "properties": {
          "lexica": { "type": "integer", "title": "Ventana léxica", "minimum": 1, "maximum": 100 },
          "vectorial": { "type": "integer", "title": "Ventana vectorial", "minimum": 1, "maximum": 100 } }, "required": ["lexica"] }
      },
      "types": [
        { "type": "entrada", "title": "Entrada", "description": "Raíz: recibe la pregunta de la prueba.", "root": true, "inputs": [],
          "outputs": [{ "name": "pregunta", "type": "texto" }], "params": { "type": "object", "properties": {} } },
        { "type": "buscar", "title": "Buscar en la biblioteca", "description": "Recupera pasajes de la biblioteca publicada de esta Web.", "root": false,
          "inputs": [{ "name": "pregunta", "type": "texto" }], "outputs": [{ "name": "evidencias", "type": "evidencias" }],
          "params": { "type": "object", "properties": {
            "modo": { "type": "string", "title": "Modo", "enum": ["lexical", "hybrid"] },
            "topK": { "type": "integer", "title": "Pasajes", "minimum": 1, "maximum": 20 },
            "ventanas": { "$ref": "#/definitions/ventana" } }, "required": ["modo"] } },
        { "type": "filtrar", "title": "Filtrar evidencias", "description": "Conserva las evidencias cuya ruta contiene alguno de los textos y limita la cantidad.", "root": false,
          "inputs": [{ "name": "evidencias", "type": "evidencias" }], "outputs": [{ "name": "evidencias", "type": "evidencias" }],
          "params": { "type": "object", "properties": {
            "maxResultados": { "type": "integer", "title": "Máximo de evidencias", "minimum": 1, "maximum": 20 },
            "rutaContiene": { "type": "array", "title": "La ruta contiene", "maxItems": 10, "items": { "type": "string", "minLength": 1, "maxLength": 120 } } },
            "required": ["maxResultados"] } },
        { "type": "solicitar", "title": "Solicitar un dato", "description": "Pausa la ejecución y pide un dato a quien prueba; caduca si nadie responde.", "root": false,
          "inputs": [{ "name": "evidencias", "type": "evidencias" }], "outputs": [{ "name": "evidencias", "type": "evidencias" }, { "name": "dato", "type": "texto" }],
          "params": { "type": "object", "properties": {
            "pregunta": { "type": "string", "title": "Qué se pide", "minLength": 1, "maxLength": 300 },
            "respuesta": { "type": "object", "title": "Forma de la respuesta", "properties": {
              "tipo": { "type": "string", "title": "Tipo", "enum": ["texto", "opcion", "si-no"] },
              "opciones": { "type": "array", "title": "Opciones", "minItems": 2, "maxItems": 10, "items": { "type": "string", "minLength": 1, "maxLength": 80 } } },
              "required": ["tipo"] },
            "caducidadSegundos": { "type": "integer", "title": "Caducidad (s)", "minimum": 5, "maximum": 3600 } }, "required": ["pregunta", "respuesta"] } },
        { "type": "responder", "title": "Responder", "description": "Compone una respuesta extractiva con las evidencias (sin modelo de generación).", "root": false,
          "inputs": [{ "name": "evidencias", "type": "evidencias" }, { "name": "dato", "type": "texto", "required": false }], "outputs": [],
          "params": { "type": "object", "properties": {
            "formato": { "type": "string", "title": "Formato", "enum": ["extractivo", "lista"] },
            "maxCitas": { "type": "integer", "title": "Máximo de citas", "minimum": 1, "maximum": 10 } }, "required": ["formato"] } }
      ]
    }
    """;

    private static readonly JsonSerializerOptions Read = new(JsonSerializerDefaults.Web);
    public static readonly JsonObject Definitions = (JsonObject)JsonNode.Parse(RegistryJson)!["definitions"]!;
    public static readonly List<FlowNodeType> Types = JsonDocument.Parse(RegistryJson).RootElement.GetProperty("types").Deserialize<List<FlowNodeType>>(Read)!;
    private static readonly Regex IdPattern = new("^[a-z0-9_-]{1,32}$", RegexOptions.CultureInvariant);

    public static FlowDefinition Template() => Wire.Decode<FlowDefinition>("""
    { "root": "entrada", "nodes": [
        { "id": "entrada", "type": "entrada", "params": {}, "ui": { "x": 30, "y": 60 } },
        { "id": "buscar", "type": "buscar", "params": { "modo": "lexical", "topK": 5 }, "ui": { "x": 250, "y": 60 } },
        { "id": "responder", "type": "responder", "params": { "formato": "extractivo", "maxCitas": 3 }, "ui": { "x": 470, "y": 60 } } ],
      "connections": [ { "from": "entrada.pregunta", "to": "buscar.pregunta" }, { "from": "buscar.evidencias", "to": "responder.evidencias" } ] }
    """);

    public static void ValidateValue(JsonNode schema, JsonElement value, string path, List<FlowDiagnostic> d, string? nodeId)
    {
        if (schema["$ref"] is JsonValue reference)
        {
            var name = ((string)reference!).Replace("#/definitions/", "", StringComparison.Ordinal);
            schema = Definitions[name] ?? throw new InvalidOperationException("Referencia de esquema desconocida: " + name);
        }
        void Add(string p, string code, string message) => d.Add(new(p, code, message, nodeId));
        var type = (string?)schema["type"];
        switch (type)
        {
            case "object":
                if (value.ValueKind != JsonValueKind.Object) { Add(path, "type", "Debe ser un objeto."); return; }
                var properties = schema["properties"] as JsonObject ?? [];
                foreach (var p in value.EnumerateObject())
                    if (!properties.ContainsKey(p.Name)) Add(path + "." + p.Name, "unknown", $"Parámetro desconocido «{p.Name}»: no se acepta en silencio.");
                foreach (var required in schema["required"] as JsonArray ?? [])
                    if (!value.TryGetProperty((string)required!, out _)) Add(path + "." + (string)required!, "required", $"Falta el parámetro obligatorio «{(string)required!}».");
                foreach (var (name, sub) in properties)
                    if (value.TryGetProperty(name, out var child)) ValidateValue(sub!, child, path + "." + name, d, nodeId);
                return;
            case "array":
                if (value.ValueKind != JsonValueKind.Array) { Add(path, "type", "Debe ser una lista."); return; }
                var count = value.GetArrayLength();
                if (schema["minItems"] is JsonValue min && count < (int)min) Add(path, "minItems", $"Necesita al menos {(int)min} elementos.");
                if (schema["maxItems"] is JsonValue max && count > (int)max) Add(path, "maxItems", $"Admite como máximo {(int)max} elementos.");
                var index = 0;
                foreach (var item in value.EnumerateArray()) ValidateValue(schema["items"]!, item, $"{path}[{index++}]", d, nodeId);
                return;
            case "string":
                if (value.ValueKind != JsonValueKind.String) { Add(path, "type", "Debe ser texto."); return; }
                var text = value.GetString()!;
                if (schema["minLength"] is JsonValue minLength && text.Trim().Length < (int)minLength) Add(path, "minLength", $"Necesita al menos {(int)minLength} caracteres.");
                if (schema["maxLength"] is JsonValue maxLength && text.Length > (int)maxLength) Add(path, "maxLength", $"Admite como máximo {(int)maxLength} caracteres.");
                if (text.Any(char.IsControl)) Add(path, "control", "No admite caracteres de control.");
                if (schema["enum"] is JsonArray options && !options.Any(o => (string?)o == text))
                    Add(path, "enum", "Valor no permitido; opciones: " + string.Join(", ", options.Select(o => (string?)o)) + ".");
                return;
            case "integer" or "number":
                if (value.ValueKind != JsonValueKind.Number || type == "integer" && !value.TryGetInt64(out _)) { Add(path, "type", type == "integer" ? "Debe ser un número entero." : "Debe ser un número."); return; }
                var number = value.GetDouble();
                if (schema["minimum"] is JsonValue minimum && number < (double)minimum) Add(path, "minimum", $"Debe ser al menos {(double)minimum}.");
                if (schema["maximum"] is JsonValue maximum && number > (double)maximum) Add(path, "maximum", $"Debe ser como máximo {(double)maximum}.");
                return;
            case "boolean":
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) Add(path, "type", "Debe ser verdadero o falso.");
                return;
        }
    }

    private static (string Node, string Port)? Endpoint(string? text)
    {
        if (text is null) return null;
        var dot = text.LastIndexOf('.');
        return dot <= 0 || dot == text.Length - 1 ? null : (text[..dot], text[(dot + 1)..]);
    }

    /// <summary>Validación estructural completa. Devuelve el orden de ejecución si no hay diagnósticos.</summary>
    public static (List<FlowDiagnostic> Diagnostics, List<FlowNode> Order) Check(FlowDefinition? definition)
    {
        var d = new List<FlowDiagnostic>();
        if (definition is null) { d.Add(new("definition", "required", "Falta la definición del flujo.")); return (d, []); }
        var nodes = definition.Nodes ?? []; var connections = definition.Connections ?? [];
        if (nodes.Count is < 1 or > 30) d.Add(new("nodes", "count", "Un flujo tiene de 1 a 30 nodos."));
        if (connections.Count > 60) d.Add(new("connections", "count", "Un flujo admite como máximo 60 conexiones."));
        var byId = new Dictionary<string, (FlowNode Node, FlowNodeType Type)>(StringComparer.Ordinal);
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i]; var path = $"nodes[{i}]";
            if (node.Id is null || !IdPattern.IsMatch(node.Id)) { d.Add(new(path + ".id", "invalid", "Identificador inválido: 1-32 minúsculas, dígitos, guion o guion bajo.", node.Id)); continue; }
            if (byId.ContainsKey(node.Id)) { d.Add(new(path + ".id", "duplicate", $"El identificador «{node.Id}» está repetido.", node.Id)); continue; }
            var type = Types.SingleOrDefault(t => t.Type == node.Type);
            if (type is null) { d.Add(new(path + ".type", "unknown", $"Tipo de nodo desconocido «{node.Type}».", node.Id)); continue; }
            byId[node.Id] = (node, type);
            ValidateValue(JsonNode.Parse(type.Params.GetRawText())!, node.Params ?? JsonDocument.Parse("{}").RootElement.Clone(), path + ".params", d, node.Id);
            if (node.Ui is { } ui && (ui.X is not null and not (>= 0 and <= 4000) || ui.Y is not null and not (>= 0 and <= 4000)))
                d.Add(new(path + ".ui", "range", "La posición debe estar entre 0 y 4000.", node.Id));
        }
        // Raíz: debe existir, ser de tipo entrada y no tener entradas.
        var roots = byId.Values.Where(v => v.Type.Root).ToList();
        if (definition.Root is null || !byId.TryGetValue(definition.Root, out var root)) d.Add(new("root", "missing", "La raíz no apunta a un nodo existente."));
        else if (!root.Type.Root) d.Add(new("root", "type", $"La raíz «{definition.Root}» debe ser un nodo de entrada.", definition.Root));
        if (roots.Count > 1) foreach (var extra in roots.Where(r => r.Node.Id != definition.Root)) d.Add(new("root", "multiple", $"Sobra el nodo de entrada «{extra.Node.Id}»: solo hay una raíz.", extra.Node.Id));
        var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
        var edges = new List<(string From, string To)>();
        for (var i = 0; i < connections.Count; i++)
        {
            var c = connections[i]; var path = $"connections[{i}]";
            var from = Endpoint(c.From); var to = Endpoint(c.To);
            if (from is null || to is null) { d.Add(new(path, "format", "Cada conexión va de «nodo.puerto» a «nodo.puerto».", Connection: i)); continue; }
            if (!byId.TryGetValue(from.Value.Node, out var source)) { d.Add(new(path + ".from", "unknown", $"El nodo de origen «{from.Value.Node}» no existe.", Connection: i)); continue; }
            if (!byId.TryGetValue(to.Value.Node, out var target)) { d.Add(new(path + ".to", "unknown", $"El nodo de destino «{to.Value.Node}» no existe.", Connection: i)); continue; }
            var output = source.Type.Outputs.SingleOrDefault(p => p.Name == from.Value.Port);
            var input = target.Type.Inputs.SingleOrDefault(p => p.Name == to.Value.Port);
            if (output is null) { d.Add(new(path + ".from", "port", $"«{source.Type.Title}» no tiene la salida «{from.Value.Port}».", from.Value.Node, i)); continue; }
            if (input is null) { d.Add(new(path + ".to", "port", $"«{target.Type.Title}» no tiene la entrada «{to.Value.Port}».", to.Value.Node, i)); continue; }
            if (from.Value.Node == to.Value.Node) { d.Add(new(path, "self", "Un nodo no se conecta consigo mismo.", from.Value.Node, i)); continue; }
            if (output.Type != input.Type) { d.Add(new(path, "incompatible", $"Conexión incompatible: sale «{output.Type}» y la entrada espera «{input.Type}».", to.Value.Node, i)); continue; }
            if (!incoming.TryAdd(c.To!, c.From!)) { d.Add(new(path + ".to", "multiple", $"La entrada «{c.To}» ya está conectada.", to.Value.Node, i)); continue; }
            edges.Add((from.Value.Node, to.Value.Node));
        }
        if (definition.Root is { } rootId && edges.Any(e => e.To == rootId)) d.Add(new("root", "incoming", "La raíz no puede recibir conexiones.", rootId));
        foreach (var (id, (_, type)) in byId)
            foreach (var port in type.Inputs.Where(p => p.Required && !incoming.ContainsKey(id + "." + p.Name)))
                d.Add(new($"nodes[{nodes.FindIndex(n => n.Id == id)}].inputs.{port.Name}", "unconnected", $"La entrada obligatoria «{port.Name}» de «{id}» no está conectada.", id));
        // Orden topológico (Kahn) y ciclos.
        var indegree = byId.Keys.ToDictionary(k => k, k => edges.Count(e => e.To == k), StringComparer.Ordinal);
        var queue = new Queue<string>(indegree.Where(x => x.Value == 0).Select(x => x.Key).OrderBy(k => k == definition.Root ? 0 : 1).ThenBy(k => nodes.FindIndex(n => n.Id == k)));
        var order = new List<string>();
        while (queue.TryDequeue(out var next))
        {
            order.Add(next);
            foreach (var e in edges.Where(e => e.From == next)) if (--indegree[e.To] == 0) queue.Enqueue(e.To);
        }
        foreach (var cyclic in indegree.Where(x => x.Value > 0).Select(x => x.Key)) d.Add(new($"nodes[{nodes.FindIndex(n => n.Id == cyclic)}]", "cycle", $"«{cyclic}» forma parte de un ciclo.", cyclic));
        // Alcance desde la raíz y al menos una respuesta.
        if (definition.Root is { } start && byId.ContainsKey(start))
        {
            var reached = new HashSet<string>(StringComparer.Ordinal) { start }; var stack = new Stack<string>([start]);
            while (stack.TryPop(out var at)) foreach (var e in edges.Where(e => e.From == at)) if (reached.Add(e.To)) stack.Push(e.To);
            foreach (var id in byId.Keys.Where(k => !reached.Contains(k))) d.Add(new($"nodes[{nodes.FindIndex(n => n.Id == id)}]", "unreachable", $"«{id}» no es alcanzable desde la raíz.", id));
            if (!reached.Any(id => byId[id].Type.Type == "responder")) d.Add(new("nodes", "no_answer", "Ningún nodo «Responder» es alcanzable desde la raíz."));
        }
        return (d, d.Count == 0 ? order.Select(id => byId[id].Node).ToList() : []);
    }
}

internal sealed class FlowRun
{
    public required string Id { get; init; }
    public required string FlowId { get; init; }
    public required string Owner { get; init; }
    public required string RequestId { get; init; }
    public required string Question { get; init; }
    public required int Version { get; init; }
    public required int Attempt { get; init; }
    public required string DefinitionSha256 { get; init; }
    public DateTimeOffset CreatedUtc { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedUtc { get; set; }
    public string State { get; set; } = "Running";
    public object? Result { get; set; }
    public FlowFeedback? Pending { get; set; }
    public TaskCompletionSource<string>? Waiter { get; set; }
    public List<FlowEvent> Events { get; } = [];
    public List<string> CompletedStages { get; } = [];
    public HashSet<string> Answered { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Expired { get; } = new(StringComparer.Ordinal);
    public CancellationTokenSource Cancel { get; } = new();
    public object Gate { get; } = new();
    public static bool Terminal(string state) => state is "Completed" or "Failed" or "Cancelled" or "Expired";
}

internal sealed class FlowCatalog(string directory, LocalWorkbench workbench, SemaphoreSlim gate)
{
    public const int MaxFlows = 50, MaxRuns = 200;
    private readonly JsonStateFile<FlowState> _file = new(directory, "flows.json");
    private readonly ConcurrentDictionary<string, FlowRun> _runs = new(StringComparer.Ordinal);
    private readonly object _runsGate = new();
    private static readonly JsonSerializerOptions Line = new(JsonSerializerDefaults.Web);

    private static string CleanName(string? name)
    {
        Wire.Require(StudioHttp.PlainText(name, 1, 80), "El nombre debe tener 1-80 caracteres sin controles.");
        return name!.Trim();
    }

    private static int Index(FlowState s, string id) => s.Items.FindIndex(f => f.Id == id) is var i and >= 0 ? i : throw new KeyNotFoundException("Flujo inexistente.");

    private static object View(FlowRecord f) => new
    {
        f.Id, f.Name, f.Revision, draft = f.Draft, diagnostics = FlowSchema.Check(f.Draft).Diagnostics, versions = f.Versions.Select(v => new { v.Version, v.Sha256, v.PublishedBy, v.PublishedUtc }),
        published = f.Versions.LastOrDefault()?.Version, draftChanged = f.Versions.LastOrDefault()?.Sha256 != StudioHttp.Sha(f.Draft), f.CreatedBy, f.CreatedUtc, f.UpdatedUtc
    };

    public object List(bool admin) => _file.Read(s => new
    {
        items = s.Items.Where(f => admin || f.Versions.Count > 0).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => admin ? View(f) : new { f.Id, f.Name, published = f.Versions.Last().Version }).ToList()
    });

    public object? Get(string id, bool admin) => _file.Read(s => s.Items.SingleOrDefault(f => f.Id == id) is { } f
        ? admin ? View(f) : f.Versions.LastOrDefault() is { } v ? new { f.Id, f.Name, published = v.Version, definition = v.Definition } : null
        : null);

    public object Create(FlowCreateInput input, string actor) => _file.Use(s =>
    {
        var name = CleanName(input.Name);
        Wire.Require(s.Items.Count < MaxFlows, $"Hay {MaxFlows} flujos.");
        if (s.Items.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new StudioException(409, "Ya existe un flujo con ese nombre.", code: "duplicate");
        var now = DateTimeOffset.UtcNow;
        var flow = new FlowRecord(StudioHttp.NewId(), name, 1, input.Definition ?? FlowSchema.Template(), [], actor, now, now);
        s.Items.Add(flow);
        return (View(flow), true);
    });

    public object Update(string id, FlowUpdateInput input) => _file.Use(s =>
    {
        var i = Index(s, id); var f = s.Items[i];
        StudioHttp.Expect(f.Revision, input.ExpectedRevision, "El flujo");
        var name = input.Name is null ? f.Name : CleanName(input.Name);
        if (s.Items.Any(x => x.Id != id && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new StudioException(409, "Ya existe un flujo con ese nombre.", code: "duplicate");
        var next = f with { Name = name, Draft = input.Definition ?? f.Draft, Revision = f.Revision + 1, UpdatedUtc = DateTimeOffset.UtcNow };
        s.Items[i] = next;
        return (View(next), true);
    });

    public object Publish(string id, long? expected, string actor) => _file.Use(s =>
    {
        var i = Index(s, id); var f = s.Items[i];
        StudioHttp.Expect(f.Revision, expected, "El flujo");
        var diagnostics = FlowSchema.Check(f.Draft).Diagnostics;
        if (diagnostics.Count > 0) throw new StudioException(409, "El flujo tiene errores y no se publica.", new { diagnostics }, "invalid");
        var sha = StudioHttp.Sha(f.Draft);
        if (f.Versions.LastOrDefault()?.Sha256 == sha) throw new StudioException(409, "La versión publicada ya es este borrador.", code: "unchanged");
        var now = DateTimeOffset.UtcNow;
        var next = f with { Versions = [.. f.Versions, new(f.Versions.Count + 1, f.Draft, sha, actor, now)], Revision = f.Revision + 1, UpdatedUtc = now };
        s.Items[i] = next;
        return (View(next), true);
    });

    // ---- Ejecución de prueba ----

    private static void Emit(FlowRun run, string kind, string? nodeId, string message, object? data = null)
    {
        lock (run.Gate) run.Events.Add(new(run.Events.Count + 1, DateTimeOffset.UtcNow, kind, nodeId, message, data));
    }

    private static void Finish(FlowRun run, string state, string kind, string message, object? data = null)
    {
        lock (run.Gate)
        {
            if (FlowRun.Terminal(run.State)) return;
            run.State = state; run.FinishedUtc = DateTimeOffset.UtcNow; run.Pending = null; run.Waiter = null;
            run.Events.Add(new(run.Events.Count + 1, DateTimeOffset.UtcNow, kind, null, message, data ?? new { completedStages = run.CompletedStages.ToList() }));
        }
    }

    public FlowRun? FindRun(string runId, string owner, bool admin) => _runs.TryGetValue(runId, out var run) && (admin || run.Owner == owner) ? run : null;

    public object RunView(FlowRun r)
    {
        lock (r.Gate) return new
        {
            r.Id, r.FlowId, r.Version, draft = r.Version == 0, r.Attempt, r.RequestId, r.Question, r.State, terminal = FlowRun.Terminal(r.State), lastSeq = r.Events.Count,
            completedStages = r.CompletedStages.ToList(), pending = r.Pending, result = r.Result, r.DefinitionSha256, r.CreatedUtc, r.FinishedUtc,
            recovery = FlowRun.Terminal(r.State) ? "El resultado queda en GET /api/flows/runs/" + r.Id + " mientras el servidor siga en marcha."
                : "Sigue en el servidor: reconecta a los eventos desde lastSeq o consulta el estado; no repitas la prueba."
        };
    }

    public (FlowRun Run, bool Replayed) Start(string flowId, FlowRunInput input, string owner, bool admin)
    {
        Wire.Require(QuerySessionStore.ValidRequestId(input.RequestId), "requestId debe tener 16-64 letras, dígitos, guion o guion bajo.");
        var question = (input.Question ?? "").Trim();
        Wire.Require(question.Length is >= 1 and <= QuerySessionStore.MaxQuestion, $"La pregunta debe tener 1-{QuerySessionStore.MaxQuestion} caracteres.");
        if (input.Draft && !admin) throw new StudioException(403, "Solo un administrador prueba borradores.");
        var flow = _file.Read(s => s.Items.SingleOrDefault(f => f.Id == flowId)) ?? throw new KeyNotFoundException("Flujo inexistente.");
        lock (_runsGate)
        {
            if (_runs.Values.SingleOrDefault(r => r.Owner == owner && r.RequestId == input.RequestId) is { } existing)
            {
                if (existing.Question != question || existing.FlowId != flowId) throw new StudioException(409, "Ese requestId ya se usó con otra prueba.", code: "request_reused");
                return (existing, true);
            }
            var (definition, version) = input.Draft ? (flow.Draft, 0)
                : flow.Versions.LastOrDefault() is { } v ? (v.Definition, v.Version) : throw new StudioException(409, "El flujo no tiene versión publicada; prueba el borrador.", code: "unpublished");
            var (diagnostics, order) = FlowSchema.Check(definition);
            if (diagnostics.Count > 0) throw new StudioException(409, "El flujo tiene errores; corrígelos antes de probarlo.", new { diagnostics }, "invalid");
            var run = new FlowRun
            {
                Id = StudioHttp.NewId(), FlowId = flowId, Owner = owner, RequestId = input.RequestId!, Question = question, Version = version,
                Attempt = _runs.Values.Count(r => r.Owner == owner && r.FlowId == flowId && r.Question == question) + 1, DefinitionSha256 = StudioHttp.Sha(definition)
            };
            foreach (var old in _runs.Values.Where(r => FlowRun.Terminal(r.State)).OrderBy(r => r.CreatedUtc).Take(Math.Max(0, _runs.Count + 1 - MaxRuns)).ToList())
                _runs.TryRemove(old.Id, out _);
            _runs[run.Id] = run;
            Emit(run, "run-started", null, version == 0 ? "Prueba del borrador iniciada." : $"Prueba de la versión {version} iniciada.", new { run.Attempt, run.RequestId });
            _ = Task.Run(() => ExecuteAsync(run, definition, order));
            return (run, false);
        }
    }

    private static T? Param<T>(FlowNode node, string name)
    {
        if (node.Params is not { ValueKind: JsonValueKind.Object } p || !p.TryGetProperty(name, out var value)) return default;
        return value.Deserialize<T>(Line);
    }

    private async Task ExecuteAsync(FlowRun run, FlowDefinition definition, List<FlowNode> order)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var incoming = (definition.Connections ?? []).ToDictionary(c => c.To!, c => c.From!, StringComparer.Ordinal);
        var token = run.Cancel.Token;
        FlowNode? current = null;
        try
        {
            foreach (var node in order)
            {
                token.ThrowIfCancellationRequested();
                current = node;
                object? In(string port) => incoming.TryGetValue(node.Id + "." + port, out var from) && values.TryGetValue(from, out var v) ? v : null;
                var type = FlowSchema.Types.Single(t => t.Type == node.Type);
                Emit(run, "stage-started", node.Id, type.Title);
                object? data = null;
                switch (node.Type)
                {
                    case "entrada":
                        values[node.Id + ".pregunta"] = run.Question;
                        data = new { question = run.Question };
                        break;
                    case "buscar":
                    {
                        var mode = Param<string>(node, "modo")!; var topK = Param<int?>(node, "topK");
                        var windows = node.Params!.Value.TryGetProperty("ventanas", out var w) ? w : (JsonElement?)null;
                        int? lexical = windows?.TryGetProperty("lexica", out var l) == true ? l.GetInt32() : null;
                        int? vector = windows?.TryGetProperty("vectorial", out var vv) == true ? vv.GetInt32() : null;
                        Wire.Require(workbench.LibraryId is not null, "Esta Web no sirve una biblioteca: «Buscar» no tiene dónde buscar.");
                        Wire.Require(mode == "lexical" && topK is null && lexical is null && vector is null || workbench.EmbeddingsConfiguration is not null,
                            "Esta búsqueda necesita el perfil de embeddings del servidor, que no está configurado.");
                        await gate.WaitAsync(token);
                        SearchResult result;
                        try { result = await workbench.SearchWithSourcePagesAsync(new SearchInput((string)In("pregunta")!, mode, null, TopK: topK, LexicalWindow: lexical, VectorWindow: vector), token); }
                        finally { gate.Release(); }
                        var evidence = result.Citations.Select(c => new FlowEvidence(c.Id, c.UnitPath, c.Page, c.Text.Length > 500 ? c.Text[..500] : c.Text)).ToList();
                        values[node.Id + ".evidencias"] = evidence;
                        data = new { count = evidence.Count, status = result.Status, evidence = evidence.Take(5) };
                        break;
                    }
                    case "filtrar":
                    {
                        var evidence = (List<FlowEvidence>)In("evidencias")!;
                        var contains = Param<List<string>>(node, "rutaContiene") ?? [];
                        var kept = evidence.Where(e => contains.Count == 0 || contains.Any(t => e.UnitPath.Contains(t, StringComparison.OrdinalIgnoreCase)))
                            .Take(Param<int>(node, "maxResultados")).ToList();
                        values[node.Id + ".evidencias"] = kept;
                        data = new { before = evidence.Count, after = kept.Count };
                        break;
                    }
                    case "solicitar":
                    {
                        var evidence = (List<FlowEvidence>)In("evidencias")!;
                        var answer = await AwaitFeedbackAsync(run, node, token);
                        if (answer is null) return; // caducó: la ejecución ya quedó cerrada con su desenlace
                        values[node.Id + ".evidencias"] = evidence;
                        values[node.Id + ".dato"] = answer;
                        data = new { value = answer };
                        break;
                    }
                    case "responder":
                    {
                        var evidence = (List<FlowEvidence>)In("evidencias")!;
                        var extra = In("dato") as string;
                        var cited = evidence.Take(Param<int?>(node, "maxCitas") ?? 3).ToList();
                        var format = Param<string>(node, "formato")!;
                        var text = cited.Count == 0 ? "" : format == "lista"
                            ? string.Join("\n", cited.Select((e, i) => $"[{i + 1}] {e.UnitPath}{(e.Page is { } p ? " (pág. " + p + ")" : "")}"))
                            : string.Join("\n\n", cited.Select((e, i) => $"[{i + 1}] {e.Text}"));
                        if (extra is not null) text += (text.Length > 0 ? "\n\n" : "") + "Dato aportado en la prueba: " + extra;
                        lock (run.Gate) run.Result = new
                        {
                            nodeId = node.Id, format, status = cited.Count == 0 ? "InsufficientEvidence" : "Answered", text, citations = cited, providedValue = extra,
                            notice = "Respuesta extractiva: reproduce pasajes citados; no interviene un modelo de generación."
                        };
                        data = new { citations = cited.Count, status = cited.Count == 0 ? "InsufficientEvidence" : "Answered" };
                        break;
                    }
                }
                lock (run.Gate) run.CompletedStages.Add(node.Id!);
                Emit(run, "stage-completed", node.Id, type.Title, data);
            }
            Finish(run, "Completed", "run-completed", "Flujo terminado.");
        }
        catch (OperationCanceledException) when (run.Cancel.IsCancellationRequested)
        {
            Finish(run, "Cancelled", "run-cancelled", "Cancelación confirmada por el servidor. Las etapas completadas conservan su resultado y no se revierten.");
        }
        catch (Exception error)
        {
            Emit(run, "stage-failed", current?.Id, error.Message);
            Finish(run, "Failed", "run-failed", "La prueba falló en «" + current?.Id + "»: " + error.Message);
        }
    }

    private static async Task<string?> AwaitFeedbackAsync(FlowRun run, FlowNode node, CancellationToken token)
    {
        var seconds = Param<int?>(node, "caducidadSegundos") ?? 300;
        var shape = node.Params!.Value.GetProperty("respuesta");
        var kind = shape.GetProperty("tipo").GetString()!;
        var options = shape.TryGetProperty("opciones", out var o) ? o.Deserialize<List<string>>(Line)! : kind == "si-no" ? ["si", "no"] : [];
        var feedback = new FlowFeedback(StudioHttp.NewId(), node.Id!, Param<string>(node, "pregunta")!, kind, options, DateTimeOffset.UtcNow.AddSeconds(seconds));
        var waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (run.Gate) { run.Pending = feedback; run.Waiter = waiter; run.State = "WaitingForInput"; }
        Emit(run, "feedback-requested", node.Id, feedback.Prompt, feedback);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var value = await waiter.Task.WaitAsync(timeout.Token);
            lock (run.Gate) run.State = "Running";
            Emit(run, "feedback-received", node.Id, "Dato recibido.", new { feedback.FeedbackId, value });
            return value;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            lock (run.Gate) { run.Expired.Add(feedback.FeedbackId); }
            Emit(run, "feedback-expired", node.Id, "La solicitud de dato caducó sin respuesta.", new { feedback.FeedbackId, feedback.ExpiresUtc });
            Finish(run, "Expired", "run-expired",
                "La ejecución se cerró por abandono: nadie respondió a tiempo. No se repitieron etapas ni se revirtieron efectos; las completadas conservan su resultado.");
            return null;
        }
    }

    public (int Status, object Body) Feedback(FlowRun run, FlowFeedbackInput input)
    {
        lock (run.Gate)
        {
            var id = input.FeedbackId ?? "";
            if (run.Answered.Contains(id)) return (409, new { error = "Esa solicitud ya se respondió; un segundo envío no se aplica.", code = "duplicate" });
            if (run.Expired.Contains(id)) return (410, new { error = "La solicitud caducó; la ejecución terminó con estado Expired.", code = "expired", state = run.State });
            if (run.Pending is not { } pending || pending.FeedbackId != id)
                return (409, new { error = "El dato no corresponde a la solicitud pendiente de esta ejecución.", code = "not_pending", state = run.State });
            if (DateTimeOffset.UtcNow >= pending.ExpiresUtc) return (410, new { error = "La solicitud acaba de caducar.", code = "expired", state = run.State });
            var value = (input.Value ?? "").Trim();
            var problem = pending.Kind switch
            {
                "texto" => value.Length is >= 1 and <= 500 && !value.Any(char.IsControl) ? null : "Escribe de 1 a 500 caracteres sin controles.",
                _ => pending.Options.Contains(value, StringComparer.Ordinal) ? null : "Elige una de las opciones: " + string.Join(", ", pending.Options) + "."
            };
            if (problem is not null) return (400, new { error = problem, code = "validation", pending });
            run.Answered.Add(id);
            run.Pending = null;
            run.Waiter!.TrySetResult(value);
            return (200, new { accepted = id, notice = "Dato aceptado; la ejecución continúa." });
        }
    }

    public async Task<(int Status, object Body)> CancelAsync(FlowRun run)
    {
        lock (run.Gate)
            if (FlowRun.Terminal(run.State))
                return (409, new { error = $"La ejecución ya había terminado (estado {run.State}) antes de cancelarse.", code = "finished", state = run.State });
        run.Cancel.Cancel();
        for (var i = 0; i < 50; i++)
        {
            lock (run.Gate) if (FlowRun.Terminal(run.State)) break;
            await Task.Delay(100);
        }
        lock (run.Gate)
            return (200, new { state = run.State, confirmed = run.State == "Cancelled",
                notice = run.State == "Cancelled" ? "Cancelación confirmada por el servidor." : FlowRun.Terminal(run.State) ? "La ejecución terminó antes de cancelarse." : "Cancelación solicitada; aún no confirmada." });
    }

    /// <summary>Transmite los eventos en NDJSON desde «after». Termina con el evento final, al cortar el cliente o al vencer la ventana.</summary>
    public static async Task StreamAsync(FlowRun run, int after, int? maxEvents, HttpContext http)
    {
        http.Response.ContentType = "application/x-ndjson; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        var seq = Math.Max(0, after); var sent = 0; var until = DateTimeOffset.UtcNow.AddSeconds(50);
        try
        {
            while (!http.RequestAborted.IsCancellationRequested)
            {
                FlowEvent[] batch; bool terminal;
                lock (run.Gate) { batch = run.Events.Skip(seq).ToArray(); terminal = FlowRun.Terminal(run.State); }
                foreach (var e in batch)
                {
                    await http.Response.WriteAsync(JsonSerializer.Serialize(e, Line) + "\n", http.RequestAborted);
                    seq = e.Seq;
                    // Corte deliberado para comprobar la reconexión: el cliente no debe tomarlo como final.
                    if (maxEvents is { } max && ++sent >= max) { await http.Response.Body.FlushAsync(http.RequestAborted); return; }
                }
                await http.Response.Body.FlushAsync(http.RequestAborted);
                if (terminal || DateTimeOffset.UtcNow > until) return;
                await Task.Delay(100, http.RequestAborted);
            }
        }
        catch (OperationCanceledException) { }
    }
}

internal static class FlowEndpoints
{
    public static void Map(WebApplication app, FlowCatalog flows, string authority, Func<HttpContext, bool> isAdmin)
    {
        IResult Forbidden() => Results.Json(new { error = "Solo un administrador edita flujos." }, statusCode: 403);
        IResult Missing() => Results.NotFound(new { error = "Ejecución inexistente o ajena." });
        app.MapGet("/api/flows/node-types", () => Results.Text(FlowSchema.RegistryJson, "application/json; charset=utf-8"));
        app.MapGet("/api/flows", (HttpContext http) => Results.Ok(flows.List(isAdmin(http))));
        app.MapGet("/api/flows/{id}", (string id, HttpContext http) => StudioHttp.Get(() => flows.Get(id, isAdmin(http))));
        app.MapPost("/api/flows/validate", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<FlowValidateInput>(http, authority, input =>
            Results.Ok(new { diagnostics = FlowSchema.Check(input.Definition).Diagnostics }))));
        app.MapPost("/api/flows/create", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<FlowCreateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(flows.Create(input, RequestIdentity.Author(http))) : Forbidden())));
        app.MapPost("/api/flows/{id}/update", (string id, HttpContext http) => StudioHttp.Post<FlowUpdateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(flows.Update(id, input)) : Forbidden()));
        app.MapPost("/api/flows/{id}/publish", (string id, HttpContext http) => StudioHttp.Post<AgentRevisionInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(flows.Publish(id, input.ExpectedRevision, RequestIdentity.Author(http))) : Forbidden()));
        app.MapPost("/api/flows/{id}/runs", (string id, HttpContext http) => StudioHttp.Post<FlowRunInput>(http, authority, input =>
        {
            var (run, replayed) = flows.Start(id, input, RequestIdentity.Author(http), isAdmin(http));
            return Results.Ok(new { run = flows.RunView(run), replayed });
        }));
        app.MapGet("/api/flows/runs/{runId}", (string runId, HttpContext http) =>
            flows.FindRun(runId, RequestIdentity.Author(http), isAdmin(http)) is { } run ? Results.Ok(flows.RunView(run)) : Missing());
        app.MapGet("/api/flows/runs/{runId}/events", async (string runId, int? after, int? maxEvents, HttpContext http) =>
        {
            if (flows.FindRun(runId, RequestIdentity.Author(http), isAdmin(http)) is not { } run) return Missing();
            if (maxEvents is not null and not (>= 1 and <= 1000)) return Results.BadRequest(new { error = "maxEvents debe estar entre 1 y 1000." });
            await FlowCatalog.StreamAsync(run, after ?? 0, maxEvents, http);
            return Results.Empty;
        });
        app.MapPost("/api/flows/runs/{runId}/cancel", (string runId, HttpContext http) => StudioHttp.Post<FlowEmptyInput>(http, authority, async _ =>
        {
            if (flows.FindRun(runId, RequestIdentity.Author(http), isAdmin(http)) is not { } run) return Missing();
            var (status, body) = await flows.CancelAsync(run);
            return Results.Json(body, statusCode: status);
        }));
        app.MapPost("/api/flows/runs/{runId}/feedback", (string runId, HttpContext http) => StudioHttp.Post<FlowFeedbackInput>(http, authority, input =>
        {
            // Una ejecución ajena se comporta como inexistente: el dato de otra sesión nunca se aplica.
            if (flows.FindRun(runId, RequestIdentity.Author(http), false) is not { } run) return Missing();
            var (status, body) = flows.Feedback(run, input);
            return Results.Json(body, statusCode: status);
        }));
    }
}
