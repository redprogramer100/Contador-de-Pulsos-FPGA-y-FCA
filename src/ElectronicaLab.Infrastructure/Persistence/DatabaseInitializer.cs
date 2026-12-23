using System.Data;
using System.Data.Common;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Persistence;

/// <summary>Crea la carpeta de datos, aplica migraciones, activa WAL y comprueba la integridad de SQLite.</summary>
public sealed partial class DatabaseInitializer : IDatabaseInitializer
{
    /// <summary>Respuesta de SQLite cuando la base está sana.</summary>
    public const string IntegrityOkResult = "ok";

    private readonly IDbContextFactory<ElectronicaLabDbContext> _contextFactory;
    private readonly StoragePaths _paths;
    private readonly ILogger<DatabaseInitializer> _logger;

    /// <summary>Crea el inicializador.</summary>
    /// <param name="contextFactory">Fábrica de contextos.</param>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="logger">Log técnico.</param>
    public DatabaseInitializer(IDbContextFactory<ElectronicaLabDbContext> contextFactory, StoragePaths paths, ILogger<DatabaseInitializer> logger)
    {
        _contextFactory = contextFactory;
        _paths = paths;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _paths.EnsureDataDirectory();
        await using ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<string> pending = await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
        int pendingCount = pending.Count();
        await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

        // WAL: lecturas y escrituras concurrentes sin bloquear (p. ej. auditoría mientras se guarda un usuario).
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
        LogInitialized(pendingCount);
    }

    /// <inheritdoc />
    public async Task<bool> CheckIntegrityAsync(CancellationToken cancellationToken = default)
    {
        await using ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        DbConnection connection = context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        var problems = new List<string>();
        await using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                problems.Add(reader.GetString(0));
            }
        }

        bool healthy = problems.Count == 1 && string.Equals(problems[0], IntegrityOkResult, StringComparison.OrdinalIgnoreCase);
        if (!healthy)
        {
            LogIntegrityFailed(problems.Count);
        }

        return healthy;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Base de datos lista ({PendingCount} migraciones aplicadas).")]
    private partial void LogInitialized(int pendingCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "PRAGMA integrity_check informó {ProblemCount} problemas en la base de datos.")]
    private partial void LogIntegrityFailed(int problemCount);
}
