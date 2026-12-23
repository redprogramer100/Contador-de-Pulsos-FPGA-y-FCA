using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Audita la creación, la eliminación y el restablecimiento de puntos de caudal con el usuario de la sesión (mismo patrón que los KF:
/// <see cref="IAuditLog.WriteAsync"/>, cuyo fallo se registra y no interrumpe la medición).
/// </summary>
public sealed class CalibrationPointAudit : ICalibrationPointAudit
{
    /// <summary>Acción del detalle de auditoría al restablecer un punto.</summary>
    public const string ResetPointAction = "restablecer-punto";

    /// <summary>Acción del detalle de auditoría al restablecer toda la calibración.</summary>
    public const string ResetAllAction = "restablecer-todo";

    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;

    /// <summary>Crea el servicio.</summary>
    /// <param name="sessionService">Usuario de la sesión.</param>
    /// <param name="auditLog">Auditoría.</param>
    public CalibrationPointAudit(ISessionService sessionService, IAuditLog auditLog)
    {
        _sessionService = sessionService;
        _auditLog = auditLog;
    }

    /// <inheritdoc />
    public Task PointAddedAsync(int pointNumber, int pointCount, CancellationToken cancellationToken = default) =>
        WriteAsync(
            AuditEventType.CalibrationPointAdded,
            string.Create(CultureInfo.InvariantCulture, $"punto={pointNumber}; puntos={pointCount}"),
            cancellationToken);

    /// <inheritdoc />
    public Task PointRemovedAsync(int pointNumber, int completedRows, int pointCount, CancellationToken cancellationToken = default) =>
        WriteAsync(
            AuditEventType.CalibrationPointRemoved,
            string.Create(CultureInfo.InvariantCulture, $"punto={pointNumber}; filas-medidas={completedRows}; puntos={pointCount}"),
            cancellationToken);

    /// <inheritdoc />
    public Task PointResetAsync(int pointNumber, int completedRows, bool wholeCalibration, CancellationToken cancellationToken = default) =>
        WriteAsync(
            AuditEventType.CalibrationPointRemoved,
            string.Create(
                CultureInfo.InvariantCulture,
                $"punto={pointNumber}; filas-medidas={completedRows}; accion={(wholeCalibration ? ResetAllAction : ResetPointAction)}"),
            cancellationToken);

    private Task WriteAsync(AuditEventType type, string detail, CancellationToken cancellationToken)
    {
        UserSession? session = _sessionService.Current;
        return _auditLog.WriteAsync(new AuditEvent(type, session?.UserId, session?.UserName, Detail: detail), cancellationToken);
    }
}
