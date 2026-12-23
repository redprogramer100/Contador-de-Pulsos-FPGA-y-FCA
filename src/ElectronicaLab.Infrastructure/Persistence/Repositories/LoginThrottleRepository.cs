using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Infrastructure.Persistence.Repositories;

/// <summary>
/// Intentos con nombres inexistentes (QA-012). La clave es un HMAC del nombre normalizado: no se guarda el texto escrito.
/// La tabla se mantiene acotada: se purgan filas sin bloqueo vigente con más de un día y, si aún sobran, las más antiguas.
/// </summary>
public sealed class LoginThrottleRepository : ILoginThrottleRepository
{
    /// <summary>Máximo de filas guardadas.</summary>
    public const int MaxRows = 1000;

    /// <summary>Antigüedad a partir de la cual se purga una fila sin bloqueo vigente.</summary>
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(1);

    private const string Purpose = "unknown-login-v1";

    private readonly ElectronicaLabDbContext _context;
    private readonly IntegrityKeyProvider _integrity;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="context">Contexto de la unidad de trabajo.</param>
    /// <param name="integrity">HMAC del nombre.</param>
    public LoginThrottleRepository(ElectronicaLabDbContext context, IntegrityKeyProvider integrity)
    {
        _context = context;
        _integrity = integrity;
    }

    /// <inheritdoc />
    public async Task<LoginThrottle?> FindAsync(string normalizedUserName, CancellationToken cancellationToken = default)
    {
        string key = await HashAsync(normalizedUserName, cancellationToken).ConfigureAwait(false);
        return await _context.LoginThrottles.AsNoTracking().FirstOrDefaultAsync(row => row.KeyHash == key, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<LoginThrottle> GetOrCreateAsync(string normalizedUserName, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        string key = await HashAsync(normalizedUserName, cancellationToken).ConfigureAwait(false);
        LoginThrottle? existing = await _context.LoginThrottles.FirstOrDefaultAsync(row => row.KeyHash == key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        await PurgeAsync(nowUtc, cancellationToken).ConfigureAwait(false);
        var created = new LoginThrottle { KeyHash = key, LastFailureUtc = nowUtc };
        _context.LoginThrottles.Add(created);
        return created;
    }

    private async Task PurgeAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        DateTimeOffset cutoff = nowUtc - RetentionPeriod;
        List<LoginThrottle> stale = await _context.LoginThrottles
            .Where(row => row.LastFailureUtc < cutoff && (row.LockoutEndUtc == null || row.LockoutEndUtc < nowUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _context.LoginThrottles.RemoveRange(stale);

        int remaining = await _context.LoginThrottles.CountAsync(cancellationToken).ConfigureAwait(false) - stale.Count;
        if (remaining >= MaxRows)
        {
            List<LoginThrottle> oldest = await _context.LoginThrottles
                .OrderBy(row => row.LastFailureUtc)
                .Take(remaining - MaxRows + 1)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.LoginThrottles.RemoveRange(oldest.Except(stale));
        }
    }

    private Task<string> HashAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        _integrity.ComputeAsync(Purpose, [normalizedUserName], cancellationToken);
}
