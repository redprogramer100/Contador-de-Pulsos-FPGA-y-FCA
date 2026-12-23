using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;

namespace ElectronicaLab.Desktop.Services;

/// <summary>Arma la cabecera de las exportaciones (fecha, usuario e identidad del contador).</summary>
public interface IExportHeaderSource
{
    /// <summary>Cabecera con los datos de este momento.</summary>
    /// <returns>Cabecera.</returns>
    ExportHeader Create();
}

/// <summary>Cabecera a partir de la sesión, el FCA3100 y el reloj.</summary>
public sealed class ExportHeaderSource : IExportHeaderSource
{
    private readonly ISessionService _sessionService;
    private readonly IFca3100Client _client;
    private readonly TimeProvider _timeProvider;

    /// <summary>Crea la fuente.</summary>
    /// <param name="sessionService">Usuario que exporta.</param>
    /// <param name="client">Contador (identidad).</param>
    /// <param name="timeProvider">Reloj.</param>
    public ExportHeaderSource(ISessionService sessionService, IFca3100Client client, TimeProvider timeProvider)
    {
        _sessionService = sessionService;
        _client = client;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public ExportHeader Create()
    {
        InstrumentIdentity? identity = _client.Identity;
        string? instrument = identity is null
            ? null
            : $"{identity.Manufacturer} {identity.Model} · serie {identity.SerialNumber} · firmware {identity.Firmware}";
        return new ExportHeader(_timeProvider.GetUtcNow(), _sessionService.Current?.UserName ?? "(sin sesión)", instrument, _client.IsSimulated);
    }
}
