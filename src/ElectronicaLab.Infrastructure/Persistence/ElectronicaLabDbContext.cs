using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Infrastructure.Persistence;

/// <summary>
/// Contexto EF Core de la base local SQLite. Se crea con <c>IDbContextFactory</c> y vive lo que dura un caso de uso.
/// </summary>
public sealed class ElectronicaLabDbContext : DbContext
{
    /// <summary>Crea el contexto.</summary>
    /// <param name="options">Opciones (proveedor y cadena de conexión).</param>
    public ElectronicaLabDbContext(DbContextOptions<ElectronicaLabDbContext> options)
        : base(options)
    {
    }

    /// <summary>Usuarios.</summary>
    public DbSet<User> Users => Set<User>();

    /// <summary>Códigos de restablecimiento por correo.</summary>
    public DbSet<PasswordResetCode> PasswordResetCodes => Set<PasswordResetCode>();

    /// <summary>Códigos de recuperación.</summary>
    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();

    /// <summary>Intentos con nombres de usuario inexistentes (QA-012).</summary>
    public DbSet<LoginThrottle> LoginThrottles => Set<LoginThrottle>();

    /// <summary>Registro de auditoría encadenado.</summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ElectronicaLabDbContext).Assembly);
    }

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksDateTimeOffsetConverter>();
        configurationBuilder.Properties<UserRole>().HaveConversion<string>().HaveMaxLength(32);
        configurationBuilder.Properties<AuditEventType>().HaveConversion<string>().HaveMaxLength(64);
    }
}
