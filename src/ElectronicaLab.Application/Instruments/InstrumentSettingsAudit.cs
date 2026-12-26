using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;

namespace ElectronicaLab.Application.Instruments;

/// <summary>
/// Audita los cambios de configuración de un instrumento que afectan a los resultados (ADR 0012 §4.5): el factor de
/// corrección ppm del contador FPGA (cambia el tiempo y la frecuencia de cada lectura), el filtro de ruido y la fuente de
/// cada canal (cambian qué pulsos se cuentan), el puerto usado y la prueba «Probar filtro».
/// </summary>
public interface IInstrumentSettingsAudit
{
    /// <summary>
    /// Registra <see cref="AuditEventType.InstrumentSettingsChanged"/> si cambió el ppm, la tolerancia, el filtro de ruido,
    /// la fuente o el flanco de un canal o el puerto del FPGA (detalle «contador=FPGA; ppm=0->16; filtro-patron-ns=0->200;
    /// puerto=COM4->COM5», solo con lo que cambió). No escribe nada si no cambió nada.
    /// </summary>
    /// <param name="previous">Configuración anterior, o <c>null</c> si no había.</param>
    /// <param name="current">Configuración nueva.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si se escribió una entrada.</returns>
    Task<bool> FpgaSettingsChangedAsync(FpgaCounterSettings? previous, FpgaCounterSettings current, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra la prueba «Probar filtro» del FPGA como <see cref="AuditEventType.InstrumentSettingsChanged"/>: durante la
    /// prueba se cambió temporalmente la configuración de los dos canales (detalle «contador=FPGA; prueba-filtro=pasa; …;
    /// restaurado=si»).
    /// </summary>
    /// <param name="result">Resultado de la prueba.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    Task FpgaFilterTestedAsync(FpgaFilterTestResult result, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra «Restaurar configuración de la placa» del FPGA como <see cref="AuditEventType.InstrumentSettingsChanged"/>
    /// (detalle «contador=FPGA; restaurar-placa=si; ppm=-16; filtro-patron-ns=200; filtro-ibp-ns=200; fuente-patron=1; fuente-ibp=3»).
    /// </summary>
    /// <param name="saved">Configuración que se reaplicó.</param>
    /// <param name="outcome">Resultado de la restauración.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    Task FpgaBoardRestoredAsync(FpgaCounterSettings saved, FpgaRestoreOutcome outcome, CancellationToken cancellationToken = default);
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

        if (previous is not null)
        {
            AddChannelChanges(changes, "patron", previous.Reference, current.Reference);
            AddChannelChanges(changes, "ibp", previous.UnderTest, current.UnderTest);
        }

        if (!string.Equals(previous?.LastPortName, current.LastPortName, StringComparison.OrdinalIgnoreCase) && current.LastPortName is not null)
        {
            changes.Add($"puerto={previous?.LastPortName ?? NoValue}->{current.LastPortName}");
        }

        if (changes.Count == 0)
        {
            return false;
        }

        await WriteAsync(string.Join("; ", changes), cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public Task FpgaFilterTestedAsync(FpgaFilterTestResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        return WriteAsync(result.AuditDetail(), cancellationToken);
    }

    /// <inheritdoc />
    public Task FpgaBoardRestoredAsync(FpgaCounterSettings saved, FpgaRestoreOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(outcome);
        string detail = string.Create(
            CultureInfo.InvariantCulture,
            $"restaurar-placa={outcome.AuditCode()}; ppm={saved.TimeBaseCorrectionPpm:0.###}; filtro-patron-ns={saved.Reference.FilterCycles * FpgaNoiseFilter.CycleNanoseconds}; filtro-ibp-ns={saved.UnderTest.FilterCycles * FpgaNoiseFilter.CycleNanoseconds}; fuente-patron={saved.Reference.Source}; fuente-ibp={saved.UnderTest.Source}");
        return WriteAsync(detail, cancellationToken);
    }

    private static void AddChannelChanges(List<string> changes, string role, FpgaChannelSettings? previous, FpgaChannelSettings? current)
    {
        if (previous is null || current is null)
        {
            return;
        }

        if (previous.FilterCycles != current.FilterCycles)
        {
            // En ns, que es como lo ve el usuario (1 ciclo = 10 ns).
            changes.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"filtro-{role}-ns={previous.FilterCycles * FpgaNoiseFilter.CycleNanoseconds}->{current.FilterCycles * FpgaNoiseFilter.CycleNanoseconds}"));
        }

        if (previous.Source != current.Source)
        {
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"fuente-{role}={previous.Source}->{current.Source}"));
        }

        if (previous.Edge != current.Edge)
        {
            changes.Add($"flanco-{role}={previous.Edge}->{current.Edge}");
        }
    }

    private async Task WriteAsync(string changes, CancellationToken cancellationToken)
    {
        UserSession? session = _sessionService.Current;
        string detail = $"contador={FpgaCounterName}; " + changes;
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.InstrumentSettingsChanged, session?.UserId, session?.UserName, Detail: detail), cancellationToken).ConfigureAwait(false);
    }
}
