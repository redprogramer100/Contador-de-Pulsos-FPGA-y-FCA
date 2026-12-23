using ElectronicaLab.Application.Instruments;

namespace ElectronicaLab.Application.Series;

/// <summary>Adquiere los datos crudos de una fila (un ciclo de compuerta y las frecuencias de A y B).</summary>
public interface IRowAcquirer
{
    /// <summary>
    /// Mide una fila: conteo A+B durante <paramref name="gate"/>, lectura final y, al terminar, frecuencia de A y de B.
    /// </summary>
    /// <param name="gate">Tiempo de medición T.</param>
    /// <param name="onProgress">Lecturas en vivo (se invoca desde un hilo de fondo), o <c>null</c>.</param>
    /// <param name="cancellationToken">Cancelación («Parar»): la compuerta se cierra y la fila se descarta.</param>
    /// <returns>Datos crudos de la fila.</returns>
    /// <exception cref="InstrumentException">Si el equipo no está armado o falla la comunicación.</exception>
    /// <exception cref="OperationCanceledException">Si se canceló.</exception>
    Task<RowAcquisition> AcquireAsync(TimeSpan gate, Action<RowProgress>? onProgress, CancellationToken cancellationToken);
}

/// <summary>
/// Secuencia de medición con el FCA3100 (decidida por el usuario): registros a cero y <c>TOT:GATE ON</c>; durante T se
/// consulta el conteo cada <see cref="PollInterval"/> (<c>FETC:ARR? -1</c>); al cumplirse T, <c>TOT:GATE OFF</c> y lectura
/// final; después se mide la frecuencia de A y de B (cambio a modo frecuencia y vuelta a conteo).
/// </summary>
public sealed class Fca3100RowAcquirer : IRowAcquirer
{
    /// <summary>Cada cuánto se consulta el conteo en vivo.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private readonly IFca3100Client _client;
    private readonly TimeProvider _timeProvider;

    /// <summary>Crea el adquisidor.</summary>
    /// <param name="client">Contador FCA3100 (real o simulado).</param>
    /// <param name="timeProvider">Reloj (esperas y tiempo transcurrido).</param>
    public Fca3100RowAcquirer(IFca3100Client client, TimeProvider timeProvider)
    {
        _client = client;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<RowAcquisition> AcquireAsync(TimeSpan gate, Action<RowProgress>? onProgress, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(gate, TimeSpan.Zero);
        await _client.OpenGateAsync(cancellationToken).ConfigureAwait(false);
        long startedAt = _timeProvider.GetTimestamp();
        try
        {
            while (true)
            {
                TimeSpan remaining = gate - _timeProvider.GetElapsedTime(startedAt);
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                await Task.Delay(remaining < PollInterval ? remaining : PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
                TimeSpan elapsed = _timeProvider.GetElapsedTime(startedAt);
                if (elapsed < gate)
                {
                    Fca3100Counts counts = await _client.ReadCountsAsync(cancellationToken).ConfigureAwait(false);
                    onProgress?.Invoke(new RowProgress(counts.PulsesA, counts.PulsesB, elapsed, gate - elapsed));
                }
            }
        }
        catch
        {
            // Parar o fallo: la compuerta no puede quedar abierta. Si la sesión ya se cerró por el fallo, no hay nada que cerrar.
            await TryCloseGateAsync().ConfigureAwait(false);
            throw;
        }

        Fca3100GateResult result = await _client.CloseGateAsync(CancellationToken.None).ConfigureAwait(false);
        onProgress?.Invoke(new RowProgress(result.PulsesA, result.PulsesB, result.Duration, TimeSpan.Zero));

        // Al terminar el conteo de la fila se pide la frecuencia al equipo: primero A (patrón) y luego B (IBP).
        double? referenceHz = await _client.MeasureFrequencyAsync(CounterInput.A, cancellationToken).ConfigureAwait(false);
        double? underTestHz = await _client.MeasureFrequencyAsync(CounterInput.B, cancellationToken).ConfigureAwait(false);
        return new RowAcquisition(result.PulsesA, result.PulsesB, result.Duration, referenceHz, underTestHz);
    }

    private async Task TryCloseGateAsync()
    {
        try
        {
            await _client.CloseGateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (InstrumentException)
        {
            // El cliente ya registró el fallo y dejó el estado en Error; aquí solo se evita ocultar la causa original.
        }
    }
}
