using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

internal sealed class PostgresFactAttribute : FactAttribute
{
    internal const string Variable = "SVERKA_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to a local test cluster with CREATEDB privileges.";
    }
}

internal sealed class TemporaryDatabase : IAsyncDisposable
{
    private readonly string _name = "sverka_test_" + Guid.NewGuid().ToString("N");
    private readonly NpgsqlConnectionStringBuilder _admin;

    private TemporaryDatabase()
    {
        _admin = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable))
        {
            Pooling = false
        };
        if (_admin.Host is not ("127.0.0.1" or "localhost" or "::1"))
            throw new InvalidOperationException("Integration tests require a local PostgreSQL instance.");
    }

    public IConfiguration Configuration
    {
        get
        {
            var database = new NpgsqlConnectionStringBuilder(_admin.ConnectionString) { Database = _name };
            return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Database"] = database.ConnectionString
            }).Build();
        }
    }

    public static async Task<TemporaryDatabase> CreateAsync()
    {
        var db = new TemporaryDatabase();
        await db.Execute($"CREATE DATABASE {db._name}");
        return db;
    }

    public async ValueTask DisposeAsync() => await Execute($"DROP DATABASE {_name}");

    private async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(_admin.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
