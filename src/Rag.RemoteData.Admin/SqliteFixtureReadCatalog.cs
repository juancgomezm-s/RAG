using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

internal static class SqliteFixtureReadCatalog
{
    internal sealed record Entry(string Id, AuthorizedQuery Query, AdoNetCommandDefinition Command);

    private static readonly Entry Schema = Define(RemoteDatabaseFixture.SchemaCatalog, RemoteOperation.SchemaRead, "schema.tables",
        "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name",
        [], 50, 32768);
    private static readonly Entry Data = Define(RemoteDatabaseFixture.DataCatalog, RemoteOperation.DataRead, "sales.by-region",
        "SELECT region, order_count, gross_cents FROM sales WHERE region = @region ORDER BY region",
        [new("region", ParameterKind.Text, MaxLength: 32)], 100, 65536, "@");

    public static IReadOnlyList<AdoNetCommandDefinition> Commands { get; } =
        Array.AsReadOnly(new[] { Schema.Command, Data.Command });

    public static Entry For(RemoteOperation operation) => operation switch
    {
        RemoteOperation.SchemaRead => Schema,
        RemoteOperation.DataRead => Data,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static Entry Define(string catalogId, RemoteOperation operation, string queryId, string sql,
        IReadOnlyList<QueryParameterDefinition> parameters, int maxRows, int maxBytes, string prefix = "")
    {
        var definitions = Array.AsReadOnly(parameters.ToArray());
        return new(catalogId, new(queryId, operation, definitions, maxRows, maxBytes, TimeSpan.FromSeconds(5), 2),
            new(queryId, sql, definitions, prefix));
    }
}
