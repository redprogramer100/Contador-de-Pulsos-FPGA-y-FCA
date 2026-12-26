using System.Globalization;
using System.Text.Json.Serialization;
using ElectronicaLab.Application.Instruments.Counters;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Un punto de caudal de la calibración: equivale a un bloque de la planilla DMIC-LFL-PE-01/F01 (hoja <c>'Protocol RP'</c>,
/// bloques «Primera medición», «Segunda medición»…). Tiene sus propias filas, su densidad del patrón (celda <c>G21</c>,
/// <c>G38</c>, <c>G55</c>… una por bloque) y sus condiciones ambientales inicial y final (celdas <c>C20:E21</c>,
/// <c>C37:E38</c>… una pareja por bloque). El caudal no se escribe: es el que se mide. Desde el formato 3 cada fila lleva una
/// lectura por contador elegido y los datos del agua una sola vez (ADR 0012).
/// </summary>
/// <param name="Rows">Filas del punto, en orden.</param>
/// <param name="IsFinished"><c>true</c> si se completaron las N filas o el usuario pulsó «Terminar» en este punto.</param>
/// <param name="ReferenceDensity">Densidad que indica el patrón en este punto [kg/m³] (solo masa–volumen), o <c>null</c>.</param>
/// <param name="AmbientInitial">Condiciones ambientales al inicio del punto, o <c>null</c> si no se tomaron.</param>
/// <param name="AmbientFinal">Condiciones ambientales al final del punto, o <c>null</c> si no se tomaron.</param>
public sealed record FlowPointDocument(
    IReadOnlyList<PointRow> Rows,
    bool IsFinished,
    double? ReferenceDensity = null,
    AmbientReading? AmbientInitial = null,
    AmbientReading? AmbientFinal = null)
{
    /// <summary><c>true</c> si alguna fila tiene una lectura completa de cualquier contador.</summary>
    [JsonIgnore]
    public bool HasMeasuredRows => Rows.Any(row => row.HasCompletedReading);

    /// <summary>
    /// Contador cuyas lecturas dan la etiqueta y el caudal del punto: el primero (FCA3100 antes que FPGA) que tiene alguna
    /// lectura completa; FCA3100 si todavía no hay ninguna.
    /// </summary>
    [JsonIgnore]
    public CounterKind PrimaryCounter => Rows
        .SelectMany(row => row.Readings)
        .Where(reading => reading.IsCompleted)
        .Select(reading => reading.Counter)
        .DefaultIfEmpty(CounterKind.Fca3100)
        .Min();

    /// <summary>Caudal medio del IBP [L/min] (celda <c>Q53</c>) con el contador <see cref="PrimaryCounter"/>, o <c>null</c> sin filas medidas.</summary>
    [JsonIgnore]
    public double? MeanUnderTestFlow => MeanUnderTestFlowFor(PrimaryCounter);

    /// <summary>Filas completas del contador <see cref="PrimaryCounter"/>, proyectadas como filas de serie.</summary>
    [JsonIgnore]
    public IEnumerable<SeriesRow> CompletedRows => CompletedRowsFor(PrimaryCounter);

    /// <summary>Crea un punto a partir de filas de un solo contador (borradores antiguos, pruebas).</summary>
    /// <param name="rows">Filas de serie.</param>
    /// <param name="isFinished">Punto terminado.</param>
    /// <param name="referenceDensity">Densidad del patrón.</param>
    /// <param name="ambientInitial">Ambiente inicial.</param>
    /// <param name="ambientFinal">Ambiente final.</param>
    /// <param name="counter">Contador que midió las filas.</param>
    /// <returns>Punto.</returns>
    public static FlowPointDocument FromSeriesRows(
        IEnumerable<SeriesRow> rows,
        bool isFinished,
        double? referenceDensity = null,
        AmbientReading? ambientInitial = null,
        AmbientReading? ambientFinal = null,
        CounterKind counter = CounterKind.Fca3100)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new FlowPointDocument(rows.Select(row => PointRow.FromSeriesRow(row, counter)).ToList(), isFinished, referenceDensity, ambientInitial, ambientFinal);
    }

    /// <summary>Lecturas completas de un contador (las únicas que entran en sus cálculos).</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Lecturas.</returns>
    public IEnumerable<CounterReading> CompletedReadingsFor(CounterKind counter) =>
        Rows.Select(row => row.ReadingFor(counter)).Where(reading => reading is { IsCompleted: true })!;

    /// <summary>Filas completas de un contador, proyectadas como filas de serie.</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Filas.</returns>
    public IEnumerable<SeriesRow> CompletedRowsFor(CounterKind counter) =>
        Rows.Where(row => row.ReadingFor(counter) is { IsCompleted: true }).Select(row => row.ToSeriesRow(counter));

    /// <summary>Caudal medio del IBP de las lecturas completas de un contador [L/min], o <c>null</c>.</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Caudal o <c>null</c>.</returns>
    public double? MeanUnderTestFlowFor(CounterKind counter)
    {
        List<double> flows = CompletedReadingsFor(counter).Select(reading => reading.Computed!.UnderTestFlowLitersPerMinute).ToList();
        return flows.Count == 0 ? null : flows.Average();
    }
}

/// <summary>
/// Calibración completa: configuración común, contadores elegidos y lista de puntos de caudal (máximo
/// <see cref="MaxPoints"/>, como los 10 bloques de la planilla). Es lo que se autoguarda, se exporta y se pasa al motor (un
/// cálculo por punto y por contador). Comunes a todos los puntos (celdas <c>'Protocol RP'!G11:G16</c>): método, KF del
/// patrón, KF del IBP, T y N; desde el formato 3, también los contadores.
/// </summary>
/// <param name="Settings">Configuración común (se fija al medir la primera fila).</param>
/// <param name="Points">Puntos de caudal en el orden en que se midieron.</param>
public sealed record CalibrationDocument(SeriesSettings Settings, IReadOnlyList<FlowPointDocument> Points)
{
    /// <summary>
    /// Versión actual del formato del borrador: 1 = una sola serie; 2 = varios puntos; 3 = varios puntos con una lectura
    /// por contador en cada fila (ADR 0012).
    /// </summary>
    public const int CurrentVersion = 3;

    /// <summary>Número máximo de puntos de caudal (bloques de la hoja <c>Uncertainty</c> de la planilla).</summary>
    public const int MaxPoints = 10;

    /// <summary>Qué contadores mide la calibración (común, fijo al medir la primera fila). Los formatos 1 y 2 son FCA3100.</summary>
    public CounterSelection Counters { get; init; } = CounterSelection.Fca3100;

    /// <summary>Versión del formato (se guarda en el borrador para migraciones futuras).</summary>
    public int Version { get; init; } = CurrentVersion;

    /// <summary>
    /// Configuraciones del contador FPGA (fuente, flanco y filtro de ruido de cada canal, y ppm) con que se midieron las
    /// filas, sin repetir y en el orden en que se usaron; vacía si no se midió con el FPGA. Campo opcional del formato 3: un
    /// borrador anterior no lo tiene y las versiones anteriores de la app lo ignoran.
    /// </summary>
    public IReadOnlyList<FpgaMeasurementTrace> FpgaConfigurations { get; init; } = [];

    /// <summary>
    /// <c>true</c> si la calibración tiene filas del FPGA medidas sin traza (borrador de la v3.0 reanudado en la v3.1,
    /// QA7-002): las configuraciones de <see cref="FpgaConfigurations"/> valen solo para las filas medidas después, y la
    /// exportación lo indica. Campo opcional del formato 3 (falta en los borradores anteriores = <c>false</c>).
    /// </summary>
    public bool HasUnrecordedFpgaRows { get; init; }

    /// <summary>Contadores de la selección, en el orden fijo de las lecturas: FCA3100 y luego FPGA.</summary>
    [JsonIgnore]
    public IReadOnlyList<CounterKind> SelectedCounters => CountersOf(Counters);

    /// <summary><c>true</c> si el método necesita la densidad del patrón (masa–volumen).</summary>
    [JsonIgnore]
    public bool RequiresReferenceDensity => Settings.Method == CalibrationMethod.MassVolume;

    /// <summary><c>true</c> si algún punto tiene alguna lectura completa.</summary>
    [JsonIgnore]
    public bool HasMeasuredRows => Points.Any(point => point.HasMeasuredRows);

    /// <summary>
    /// Añade la configuración del FPGA con que se va a medir (si no estaba ya). Si es la primera traza y ya hay lecturas
    /// del FPGA completas, esas filas se midieron sin registrar su configuración (borrador de la v3.0): se marca
    /// <see cref="HasUnrecordedFpgaRows"/> para que la traza nueva no se les atribuya (QA7-002).
    /// </summary>
    /// <param name="trace">Configuración aplicada al pulsar «Iniciar».</param>
    /// <returns>Calibración con la traza.</returns>
    /// <exception cref="ArgumentNullException">Si <paramref name="trace"/> es <c>null</c>.</exception>
    public CalibrationDocument WithFpgaTrace(FpgaMeasurementTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        IReadOnlyList<FpgaMeasurementTrace> traces = FpgaConfigurations ?? [];
        if (traces.Any(existing => existing.SameAs(trace)))
        {
            return this;
        }

        bool unrecorded = HasUnrecordedFpgaRows
            || (traces.Count == 0 && Points.Any(point => point.CompletedReadingsFor(CounterKind.Fpga).Any()));
        return this with { FpgaConfigurations = [.. traces, trace], HasUnrecordedFpgaRows = unrecorded };
    }

    /// <summary>Contadores de una selección, en el orden fijo FCA3100, FPGA.</summary>
    /// <param name="selection">Selección.</param>
    /// <returns>Lista de contadores.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si la selección no es válida.</exception>
    public static IReadOnlyList<CounterKind> CountersOf(CounterSelection selection) => selection switch
    {
        CounterSelection.Fca3100 => [CounterKind.Fca3100],
        CounterSelection.Fpga => [CounterKind.Fpga],
        CounterSelection.Both => [CounterKind.Fca3100, CounterKind.Fpga],
        _ => throw new ArgumentOutOfRangeException(nameof(selection), selection, "Selección de contadores no válida."),
    };

    /// <summary>Crea una calibración de un solo punto a partir de una serie del FCA3100 (p. ej. un borrador del formato 1).</summary>
    /// <param name="series">Serie.</param>
    /// <returns>Calibración con un punto.</returns>
    public static CalibrationDocument FromSeries(SeriesDocument series)
    {
        ArgumentNullException.ThrowIfNull(series);
        return new CalibrationDocument(series.Settings, [FlowPointDocument.FromSeriesRows(series.Rows, series.IsFinished, series.ReferenceDensity)]);
    }

    /// <summary>
    /// Serie de un punto para un contador (configuración común + su lectura en cada fila, los datos del agua de la fila y
    /// la densidad del punto), tal como la usan el motor, los validadores por serie y la exportación.
    /// </summary>
    /// <param name="index">Índice del punto (0..n−1).</param>
    /// <param name="counter">Contador.</param>
    /// <returns>Serie del punto.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si el índice no existe.</exception>
    public SeriesDocument PointSeries(int index, CounterKind counter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Points.Count);
        FlowPointDocument point = Points[index];
        return new SeriesDocument(Settings, point.Rows.Select(row => row.ToSeriesRow(counter)).ToList(), point.IsFinished, point.ReferenceDensity);
    }

    /// <summary>Serie de un punto para el primer contador de la selección (FCA3100 con «Ambos»).</summary>
    /// <param name="index">Índice del punto (0..n−1).</param>
    /// <returns>Serie del punto.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si el índice no existe.</exception>
    public SeriesDocument PointSeries(int index) => PointSeries(index, SelectedCounters[0]);

    /// <summary>Etiqueta automática de un punto: «Punto k · Q = 150,69 L/min» (caudal medio del IBP) o «Punto k» sin filas.</summary>
    /// <param name="number">Número del punto (1..10).</param>
    /// <param name="meanUnderTestFlow">Caudal medio del IBP [L/min], o <c>null</c>.</param>
    /// <returns>Etiqueta.</returns>
    public static string PointLabel(int number, double? meanUnderTestFlow) => meanUnderTestFlow is { } flow && double.IsFinite(flow)
        ? string.Create(CultureInfo.CurrentCulture, $"Punto {number} · Q = {flow:0.00} L/min")
        : string.Create(CultureInfo.CurrentCulture, $"Punto {number}");

    /// <summary>Nombre corto del contador para el usuario: «FCA3100» o «Contador FPGA».</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Nombre.</returns>
    public static string CounterName(CounterKind counter) => counter == CounterKind.Fpga ? "Contador FPGA" : "FCA3100";
}
