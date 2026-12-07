using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;

namespace Rag.Web;

internal sealed record LoyaltyPeriodParameters(string Network, string Subject, string Start, string End);
internal sealed record LoyaltyPeriodFields(string Network, string Subject, string Start, string End, string DataCut, string Complete, string PointsKnown, string Points, string LastOrderKnown, string LastOrderDate);
internal sealed record LoyaltyPeriodMapping(string SourceId, long SourceRevision, string CatalogVersion, string OperationId, LoyaltyPeriodParameters Parameters, LoyaltyPeriodFields Fields);
internal sealed record LoyaltyPeriodConfiguration(string Version, bool SyntheticOnly, string ScopeFile, LoyaltyPeriodMapping Mapping);
internal sealed record LoyaltyPeriodGrant(string Id, string PrincipalSid, string Network, string Subject, string Label, string Permission, bool Enabled, DateTimeOffset ExpiresUtc);
internal sealed record LoyaltyPeriodScopes(string Version, long Revision, List<LoyaltyPeriodGrant> Grants);
internal sealed record LoyaltyPeriodInput(string GrantId, string ScopeSha256, string MappingSha256, string Start, string End);
internal sealed record LoyaltyPeriodValue(string State, long? Points, string? Date);
internal sealed record LoyaltyPeriodProof(string SourceId, string OperationId, long Revision, string CatalogVersion, string ContractSha256, string ResponseSha256, string DataCut, DateTimeOffset RetrievedUtc);
internal sealed record LoyaltyPeriodAnswer(string State, bool Synthetic, string Message, LoyaltyPeriodValue Points, LoyaltyPeriodValue LastEligibleOrder, LoyaltyPeriodProof Source);
internal sealed class LoyaltyPeriodDeniedException : Exception { }

/// <summary>Opt-in demonstration only. No name resolution, inference or client-selected provider/query/network.</summary>
internal sealed class LoyaltyPeriodQuery
{
    internal const string Permission = "loyalty.period.read";
    internal const string Rules = "Demostración ficticia: puntos ganados entre ambas fechas inclusive (UTC); último pedido pagado y no cancelado dentro del mismo periodo. El pedido no explica por sí mismo los puntos.";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 16, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private readonly HttpApiReadService _http;
    private readonly LoyaltyPeriodConfiguration _config;
    internal string MappingSha256 { get; }

    internal LoyaltyPeriodQuery(HttpApiReadService http, LoyaltyPeriodConfiguration configuration)
    {
        Require(configuration.Version == "loyalty-http-demo/1" && configuration.SyntheticOnly && Path.IsPathFullyQualified(configuration.ScopeFile), "Configuración de demostración no válida.");
        _http = http; _config = JsonSerializer.Deserialize<LoyaltyPeriodConfiguration>(JsonSerializer.Serialize(configuration, Json), Json)!;
        MappingSha256 = Hash(JsonSerializer.SerializeToUtf8Bytes(_config, Json));
        _ = Scope(); _ = Catalog();
    }
    internal static LoyaltyPeriodQuery Open(HttpApiReadService http, string file) => new(http, Read<LoyaltyPeriodConfiguration>(file).Value);
    private static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition, string message) { if (!condition) throw new ArgumentException(message); }
    private static bool Name(string? value) => value is not null && Regex.IsMatch(value, "^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static (T Value, string Sha) Read<T>(string file)
    {
        var path = Path.GetFullPath(file);
        for (var p = new FileInfo(path).Directory; p is not null; p = p.Parent) Require((p.Attributes & FileAttributes.ReparsePoint) == 0, "Ruta de configuración no admitida.");
        Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 && new FileInfo(path).Length is > 0 and <= 65536, "Configuración ausente o fuera de límite.");
        var bytes = File.ReadAllBytes(path); using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        void Unique(JsonElement e) { if (e.ValueKind == JsonValueKind.Object) { var keys = new HashSet<string>(); foreach (var p in e.EnumerateObject()) { Require(keys.Add(p.Name), "Propiedad duplicada."); Unique(p.Value); } } else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Unique(x); }
        Unique(doc.RootElement);
        return (JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new ArgumentException("Configuración vacía."), Hash(bytes));
    }
    private (LoyaltyPeriodScopes Value, string Sha) Scope()
    {
        var scope = Read<LoyaltyPeriodScopes>(_config.ScopeFile);
        Require(scope.Value.Version == "loyalty-http-scope/1" && scope.Value.Revision >= 1 && scope.Value.Grants is { Count: <= 256 }, "Concesiones no válidas.");
        var ids = new HashSet<string>(); var targets = new HashSet<string>();
        foreach (var g in scope.Value.Grants)
            Require(Name(g.Id) && ids.Add(g.Id) && g.PrincipalSid is not null && Regex.IsMatch(g.PrincipalSid, "^S-1-[0-9-]{3,160}$")
                && Name(g.Network) && Name(g.Subject) && targets.Add(g.PrincipalSid + ":" + g.Network + ":" + g.Subject)
                && g.Label is { Length: > 0 and <= 100 } && !g.Label.Any(char.IsControl) && g.Permission == Permission && g.ExpiresUtc != default, "Concesión de red/sujeto no válida.");
        return scope;
    }
    private HttpApiSourceView Catalog()
    {
        var m = _config.Mapping; Require(m is not null && Name(m.SourceId), "Falta mapeo del operador.");
        var source = _http.Sources().SingleOrDefault(s => s.Id == m.SourceId);
        if (source is null || !source.Enabled || !source.BindingCurrent || source.Revision != m.SourceRevision || source.CatalogVersion != m.CatalogVersion) throw new HttpApiConflictException();
        var op = source.Operations.SingleOrDefault(o => o.Id == m.OperationId);
        Require(op is not null && !op.Array, "Se requiere una lectura aprobada con un solo objeto.");
        var ps = m.Parameters; var fs = m.Fields;
        Require(ps is not null && fs is not null, "Falta mapeo de parámetros o campos.");
        var parameterNames = new[] { ps.Network, ps.Subject, ps.Start, ps.End };
        Require(parameterNames.All(Name) && parameterNames.Distinct().Count() == 4 && op.Parameters.Count == 4
            && op.Parameters.All(p => parameterNames.Contains(p.Name) && p.Kind == ParameterKind.Text), "Parámetros incompatibles.");
        var fields = new[] { (fs.Network,"string",false), (fs.Subject,"string",false), (fs.Start,"string",false), (fs.End,"string",false), (fs.DataCut,"string",false),
            (fs.Complete,"boolean",false), (fs.PointsKnown,"boolean",false), (fs.Points,"integer",true), (fs.LastOrderKnown,"boolean",false), (fs.LastOrderDate,"string",true) };
        Require(fields.Select(f => f.Item1).All(Name) && fields.Select(f => f.Item1).Distinct().Count() == 10 && op.Fields.Count == 10
            && fields.All(f => op.Fields.Any(x => x.Name == f.Item1 && x.Type == f.Item2 && x.Required && x.Nullable == f.Item3)), "Respuesta incompatible con el mapeo.");
        return source;
    }
    private static bool Sid(string? sid) => sid is not null && Regex.IsMatch(sid, "^S-1-[0-9-]{3,160}$");
    internal object Options(Func<string?> authenticatedSid)
    {
        var sid = authenticatedSid(); if (!Sid(sid)) throw new LoyaltyPeriodDeniedException();
        var scope = Scope(); _ = Catalog();
        return new { enabled = true, synthetic = true, rules = Rules, mappingSha256 = MappingSha256, scopeSha256 = scope.Sha,
            grants = scope.Value.Grants.Where(g => g.PrincipalSid == sid && g.Enabled && g.ExpiresUtc > DateTimeOffset.UtcNow).Select(g => new { g.Id, g.Label }).ToArray() };
    }
    private (LoyaltyPeriodGrant Grant, string Sha) Authorize(LoyaltyPeriodInput input, Func<string?> authenticatedSid)
    {
        var sid = authenticatedSid(); if (!Sid(sid)) throw new LoyaltyPeriodDeniedException();
        var scope = Scope(); var grant = scope.Value.Grants.SingleOrDefault(g => g.Id == input.GrantId && g.PrincipalSid == sid && g.Enabled && g.ExpiresUtc > DateTimeOffset.UtcNow && g.Permission == Permission);
        if (grant is null) throw new LoyaltyPeriodDeniedException();
        if (scope.Sha != input.ScopeSha256 || input.MappingSha256 != MappingSha256) throw new HttpApiConflictException();
        return (grant, scope.Sha);
    }
    private static DateOnly Date(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 2000 and <= 2100 ? d : throw new ArgumentException("Fecha no válida.");
    internal async Task<LoyaltyPeriodAnswer> ExecuteAsync(LoyaltyPeriodInput input, Func<string?> authenticatedSid, CancellationToken ct)
    {
        var allowed = Authorize(input, authenticatedSid); var principalSid = authenticatedSid(); var m = _config.Mapping;
        var start = Date(input.Start); var end = Date(input.End); Require(end >= start && end.DayNumber - start.DayNumber < 366, "Periodo máximo de 366 días, ambas fechas inclusive.");
        _ = Catalog();
        var p = m.Parameters; var grant = allowed.Grant;
        var parameters = new Dictionary<string, JsonElement> { [p.Network] = JsonSerializer.SerializeToElement(grant.Network), [p.Subject] = JsonSerializer.SerializeToElement(grant.Subject), [p.Start] = JsonSerializer.SerializeToElement(input.Start), [p.End] = JsonSerializer.SerializeToElement(input.End) };
        var request = new HttpApiReadInput(m.SourceRevision, m.CatalogVersion, m.OperationId, parameters);
        var review = JsonSerializer.SerializeToElement(_http.Review(m.SourceId, request)); request = request with { ReviewToken = review.GetProperty("reviewToken").GetString() };
        // The capability is created only after this exact principal/network/subject grant was verified; no client DataRead switch.
        var response = await _http.ReadAuthorizedAsync(m.SourceId, request, new HashSet<RemoteOperation> { RemoteOperation.DataRead }, ct);
        var again = Authorize(input, authenticatedSid);
        if (again != allowed || principalSid != authenticatedSid()) throw new LoyaltyPeriodDeniedException();
        _ = Catalog(); ct.ThrowIfCancellationRequested();
        Require(response.Rows.Count == 1, "Respuesta sin objeto único."); var row = response.Rows[0].Values; var f = m.Fields;
        string Text(string key) => row[key] as string ?? throw new ArgumentException("Falta dato tipado.");
        bool Bool(string key) => row[key] is bool b ? b : throw new ArgumentException("Falta estado tipado.");
        Require(Text(f.Network) == grant.Network && Text(f.Subject) == grant.Subject && Text(f.Start) == input.Start && Text(f.End) == input.End, "Respuesta de otro ámbito o periodo.");
        var cut = Text(f.DataCut); Require(cut.Length is > 0 and <= 128 && !cut.Any(char.IsControl), "Falta corte verificable de la respuesta.");
        var complete = Bool(f.Complete); var pointsKnown = Bool(f.PointsKnown); var orderKnown = Bool(f.LastOrderKnown);
        long? points = row[f.Points] is long amount && amount is >= 0 and <= 1000000000 ? amount : null;
        Require(pointsKnown ? points is not null : row[f.Points] is null, "Puntos desconocidos o inválidos.");
        var order = row[f.LastOrderDate] as string;
        Require(row[f.LastOrderDate] is null || order is not null, "Fecha no válida.");
        Require(orderKnown || order is null, "Pedido desconocido con fecha.");
        if (order is not null) Require(Date(order) >= start && Date(order) <= end, "Pedido fuera del periodo.");
        return new(complete ? "Complete" : "Partial", true, complete ? Rules : "Fuente parcial: no se confirman puntos ni último pedido. " + Rules,
            new(complete && pointsKnown ? "Known" : "Unknown", complete && pointsKnown ? points : null, null),
            new(complete && orderKnown ? order is null ? "None" : "Known" : "Unknown", null, complete && orderKnown ? order : null),
            new(response.SourceId, m.OperationId, response.Revision, response.CatalogVersion, response.ContractSha256, response.ResponseSha256, cut, response.RetrievedUtc));
    }
}
