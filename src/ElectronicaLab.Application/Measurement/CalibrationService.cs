using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Measurement;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Measurement;

/// <summary>
/// Aplica, audita y persiste los factores K (QA-005, QA-007). Cualquier usuario autenticado puede cambiarlos
/// (decisión del usuario); la trazabilidad la da la auditoría con valores anterior y nuevo.
/// </summary>
public sealed partial class CalibrationService : ICalibrationService
{
    private readonly ICalibrationStore _store;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly TimeProvider _timeProvider;
    private readonly CalibrationFactors _factoryFactors;
    private readonly ILogger<CalibrationService> _logger;
    private CalibrationRecord? _lastChange;

    /// <summary>Crea el servicio.</summary>
    /// <param name="store">Persistencia de los factores.</param>
    /// <param name="sessionService">Usuario actual.</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="options">Factores de fábrica.</param>
    /// <param name="logger">Log técnico.</param>
    public CalibrationService(
        ICalibrationStore store,
        ISessionService sessionService,
        IAuditLog auditLog,
        TimeProvider timeProvider,
        IOptions<MeasurementOptions> options,
        ILogger<CalibrationService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _timeProvider = timeProvider;
        _factoryFactors = new CalibrationFactors(options.Value.ReferencePulsesPerLiter, options.Value.UnderTestPulsesPerLiter);
        _logger = logger;
    }

    /// <inheritdoc />
    public CalibrationRecord? LastChange => Volatile.Read(ref _lastChange);

    /// <inheritdoc />
    public CalibrationFactors Current => LastChange?.Factors ?? _factoryFactors;

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        CalibrationRecord? saved = await _store.GetAsync(cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _lastChange, saved);
    }

    /// <inheritdoc />
    public async Task<CalibrationRecord> ApplyAsync(CalibrationFactors factors, CancellationToken cancellationToken = default)
    {
        UserSession session = _sessionService.Current
            ?? throw new UnauthorizedAccessException("Tu sesión ha terminado. Vuelve a iniciar sesión.");
        factors.EnsureValid();
        CalibrationFactors previous = Current;

        // Primero se persiste: si falla el guardado, siguen los K anteriores y no queda nada a medias.
        var record = new CalibrationRecord(factors, _timeProvider.GetUtcNow(), session.UserName);
        await _store.SaveAsync(record, cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref _lastChange, record);

        await _auditLog.WriteAsync(
            new AuditEvent(AuditEventType.CalibrationFactorsChanged, session.UserId, session.UserName, Detail: DescribeChange(previous, factors)),
            cancellationToken).ConfigureAwait(false);
        LogApplied(session.UserId);
        return record;
    }

    /// <summary>Detalle de auditoría con valores anterior y nuevo (formato invariante para que no dependa de la cultura).</summary>
    /// <param name="previous">Factores anteriores.</param>
    /// <param name="current">Factores nuevos.</param>
    /// <returns>Texto corto.</returns>
    public static string DescribeChange(CalibrationFactors previous, CalibrationFactors current) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"k-patron={previous.ReferencePulsesPerLiter:R}->{current.ReferencePulsesPerLiter:R}; k-ibp={previous.UnderTestPulsesPerLiter:R}->{current.UnderTestPulsesPerLiter:R}");

    [LoggerMessage(Level = LogLevel.Information, Message = "Factores K cambiados por el usuario {UserId} (auditado).")]
    private partial void LogApplied(Guid userId);
}
