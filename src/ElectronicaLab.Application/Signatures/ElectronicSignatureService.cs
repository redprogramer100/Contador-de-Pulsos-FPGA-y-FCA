using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Signatures;

/// <summary>Firma electrónica con la contraseña del usuario de la sesión (ver <see cref="IElectronicSignatureService"/>).</summary>
public sealed partial class ElectronicSignatureService : IElectronicSignatureService
{
    /// <summary>Mensaje si la contraseña está vacía o no es correcta.</summary>
    public const string WrongPasswordMessage = "La contraseña no es correcta. No se guardó nada; vuelve a escribirla.";

    /// <summary>Mensaje si la cuenta quedó bloqueada.</summary>
    public const string LockedOutMessage = "Demasiados intentos con una contraseña incorrecta. Por seguridad se cerró la sesión y no se guardó nada; espera unos minutos y vuelve a entrar.";

    /// <summary>Mensaje si no hay sesión.</summary>
    public const string SessionEndedMessage = "Tu sesión ha terminado. Vuelve a iniciar sesión; no se guardó nada.";

    private const string AuditOperation = "operacion=firma-electronica";

    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly ISessionService _sessionService;
    private readonly TimeProvider _timeProvider;
    private readonly CurrentUserReauthenticator _reauthenticator;
    private readonly ElectronicSignatureLedger _ledger;
    private readonly ILogger<ElectronicSignatureService> _logger;

    /// <summary>Crea el servicio.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo (usuario y contadores de fallos).</param>
    /// <param name="passwordHasher">Hasher PBKDF2.</param>
    /// <param name="sessionService">Sesión actual.</param>
    /// <param name="auditLog">Auditoría (fallos de contraseña y bloqueos).</param>
    /// <param name="timeProvider">Reloj (momento de la firma).</param>
    /// <param name="securityOptions">Bloqueo progresivo (el mismo del inicio de sesión).</param>
    /// <param name="ledger">Registro de firmas de un solo uso (el mismo que usan las operaciones firmadas).</param>
    /// <param name="logger">Log técnico (sin contraseñas).</param>
    public ElectronicSignatureService(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ISessionService sessionService,
        IAuditLog auditLog,
        TimeProvider timeProvider,
        IOptions<SecurityOptions> securityOptions,
        ElectronicSignatureLedger ledger,
        ILogger<ElectronicSignatureService> logger)
    {
        ArgumentNullException.ThrowIfNull(securityOptions);
        ArgumentNullException.ThrowIfNull(ledger);
        _ledger = ledger;
        _unitOfWorkFactory = unitOfWorkFactory;
        _sessionService = sessionService;
        _timeProvider = timeProvider;
        _logger = logger;
        _reauthenticator = new CurrentUserReauthenticator(unitOfWorkFactory, passwordHasher, sessionService, auditLog, timeProvider, securityOptions.Value);
    }

    /// <inheritdoc />
    public async Task<ElectronicSignatureResult> SignAsync(string password, string meaning, string? reason, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meaning);
        string? cleanReason = ElectronicSignatureRules.NormalizeReason(reason);
        if (cleanReason is { Length: > ElectronicSignatureRules.MaxReasonLength })
        {
            return Failure(
                ElectronicSignatureStatus.InvalidReason,
                string.Create(CultureInfo.CurrentCulture, $"El motivo admite como máximo {ElectronicSignatureRules.MaxReasonLength} caracteres; acórtalo."));
        }

        if (_sessionService.Current is not { } session)
        {
            return Failure(ElectronicSignatureStatus.SessionEnded, SessionEndedMessage);
        }

        // Una contraseña vacía no se comprueba: no es un intento de adivinarla y no debe contar para el bloqueo.
        if (string.IsNullOrEmpty(password))
        {
            return Failure(ElectronicSignatureStatus.WrongPassword, "Escribe tu contraseña para firmar.");
        }

        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByIdAsync(session.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || !user.IsActive)
        {
            return Failure(ElectronicSignatureStatus.SessionEnded, SessionEndedMessage);
        }

        ReauthenticationStatus status = await _reauthenticator.VerifyAsync(user, password, AuditOperation, cancellationToken).ConfigureAwait(false);
        switch (status)
        {
            case ReauthenticationStatus.Verified:
                await ResetFailedAttemptsAsync(unitOfWork, user, cancellationToken).ConfigureAwait(false);
                LogSigned(user.Id);
                ElectronicSignature signature = _ledger.Issue(new ElectronicSignature(user.Id, user.UserName, _timeProvider.GetUtcNow(), meaning.Trim(), cleanReason));
                return new ElectronicSignatureResult(ElectronicSignatureStatus.Accepted, signature, null);
            case ReauthenticationStatus.WrongPassword:
                LogRejected(user.Id);
                return Failure(ElectronicSignatureStatus.WrongPassword, WrongPasswordMessage);
            default:
                LogRejected(user.Id);
                return Failure(ElectronicSignatureStatus.LockedOut, LockedOutMessage);
        }
    }

    /// <summary>
    /// Una firma correcta pone a cero los fallos acumulados, como un inicio de sesión correcto (QA2-012): el bloqueo es por
    /// fallos consecutivos. No toca el nivel de bloqueo. Si otro intento guardó a la vez, se deja como está (es lo prudente).
    /// </summary>
    private async Task ResetFailedAttemptsAsync(IIdentityUnitOfWork unitOfWork, User user, CancellationToken cancellationToken)
    {
        if (!CurrentUserReauthenticator.ResetFailedAttempts(user))
        {
            return;
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            LogResetSkipped(user.Id);
        }
    }

    private static ElectronicSignatureResult Failure(ElectronicSignatureStatus status, string message) => new(status, null, message);

    [LoggerMessage(Level = LogLevel.Information, Message = "Firma electrónica emitida para el usuario {UserId}.")]
    private partial void LogSigned(Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pusieron a cero los fallos de contraseña del usuario {UserId} tras firmar: otro intento guardó a la vez.")]
    private partial void LogResetSkipped(Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Firma electrónica rechazada para el usuario {UserId} (contraseña incorrecta o cuenta bloqueada).")]
    private partial void LogRejected(Guid userId);
}
