using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Infrastructure.Persistence.Repositories;

/// <summary>Repositorio de códigos de recuperación.</summary>
public sealed class RecoveryCodeRepository : IRecoveryCodeRepository
{
    private readonly ElectronicaLabDbContext _context;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="context">Contexto de la unidad de trabajo.</param>
    public RecoveryCodeRepository(ElectronicaLabDbContext context)
    {
        _context = context;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RecoveryCode>> ListUnusedAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await _context.RecoveryCodes
            .Where(code => code.UserId == userId && code.UsedUtc == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    /// <inheritdoc />
    public async Task DeleteAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        // Con seguimiento para que el borrado y la inserción de los nuevos códigos sean una sola transacción.
        List<RecoveryCode> existing = await _context.RecoveryCodes
            .Where(code => code.UserId == userId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _context.RecoveryCodes.RemoveRange(existing);
    }

    /// <inheritdoc />
    public void AddRange(IEnumerable<RecoveryCode> codes) => _context.RecoveryCodes.AddRange(codes);
}
