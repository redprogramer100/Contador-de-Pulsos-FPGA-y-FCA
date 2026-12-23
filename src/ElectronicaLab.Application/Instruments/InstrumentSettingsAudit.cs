using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;

namespace ElectronicaLab.Application.Instruments;

/// <summary>
/// Audita los cambios de configuración de un instrumento que afectan a los resultados (ADR 0012 §4.5): el factor de
/// corrección ppm del contador FPGA (cambia el tiempo y la frecuencia de cada lectura) y el puerto usado.
/// </summary>
public interface IInstrumentSettingsAudit
{
    /// <summary>
    /// Registra <see cref="AuditEventType.InstrumentSettingsChanged"/> si cambió el ppm o el puerto del FPGA (detalle
    /// «contador=FPGA; ppm=0->16; puerto=COM4->COM5», solo con lo que cambió). No escribe nada si no cambió nada.
    /// </summary>
    /// <param name="previous">Configuración anterior, o <c>null</c> si no había.</param>
    /// <param name="current">Configuración nueva.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si se escribió una entrada.</returns>
    Task<bool> FpgaSettingsChangedAsync(FpgaCounterSettings? previous, FpgaCounterSettings current, CancellationToken cancellationToken = default);
}

/// <summary>Auditoría de configuración de instrumentos con el usuario de la sesión.</summary>
public sealed class InstrumentSettingsAudit : IInstrumentSettingsAudit
{
    /// <summary>Valor del detalle para el contador FPGA.</summary>
    public const string FpgaCounterName = "FPGA";

    private const string NoValue = "-";

    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;

    /// <summary>Crea el servicio.</summary>
    /// <param name="sessionService">Usuario de la sesión.</param>
    /// <param name="auditLog">Auditoría.</param>
    public InstrumentSettingsAudit(ISessionService sessionService, IAuditLog auditLog)
    {
        _sessionService = sessionService;
        _auditLog = auditLog;
    }

    /// <inheritdoc />
    public async Task<bool> FpgaSettingsChangedAsync(FpgaCounterSettings? previous, FpgaCounterSettings current, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var changes = new List<string>();
        double previousPpm = previous?.TimeBaseCorrectionPpm ?? 0;
        if (!previousPpm.Equals(current.TimeBaseCorrectionPpm))
        {
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"ppm={previousPpm:0.###}->{current.TimeBaseCorrectionPpm:0.###}"));
        }

        if (previous is not null && !previous.ValidationTolerancePpm.Equals(current.ValidationTolerancePpm))
        {
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"tolerancia-ppm={previous.ValidationTolerancePpm:0.###}->{current.ValidationTolerancePpm:0.###}"));
        }

        if (!string.Equals(previous?.LastPortName, current.LastPortName, StringComparison.OrdinalIgnoreCase) && current.LastPortName is not null)
        {
            changes.Add($"puerto={previous?.LastPortName ?? NoValue}->{current.LastPortName}");
        }

        if (changes.Count == 0)
        {
            return false;
        }

        UserSession? session = _sessionService.Current;
        string detail = $"contador={FpgaCounterName}; " + string.Join("; ", changes);
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.InstrumentSettingsChanged, session?.UserId, session?.UserName, Detail: detail), cancellationToken).ConfigureAwait(false);
        return true;
    }
}
