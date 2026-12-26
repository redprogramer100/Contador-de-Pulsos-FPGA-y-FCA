namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>Resultado de restaurar la configuración guardada en la placa del FPGA.</summary>
/// <param name="Verified"><c>true</c> si <c>CH?</c> confirma la fuente, el flanco y el filtro de los dos canales.</param>
/// <param name="Channels">Canales leídos con <c>CH?</c> después de restaurar (vacía si no se pudieron leer).</param>
/// <param name="Problem">Motivo si no se pudo verificar, o <c>null</c>.</param>
/// <param name="Attempted">
/// <c>false</c> si no hizo falta restaurar porque no se llegó a cambiar nada en la placa (p. ej. la prueba no se ejecutó
/// por haber otra compuerta abierta).
/// </param>
public sealed record FpgaRestoreOutcome(bool Verified, IReadOnlyList<FpgaChannelSettings> Channels, string? Problem, bool Attempted = true)
{
    /// <summary>No se tocó la placa, así que no hubo nada que restaurar.</summary>
    public static FpgaRestoreOutcome NotNeeded { get; } = new(false, [], null, Attempted: false);

    /// <summary>Texto para el usuario («Se restauró…», «ATENCIÓN: …» o «No se cambió nada en la placa»).</summary>
    /// <returns>Texto.</returns>
    public string Describe()
    {
        if (!Attempted)
        {
            return "No se cambió nada en la placa.";
        }

        return Verified
            ? "Se restauró la configuración guardada (comprobada con CH?)."
            : "ATENCIÓN: " + (Problem ?? "no se pudo comprobar la configuración restaurada.") + " " + FpgaBoardRestorer.ManualRecoveryHint;
    }

    /// <summary>Código para la auditoría: <c>si</c>, <c>no</c> o <c>no-hacia-falta</c>.</summary>
    /// <returns>Código.</returns>
    public string AuditCode() => !Attempted ? "no-hacia-falta" : Verified ? "si" : "no";
}

/// <summary>
/// Vuelve a dejar la placa con la configuración guardada (lo usan «Probar filtro» al terminar y «Restaurar configuración
/// de la placa»): <c>CLR</c> si hay una compuerta abierta (un <c>ERR 3</c> en MANUAL se tolera: los <c>CH:</c> se admiten
/// igual en MAN, guía §3.5), reaplicación de <c>CH:SRC</c>, <c>CH:EDGE</c> y <c>CH:FILT</c> de los dos canales y
/// comprobación con <c>CH?</c>. Nunca usa el token del usuario: una restauración a medias sería peor que esperar.
/// </summary>
public sealed class FpgaBoardRestorer
{
    /// <summary>Qué hacer si no se pudo restaurar.</summary>
    public const string ManualRecoveryHint = "Pulsa «Restaurar configuración de la placa» o desconecta y vuelve a conectar el contador FPGA antes de medir.";

    private readonly IFpgaCounterClient _client;

    /// <summary>Crea el servicio.</summary>
    /// <param name="client">Cliente del contador FPGA (conectado).</param>
    public FpgaBoardRestorer(IFpgaCounterClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <summary><c>true</c> si el canal leído con <c>CH?</c> coincide en número, fuente, flanco y filtro (el rótulo no cuenta).</summary>
    /// <param name="actual">Leído.</param>
    /// <param name="expected">Esperado.</param>
    /// <returns><c>true</c> si coincide.</returns>
    public static bool SameHardware(FpgaChannelSettings actual, FpgaChannelSettings expected)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expected);
        return actual.Channel == expected.Channel && actual.Source == expected.Source && actual.Edge == expected.Edge && actual.FilterCycles == expected.FilterCycles;
    }

    /// <summary>
    /// Restaura y comprueba. No lanza por fallos del equipo: los indica en el resultado. Una excepción inesperada (no del
    /// equipo) se propaga.
    /// </summary>
    /// <param name="saved">Configuración guardada.</param>
    /// <param name="clearGateFirst"><c>true</c> para enviar antes <c>CLR</c> (hay o puede haber una compuerta abierta).</param>
    /// <returns>Resultado.</returns>
    public async Task<FpgaRestoreOutcome> RestoreAsync(FpgaCounterSettings saved, bool clearGateFirst)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (clearGateFirst)
        {
            try
            {
                await _client.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsDeviceFailure(ex))
            {
                // En MANUAL el CLR responde ERR 3 y el cliente olvida la compuerta: los CH: se envían igual (guía §3.5).
            }
        }

        try
        {
            await _client.ApplySettingsAsync(saved, CancellationToken.None).ConfigureAwait(false);
            FpgaChannelSettings reference = await _client.ReadChannelAsync(saved.Reference.Channel, CancellationToken.None).ConfigureAwait(false);
            FpgaChannelSettings underTest = await _client.ReadChannelAsync(saved.UnderTest.Channel, CancellationToken.None).ConfigureAwait(false);
            bool verified = reference is not null && underTest is not null
                && SameHardware(reference, saved.Reference) && SameHardware(underTest, saved.UnderTest);
            return new FpgaRestoreOutcome(
                verified,
                new[] { reference, underTest }.OfType<FpgaChannelSettings>().ToList(),
                verified ? null : "La placa no confirmó la configuración guardada al leerla con CH?.");
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
            return new FpgaRestoreOutcome(false, [], "No se pudo restaurar la configuración guardada: " + ex.Message);
        }
    }

    /// <summary>Fallos del equipo o de la conexión que se informan en el resultado en vez de propagarse.</summary>
    /// <param name="ex">Excepción.</param>
    /// <returns><c>true</c> si es un fallo del equipo.</returns>
    internal static bool IsDeviceFailure(Exception ex) => ex is InstrumentException or ObjectDisposedException or InvalidOperationException;
}
