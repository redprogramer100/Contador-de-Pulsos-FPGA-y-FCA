using System.Globalization;
using System.Text.Json.Serialization;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Un punto de caudal de la calibración: equivale a un bloque de la planilla DMIC-LFL-PE-01/F01 (hoja <c>'Protocol RP'</c>,
/// bloques «Primera medición», «Segunda medición»…). Tiene sus propias filas, su densidad del patrón (celda <c>G21</c>,
/// <c>G38</c>, <c>G55</c>… una por bloque) y sus condiciones ambientales inicial y final (celdas <c>C20:E21</c>,
/// <c>C37:E38</c>… una pareja por bloque). El caudal no se escribe: es el que se mide.
/// </summary>
/// <param name="Rows">Filas del punto, en orden.</param>
/// <param name="IsFinished"><c>true</c> si se completaron las N filas o el usuario pulsó «Terminar» en este punto.</param>
/// <param name="ReferenceDensity">Densidad que indica el patrón en este punto [kg/m³] (solo masa–volumen), o <c>null</c>.</param>
/// <param name="AmbientInitial">Condiciones ambientales al inicio del punto, o <c>null</c> si no se tomaron.</param>
/// <param name="AmbientFinal">Condiciones ambientales al final del punto, o <c>null</c> si no se tomaron.</param>
public sealed record FlowPointDocument(
    IReadOnlyList<SeriesRow> Rows,
    bool IsFinished,
    double? ReferenceDensity = null,
    AmbientReading? AmbientInitial = null,
    AmbientReading? AmbientFinal = null)
{
    /// <summary>Filas completas (las únicas que entran en los cálculos).</summary>
    [JsonIgnore]
    public IEnumerable<SeriesRow> CompletedRows => Rows.Where(row => row.IsCompleted);

    /// <summary>Caudal medio del IBP de las filas completas [L/min] (celda <c>Q53</c>), o <c>null</c> si no hay filas medidas.</summary>
    [JsonIgnore]
    public double? MeanUnderTestFlow
    {
        get
        {
            List<double> flows = CompletedRows.Select(row => row.Computed!.UnderTestFlowLitersPerMinute).ToList();
            return flows.Count == 0 ? null : flows.Average();
        }
    }
}

/// <summary>
/// Calibración completa: configuración común y lista de puntos de caudal (máximo <see cref="MaxPoints"/>, como los 10
/// bloques de la planilla). Es lo que se autoguarda, se exporta y se pasa al motor (un cálculo por punto).
/// Comunes a todos los puntos (celdas <c>'Protocol RP'!G11:G16</c>): método, KF del patrón, KF del IBP, T y N.
/// </summary>
/// <param name="Settings">Configuración común (se fija al medir la primera fila).</param>
/// <param name="Points">Puntos de caudal en el orden en que se midieron.</param>
public sealed record CalibrationDocument(SeriesSettings Settings, IReadOnlyList<FlowPointDocument> Points)
{
    /// <summary>Versión actual del formato del borrador (la 1 era una sola serie sin este campo).</summary>
    public const int CurrentVersion = 2;

    /// <summary>Número máximo de puntos de caudal (bloques de la hoja <c>Uncertainty</c> de la planilla).</summary>
    public const int MaxPoints = 10;

    /// <summary>Versión del formato (se guarda en el borrador para migraciones futuras).</summary>
    public int Version { get; init; } = CurrentVersion;

    /// <summary><c>true</c> si el método necesita la densidad del patrón (masa–volumen).</summary>
    [JsonIgnore]
    public bool RequiresReferenceDensity => Settings.Method == CalibrationMethod.MassVolume;

    /// <summary><c>true</c> si algún punto tiene filas medidas.</summary>
    [JsonIgnore]
    public bool HasMeasuredRows => Points.Any(point => point.CompletedRows.Any());

    /// <summary>Crea una calibración de un solo punto a partir de una serie (p. ej. un borrador del formato 1).</summary>
    /// <param name="series">Serie.</param>
    /// <returns>Calibración con un punto.</returns>
    public static CalibrationDocument FromSeries(SeriesDocument series)
    {
        ArgumentNullException.ThrowIfNull(series);
        return new CalibrationDocument(series.Settings, [new FlowPointDocument(series.Rows, series.IsFinished, series.ReferenceDensity)]);
    }

    /// <summary>Serie de un punto (configuración común + filas y densidad del punto), tal como la usan el motor y la exportación.</summary>
    /// <param name="index">Índice del punto (0..n−1).</param>
    /// <returns>Serie del punto.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si el índice no existe.</exception>
    public SeriesDocument PointSeries(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Points.Count);
        FlowPointDocument point = Points[index];
        return new SeriesDocument(Settings, point.Rows, point.IsFinished, point.ReferenceDensity);
    }

    /// <summary>Etiqueta automática de un punto: «Punto k · Q = 150,69 L/min» (caudal medio del IBP) o «Punto k» sin filas.</summary>
    /// <param name="number">Número del punto (1..10).</param>
    /// <param name="meanUnderTestFlow">Caudal medio del IBP [L/min], o <c>null</c>.</param>
    /// <returns>Etiqueta.</returns>
    public static string PointLabel(int number, double? meanUnderTestFlow) => meanUnderTestFlow is { } flow && double.IsFinite(flow)
        ? string.Create(CultureInfo.CurrentCulture, $"Punto {number} · Q = {flow:0.00} L/min")
        : string.Create(CultureInfo.CurrentCulture, $"Punto {number}");
}
