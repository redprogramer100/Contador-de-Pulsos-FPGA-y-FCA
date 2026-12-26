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

/// <summary>Entrada física que se prueba en una pasada de «Probar filtro».</summary>
public enum FpgaFilterTestInput
{
    /// <summary>La entrada del patrón (fuente del canal del patrón, normalmente BNC1).</summary>
    Reference,

    /// <summary>La entrada del IBP (fuente del canal del IBP, normalmente BNC2).</summary>
    UnderTest,
}

/// <summary>Veredicto de una entrada en «Probar filtro».</summary>
public enum FpgaFilterInputOutcome
{
    /// <summary>El canal con filtro contó lo mismo que el canal sin filtro (±1).</summary>
    Passes,

    /// <summary>Las cuentas difieren en más de 1: el filtro quita pulsos (ruido o pulsos reales más cortos) o hay un problema.</summary>
    Fails,

    /// <summary>No llegó señal a esa entrada (los dos canales contaron 0): no se pudo probar, no es un fallo del filtro.</summary>
    NoSignal,

    /// <summary>La pasada no terminó (cancelada o con un fallo del equipo).</summary>
    NotMeasured,
}

/// <summary>Resultado de una pasada de «Probar filtro»: los dos canales en la misma entrada, uno sin filtro y otro con él.</summary>
/// <param name="Input">Entrada probada.</param>
/// <param name="Source">Fuente física común de los dos canales.</param>
/// <param name="FilterCycles">Filtro probado en el canal con filtro [ciclos de 10 ns].</param>
/// <param name="UnfilteredCount">Pulsos del canal sin filtro, o <c>null</c> si no se llegó a medir.</param>
/// <param name="FilteredCount">Pulsos del canal con filtro, o <c>null</c>.</param>
/// <param name="Outcome">Veredicto.</param>
/// <param name="Verdict">Veredicto en palabras del usuario.</param>
public sealed record FpgaFilterInputResult(
    FpgaFilterTestInput Input,
    int Source,
    int FilterCycles,
    long? UnfilteredCount,
    long? FilteredCount,
    FpgaFilterInputOutcome Outcome,
    string Verdict)
{
    /// <summary>Diferencia sin filtro − con filtro [pulsos], o <c>null</c>.</summary>
    public long? Difference => UnfilteredCount is { } unfiltered && FilteredCount is { } filtered ? unfiltered - filtered : null;

    /// <summary>Diferencia relativa respecto al canal sin filtro [ppm], o <c>null</c> si no hay cuentas.</summary>
    public double? RelativeDifferencePpm => Difference is { } difference && UnfilteredCount is > 0 ? difference * 1e6 / UnfilteredCount.Value : null;

    /// <summary>Nombre de la entrada para el usuario («la entrada del patrón (BNC1 5 V)»).</summary>
    public string InputName => FpgaFilterTestResult.DescribeInput(Input, Source);

    /// <summary>Cuentas de la pasada para el panel, o <c>null</c> si no se midió.</summary>
    /// <returns>Texto.</returns>
    public string? DescribeCounts() => UnfilteredCount is { } unfiltered && FilteredCount is { } filtered
        ? string.Create(
            CultureInfo.CurrentCulture,
            $"{char.ToUpper(InputName[0], CultureInfo.CurrentCulture)}{InputName[1..]}: sin filtro {unfiltered:N0} pulsos, con filtro de {FpgaNoiseFilter.DescribeDuration(FilterCycles)} {filtered:N0} pulsos; diferencia {Difference:N0} ({RelativeDifferencePpm ?? 0:0.###} ppm).")
        : null;

    /// <summary>Detalle para la auditoría («patron=pasa fuente=1 filtro-ns=200 sin-filtro=2500 con-filtro=2500»).</summary>
    /// <returns>Texto.</returns>
    public string AuditDetail() => string.Create(
        CultureInfo.InvariantCulture,
        $"{(Input == FpgaFilterTestInput.Reference ? "patron" : "ibp")}={OutcomeCode()} fuente={Source} filtro-ns={FpgaNoiseFilter.ToNanoseconds(FilterCycles)} sin-filtro={Count(UnfilteredCount)} con-filtro={Count(FilteredCount)}");

    private static string Count(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private string OutcomeCode() => Outcome switch
    {
        FpgaFilterInputOutcome.Passes => "pasa",
        FpgaFilterInputOutcome.Fails => "no-pasa",
        FpgaFilterInputOutcome.NoSignal => "sin-senal",
        _ => "sin-medir",
    };
}

/// <summary>Resultado de la prueba «Probar filtro» (análisis de la señal de entrada §4), en dos pasadas: patrón e IBP.</summary>
/// <param name="Status">Cómo terminó.</param>
/// <param name="Inputs">Pasadas hechas, en orden (patrón e IBP); vacía si la prueba no se ejecutó.</param>
/// <param name="GateMilliseconds">Compuerta común de cada pasada [ms].</param>
/// <param name="Passes"><c>true</c> si ninguna entrada falló y al menos una se pudo probar.</param>
/// <param name="Verdict">Veredicto global o motivo del fallo, en palabras del usuario.</param>
/// <param name="Restore">Restauración de la configuración guardada.</param>
public sealed record FpgaFilterTestResult(
    FpgaFilterTestStatus Status,
    IReadOnlyList<FpgaFilterInputResult> Inputs,
    long GateMilliseconds,
    bool Passes,
    string Verdict,
    FpgaRestoreOutcome Restore)
{
    /// <summary>Motivo cuando la prueba no se ejecuta porque ya hay una compuerta abierta (QA6-006).</summary>
    public const string GateBusyVerdict = "No se ejecutó: hay una medición o compuerta en curso en el contador FPGA. Espera a que termine y repite la prueba.";

    /// <summary>Pasada de una entrada, o <c>null</c> si no se llegó a hacer.</summary>
    /// <param name="input">Entrada.</param>
    /// <returns>Pasada o <c>null</c>.</returns>
    public FpgaFilterInputResult? For(FpgaFilterTestInput input) => Inputs.FirstOrDefault(candidate => candidate.Input == input);

    /// <summary>Texto completo para el panel (veredicto, cuentas de cada entrada y estado de la restauración).</summary>
    /// <returns>Texto.</returns>
    public string Describe()
    {
        var parts = new List<string> { Verdict };
        if (Inputs.Any(input => input.UnfilteredCount is not null))
        {
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"Compuerta de {GateMilliseconds / 1000.0:0.###} s por entrada."));
        }

        parts.AddRange(Inputs.Select(input => input.DescribeCounts()).OfType<string>());
        parts.Add(Restore.Describe());
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Detalle para la auditoría («prueba-filtro=pasa; restaurado=si; compuerta-ms=10000; patron=pasa fuente=1 …; ibp=…»).
    /// El estado de la restauración va primero: el registro corta los detalles largos.
    /// </summary>
    /// <returns>Texto.</returns>
    public string AuditDetail()
    {
        string head = string.Create(CultureInfo.InvariantCulture, $"prueba-filtro={StatusCode()}; restaurado={Restore.AuditCode()}; compuerta-ms={GateMilliseconds}");
        return Inputs.Count == 0 ? head : head + "; " + string.Join("; ", Inputs.Select(input => input.AuditDetail()));
    }

    /// <summary>Nombre de una entrada para el usuario («la entrada del patrón (BNC1 5 V)»).</summary>
    /// <param name="input">Entrada.</param>
    /// <param name="source">Fuente física.</param>
    /// <returns>Texto.</returns>
    internal static string DescribeInput(FpgaFilterTestInput input, int source) =>
        (input == FpgaFilterTestInput.Reference ? "la entrada del patrón (" : "la entrada del IBP (") + FpgaBoardDescriptions.DescribeSource(source) + ")";

    private string StatusCode() => Status switch
    {
        FpgaFilterTestStatus.Completed => Passes ? "pasa" : "no-pasa",
        FpgaFilterTestStatus.Cancelled => "cancelada",
        _ => Restore.Attempted ? "fallo" : "no-ejecutada",
    };
}

/// <summary>Veredicto de la prueba del filtro a partir de las dos cuentas (regla del análisis §4: C1 = C2 ± 1).</summary>
public static class FpgaFilterTestEvaluator
{
    /// <summary>Diferencia máxima admitida entre los dos canales [pulsos]: la compuerta es la misma, solo cabe ±1 en los bordes.</summary>
    public const long MaxCountDifference = 1;

    /// <summary>Veredicto de una entrada.</summary>
    /// <param name="unfiltered">Pulsos del canal sin filtro.</param>
    /// <param name="filtered">Pulsos del canal con filtro.</param>
    /// <param name="filterCycles">Filtro probado [ciclos de 10 ns].</param>
    /// <param name="source">Fuente física probada (para nombrar el conector si no hay señal).</param>
    /// <returns>Veredicto y texto.</returns>
    public static (FpgaFilterInputOutcome Outcome, string Verdict) Evaluate(long unfiltered, long filtered, int filterCycles, int source)
    {
        string filter = FpgaNoiseFilter.DescribeDuration(filterCycles);
        if (unfiltered <= 0 && filtered <= 0)
        {
            // Sin señal no se puede decir nada del filtro: no se cuenta como fallo.
            return (FpgaFilterInputOutcome.NoSignal, $"Sin señal en {FpgaBoardDescriptions.DescribeSource(source)}: no se pudo probar el filtro de esa entrada (no es un fallo del filtro). Conecta la señal y repite la prueba.");
        }

        long difference = unfiltered - filtered;
        if (Math.Abs(difference) <= MaxCountDifference)
        {
            return (FpgaFilterInputOutcome.Passes, "El filtro no pierde pulsos: el canal con filtro contó lo mismo que el canal sin filtro (±1).");
        }

        return difference > 0
            ? (FpgaFilterInputOutcome.Fails, string.Create(CultureInfo.CurrentCulture, $"El canal sin filtro contó {difference:N0} pulsos de más: la señal tiene picos o pulsos más cortos que {filter}. Si son ruido, el filtro los está quitando bien; si son pulsos reales, baja el filtro. Conviene mirar la señal con el osciloscopio después del desplazador de nivel."))
            : (FpgaFilterInputOutcome.Fails, string.Create(CultureInfo.CurrentCulture, $"El canal con filtro contó {-difference:N0} pulsos más que el canal sin filtro, lo que no debería pasar: revisa las conexiones y repite la prueba."));
    }

    /// <summary>Veredicto global de las pasadas medidas.</summary>
    /// <param name="inputs">Pasadas completas (patrón e IBP).</param>
    /// <returns><c>true</c> si ninguna falló y al menos una se pudo probar, y el texto.</returns>
    public static (bool Passes, string Verdict) Summarize(IReadOnlyList<FpgaFilterInputResult> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        List<FpgaFilterInputResult> failed = inputs.Where(input => input.Outcome == FpgaFilterInputOutcome.Fails).ToList();
        List<FpgaFilterInputResult> passed = inputs.Where(input => input.Outcome == FpgaFilterInputOutcome.Passes).ToList();
        List<FpgaFilterInputResult> silent = inputs.Where(input => input.Outcome == FpgaFilterInputOutcome.NoSignal).ToList();
        IEnumerable<string> silentNotes = silent.Select(input => input.Verdict);
        if (failed.Count > 0)
        {
            string where = string.Join(" y en ", failed.Select(input => input.InputName));
            return (false, string.Join(" ", new[] { $"El filtro no pasó la prueba en {where}." }.Concat(failed.Select(input => input.Verdict)).Concat(silentNotes)));
        }

        if (passed.Count == 0)
        {
            return (false, "No llegó señal a ninguna de las entradas probadas: conecta las señales del patrón y del IBP y repite la prueba.");
        }

        string tested = passed.Count == inputs.Count && inputs.Count > 1
            ? "El filtro no pierde pulsos en las dos entradas: en cada una, el canal con filtro contó lo mismo que el canal sin filtro (±1)."
            : $"El filtro no pierde pulsos en {string.Join(" ni en ", passed.Select(input => input.InputName))}: el canal con filtro contó lo mismo que el canal sin filtro (±1).";
        return (true, string.Join(" ", new[] { tested }.Concat(silentNotes)));
    }
}

/// <summary>
/// Prueba «Probar filtro» (análisis de la señal de entrada §4) en dos pasadas: primero la entrada del patrón y después la del
/// IBP. En cada una pone los dos canales en la MISMA entrada, el primero sin filtro y el segundo con el filtro configurado
/// para el canal de esa entrada, abre una compuerta común (<c>GATE T 1,2</c>) y compara las cuentas. Si una pasada se cancela
/// o falla, no se hace la siguiente. Pase lo que pase restaura la configuración guardada y la comprueba con <c>CH?</c>; si
/// ya había otra compuerta abierta no toca nada.
/// </summary>
public sealed class FpgaFilterTestRunner
{
    /// <summary>Duración por defecto de la compuerta de cada pasada.</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(10);

    /// <summary>Margen sobre la compuerta para esperar el <c>!FIN</c>.</summary>
    public static readonly TimeSpan GateEndMargin = TimeSpan.FromSeconds(3);

    /// <summary>Duración máxima admitida por pasada (la prueba bloquea el contador mientras dura).</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    private readonly IFpgaCounterClient _client;
    private readonly FpgaBoardRestorer _restorer;

    /// <summary>Crea la prueba.</summary>
    /// <param name="client">Cliente del contador FPGA (conectado).</param>
    public FpgaFilterTestRunner(IFpgaCounterClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _restorer = new FpgaBoardRestorer(client);
    }

    /// <summary>Filtro que se prueba en la entrada del patrón si el usuario no elige otro (ver la sobrecarga por entrada).</summary>
    /// <param name="settings">Configuración guardada.</param>
    /// <returns>Ciclos de 10 ns (1..255).</returns>
    public static int DefaultFilterCycles(FpgaCounterSettings settings) => DefaultFilterCycles(settings, FpgaFilterTestInput.Reference);

    /// <summary>
    /// Filtro que se prueba en una entrada si el usuario no elige otro: el del canal de esa entrada si tiene; si no, el del
    /// otro canal; y si ninguno tiene, el recomendado (20 ciclos = 200 ns).
    /// </summary>
    /// <param name="settings">Configuración guardada.</param>
    /// <param name="input">Entrada.</param>
    /// <returns>Ciclos de 10 ns (1..255).</returns>
    public static int DefaultFilterCycles(FpgaCounterSettings settings, FpgaFilterTestInput input)
    {
        ArgumentNullException.ThrowIfNull(settings);
        (FpgaChannelSettings own, FpgaChannelSettings other) = input == FpgaFilterTestInput.Reference
            ? (settings.Reference, settings.UnderTest)
            : (settings.UnderTest, settings.Reference);
        return own.FilterCycles > 0 ? own.FilterCycles
            : other.FilterCycles > 0 ? other.FilterCycles
            : FpgaNoiseFilter.RecommendedCycles;
    }

    /// <summary>Ejecuta la prueba. No lanza por fallos del equipo ni por cancelación: lo indica en el resultado.</summary>
    /// <param name="duration">Compuerta común de cada pasada (1 s .. 10 min).</param>
    /// <param name="filterCycles">Filtro a probar en las dos entradas (1..255), o <c>null</c> para <see cref="DefaultFilterCycles(FpgaCounterSettings, FpgaFilterTestInput)"/>.</param>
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

        long gateMilliseconds = (long)Math.Round(duration.TotalMilliseconds, MidpointRounding.AwayFromZero);
        if (_client.IsGateOpen || status.State is FpgaMeasurementState.Armed or FpgaMeasurementState.Counting)
        {
            // Otra medición en curso: no se toca nada (ni CH:, ni CLR, ni GATE), así que tampoco hay que restaurar (QA6-006).
            return new FpgaFilterTestResult(FpgaFilterTestStatus.Failed, [], gateMilliseconds, false, FpgaFilterTestResult.GateBusyVerdict, FpgaRestoreOutcome.NotNeeded);
        }

        var gate = new GateTracker();
        bool restored = false;
        try
        {
            var inputs = new List<FpgaFilterInputResult>();
            FpgaFilterTestStatus outcome = FpgaFilterTestStatus.Completed;
            string? stopVerdict = null;
            foreach (InputPlan plan in Plans(saved, filterCycles))
            {
                (FpgaFilterTestStatus passStatus, FpgaFilterInputResult input, string? passVerdict) =
                    await MeasureAsync(plan, gateMilliseconds, duration, gate, cancellationToken).ConfigureAwait(false);
                inputs.Add(input);
                if (passStatus != FpgaFilterTestStatus.Completed)
                {
                    // Una pasada cancelada o fallida detiene la prueba: no tiene sentido seguir midiendo.
                    outcome = passStatus;
                    stopVerdict = passVerdict;
                    break;
                }
            }

            // Siempre, también al cancelar o fallar: el usuario no debe quedarse con los dos canales en la misma entrada.
            FpgaRestoreOutcome restore = await _restorer.RestoreAsync(saved, gate.IsOpen).ConfigureAwait(false);
            restored = true;
            (bool passes, string verdict) = outcome == FpgaFilterTestStatus.Completed
                ? FpgaFilterTestEvaluator.Summarize(inputs)
                : (false, stopVerdict ?? string.Empty);
            return new FpgaFilterTestResult(outcome, inputs, gateMilliseconds, passes, verdict, restore);
        }
        finally
        {
            // Un error inesperado (no del equipo) también deja restaurada la configuración antes de propagarse.
            if (!restored)
            {
                await _restorer.RestoreAsync(saved, gate.IsOpen).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Las dos pasadas: canales en la entrada del patrón y después en la del IBP.</summary>
    private static IEnumerable<InputPlan> Plans(FpgaCounterSettings saved, int? filterCycles)
    {
        int referenceCycles = filterCycles ?? DefaultFilterCycles(saved, FpgaFilterTestInput.Reference);
        yield return new InputPlan(
            FpgaFilterTestInput.Reference,
            saved.Reference with { FilterCycles = 0 },
            saved.UnderTest with { Source = saved.Reference.Source, Edge = saved.Reference.Edge, FilterCycles = referenceCycles });

        int underTestCycles = filterCycles ?? DefaultFilterCycles(saved, FpgaFilterTestInput.UnderTest);
        yield return new InputPlan(
            FpgaFilterTestInput.UnderTest,
            saved.Reference with { Source = saved.UnderTest.Source, Edge = saved.UnderTest.Edge, FilterCycles = 0 },
            saved.UnderTest with { FilterCycles = underTestCycles });
    }

    private static InstrumentException NotConnected() =>
        new(InstrumentErrorKind.InvalidState, "El contador FPGA no está conectado: conéctalo antes de probar el filtro.");

    private static long ChannelCount(FpgaCounts counts, int channel) => channel switch
    {
        1 => counts.Channel1,
        2 => counts.Channel2,
        3 => counts.Channel3,
        4 => counts.Channel4,
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    private async Task<(FpgaFilterTestStatus Status, FpgaFilterInputResult Input, string? Verdict)> MeasureAsync(
        InputPlan plan,
        long gateMilliseconds,
        TimeSpan duration,
        GateTracker gate,
        CancellationToken cancellationToken)
    {
        int source = plan.Filtered.Source;
        int cycles = plan.Filtered.FilterCycles;
        FpgaFilterInputResult NotMeasured(string verdict) => new(plan.Input, source, cycles, null, null, FpgaFilterInputOutcome.NotMeasured, verdict);
        try
        {
            await _client.ApplyChannelAsync(plan.Unfiltered, cancellationToken).ConfigureAwait(false);
            await _client.ApplyChannelAsync(plan.Filtered, cancellationToken).ConfigureAwait(false);
            await _client.ClearAsync(cancellationToken).ConfigureAwait(false);
            await _client.StartGateAsync(gateMilliseconds, cancellationToken).ConfigureAwait(false);
            gate.IsOpen = true;
            (FpgaCounts final, _) = await _client.WaitForGateEndAsync(duration + GateEndMargin, cancellationToken).ConfigureAwait(false);
            gate.IsOpen = false;
            long unfilteredCount = ChannelCount(final, plan.Unfiltered.Channel);
            long filteredCount = ChannelCount(final, plan.Filtered.Channel);
            (FpgaFilterInputOutcome outcome, string verdict) = FpgaFilterTestEvaluator.Evaluate(unfilteredCount, filteredCount, cycles, source);
            return (FpgaFilterTestStatus.Completed, new FpgaFilterInputResult(plan.Input, source, cycles, unfilteredCount, filteredCount, outcome, verdict), null);
        }
        catch (OperationCanceledException)
        {
            const string Cancelled = "Prueba del filtro cancelada.";
            return (FpgaFilterTestStatus.Cancelled, NotMeasured(Cancelled), Cancelled);
        }
        catch (Exception ex) when (FpgaBoardRestorer.IsDeviceFailure(ex))
        {
            string verdict = $"No se pudo completar la prueba del filtro en {FpgaFilterTestResult.DescribeInput(plan.Input, source)}: {ex.Message}";
            return (FpgaFilterTestStatus.Failed, NotMeasured(verdict), verdict);
        }
    }

    /// <summary>Canales de una pasada: el primero sin filtro y el segundo con el filtro, los dos en la misma entrada.</summary>
    private sealed record InputPlan(FpgaFilterTestInput Input, FpgaChannelSettings Unfiltered, FpgaChannelSettings Filtered);

    /// <summary>Si la compuerta de la prueba quedó abierta (para cancelarla con <c>CLR</c> antes de restaurar).</summary>
    private sealed class GateTracker
    {
        public bool IsOpen { get; set; }
    }
}
