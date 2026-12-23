using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Persistence.Repositories;

/// <summary>
/// Repositorio de usuarios sobre el contexto de la unidad de trabajo. Las búsquedas que alimentan decisiones de seguridad
/// (inicio de sesión, restablecimiento, cuenta) verifican el MAC de integridad: un registro modificado fuera de la app se
/// trata como inexistente (respuesta genérica) y se registra. La verificación de arranque lo detecta y bloquea la app.
/// </summary>
public sealed partial class UserRepository : IUserRepository
{
    private readonly ElectronicaLabDbContext _context;
    private readonly IntegrityKeyProvider _integrity;
    private readonly ILogger _logger;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="context">Contexto de la unidad de trabajo.</param>
    /// <param name="integrity">Verificación del MAC de usuarios.</param>
    /// <param name="logger">Log técnico.</param>
    public UserRepository(ElectronicaLabDbContext context, IntegrityKeyProvider integrity, ILogger logger)
    {
        _context = context;
        _integrity = integrity;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<User?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await VerifiedAsync(await _context.Users.FirstOrDefaultAsync(user => user.Id == id, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<User?> FindByUserNameAsync(string normalizedUserName, CancellationToken cancellationToken = default) =>
        await VerifiedAsync(
            await _context.Users.FirstOrDefaultAsync(user => user.NormalizedUserName == normalizedUserName, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default) =>
        await VerifiedAsync(
            await _context.Users.FirstOrDefaultAsync(user => user.NormalizedEmail == normalizedEmail, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<bool> AnyActiveAdministratorAsync(CancellationToken cancellationToken = default) =>
        _context.Users.AnyAsync(user => user.IsActive && user.Role == UserRole.Administrator, cancellationToken);

    /// <inheritdoc />
    public Task<bool> AnyAsync(CancellationToken cancellationToken = default) => _context.Users.AnyAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken = default) =>
        await _context.Users.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(User user) => _context.Users.Add(user);

    private async Task<User?> VerifiedAsync(User? user, CancellationToken cancellationToken)
    {
        if (user is null || await _integrity.VerifyAsync(UserIntegrity.Purpose, UserIntegrity.Fields(user), user.IntegrityMac, cancellationToken).ConfigureAwait(false))
        {
            return user;
        }

        LogTamperedUser(user.Id);
        _context.Entry(user).State = EntityState.Detached;
        return null;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "El usuario {UserId} fue modificado fuera de la aplicación (MAC de integridad inválido); se ignora.")]
    private partial void LogTamperedUser(Guid userId);
}
