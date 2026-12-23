using ElectronicaLab.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>
/// Base SQLite en memoria con las migraciones reales aplicadas. La conexión queda abierta mientras dura la prueba
/// (si se cierra, la base en memoria desaparece).
/// </summary>
public sealed class SqliteTestDatabase : IDbContextFactory<ElectronicaLabDbContext>, IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<ElectronicaLabDbContext> _options;

    private SqliteTestDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _connection.Open();
        _options = new DbContextOptionsBuilder<ElectronicaLabDbContext>().UseSqlite(_connection).Options;
    }

    public static async Task<SqliteTestDatabase> CreateAsync()
    {
        var database = new SqliteTestDatabase();
        await using ElectronicaLabDbContext context = database.CreateDbContext();
        await context.Database.MigrateAsync();
        return database;
    }

    public ElectronicaLabDbContext CreateDbContext() => new(_options);

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
}
