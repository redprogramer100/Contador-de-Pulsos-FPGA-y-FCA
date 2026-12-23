using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Infrastructure.Persistence.Repositories;

/// <summary>Repositorio de códigos de restablecimiento.</summary>
public sealed class PasswordResetCodeRepository : IPasswordResetCodeRepository
{
    private readonly ElectronicaLabDbContext _context;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="context">Contexto de la unidad de trabajo.</param>
    public PasswordResetCodeRepository(ElectronicaLabDbContext context)
    {
        _context = context;
    }

    /// <inheritdoc />
    public Task<PasswordResetCode?> FindActiveAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        _context.PasswordResetCodes
            .Where(code => code.UserId == userId && code.ConsumedUtc == null && code.ExpiresUtc > nowUtc)
            .OrderByDescending(code => code.CreatedUtc)
            .FirstOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task<int> CountIssuedSinceAsync(Guid userId, DateTimeOffset sinceUtc, CancellationToken cancellationToken = default) =>
        _context.PasswordResetCodes.CountAsync(code => code.UserId == userId && code.CreatedUtc >= sinceUtc, cancellationToken);

    /// <inheritdoc />
    public async Task InvalidateAllAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        // Se cargan con seguimiento (no ExecuteUpdate) para que el cambio forme parte del mismo SaveChanges atómico.
        List<PasswordResetCode> active = await _context.PasswordResetCodes
            .Where(code => code.UserId == userId && code.ConsumedUtc == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (PasswordResetCode code in active)
        {
            code.ConsumedUtc = nowUtc;
        }

        // Incluye códigos añadidos en esta misma unidad de trabajo y aún no guardados.
        foreach (PasswordResetCode pending in _context.ChangeTracker.Entries<PasswordResetCode>()
                     .Where(entry => entry.State == EntityState.Added && entry.Entity.UserId == userId)
                     .Select(entry => entry.Entity))
        {
            pending.ConsumedUtc ??= nowUtc;
        }
    }

    /// <inheritdoc />
    public void Add(PasswordResetCode code) => _context.PasswordResetCodes.Add(code);
}
