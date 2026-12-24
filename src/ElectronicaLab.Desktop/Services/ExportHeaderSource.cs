using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;

namespace ElectronicaLab.Desktop.Services;

/// <summary>Arma la cabecera de las exportaciones (fecha, usuario e identidad de cada contador).</summary>
public interface IExportHeaderSource
{
    /// <summary>Cabecera con los datos de este momento (identidad del FCA3100).</summary>
    /// <returns>Cabecera.</returns>
    ExportHeader Create();

    /// <summary>Datos de cada contador de la calibración (identidad, simulador, factor ppm y configuración aplicada del FPGA).</summary>
    /// <param name="calibration">Calibración que se exporta.</param>
    /// <returns>Un elemento por contador de la selección, en orden FCA3100, FPGA.</returns>
    IReadOnlyList<CounterExportInfo> CreateCounters(CalibrationDocument calibration);
}

/// <summary>Cabecera a partir de la sesión, los contadores y el reloj.</summary>
public sealed class ExportHeaderSource : IExportHeaderSource
{
    private readonly ISessionService _sessionService;
    private readonly IFca3100Client _client;
    private readonly IFpgaCounterClient? _fpgaClient;
    private readonly TimeProvider _timeProvider;

    /// <summary>Crea la fuente solo con el FCA3100 (el FPGA figura como «no conectado»).</summary>
    /// <param name="sessionService">Usuario que exporta.</param>
    /// <param name="client">FCA3100 (identidad).</param>
    /// <param name="timeProvider">Reloj.</param>
    public ExportHeaderSource(ISessionService sessionService, IFca3100Client client, TimeProvider timeProvider)
        : this(sessionService, client, null, timeProvider)
    {
    }

    /// <summary>Crea la fuente.</summary>
    /// <param name="sessionService">Usuario que exporta.</param>
    /// <param name="client">FCA3100 (identidad).</param>
    /// <param name="fpgaClient">Contador FPGA (identidad y ppm), o <c>null</c>.</param>
    /// <param name="timeProvider">Reloj.</param>
    public ExportHeaderSource(ISessionService sessionService, IFca3100Client client, IFpgaCounterClient? fpgaClient, TimeProvider timeProvider)
    {
        _sessionService = sessionService;
        _client = client;
        _fpgaClient = fpgaClient;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public ExportHeader Create() =>
        new(_timeProvider.GetUtcNow(), _sessionService.Current?.UserName ?? "(sin sesión)", Describe(_client.Identity), _client.IsSimulated);

    /// <inheritdoc />
    public IReadOnlyList<CounterExportInfo> CreateCounters(CalibrationDocument calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        return calibration.SelectedCounters.Select(counter => counter == CounterKind.Fca3100
                ? new CounterExportInfo(counter, Describe(_client.Identity), _client.IsSimulated, null)
                : new CounterExportInfo(
                    counter,
                    Describe(_fpgaClient?.Identity),
                    _fpgaClient?.IsSimulated ?? false,
                    FpgaPpm(calibration),
                    _fpgaClient?.AppliedSettings is { } applied ? FpgaMeasurementTrace.From(applied) : null))
            .ToList();
    }

    private static string? Describe(InstrumentIdentity? identity) => identity is null
        ? null
        : $"{identity.Manufacturer} {identity.Model} · serie {identity.SerialNumber} · firmware {identity.Firmware}";

    /// <summary>El factor con el que se midió (el de las lecturas guardadas); si aún no hay, el aplicado ahora.</summary>
    private double? FpgaPpm(CalibrationDocument calibration) =>
        calibration.Points
            .SelectMany(point => point.Rows)
            .Select(row => row.ReadingFor(CounterKind.Fpga))
            .FirstOrDefault(reading => reading is { IsCompleted: true })?.TimeBaseCorrectionPpm
        ?? _fpgaClient?.AppliedSettings?.TimeBaseCorrectionPpm;
}
