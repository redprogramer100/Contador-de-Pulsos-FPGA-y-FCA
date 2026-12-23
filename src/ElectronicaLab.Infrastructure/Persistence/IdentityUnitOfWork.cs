using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Persistence.Repositories;
using ElectronicaLab.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Persistence;

/// <summary>
/// Unidad de trabajo de identidad: un <see cref="ElectronicaLabDbContext"/> de vida corta compartido por los repositorios.
/// Al guardar recalcula el MAC de integridad de cada usuario nuevo o modificado (ADR 0007).
/// </summary>
public sealed class IdentityUnitOfWork : IIdentityUnitOfWork
{
    private readonly ElectronicaLabDbContext _context;
    private readonly IntegrityKeyProvider _integrity;

    /// <summary>Crea la unidad de trabajo y se adueña del contexto (lo desecha al terminar).</summary>
    /// <param name="context">Contexto nuevo.</param>
    /// <param name="integrity">Clave y cálculo de MAC de integridad.</param>
    /// <param name="logger">Log técnico (registros manipulados).</param>
    public IdentityUnitOfWork(ElectronicaLabDbContext context, IntegrityKeyProvider integrity, ILogger logger)
    {
        _context = context;
        _integrity = integrity;
        Users = new UserRepository(context, integrity, logger);
        ResetCodes = new PasswordResetCodeRepository(context);
        RecoveryCodes = new RecoveryCodeRepository(context);
        LoginThrottles = new LoginThrottleRepository(context, integrity);
    }

    /// <inheritdoc />
    public IUserRepository Users { get; }

    /// <inheritdoc />
    public IPasswordResetCodeRepository ResetCodes { get; }

    /// <inheritdoc />
    public IRecoveryCodeRepository RecoveryCodes { get; }

    /// <inheritdoc />
    public ILoginThrottleRepository LoginThrottles { get; }

    /// <inheritdoc />
    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (EntityEntry<User> entry in _context.ChangeTracker.Entries<User>()
                     .Where(candidate => candidate.State is EntityState.Added or EntityState.Modified)
                     .ToList())
        {
            entry.Entity.IntegrityMac = await _integrity.ComputeAsync(UserIntegrity.Purpose, UserIntegrity.Fields(entry.Entity), cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("Otro proceso modificó el registro al mismo tiempo.", ex);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _context.DisposeAsync();
}
