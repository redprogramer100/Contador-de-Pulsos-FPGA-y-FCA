using System.Globalization;

namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>Cómo terminó la prueba del filtro.</summary>
public enum FpgaFilterTestStatus
{
    /// <summary>Se midió y se comparó.</summary>
    Completed,

    /// <summary>El usuario la canceló.</summary>
    Cancelled,

    /// <summary>Falló la comunicación o el equipo rechazó un comando.</summary>
    Failed,
}

/// <summary>Resultado de restaurar la configuración guardada tras la prueba del filtro.</summary>
/// <param name="Verified"><c>true</c> si <c>CH?</c> confirma la fuente, el flanco y el filtro de los dos canales.</param>
/// <param name="Channels">Canales leídos con <c>CH?</c> después de restaurar (vacía si no se pudieron leer).</param>
/// <param name="Problem">Motivo si no se pudo verificar, o <c>null</c>.</param>
public sealed record FpgaRestoreOutcome(bool Verified, IReadOnlyList<FpgaChannelSettings> Channels, string? Problem);

/// <summary>Resultado de la prueba «Probar filtro» (análisis de la señal de entrada §4).</summary>
/// <param name="Status">Cómo terminó.</param>
/// <param name="Source">Fuente física común de los dos canales durante la prueba.</param>
/// <param name="FilterCycles">Filtro probado en el segundo canal [ciclos de 10 ns] (el primero va sin filtro).</param>
/// <param name="GateMilliseconds">Compuerta común [ms].</param>
/// <param name="UnfilteredCount">Pulsos del canal sin filtro, o <c>null</c> si no se llegó a medir.</param>
/// <param name="FilteredCount">Pulsos del canal con filtro, o <c>null</c>.</param>
/// <param name="Passes"><c>true</c> si la diferencia es de 1 cuenta como mucho y hubo señal.</param>
/// <param name="Verdict">Veredicto o motivo del fallo, en palabras del usuario.</param>
/// <param name="Restore">Restauración de la configuración guardada.</param>
public sealed record FpgaFilterTestResult(
    FpgaFilterTestStatus Status,
    int Source,
    int FilterCycles,
    long GateMilliseconds,
    long? UnfilteredCount,
    long? FilteredCount,
    bool Passes,
    string Verdict,
    FpgaRestoreOutcome Restore)
{
    /// <summary>Diferencia sin filtro − con filtro [pulsos], o <c>null</c>.</summary>
    public long? Difference => UnfilteredCount is { } unfiltered && FilteredCount is { } filtered ? unfiltered - filtered : null;

    /// <summary>Diferencia relativa respecto al canal sin filtro [ppm], o <c>null</c> si no hay cuentas.</summary>
    public double? RelativeDifferencePpm => Difference is { } difference && UnfilteredCount is > 0 ? difference * 1e6 / UnfilteredCount.Value : null;

    /// <summary>Texto completo para el panel (veredicto, cuentas y estado de la restauración).</summary>
    public string Describe()
    {
        var parts = new List<string> { Verdict };
        if (UnfilteredCount is { } unfiltered && FilteredCount is { } filtered)
        {
            parts.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"Misma entrada ({FpgaBoardDescriptions.DescribeSource(Source)}) y misma compuerta de {GateMilliseconds / 1000.0:0.###} s: sin filtro {unfiltered:N0} pulsos, con filtro de {FpgaNoiseFilter.DescribeDuration(FilterCycles)} {filtered:N0} pulsos; diferencia {Difference:N0} ({RelativeDifferencePpm ?? 0:0.###} ppm)."));
        }

        parts.Add(Restore.Verified
            ? "Se restauró la configuración guardada (comprobada con CH?)."
            : "ATENCIÓN: " + (Restore.Problem ?? "no se pudo comprobar la configuración restaurada.") + " Desconecta y vuelve a conectar el contador FPGA antes de medir.");
        return string.Join(" ", parts);
    }

    /// <summary>Detalle para la auditoría («resultado=pasa; fuente=1; filtro-ns=200; …»).</summary>
    public string AuditDetail() => string.Create(
        CultureInfo.InvariantCulture,
        $"prueba-filtro={StatusCode()}; fuente={Source}; filtro-ns={FpgaNoiseFilter.ToNanoseconds(FilterCycles)}; compuerta-ms={GateMilliseconds}; sin-filtro={Count(UnfilteredCount)}; con-filtro={Count(FilteredCount)}; restaurado={(Restore.Verified ? "si" : "no")}");

    private static string Count(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private string StatusCode() => Status switch
    {
        FpgaFilterTestStatus.Completed => Passes ? "pasa" : "no-pasa",
        FpgaFilterTestStatus.Cancelled => "cancelada",
        _ => "fallo",
    };
}

/// <summary>Veredicto de la prueba del filtro a partir de las dos cuentas (regla del análisis §4: C1 = C2 ± 1).</summary>
public static class FpgaFilterTestEvaluator
{
    /// <summary>Diferencia máxima admitida entre los dos canales [pulsos]: la compuerta es la misma, solo cabe ±1 en los bordes.</summary>
    public const long MaxCountDifference = 1;

    /// <summary>Veredicto de la prueba.</summary>
    /// <param name="unfiltered">Pulsos del canal sin filtro.</param>
    /// <param name="filtered">Pulsos del canal con filtro.</param>
    /// <param name="filterCycles">Filtro probado [ciclos de 10 ns].</param>
    /// <returns><c>true</c> si pasa, y el texto del veredicto.</returns>
    public static (bool Passes, string Verdict) Evaluate(long unfiltered, long filtered, int filterCycles)
    {
        string filter = FpgaNoiseFilter.DescribeDuration(filterCycles);
        if (unfiltered <= 0 && filtered <= 0)
        {
            return (false, "No llegó ninguna señal a la entrada del patrón: conecta la señal y repite la prueba.");
        }

        long difference = unfiltered - filtered;
        if (Math.Abs(difference) <= MaxCountDifference)
        {
            return (true, "El filtro no pierde pulsos: el canal con filtro contó lo mismo que el canal sin filtro (±1).");
        }

        return difference > 0
            ? (false, string.Create(CultureInfo.CurrentCulture, $"El canal sin filtro contó {difference:N0} pulsos de más: la señal tiene picos o pulsos más cortos que {filter}. Si son ruido, el filtro los está quitando bien; si son pulsos reales, baja el filtro. Conviene mirar la señal con el osciloscopio después del desplazador de nivel."))
            : (false, string.Create(CultureInfo.CurrentCulture, $"El canal con filtro contó {-difference:N0} pulsos más que el canal sin filtro, lo que no debería pasar: revisa las conexiones y repite la prueba."));
    }
}

/// <summary>
/// Prueba «Probar filtro» (análisis de la señal de entrada §4): pone los dos canales en la MISMA entrada (la del patrón),
/// el primero sin filtro y el segundo con el filtro elegido, abre una compuerta común (<c>GATE T 1,2</c>) y compara las
/// cuentas. Pase lo que pase (bien, error o cancelación) restaura la configuración guardada y la comprueba con <c>CH?</c>.
/// </summary>
public sealed class FpgaFilterTestRunner
{
    /// <summary>Duración por defecto de la compuerta.</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(10);

    /// <summary>Margen sobre la compuerta para esperar el <c>!FIN</c>.</summary>
    public static readonly TimeSpan GateEndMargin = TimeSpan.FromSeconds(3);

    /// <summary>Duración máxima admitida (la prueba bloquea el contador mientras dura).</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    private readonly IFpgaCounterClient _client;

    /// <summary>Crea la prueba.</summary>
    /// <param name="client">Cliente del contador FPGA (conectado).</param>
    public FpgaFilterTestRunner(IFpgaCounterClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <summary>
    /// Filtro que se prueba si el usuario no elige otro: el del patrón si tiene, si no el del IBP, y si ninguno tiene, el
    /// recomendado (20 ciclos = 200 ns).
    /// </summary>
    /// <param name="settings">Configuración guardada.</param>
    /// <returns>Ciclos de 10 ns (1..255).</returns>
    public static int DefaultFilterCycles(FpgaCounterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Reference.FilterCycles > 0 ? settings.Reference.FilterCycles
            : settings.UnderTest.FilterCycles > 0 ? settings.UnderTest.FilterCycles
            : FpgaNoiseFilter.RecommendedCycles;
    }

    /// <summary>Ejecuta la prueba. No lanza por fallos del equipo ni por cancelación: lo indica en el resultado.</summary>
    /// <param name="duration">Compuerta común (1 s .. 10 min).</param>
    /// <param name="filterCycles">Filtro a probar (1..255), o <c>null</c> para <see cref="DefaultFilterCycles"/>.</param>
    /// <param name="cancellationToken">Cancelación (la restauración se hace igual).</param>
    /// <returns>Resultado.</returns>
    /// <exception cref="InstrumentException">Si el contador no está conectado o está en MANUAL (no se toca nada).</exception>
    /// <exception cref="ArgumentOutOfRangeException">Duración o filtro fuera de rango.</exception>
    public async Task<FpgaFilterTestResult> RunAsync(TimeSpan duration, int? filterCycles, CancellationToken cancellationToken)
    {
        if (duration < TimeSpan.FromSeconds(1) || duration > MaxDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "La prueba del filtro dura entre 1 s y 10 min.");
        }

        if (filterCycles is < 1 or > FpgaNoiseFilter.MaxCycles)
        {
            throw new ArgumentOutOfRangeException(nameof(filterCycles), filterCycles, "El filtro a probar debe estar entre 10 y 2550 ns.");
        }

        FpgaCounterSettings saved = _client.State == InstrumentConnectionState.Connected ? _client.AppliedSettings
            ?? throw NotConnected() : throw NotConnected();
        FpgaStatus status = await _client.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.Mode != FpgaMode.Auto)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, "El selector del contador FPGA está en MANUAL: ponlo en AUTO para probar el filtro.");
        }

        int cycles = filterCycles ?? DefaultFilterCycles(saved);
        long gateMilliseconds = (long)Math.Round(duration.TotalMilliseconds, MidpointRounding.AwayFromZero);
        FpgaChannelSettings unfiltered = saved.Reference with { FilterCycles = 0 };
        FpgaChannelSettings filtered = saved.UnderTest with { Source = saved.Reference.Source, Edge = saved.Reference.Edge, FilterCycles = cycles };
        var gate = new GateTracker();
        bool restored = false;
        try
        {
            (FpgaFilterTestStatus outcome, long? unfilteredCount, long? filteredCount, bool passes, string verdict) =
                await MeasureAsync(unfiltered, filtered, cycles, gateMilliseconds, duration, gate, cancellationToken).ConfigureAwait(false);

            // Siempre, también al cancelar o fallar: el usuario no debe quedarse con los dos canales en la misma entrada.
            FpgaRestoreOutcome restore = await RestoreAsync(saved, gate.IsOpen).ConfigureAwait(false);
            restored = true;
            return new FpgaFilterTestResult(outcome, saved.Reference.Source, cycles, gateMilliseconds, unfilteredCount, filteredCount, passes, verdict, restore);
        }
        finally
        {
            // Un error inesperado (no del equipo) también deja restaurada la configuración antes de propagarse.
            if (!restored)
            {
                await RestoreAsync(saved, gate.IsOpen).ConfigureAwait(false);
            }
        }
    }

    private async Task<(FpgaFilterTestStatus Status, long? Unfiltered, long? Filtered, bool Passes, string Verdict)> MeasureAsync(
        FpgaChannelSettings unfiltered,
        FpgaChannelSettings filtered,
        int cycles,
        long gateMilliseconds,
        TimeSpan duration,
        GateTracker gate,
        CancellationToken cancellationToken)
    {
        try
        {
            await _client.ApplyChannelAsync(unfiltered, cancellationToken).ConfigureAwait(false);
            await _client.ApplyChannelAsync(filtered, cancellationToken).ConfigureAwait(false);
            await _client.ClearAsync(cancellationToken).ConfigureAwait(false);
            await _client.StartGateAsync(gateMilliseconds, cancellationToken).ConfigureAwait(false);
            gate.IsOpen = true;
            (FpgaCounts final, _) = await _client.WaitForGateEndAsync(duration + GateEndMargin, cancellationToken).ConfigureAwait(false);
            gate.IsOpen = false;
            long unfilteredCount = ChannelCount(final, unfiltered.Channel);
            long filteredCount = ChannelCount(final, filtered.Channel);
            (bool passes, string verdict) = FpgaFilterTestEvaluator.Evaluate(unfilteredCount, filteredCount, cycles);
            return (FpgaFilterTestStatus.Completed, unfilteredCount, filteredCount, passes, verdict);
        }
        catch (OperationCanceledException)
        {
            return (FpgaFilterTestStatus.Cancelled, null, null, false, "Prueba del filtro cancelada.");
        }
        catch (Exception ex) when (ex is InstrumentException or ObjectDisposedException or InvalidOperationException)
        {
            return (FpgaFilterTestStatus.Failed, null, null, false, "No se pudo completar la prueba del filtro: " + ex.Message);
        }
    }

    private static InstrumentException NotConnected() =>
        new(InstrumentErrorKind.InvalidState, "El contador FPGA no está conectado: conéctalo antes de probar el filtro.");

    private static bool SameHardware(FpgaChannelSettings actual, FpgaChannelSettings expected) =>
        actual.Channel == expected.Channel && actual.Source == expected.Source && actual.Edge == expected.Edge && actual.FilterCycles == expected.FilterCycles;

    private static long ChannelCount(FpgaCounts counts, int channel) => channel switch
    {
        1 => counts.Channel1,
        2 => counts.Channel2,
        3 => counts.Channel3,
        4 => counts.Channel4,
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    private async Task<FpgaRestoreOutcome> RestoreAsync(FpgaCounterSettings saved, bool gateOpen)
    {
        // Sin el token del usuario: la restauración no se cancela.
        if (gateOpen)
        {
            try
            {
                await _client.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InstrumentException or ObjectDisposedException or InvalidOperationException)
            {
                // Se intenta restaurar igual; si la compuerta sigue abierta, ApplySettingsAsync lo dirá.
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
        catch (Exception ex) when (ex is InstrumentException or ObjectDisposedException or InvalidOperationException)
        {
            return new FpgaRestoreOutcome(false, [], "No se pudo restaurar la configuración guardada: " + ex.Message);
        }
    }

    /// <summary>Si la compuerta de la prueba quedó abierta (para cancelarla con <c>CLR</c> antes de restaurar).</summary>
    private sealed class GateTracker
    {
        public bool IsOpen { get; set; }
    }
}
