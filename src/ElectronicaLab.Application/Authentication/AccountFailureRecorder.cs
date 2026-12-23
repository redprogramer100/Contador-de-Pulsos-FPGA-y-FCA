using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Authentication;

/// <summary>
/// Registra un fallo de contraseña sobre la cuenta aplicando <see cref="LockoutPolicy"/>. Los contadores son token de
/// concurrencia (QA-017): si otro intento simultáneo guardó antes, se recarga y se vuelve a aplicar, así ningún fallo se pierde.
/// Lo usan el inicio de sesión y la reautenticación (cambio de contraseña, regenerar códigos; QA-004).
/// </summary>
public sealed class AccountFailureRecorder
{
    /// <summary>Reintentos ante conflicto de concurrencia.</summary>
    public const int MaxConcurrencyRetries = 5;

    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly SecurityOptions _options;

    /// <summary>Crea el registrador.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo.</param>
    /// <param name="options">Opciones de bloqueo.</param>
    public AccountFailureRecorder(IIdentityUnitOfWorkFactory unitOfWorkFactory, SecurityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _unitOfWorkFactory = unitOfWorkFactory;
        _options = options;
    }

    /// <summary>Suma un fallo a la cuenta y la bloquea si corresponde.</summary>
    /// <param name="userId">Cuenta.</param>
    /// <param name="nowUtc">Hora actual.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Nuevo estado y si este fallo provocó el bloqueo.</returns>
    public async Task<(LockoutState State, bool LockedNow)> RegisterAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
            User? user = await unitOfWork.Users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false);
            if (user is null)
            {
                return (default, false);
            }

            var current = new LockoutState(user.FailedLoginCount, user.LockoutLevel, user.LockoutEndUtc);
            (LockoutState next, bool lockedNow) = LockoutPolicy.RegisterFailure(current, nowUtc, _options);
            user.FailedLoginCount = next.FailedCount;
            user.LockoutLevel = next.Level;
            user.LockoutEndUtc = next.LockoutEndUtc;
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return (next, lockedNow);
            }
            catch (ConcurrencyConflictException) when (attempt < MaxConcurrencyRetries)
            {
                // Otro intento guardó primero: se repite con los valores recién leídos.
            }
        }
    }
}
