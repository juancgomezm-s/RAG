using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

// F4: catálogo de operaciones de negocio de solo lectura. INT-020 (catálogo con propósito, parámetros, límites, fuente, semántica,
// frescura y presupuesto), FUN-009/013 (reformulación y enrutado por intención), SEG-029 (ámbito desde el principal), DAT-030..035,
// FUN-020..027, OPE-019/020. La fuente de referencia es ficticia (SQLite en memoria, solo lectura); el SQL es fijo en el servidor.
public enum OperationScopeKind { Self = 1, Company, Network, Public }
public enum FreshnessPolicy { Block = 1, Warn }
public enum OperationResultState { Available = 1, ConfirmedZero, NoRecords, Partial, Unauthorized, Unavailable, Stale, InvalidRequest }

public sealed record OperationSemantics(string Unit, string? Currency, string Period, string TimeZone, string Aggregation, string Exclusions,
    string Rounding, string SourceCalculation);
public sealed record OperationField(string Name, string Description, bool AdministratorOnly = false);
public sealed record OperationDefinition(string Id, string Purpose, List<string> Intents, string SourceId, OperationScopeKind Scope, int MaxNetworkDepth,
    List<QueryParameterDefinition> Parameters, OperationSemantics Semantics, List<OperationField> Fields, int MaxRows, int PageSize,
    int MaxPeriodDays, int TimeoutSeconds, int MaxConcurrency, int FreshnessMaxMinutes, FreshnessPolicy Freshness, string Notes);
public sealed record OperationsCatalog(string Version, string SourceId, List<OperationDefinition> Operations, string Statement);

/// <summary>Ámbito de negocio del principal autenticado (SEG-029): cliente propio, compañía, papel en la red y audiencias.</summary>
public sealed record BusinessPrincipalScope(string Principal, string? CustomerId, string? CompanyId, bool NetworkLeader, bool Administrator,
    IReadOnlySet<string> Audiences);

public sealed record OperationCitation(string QueryId, string QueryFingerprint, string RowKey, string Column, string? Value, string SourceAsOfUtc);
public sealed record OperationValue(string Name, string? Value, string? Unit, List<OperationCitation> Citations);
public sealed record OperationRow(string Key, List<OperationValue> Values);
public sealed record OperationResult(string OperationId, OperationResultState State, string Message, string? SourceAsOfUtc, double? SourceAgeMinutes,
    bool StaleWarning, List<OperationValue> Totals, List<OperationRow> Rows, int Page, bool HasMore, string ResponseSha256,
    OperationSemantics Semantics, string TemporalMode, List<string> OmittedFields);
public sealed record IntentRoute(string Original, string Reformulated, string ReformulationStage, List<string> Intents, List<string> Operations,
    List<string> RejectedByPermission, string Statement);

/// <summary>Fuente ficticia con la forma de un sistema comercial: red de afiliados con vigencia, pedidos con estados, puntos con vencimiento,
/// promociones y elegibilidad calculadas por la propia fuente (vistas), productos con catálogo y disponibilidad, y reglas publicadas.</summary>
public sealed class BusinessOperationsFixture : IAsyncDisposable
{
    public const string SourceId = "comercial-ficticio";
    private readonly SqliteConnection _anchor;
    private readonly string _connectionString;
    public AdoNetRemoteDataConnector Connector { get; }

    public BusinessOperationsFixture(DateTimeOffset sourceAsOf)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = "rag-business-" + Guid.NewGuid().ToString("N"), Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared, Pooling = false }.ToString();
        _anchor = new SqliteConnection(_connectionString);
        _anchor.Open();
        using (var command = _anchor.CreateCommand())
        {
            command.CommandText = Seed.Replace("{ASOF}", sourceAsOf.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
        Connector = new AdoNetRemoteDataConnector(SourceId, OpenReadOnly, BusinessOperationsCatalog.Commands);
    }

    private async ValueTask<DbConnection> OpenReadOnly(RemoteSessionOptions _, CancellationToken token)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(token);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA query_only = ON";
        await pragma.ExecuteNonQueryAsync(token);
        return connection;
    }

    public async ValueTask DisposeAsync() => await _anchor.DisposeAsync();

    private const string Seed = """
        CREATE TABLE source_meta (id INTEGER PRIMARY KEY, as_of TEXT NOT NULL);
        INSERT INTO source_meta VALUES (1, '{ASOF}');
        CREATE TABLE customers (customer_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, display_name TEXT NOT NULL, tax_id TEXT NOT NULL);
        INSERT INTO customers VALUES ('C001','K1','Líder ficticio','FICT-001'),('C002','K1','Afiliada directa','FICT-002'),
          ('C003','K1','Afiliado de segundo nivel','FICT-003'),('C004','K1','Afiliada antigua','FICT-004'),('C005','K2','Otra compañía','FICT-005'),
          ('C006','K1','Sin actividad','FICT-006');
        CREATE TABLE network (sponsor_id TEXT NOT NULL, member_id TEXT NOT NULL, valid_from TEXT NOT NULL, valid_to TEXT NULL);
        INSERT INTO network VALUES ('C001','C002','2026-01-01',NULL),('C002','C003','2026-03-01',NULL),('C001','C004','2025-01-01','2026-06-30'),
          ('C001','C006','2026-01-01',NULL);
        CREATE TABLE orders (order_id TEXT PRIMARY KEY, customer_id TEXT NOT NULL, ordered_at TEXT NOT NULL, status TEXT NOT NULL,
          amount_cents INTEGER NOT NULL, tax_cents INTEGER NOT NULL, currency TEXT NOT NULL);
        INSERT INTO orders VALUES
          ('P1','C001','2026-11-02T10:00:00Z','confirmed',100000,16000,'MXN'),('P2','C001','2026-11-10T10:00:00Z','cancelled',50000,8000,'MXN'),
          ('P3','C001','2026-11-15T10:00:00Z','returned',20000,3200,'MXN'),('P4','C001','2026-11-20T10:00:00Z','confirmed',30000,4800,'MXN'),
          ('P5','C002','2026-11-05T10:00:00Z','confirmed',40000,6400,'MXN'),('P6','C003','2026-11-06T10:00:00Z','confirmed',25000,4000,'MXN'),
          ('P7','C004','2026-11-07T10:00:00Z','confirmed',99000,15840,'MXN'),('P8','C005','2026-11-08T10:00:00Z','confirmed',70000,11200,'MXN');
        CREATE TABLE points (movement_id TEXT PRIMARY KEY, customer_id TEXT NOT NULL, points INTEGER NOT NULL, kind TEXT NOT NULL, expires_on TEXT NULL);
        INSERT INTO points VALUES ('M1','C001',1000,'earned','2027-06-30'),('M2','C001',-250,'redeemed',NULL),('M3','C001',300,'earned','2026-12-31'),
          ('M4','C006',0,'opening',NULL);
        CREATE VIEW v_points_balance AS SELECT customer_id, SUM(points) AS balance, MIN(expires_on) AS next_expiry FROM points GROUP BY customer_id;
        CREATE TABLE promotions (promo_id TEXT PRIMARY KEY, product_id TEXT NOT NULL, channel TEXT NOT NULL, valid_from TEXT NOT NULL, valid_to TEXT NOT NULL,
          conditions TEXT NOT NULL, min_points INTEGER NOT NULL);
        INSERT INTO promotions VALUES ('PR1','X1','web','2026-11-01','2026-12-31','Compra mínima de 2 unidades',500),
          ('PR2','X2','tienda','2026-10-01','2026-10-31','Solo octubre',0);
        CREATE VIEW v_promo_eligibility AS SELECT p.promo_id, b.customer_id, CASE WHEN b.balance >= p.min_points THEN 'eligible' ELSE 'not-eligible' END AS eligibility
          FROM promotions p JOIN v_points_balance b;
        CREATE TABLE products (product_id TEXT PRIMARY KEY, name TEXT NOT NULL, visible INTEGER NOT NULL, list_price_cents INTEGER NOT NULL,
          stock_units INTEGER NULL, cost_cents INTEGER NOT NULL);
        INSERT INTO products VALUES ('X1','Suplemento ficticio',1,45000,12,20000),('X2','Cápsulas de prueba',1,30000,NULL,15000),('X3','Producto oculto',0,10000,5,4000);
        CREATE TABLE commercial_rules (rule_id TEXT PRIMARY KEY, version INTEGER NOT NULL, title TEXT NOT NULL, conditions TEXT NOT NULL, exceptions TEXT NOT NULL,
          valid_from TEXT NOT NULL, valid_to TEXT NOT NULL, audience TEXT NOT NULL);
        INSERT INTO commercial_rules VALUES ('R1',3,'Bono por volumen','Consumo confirmado mayor a 1000 MXN en el mes','Excluye pedidos cancelados o devueltos','2026-11-01','2026-12-31','afiliados'),
          ('R2',1,'Comisión de dirección','Red de al menos tres afiliados activos','No aplica a cuentas suspendidas','2026-01-01','2026-12-31','direccion');
        """;
}

public static class BusinessOperationsCatalog
{
    public const string Version = "operations-catalog/1";
    private static readonly QueryParameterDefinition Customer = new("customer", ParameterKind.Text, MaxLength: 16);
    private static readonly QueryParameterDefinition From = new("from", ParameterKind.Text, MaxLength: 10);
    private static readonly QueryParameterDefinition To = new("to", ParameterKind.Text, MaxLength: 10);
    private static readonly QueryParameterDefinition Status = new("status", ParameterKind.Text, MaxLength: 16);
    private static readonly QueryParameterDefinition Offset = new("offset", ParameterKind.Integer, Minimum: 0, Maximum: 10000);
    private static readonly QueryParameterDefinition Limit = new("limit", ParameterKind.Integer, Minimum: 1, Maximum: 51);
    private static readonly QueryParameterDefinition AsOf = new("as_of", ParameterKind.Text, MaxLength: 10);
    private static readonly QueryParameterDefinition Today = new("today", ParameterKind.Text, MaxLength: 10);
    private static readonly QueryParameterDefinition Channel = new("channel", ParameterKind.Text, MaxLength: 16);
    private static readonly QueryParameterDefinition Audience = new("audience", ParameterKind.Text, MaxLength: 40);

    internal static readonly AdoNetCommandDefinition Meta = new("meta.as-of", "SELECT as_of FROM source_meta WHERE id = 1", [], "@");
    internal static readonly AdoNetCommandDefinition CustomerRow = new("customer.exists", "SELECT customer_id, company_id FROM customers WHERE customer_id = @customer", [Customer], "@");
    internal static readonly AdoNetCommandDefinition PointsBalance = new("points.balance",
        "SELECT customer_id, balance, next_expiry FROM v_points_balance WHERE customer_id = @customer", [Customer], "@");
    internal static readonly AdoNetCommandDefinition PointsMovements = new("points.movements",
        "SELECT movement_id, points, kind, expires_on FROM points WHERE customer_id = @customer ORDER BY movement_id LIMIT @limit OFFSET @offset", [Customer, Limit, Offset], "@");
    internal static readonly AdoNetCommandDefinition OrdersPage = new("orders.page",
        "SELECT order_id, ordered_at, status, amount_cents, tax_cents, currency FROM orders WHERE customer_id = @customer AND substr(ordered_at,1,10) BETWEEN @from AND @to AND (@status = '' OR status = @status) ORDER BY ordered_at, order_id LIMIT @limit OFFSET @offset",
        [Customer, From, To, Status, Limit, Offset], "@");
    internal static readonly AdoNetCommandDefinition ConsumptionTotal = new("consumption.total",
        "SELECT COUNT(*) AS orders, COALESCE(SUM(amount_cents),0) AS amount_cents, MIN(currency) AS currency FROM orders WHERE customer_id = @customer AND status = 'confirmed' AND substr(ordered_at,1,10) BETWEEN @from AND @to",
        [Customer, From, To], "@");
    internal static readonly AdoNetCommandDefinition NetworkMembers = new("network.members",
        "SELECT member_id FROM network WHERE sponsor_id = @customer AND valid_from <= @as_of AND (valid_to IS NULL OR valid_to >= @as_of) ORDER BY member_id",
        [Customer, AsOf], "@");
    internal static readonly AdoNetCommandDefinition Promotions = new("promotions.published",
        "SELECT p.promo_id, p.product_id, p.channel, p.valid_from, p.valid_to, p.conditions, e.eligibility FROM promotions p LEFT JOIN v_promo_eligibility e ON e.promo_id = p.promo_id AND e.customer_id = @customer WHERE p.valid_from <= @today AND p.valid_to >= @today AND (@channel = '' OR p.channel = @channel) ORDER BY p.promo_id",
        [Customer, Today, Channel], "@");
    internal static readonly AdoNetCommandDefinition Products = new("products.visible",
        "SELECT product_id, name, list_price_cents, stock_units, cost_cents FROM products WHERE visible = 1 ORDER BY product_id", [], "@");
    internal static readonly AdoNetCommandDefinition Rules = new("rules.published",
        "SELECT rule_id, version, title, conditions, exceptions, valid_from, valid_to, audience FROM commercial_rules WHERE audience = @audience AND valid_from <= @today AND valid_to >= @today ORDER BY rule_id",
        [Audience, Today], "@");

    public static IReadOnlyList<AdoNetCommandDefinition> Commands { get; } =
        [Meta, CustomerRow, PointsBalance, PointsMovements, OrdersPage, ConsumptionTotal, NetworkMembers, Promotions, Products, Rules];

    private static readonly OperationSemantics Money = new("centavos", "MXN", "rango de fechas inclusivo (AAAA-MM-DD) de la fecha del pedido", "UTC",
        "suma en la fuente", "excluye pedidos cancelados y devueltos; impuestos fuera del importe", "sin redondeo: enteros en centavos", "fuente");

    public static OperationsCatalog Catalog() => new(Version, BusinessOperationsFixture.SourceId,
    [
        new("customer.points", "Saldo de puntos y movimientos de una cuenta autorizada, con corte de la fuente y vencimiento.", ["puntos", "saldo"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Self, 0, [Customer, Offset],
            new("puntos", null, "corte de la fuente", "UTC", "saldo calculado por la fuente (v_points_balance)", "ninguna", "enteros", "fuente: vista de saldo"),
            [new("balance", "Saldo de la fuente"), new("next_expiry", "Próximo vencimiento"), new("movement", "Movimiento")], 50, 20, 0, 3, 2, 60, FreshnessPolicy.Block,
            "El saldo no se recalcula sumando movimientos: lo entrega la fuente."),
        new("customer.orders", "Pedidos propios o autorizados por periodo y estado, paginados.", ["pedidos", "compras"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Self, 0, [Customer, From, To, Status, Offset],
            Money with { Aggregation = "detalle por pedido", Exclusions = "ninguna: el estado se informa por pedido" },
            [new("order_id", "Pedido"), new("ordered_at", "Fecha"), new("status", "Estado"), new("amount_cents", "Importe sin impuestos"), new("tax_cents", "Impuestos")],
            50, 20, 92, 3, 2, 60, FreshnessPolicy.Block, "Periodo máximo de 92 días por consulta."),
        new("customer.consumption", "Consumo propio confirmado del periodo: total de la fuente y detalle paginado por separado.", ["consumo"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Self, 0, [Customer, From, To, Offset], Money,
            [new("orders", "Pedidos confirmados"), new("amount_cents", "Importe confirmado")], 50, 20, 92, 3, 2, 60, FreshnessPolicy.Block,
            "El total lo calcula la fuente; el detalle paginado no altera el total."),
        new("network.consumption", "Consumo confirmado de la red del principal dentro de la profundidad autorizada y la vigencia de la red.", ["red", "equipo"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Network, 2, [Customer, From, To, AsOf], Money with { Aggregation = "total por miembro, calculado por la fuente" },
            [new("member", "Miembro"), new("depth", "Nivel"), new("amount_cents", "Consumo confirmado"), new("tax_id", "Identificación fiscal", AdministratorOnly: true)],
            30, 30, 92, 3, 1, 15, FreshnessPolicy.Block, "Modo temporal explícito: red vigente a la fecha as_of (por omisión, hoy)."),
        new("promotions.published", "Promociones publicadas vigentes por canal; la elegibilidad la decide la fuente.", ["promociones", "promoción"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Self, 0, [Customer, Channel],
            new("promoción", null, "vigentes hoy", "UTC", "ninguna", "promociones fuera de vigencia", "no aplica", "fuente: vista de elegibilidad"),
            [new("promo_id", "Promoción"), new("conditions", "Condiciones"), new("eligibility", "Elegibilidad según la fuente")], 50, 50, 0, 3, 2, 60, FreshnessPolicy.Warn,
            "La elegibilidad no se infiere: la entrega la fuente."),
        new("products.visible", "Productos visibles con precio de lista; distingue catálogo de disponibilidad.", ["productos", "producto"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Public, 0, [],
            new("producto", "MXN", "corte de la fuente", "UTC", "ninguna", "productos no visibles", "enteros en centavos", "fuente"),
            [new("name", "Nombre"), new("list_price_cents", "Precio de lista"), new("stock_units", "Existencias (desconocidas si la fuente no las da)"),
             new("cost_cents", "Costo", AdministratorOnly: true)], 50, 50, 0, 3, 2, 10, FreshnessPolicy.Warn, "Estar en catálogo no implica disponibilidad."),
        new("rules.published", "Reglas comerciales publicadas para las audiencias del principal, con versión, vigencia, condiciones y excepciones.", ["regla", "reglas", "bono"],
            BusinessOperationsFixture.SourceId, OperationScopeKind.Public, 0, [],
            new("regla", null, "vigentes hoy", "UTC", "ninguna", "reglas de otras audiencias o fuera de vigencia", "no aplica", "fuente"),
            [new("title", "Regla"), new("version", "Versión"), new("conditions", "Condiciones"), new("exceptions", "Excepciones")], 20, 20, 0, 3, 2, 1440,
            FreshnessPolicy.Warn, "Solo explica reglas publicadas; no ejecuta reglas inferidas."),
    ], "Catálogo cerrado: cada operación tiene SQL fijo en el servidor y parámetros ligados. No hay SQL libre ni código generado contra la fuente.");
}

public sealed class BusinessOperationsRunner(BusinessOperationsFixture fixture, TimeProvider clock)
{
    private static readonly AuthorizedDestination Destination = new("fixture.local", 1, BusinessOperationsFixture.SourceId);
    private readonly SemaphoreSlim _network = new(1, 1);

    public async Task<OperationResult> ExecuteAsync(string operationId, IReadOnlyDictionary<string, string?> input, BusinessPrincipalScope scope, CancellationToken token)
    {
        var op = BusinessOperationsCatalog.Catalog().Operations.SingleOrDefault(o => o.Id == operationId)
            ?? throw new ArgumentException("Operación ajena al catálogo.");
        OperationResult Fail(OperationResultState state, string message) => new(op.Id, state, message, null, null, false, [], [], 0, false, "", op.Semantics, "", []);
        var unknown = input.Keys.Where(k => op.Parameters.All(p => p.Name != k)).ToList();
        if (unknown.Count > 0) return Fail(OperationResultState.InvalidRequest, "Parámetros no declarados: " + string.Join(", ", unknown));
        var offset = 0;
        if (input.TryGetValue("offset", out var offsetText) && offsetText is not null && (!int.TryParse(offsetText, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset > 10000))
            return Fail(OperationResultState.InvalidRequest, "offset debe ser un entero entre 0 y 10000.");
        var today = clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? from = input.GetValueOrDefault("from"), to = input.GetValueOrDefault("to");
        if (op.MaxPeriodDays > 0)
        {
            if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", out var f) || !DateOnly.TryParseExact(to, "yyyy-MM-dd", out var t) || t < f)
                return Fail(OperationResultState.InvalidRequest, "Indica un periodo from/to válido (AAAA-MM-DD).");
            if (t.DayNumber - f.DayNumber + 1 > op.MaxPeriodDays) return Fail(OperationResultState.InvalidRequest, $"El periodo supera {op.MaxPeriodDays} días.");
        }
        // SEG-029: el ámbito sale del principal; la cuenta pedida solo se acepta si está dentro de él.
        var customer = input.GetValueOrDefault("customer") ?? scope.CustomerId;
        if (op.Scope is OperationScopeKind.Self or OperationScopeKind.Network)
        {
            if (customer is null) return Fail(OperationResultState.Unauthorized, "El principal no tiene una cuenta de negocio asociada.");
            if (!scope.Administrator && customer != scope.CustomerId) return Fail(OperationResultState.Unauthorized, "La cuenta pedida está fuera del ámbito del principal.");
            if (op.Scope == OperationScopeKind.Network && !scope.NetworkLeader && !scope.Administrator)
                return Fail(OperationResultState.Unauthorized, "El principal no tiene papel de dirección de red.");
        }
        await using var session = await fixture.Connector.OpenSessionAsync(new(Destination, new object(), new(true, true, null), TimeSpan.FromSeconds(op.TimeoutSeconds)), token);
        async Task<RemoteQueryResult> Run(AdoNetCommandDefinition command, Dictionary<string, object?> parameters, int maxRows) =>
            await session.ExecuteAsync(command.QueryId, parameters, maxRows, 65536, token);
        string asOf;
        try { asOf = (string)(await Run(BusinessOperationsCatalog.Meta, new(), 1)).Rows[0].Values["as_of"]!; }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or RemoteDataException) { return Fail(OperationResultState.Unavailable, "La fuente no está disponible."); }
        var age = (clock.GetUtcNow() - DateTimeOffset.Parse(asOf, CultureInfo.InvariantCulture)).TotalMinutes;
        var stale = age > op.FreshnessMaxMinutes;
        if (stale && op.Freshness == FreshnessPolicy.Block)
            return Fail(OperationResultState.Stale, $"Los datos de la fuente tienen {age:F0} minutos y la operación admite como máximo {op.FreshnessMaxMinutes}; no se muestran.")
                with { SourceAsOfUtc = asOf, SourceAgeMinutes = Math.Round(age, 1) };
        if (customer is not null && op.Scope != OperationScopeKind.Public)
        {
            var exists = await Run(BusinessOperationsCatalog.CustomerRow, new() { ["customer"] = customer }, 1);
            if (exists.Rows.Count == 0) return Fail(OperationResultState.NoRecords, "La cuenta no existe en la fuente.") with { SourceAsOfUtc = asOf };
            if (!scope.Administrator && op.Scope == OperationScopeKind.Self && (string?)exists.Rows[0].Values["company_id"] is { } company && scope.CompanyId is not null && company != scope.CompanyId)
                return Fail(OperationResultState.Unauthorized, "La cuenta pertenece a otra compañía.");
        }
        var omitted = op.Fields.Where(f => f.AdministratorOnly && !scope.Administrator).Select(f => f.Name).ToList();
        var fingerprintSource = fixture.Connector;
        OperationCitation Cite(AdoNetCommandDefinition command, string rowKey, string column, object? value) =>
            new(command.QueryId, fingerprintSource.GetQueryFingerprint(command.QueryId), rowKey, column, Text(value), asOf);
        OperationValue Value(AdoNetCommandDefinition command, string rowKey, string column, object? value, string? unit) =>
            new(column, Text(value), unit, [Cite(command, rowKey, column, value)]);
        var totals = new List<OperationValue>(); var rows = new List<OperationRow>(); var hasMore = false; var temporal = "";
        var state = OperationResultState.Available; var message = "";
        switch (op.Id)
        {
            case "customer.points":
            {
                var balance = await Run(BusinessOperationsCatalog.PointsBalance, new() { ["customer"] = customer }, 1);
                if (balance.Rows.Count == 0) { state = OperationResultState.NoRecords; message = "La fuente no tiene movimientos de puntos para la cuenta: saldo desconocido, no cero."; break; }
                var b = balance.Rows[0].Values;
                totals.Add(Value(BusinessOperationsCatalog.PointsBalance, customer!, "balance", b["balance"], "puntos"));
                totals.Add(Value(BusinessOperationsCatalog.PointsBalance, customer!, "next_expiry", b["next_expiry"], null));
                var page = await Run(BusinessOperationsCatalog.PointsMovements, new() { ["customer"] = customer, ["limit"] = (long)op.PageSize + 1, ["offset"] = (long)offset }, op.PageSize + 1);
                hasMore = page.Rows.Count > op.PageSize;
                rows.AddRange(page.Rows.Take(op.PageSize).Select(r => Row(BusinessOperationsCatalog.PointsMovements, r, "movement_id", ["points", "kind", "expires_on"])));
                if (Convert.ToInt64(b["balance"], CultureInfo.InvariantCulture) == 0) { state = OperationResultState.ConfirmedZero; message = "Saldo cero confirmado por la fuente."; }
                break;
            }
            case "customer.orders":
            {
                var status = input.GetValueOrDefault("status") ?? "";
                if (status.Length > 0 && status is not ("confirmed" or "cancelled" or "returned")) return Fail(OperationResultState.InvalidRequest, "Estado inválido.");
                var page = await Run(BusinessOperationsCatalog.OrdersPage, new() { ["customer"] = customer, ["from"] = from, ["to"] = to, ["status"] = status, ["limit"] = (long)op.PageSize + 1, ["offset"] = (long)offset }, op.PageSize + 1);
                hasMore = page.Rows.Count > op.PageSize;
                rows.AddRange(page.Rows.Take(op.PageSize).Select(r => Row(BusinessOperationsCatalog.OrdersPage, r, "order_id", ["ordered_at", "status", "amount_cents", "tax_cents", "currency"])));
                if (rows.Count == 0) { state = OperationResultState.NoRecords; message = "Sin pedidos en el periodo y estado indicados."; }
                break;
            }
            case "customer.consumption":
            {
                var total = (await Run(BusinessOperationsCatalog.ConsumptionTotal, new() { ["customer"] = customer, ["from"] = from, ["to"] = to }, 1)).Rows[0].Values;
                totals.Add(Value(BusinessOperationsCatalog.ConsumptionTotal, customer!, "orders", total["orders"], "pedidos"));
                totals.Add(Value(BusinessOperationsCatalog.ConsumptionTotal, customer!, "amount_cents", total["amount_cents"], "centavos " + (total["currency"] ?? "MXN")));
                var page = await Run(BusinessOperationsCatalog.OrdersPage, new() { ["customer"] = customer, ["from"] = from, ["to"] = to, ["status"] = "confirmed", ["limit"] = (long)op.PageSize + 1, ["offset"] = (long)offset }, op.PageSize + 1);
                hasMore = page.Rows.Count > op.PageSize;
                rows.AddRange(page.Rows.Take(op.PageSize).Select(r => Row(BusinessOperationsCatalog.OrdersPage, r, "order_id", ["ordered_at", "amount_cents", "currency"])));
                if (Convert.ToInt64(total["orders"], CultureInfo.InvariantCulture) == 0) { state = OperationResultState.ConfirmedZero; message = "Consumo cero confirmado: la fuente no tiene pedidos confirmados en el periodo."; }
                break;
            }
            case "network.consumption":
            {
                if (!await _network.WaitAsync(0, token)) return Fail(OperationResultState.Unavailable, "La operación de red ya está en curso (concurrencia máxima 1).");
                try
                {
                    var asOfDate = input.GetValueOrDefault("as_of") ?? today;
                    if (!DateOnly.TryParseExact(asOfDate, "yyyy-MM-dd", out _)) return Fail(OperationResultState.InvalidRequest, "as_of debe ser AAAA-MM-DD.");
                    temporal = asOfDate == today ? "red vigente hoy" : "red vigente al " + asOfDate;
                    var frontier = new List<(string Id, int Depth)> { (customer!, 0) };
                    var members = new List<(string Id, int Depth)>();
                    for (var depth = 1; depth <= op.MaxNetworkDepth && frontier.Count > 0; depth++)
                    {
                        var next = new List<(string, int)>();
                        foreach (var (id, _) in frontier)
                            foreach (var r in (await Run(BusinessOperationsCatalog.NetworkMembers, new() { ["customer"] = id, ["as_of"] = asOfDate }, op.MaxRows)).Rows)
                                next.Add(((string)r.Values["member_id"]!, depth));
                        members.AddRange(next); frontier = next;
                        if (members.Count >= op.MaxRows) { state = OperationResultState.Partial; message = "Se alcanzó el máximo de miembros; el resultado es parcial."; break; }
                    }
                    long sum = 0;
                    foreach (var (id, depth) in members.Take(op.MaxRows))
                    {
                        var total = (await Run(BusinessOperationsCatalog.ConsumptionTotal, new() { ["customer"] = id, ["from"] = from, ["to"] = to }, 1)).Rows[0].Values;
                        var amount = Convert.ToInt64(total["amount_cents"], CultureInfo.InvariantCulture); sum += amount;
                        var values = new List<OperationValue> { new("depth", depth.ToString(CultureInfo.InvariantCulture), "nivel", []),
                            Value(BusinessOperationsCatalog.ConsumptionTotal, id, "amount_cents", amount, "centavos MXN") };
                        if (!omitted.Contains("tax_id")) values.Add(new("tax_id", "reservado-a-la-fuente", null, []));
                        rows.Add(new(id, values));
                    }
                    totals.Add(new("amount_cents", sum.ToString(CultureInfo.InvariantCulture), "centavos MXN",
                        rows.SelectMany(r => r.Values.SelectMany(v => v.Citations)).ToList()));
                    if (members.Count == 0) { state = OperationResultState.NoRecords; message = "Sin miembros en la red vigente para esa fecha."; }
                }
                finally { _network.Release(); }
                break;
            }
            case "promotions.published":
            {
                var result = await Run(BusinessOperationsCatalog.Promotions, new() { ["customer"] = customer, ["today"] = today, ["channel"] = input.GetValueOrDefault("channel") ?? "" }, op.MaxRows);
                rows.AddRange(result.Rows.Select(r => Row(BusinessOperationsCatalog.Promotions, r, "promo_id", ["product_id", "channel", "valid_from", "valid_to", "conditions", "eligibility"])));
                if (rows.Count == 0) { state = OperationResultState.NoRecords; message = "Sin promociones publicadas vigentes."; }
                break;
            }
            case "products.visible":
            {
                var result = await Run(BusinessOperationsCatalog.Products, new(), op.MaxRows);
                rows.AddRange(result.Rows.Select(r => Row(BusinessOperationsCatalog.Products, r, "product_id",
                    ["name", "list_price_cents", "stock_units", .. scope.Administrator ? new[] { "cost_cents" } : []])));
                break;
            }
            case "rules.published":
            {
                foreach (var audience in scope.Audiences.Order(StringComparer.Ordinal))
                    rows.AddRange((await Run(BusinessOperationsCatalog.Rules, new() { ["audience"] = audience, ["today"] = today }, op.MaxRows)).Rows
                        .Select(r => Row(BusinessOperationsCatalog.Rules, r, "rule_id", ["version", "title", "conditions", "exceptions", "valid_from", "valid_to", "audience"])));
                if (rows.Count == 0) { state = OperationResultState.NoRecords; message = "Sin reglas publicadas para las audiencias del principal."; }
                break;
            }
        }
        if (stale) message = (message.Length > 0 ? message + " " : "") + $"Aviso: datos de hace {age:F0} minutos (máximo recomendado {op.FreshnessMaxMinutes}).";
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { totals, rows })))).ToLowerInvariant();
        return new(op.Id, state, message, asOf, Math.Round(age, 1), stale, totals, rows, offset, hasMore, sha, op.Semantics, temporal, omitted);

        OperationRow Row(AdoNetCommandDefinition command, RemoteRow row, string key, string[] columns)
        {
            var id = Text(row.Values[key])!;
            return new(id, columns.Where(c => !omitted.Contains(c)).Select(c => Value(command, id, c, row.Values.GetValueOrDefault(c), null)).ToList());
        }
    }

    private static string? Text(object? value) => value switch
    {
        null or DBNull => null,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    /// <summary>FUN-009/013: reformula (normalización declarada) y enruta solo a operaciones compatibles con el principal.</summary>
    public static IntentRoute Route(string question, BusinessPrincipalScope scope)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 500) throw new ArgumentException("Pregunta de 1-500 caracteres.");
        var normalized = new string(question.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray())
            .ToLowerInvariant();
        var words = normalized.Split((char[])[' ', ',', '.', '¿', '?', '¡', '!', ';', ':'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var catalog = BusinessOperationsCatalog.Catalog().Operations;
        static string Fold(string s) => new(s.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        var matched = catalog.Where(o => o.Intents.Any(i => words.Contains(Fold(i)))).ToList();
        var allowed = matched.Where(o => o.Scope switch
        {
            OperationScopeKind.Self => scope.CustomerId is not null || scope.Administrator,
            OperationScopeKind.Network => scope.NetworkLeader || scope.Administrator,
            _ => true
        }).ToList();
        return new(question, string.Join(' ', words.Order(StringComparer.Ordinal)), "normalizacion-sin-acentos/1",
            matched.SelectMany(o => o.Intents.Where(i => words.Contains(Fold(i)))).Distinct().ToList(), allowed.Select(o => o.Id).ToList(),
            matched.Except(allowed).Select(o => o.Id).ToList(),
            "Enrutado por intenciones declaradas en el catálogo. La pregunta original se conserva; la reformulación solo normaliza. "
            + "Sin operación compatible, no se consulta la fuente.");
    }
}
