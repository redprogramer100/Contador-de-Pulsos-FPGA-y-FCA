using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.PasswordReset;

/// <summary>
/// Restablecimiento de contraseña por código de correo o por código de recuperación (ADR 0003).
/// No revela si una cuenta o correo existe: misma respuesta y duración mínima en la solicitud, mensaje único al confirmar.
/// </summary>
public sealed partial class PasswordResetService : IPasswordResetService
{
    /// <summary>Duración mínima por defecto de <see cref="RequestEmailCodeAsync"/> (iguala tiempos exista o no el correo).</summary>
    public static readonly TimeSpan DefaultMinimumRequestDuration = TimeSpan.FromSeconds(1.5);

    /// <summary>Código de relleno que se verifica cuando la cuenta no existe, para igualar el coste.</summary>
    private const string DummyCode = "00000000";

    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromHours(1);

    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICodeHasher _codeHasher;
    private readonly ISecretCodeGenerator _codeGenerator;
    private readonly IEmailSender _emailSender;
    private readonly IAuditLog _auditLog;
    private readonly AccountRequestValidator _validator;
    private readonly SecurityEmailNotifier _notifier;
    private readonly ResetAttemptLimiter _attemptLimiter;
    private readonly TimeProvider _timeProvider;
    private readonly PasswordResetOptions _options;
    private readonly ILogger<PasswordResetService> _logger;

    /// <summary>Crea el servicio.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo.</param>
    /// <param name="passwordHasher">Hasher de contraseñas.</param>
    /// <param name="codeHasher">HMAC de códigos.</param>
    /// <param name="codeGenerator">Generador de códigos.</param>
    /// <param name="emailSender">Remitente (solo para saber si está configurado).</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="validator">Validador de contraseñas.</param>
    /// <param name="notifier">Correos de seguridad en segundo plano.</param>
    /// <param name="attemptLimiter">Limitador de intentos del equipo.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="options">Opciones de restablecimiento.</param>
    /// <param name="logger">Log técnico.</param>
    public PasswordResetService(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ICodeHasher codeHasher,
        ISecretCodeGenerator codeGenerator,
        IEmailSender emailSender,
        IAuditLog auditLog,
        AccountRequestValidator validator,
        SecurityEmailNotifier notifier,
        ResetAttemptLimiter attemptLimiter,
        TimeProvider timeProvider,
        IOptions<PasswordResetOptions> options,
        ILogger<PasswordResetService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _unitOfWorkFactory = unitOfWorkFactory;
        _passwordHasher = passwordHasher;
        _codeHasher = codeHasher;
        _codeGenerator = codeGenerator;
        _emailSender = emailSender;
        _auditLog = auditLog;
        _validator = validator;
        _notifier = notifier;
        _attemptLimiter = attemptLimiter;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Duración mínima de la solicitud de código. Las pruebas la ponen a cero.</summary>
    internal TimeSpan MinimumRequestDuration { get; set; } = DefaultMinimumRequestDuration;

    /// <inheritdoc />
    public async Task RequestEmailCodeAsync(string email, CancellationToken cancellationToken = default)
    {
        long started = _timeProvider.GetTimestamp();
        string outcome = await TryIssueEmailCodeAsync(email, cancellationToken).ConfigureAwait(false);
        LogRequestProcessed(outcome);

        TimeSpan remaining = MinimumRequestDuration - _timeProvider.GetElapsedTime(started);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<PasswordResetResult> ResetWithEmailCodeAsync(EmailCodeResetRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_attemptLimiter.IsLimited())
        {
            return new PasswordResetResult(PasswordResetStatus.TooManyAttempts, []);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByEmailAsync(IdentityNormalizer.NormalizeEmail(request.Email), cancellationToken).ConfigureAwait(false);
        PasswordResetCode? active = user is { IsActive: true }
            ? await unitOfWork.ResetCodes.FindActiveAsync(user.Id, now, cancellationToken).ConfigureAwait(false)
            : null;

        if (user is null || active is null)
        {
            _codeHasher.Verify(DummyCode, string.Empty);
            return await RejectCodeAsync(user, "metodo=correo; motivo=sin-codigo-vigente", cancellationToken).ConfigureAwait(false);
        }

        if (!_codeHasher.Verify(request.Code ?? string.Empty, active.CodeHash))
        {
            await RegisterCodeFailureAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
            return await RejectCodeAsync(user, "metodo=correo; motivo=codigo-incorrecto", cancellationToken).ConfigureAwait(false);
        }

        // La política solo se evalúa DESPUÉS de validar el código, para no dar pistas a quien no lo tiene.
        IReadOnlyList<string> errors = _validator.ValidateNewPassword(request.NewPassword, request.ConfirmPassword, user.UserName, user.Email);
        if (errors.Count > 0)
        {
            return new PasswordResetResult(PasswordResetStatus.PasswordRejected, errors);
        }

        await CompleteResetAsync(unitOfWork, user, request.NewPassword, now, cancellationToken).ConfigureAwait(false);
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.PasswordResetCompleted, user.Id, user.UserName, Detail: "metodo=correo"), cancellationToken).ConfigureAwait(false);
        return new PasswordResetResult(PasswordResetStatus.Success, []);
    }

    /// <inheritdoc />
    public async Task<PasswordResetResult> ResetWithRecoveryCodeAsync(RecoveryCodeResetRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_attemptLimiter.IsLimited())
        {
            return new PasswordResetResult(PasswordResetStatus.TooManyAttempts, []);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByUserNameAsync(IdentityNormalizer.NormalizeUserName(request.UserName), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<RecoveryCode> unused = user is { IsActive: true }
            ? await unitOfWork.RecoveryCodes.ListUnusedAsync(user.Id, cancellationToken).ConfigureAwait(false)
            : [];

        // Se recorren TODOS los códigos (sin cortar al encontrar uno) para que el tiempo no dependa de la posición.
        RecoveryCode? match = null;
        foreach (RecoveryCode candidate in unused)
        {
            if (_codeHasher.Verify(request.RecoveryCode ?? string.Empty, candidate.CodeHash))
            {
                match ??= candidate;
            }
        }

        if (user is null || match is null)
        {
            return await RejectCodeAsync(user, "metodo=recuperacion; motivo=codigo-incorrecto", cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<string> errors = _validator.ValidateNewPassword(request.NewPassword, request.ConfirmPassword, user.UserName, user.Email);
        if (errors.Count > 0)
        {
            return new PasswordResetResult(PasswordResetStatus.PasswordRejected, errors);
        }

        match.UsedUtc = now;
        await CompleteResetAsync(unitOfWork, user, request.NewPassword, now, cancellationToken).ConfigureAwait(false);
        int remaining = unused.Count - 1;
        await _auditLog.WriteAsync(
            new AuditEvent(AuditEventType.PasswordResetCompleted, user.Id, user.UserName, Detail: $"metodo=recuperacion; restantes={remaining}"),
            cancellationToken).ConfigureAwait(false);
        return new PasswordResetResult(PasswordResetStatus.Success, [], remaining);
    }

    /// <inheritdoc />
    public Task<bool> IsEmailResetAvailableAsync(CancellationToken cancellationToken = default) => _emailSender.IsConfiguredAsync(cancellationToken);

    private async Task<string> TryIssueEmailCodeAsync(string email, CancellationToken cancellationToken)
    {
        string normalizedEmail = IdentityNormalizer.NormalizeEmail(email);
        if (normalizedEmail.Length == 0 || normalizedEmail.Length > AccountRequestValidator.MaxEmailLength)
        {
            await AuditRequestAsync(null, "resultado=correo-invalido", cancellationToken).ConfigureAwait(false);
            return "correo-invalido";
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByEmailAsync(normalizedEmail, cancellationToken).ConfigureAwait(false);
        if (user is null || !user.IsActive)
        {
            // Se audita sin usuario ni correo: no hay que guardar texto libre de un posible atacante.
            await AuditRequestAsync(null, "resultado=sin-cuenta", cancellationToken).ConfigureAwait(false);
            return "sin-cuenta";
        }

        string? limitReason = await GetRateLimitReasonAsync(unitOfWork, user.Id, now, cancellationToken).ConfigureAwait(false);
        if (limitReason is not null)
        {
            await AuditRequestAsync(user, $"resultado={limitReason}", cancellationToken).ConfigureAwait(false);
            return limitReason;
        }

        string code = _codeGenerator.GenerateNumericCode(_options.CodeDigits);
        await unitOfWork.ResetCodes.InvalidateAllAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        unitOfWork.ResetCodes.Add(new PasswordResetCode
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            CodeHash = _codeHasher.Hash(code),
            CreatedUtc = now,
            ExpiresUtc = now.AddMinutes(_options.CodeLifetimeMinutes),
        });
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _notifier.QueueResetCode(user.Email, user.UserName, code, _options.CodeLifetimeMinutes);
        await AuditRequestAsync(user, "resultado=enviado", cancellationToken).ConfigureAwait(false);
        return "enviado";
    }

    /// <summary>
    /// Suma un intento fallido al código vigente; al llegar al máximo lo invalida aunque luego se escriba bien.
    /// <c>FailedAttempts</c> y <c>ConsumedUtc</c> son token de concurrencia (QA-017): si otro intento simultáneo guardó antes,
    /// se recarga y se repite, de modo que nunca se superan los intentos permitidos.
    /// </summary>
    private async Task RegisterCodeFailureAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
            PasswordResetCode? active = await unitOfWork.ResetCodes.FindActiveAsync(userId, now, cancellationToken).ConfigureAwait(false);
            if (active is null)
            {
                return;
            }

            active.FailedAttempts++;
            if (active.FailedAttempts >= _options.MaxCodeAttempts)
            {
                active.ConsumedUtc = now;
            }

            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (ConcurrencyConflictException) when (attempt < AccountFailureRecorderRetries)
            {
                // Otro intento guardó primero: se repite con el valor actualizado.
            }
        }
    }

    private const int AccountFailureRecorderRetries = Authentication.AccountFailureRecorder.MaxConcurrencyRetries;

    private async Task<string?> GetRateLimitReasonAsync(IIdentityUnitOfWork unitOfWork, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset cooldownStart = now.AddSeconds(-_options.ResendCooldownSeconds);
        if (await unitOfWork.ResetCodes.CountIssuedSinceAsync(userId, cooldownStart, cancellationToken).ConfigureAwait(false) > 0)
        {
            return "limitado-espera";
        }

        int lastHour = await unitOfWork.ResetCodes.CountIssuedSinceAsync(userId, now - RateLimitWindow, cancellationToken).ConfigureAwait(false);
        return lastHour >= _options.MaxRequestsPerHour ? "limitado-hora" : null;
    }

    private async Task CompleteResetAsync(IIdentityUnitOfWork unitOfWork, User user, string newPassword, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string hash = await Task.Run(() => _passwordHasher.Hash(newPassword), cancellationToken).ConfigureAwait(false);
        user.ApplyNewPassword(hash, now);
        await unitOfWork.ResetCodes.InvalidateAllAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _notifier.QueuePasswordChanged(user.Email, user.UserName);
        LogPasswordReset(user.Id);
    }

    private async Task<PasswordResetResult> RejectCodeAsync(User? user, string detail, CancellationToken cancellationToken)
    {
        _attemptLimiter.RegisterFailure();
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.PasswordResetFailed, user?.Id, user?.UserName, Detail: detail), cancellationToken).ConfigureAwait(false);
        return new PasswordResetResult(PasswordResetStatus.InvalidOrExpiredCode, []);
    }

    private Task AuditRequestAsync(User? user, string detail, CancellationToken cancellationToken) =>
        _auditLog.WriteAsync(new AuditEvent(AuditEventType.PasswordResetRequested, user?.Id, user?.UserName, Detail: detail), cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Solicitud de código de restablecimiento procesada: {Outcome}.")]
    private partial void LogRequestProcessed(string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contraseña restablecida para el usuario {UserId}.")]
    private partial void LogPasswordReset(Guid userId);
}
