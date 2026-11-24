using Rag.RemoteData.Contracts;
namespace Rag.RemoteData.Admin;

internal static class PointsExampleCatalog
{
    internal const string SeedSql = """
        CREATE TABLE example_customers (customer_id TEXT PRIMARY KEY);
        INSERT INTO example_customers VALUES ('E001'),('E002'),('E003'),('E004');
        CREATE TABLE example_points (movement_id TEXT PRIMARY KEY, customer_id TEXT NOT NULL, points INTEGER NOT NULL, origin TEXT NOT NULL);
        INSERT INTO example_points VALUES ('M01','E001',1200,'Pedido P100'),('M02','E001',-200,'Canje C10'),('M03','E001',300,'Pedido P102'),('M04','E003',0,'Saldo inicial declarado');
        CREATE TABLE example_orders (order_id TEXT PRIMARY KEY, customer_id TEXT NOT NULL, ordered_at TEXT NOT NULL, amount_cents INTEGER NOT NULL, currency TEXT NOT NULL);
        INSERT INTO example_orders VALUES ('P100','E001','2026-11-10T10:00:00Z',60000,'MXN'),('P102','E001','2026-11-20T12:30:00Z',15000,'MXN'),('P200','E002','2026-11-19T09:00:00Z',5000,'MXN');
        """;
    internal static readonly QueryParameterDefinition Customer = new("customer",ParameterKind.Text,MaxLength:16);
    internal static readonly AdoNetCommandDefinition Movements = new("example.points", "SELECT movement_id, points, origin FROM example_points WHERE customer_id = @customer ORDER BY movement_id",[Customer],"@");
    internal static readonly AdoNetCommandDefinition Orders = new("example.last-order", "SELECT order_id, ordered_at, amount_cents, currency FROM example_orders WHERE customer_id = @customer AND ordered_at = (SELECT MAX(ordered_at) FROM example_orders WHERE customer_id = @customer) ORDER BY order_id",[Customer],"@");
    internal static readonly AdoNetCommandDefinition CustomerRecord = new("example.customer", "SELECT customer_id FROM example_customers WHERE customer_id = @customer",[Customer],"@");
    internal static IReadOnlyList<AdoNetCommandDefinition> Commands => [CustomerRecord,Movements,Orders];
    internal static IReadOnlyList<AuthorizedQuery> Queries => Commands.Select(c=>new AuthorizedQuery(c.QueryId,RemoteOperation.DataRead,[Customer],100,32768,TimeSpan.FromSeconds(3),2)).ToArray();
}
