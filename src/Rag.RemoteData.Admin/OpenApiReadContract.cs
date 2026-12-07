using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public sealed record HttpApiParameter(string Name, string Location, ParameterKind Kind, int MaxLength, long? Minimum, long? Maximum);
public sealed record HttpApiField(string Name, string Type, bool Required, bool Nullable, int MaxLength);
public sealed record HttpApiReadOperation(string Id, string Path, string Label, List<HttpApiParameter> Parameters, bool Array, List<HttpApiField> Fields);
public sealed record HttpApiExcludedOperation(string Method, string Path, string Reason);
public sealed record HttpApiContract(string DocumentSha256, string OpenApiVersion, List<HttpApiReadOperation> Reads, List<HttpApiExcludedOperation> Excluded);

/// <summary>Offline, deliberately bounded subset; descriptions/examples/servers never confer execution authority.</summary>
public static class OpenApiReadContract
{
    public const int MaxDocumentBytes = 256 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 24, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string Hash<T>(T value) => Hash(JsonSerializer.Serialize(value, Json));
    internal static bool Name(string s) => Regex.IsMatch(s, "^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);
    internal static void Require(bool condition, string code) { if (!condition) throw new ArgumentException(code); }

    public static HttpApiContract Parse(string text)
    {
        Require(Encoding.UTF8.GetByteCount(text) is > 0 and <= MaxDocumentBytes, "OpenAPI: tamaño no admitido.");
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 24 });
        CheckJson(doc.RootElement, rejectRemoteReferences: true);
        var root = doc.RootElement;
        var version = root.GetProperty("openapi").GetString() ?? "";
        Require(Regex.IsMatch(version, "^3\\.[01]\\.[0-9]{1,2}$"), "OpenAPI: se admite JSON 3.0/3.1.");
        var paths = root.GetProperty("paths"); Require(paths.ValueKind == JsonValueKind.Object && paths.EnumerateObject().Count() is > 0 and <= 32, "OpenAPI: límite de rutas.");
        var reads = new List<HttpApiReadOperation>(); var excluded = new List<HttpApiExcludedOperation>();
        foreach (var path in paths.EnumerateObject())
        {
            Require(ValidPath(path.Name), "OpenAPI: ruta no admitida.");
            Require(path.Value.ValueKind == JsonValueKind.Object, "OpenAPI: ruta inválida.");
            foreach (var method in path.Value.EnumerateObject().Where(p => new[] { "get", "post", "put", "patch", "delete", "head", "options", "trace" }.Contains(p.Name)))
            {
                Require(reads.Count + excluded.Count < 64, "OpenAPI: límite de operaciones.");
                if (method.Name != "get") { excluded.Add(new(method.Name.ToUpperInvariant(), path.Name, "Sólo GET candidato; requiere aprobación de lectura.")); continue; }
                try { reads.Add(Read(root, path.Name, path.Value, method.Value)); }
                catch (ArgumentException e) { excluded.Add(new("GET", path.Name, e.Message)); }
                catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
                { excluded.Add(new("GET", path.Name, "Forma de parámetros o respuesta no soportada.")); }
            }
        }
        return new(Hash(text), version, reads, excluded);
    }

    internal static bool ValidPath(string s) => s.Length is > 0 and <= 512 && s.StartsWith('/') && !s.StartsWith("//", StringComparison.Ordinal)
        && s.Split('/').Length <= 17 && s.Split('/').Skip(1).All(x => x.Length > 0 && x is not ("." or "..")
            && (Regex.IsMatch(x, "^[A-Za-z0-9._-]+$") || x.StartsWith('{') && x.EndsWith('}') && Name(x[1..^1])));

    private static HttpApiReadOperation Read(JsonElement root, string path, JsonElement item, JsonElement op)
    {
        Require(!item.TryGetProperty("$ref", out _), "Referencia de ruta no soportada.");
        Require(!op.TryGetProperty("requestBody", out _) && !op.TryGetProperty("callbacks", out _), "Cuerpo/callback no soportado.");
        var security = op.TryGetProperty("security", out var ownSecurity) ? ownSecurity : root.TryGetProperty("security", out var globalSecurity) ? globalSecurity : default;
        Require(security.ValueKind == JsonValueKind.Undefined || security.ValueKind == JsonValueKind.Array && security.GetArrayLength() == 0, "Autenticación remota pendiente de configuración soportada; no aprobar.");
        var parameters = new Dictionary<(string, string), HttpApiParameter>();
        foreach (var owner in new[] { item, op })
        {
            if (!owner.TryGetProperty("parameters", out var ps)) continue;
            Require(ps.ValueKind == JsonValueKind.Array && ps.GetArrayLength() <= 8, "Límite de parámetros.");
            var seen = new HashSet<(string, string)>();
            foreach (var entry in ps.EnumerateArray())
            {
                var p = Resolve(root, entry, "parameters"); var name = p.GetProperty("name").GetString()!; var location = p.GetProperty("in").GetString()!;
                Require(Name(name) && location is "path" or "query" && seen.Add((name, location)), "Parámetro no soportado o duplicado.");
                Require(p.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True, "Este corte requiere parámetros obligatorios explícitos.");
                Require(!p.TryGetProperty("style", out var style) || style.GetString() == (location == "path" ? "simple" : "form"), "Estilo de parámetro no soportado.");
                Require(!p.TryGetProperty("allowReserved", out var reserved) || reserved.ValueKind == JsonValueKind.False, "allowReserved no soportado.");
                var schema = Resolve(root, p.GetProperty("schema"), "schemas"); SimpleSchema(schema);
                var type = schema.GetProperty("type").GetString();
                var kind = type switch { "string" => ParameterKind.Text, "integer" => ParameterKind.Integer, "boolean" => ParameterKind.Boolean, _ => throw new ArgumentException("Tipo de parámetro no soportado.") };
                Require(!schema.TryGetProperty("nullable", out var pn) || pn.ValueKind == JsonValueKind.False, "Parámetro nullable no soportado.");
                Require(kind == ParameterKind.Text || !schema.TryGetProperty("maxLength", out _), "Restricción de parámetro no soportada.");
                Require(kind == ParameterKind.Integer || !schema.TryGetProperty("minimum", out _) && !schema.TryGetProperty("maximum", out _), "Restricción de parámetro no soportada.");
                var length = schema.TryGetProperty("maxLength", out var ml) ? ml.GetInt32() : 128;
                Require(length is > 0 and <= 256, "Límite de texto no soportado.");
                long? min = schema.TryGetProperty("minimum", out var mn) ? mn.GetInt64() : null, max = schema.TryGetProperty("maximum", out var mx) ? mx.GetInt64() : null;
                Require(min is null || max is null || min <= max, "Rango inválido.");
                parameters[(name, location)] = new(name, location, kind, length, min, max);
            }
        }
        Require(parameters.Count <= 8 && parameters.Values.Select(x => x.Name).Distinct().Count() == parameters.Count, "Parámetros homónimos no soportados.");
        var slots = path.Split('/').Where(x => x.StartsWith('{')).Select(x => x[1..^1]).ToList();
        Require(slots.Distinct().Count() == slots.Count && slots.ToHashSet().SetEquals(parameters.Values.Where(x => x.Location == "path").Select(x => x.Name)), "Plantilla y parámetros path no coinciden.");
        var response = op.GetProperty("responses").GetProperty("200");
        Require(!response.TryGetProperty("$ref", out _), "Referencia de respuesta no soportada.");
        var schemaResponse = Resolve(root, response.GetProperty("content").GetProperty("application/json").GetProperty("schema"), "schemas");
        var array = schemaResponse.GetProperty("type").GetString() == "array";
        if (array) { Require(schemaResponse.EnumerateObject().All(p => new[] { "type", "items", "title", "description", "example", "examples" }.Contains(p.Name)), "Restricción de array no soportada."); schemaResponse = Resolve(root, schemaResponse.GetProperty("items"), "schemas"); }
        Require(schemaResponse.GetProperty("type").GetString() == "object", "Respuesta debe ser objeto plano o array de objetos.");
        Require(schemaResponse.EnumerateObject().All(p => new[] { "type", "properties", "required", "additionalProperties", "title", "description", "example", "examples" }.Contains(p.Name)), "Restricción de objeto no soportada.");
        Require(!schemaResponse.TryGetProperty("additionalProperties", out var ap) || ap.ValueKind == JsonValueKind.False, "Propiedades adicionales no soportadas.");
        var props = schemaResponse.GetProperty("properties"); Require(props.ValueKind == JsonValueKind.Object && props.EnumerateObject().Count() is > 0 and <= 16, "Límite de campos.");
        var requiredFields = schemaResponse.TryGetProperty("required", out var rf) ? rf.EnumerateArray().Select(x => x.GetString()!).ToHashSet() : new HashSet<string>();
        var fields = new List<HttpApiField>();
        foreach (var property in props.EnumerateObject())
        {
            Require(Name(property.Name), "Nombre de campo no soportado."); var field = Resolve(root, property.Value, "schemas"); SimpleSchema(field);
            var type = field.GetProperty("type").GetString()!; Require(type is "string" or "integer" or "number" or "boolean", "Campo no escalar.");
            Require(!field.TryGetProperty("minimum", out _) && !field.TryGetProperty("maximum", out _) && (type == "string" || !field.TryGetProperty("maxLength", out _)), "Restricción de campo no soportada.");
            var length = field.TryGetProperty("maxLength", out var ml) ? ml.GetInt32() : 2048; Require(length is > 0 and <= 4096, "Límite de campo no soportado.");
            fields.Add(new(property.Name, type, requiredFields.Contains(property.Name), field.TryGetProperty("nullable", out var nullable) && nullable.ValueKind == JsonValueKind.True, length));
        }
        Require(requiredFields.IsSubsetOf(fields.Select(x => x.Name).ToHashSet()), "Campo requerido sin definición.");
        var id = "read." + Hash(path)[..24];
        var label = op.TryGetProperty("operationId", out var labelNode) && labelNode.ValueKind == JsonValueKind.String && Name(labelNode.GetString()!) ? labelNode.GetString()! : "GET " + path;
        return new(id, path, label, parameters.Values.OrderBy(x => x.Name, StringComparer.Ordinal).ToList(), array, fields.OrderBy(x => x.Name, StringComparer.Ordinal).ToList());
    }

    private static void SimpleSchema(JsonElement schema)
    {
        Require(schema.ValueKind == JsonValueKind.Object, "Esquema no soportado.");
        var allowed = new[] { "type", "description", "title", "example", "examples", "deprecated", "maxLength", "minimum", "maximum", "nullable" };
        Require(schema.EnumerateObject().All(p => allowed.Contains(p.Name)), "Restricción de esquema no soportada; no se ignora.");
    }
    private static JsonElement Resolve(JsonElement root, JsonElement element, string category)
    {
        var visited = new HashSet<string>();
        for (var depth = 0; element.TryGetProperty("$ref", out var r); depth++)
        {
            var reference = r.GetString()!; var prefix = "#/components/" + category + "/";
            Require(depth < 8 && element.EnumerateObject().Count() == 1 && reference.StartsWith(prefix, StringComparison.Ordinal) && Name(reference[prefix.Length..]) && visited.Add(reference), "Referencia local no soportada o cíclica.");
            element = root.GetProperty("components").GetProperty(category).GetProperty(reference[prefix.Length..]);
        }
        return element;
    }
    internal static void CheckJson(JsonElement element, bool rejectRemoteReferences)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
            {
                Require(names.Add(p.Name), "JSON con propiedades duplicadas.");
                if (rejectRemoteReferences && p.Name == "$ref") Require(p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.StartsWith("#/components/", StringComparison.Ordinal), "Referencias remotas no admitidas.");
                CheckJson(p.Value, rejectRemoteReferences);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var x in element.EnumerateArray()) CheckJson(x, rejectRemoteReferences);
    }
}
