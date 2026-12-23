using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Un punto de caudal de la página 1 (un bloque de la planilla): sus filas, su densidad del patrón, su ambiente inicial y
/// final y si está terminado. El caudal no se escribe: la etiqueta muestra el caudal medio medido del IBP. El estado dice
/// también si faltan datos escritos a mano (T/P de las filas medidas y, en masa–volumen, la densidad; QA3-005).
/// </summary>
public sealed partial class FlowPointViewModel : ObservableObject
{
    /// <summary>Número del punto (1..10).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    private int _number;

    /// <summary><c>true</c> si se completaron las N filas o se pulsó «Terminar» en este punto.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isFinished;

    /// <summary>
    /// <c>true</c> si la calibración es masa–volumen y el punto necesita la densidad del patrón (lo mantiene la página según
    /// el método elegido).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDensityMissing), nameof(HasMissingManualData), nameof(MissingDataText), nameof(StatusText))]
    private bool _requiresDensity;

    /// <summary>
    /// Densidad que indica el patrón en este punto [kg/m³] (texto; solo masa–volumen). La planilla tiene una por bloque
    /// (celdas <c>'Protocol RP'!G21</c>, <c>G38</c>…). Se puede escribir antes, durante o después de medir.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceDensityError), nameof(IsDensityMissing), nameof(HasMissingManualData), nameof(MissingDataText), nameof(StatusText))]
    private string _referenceDensityText = string.Empty;

    /// <summary>Crea un punto con filas vacías del FCA3100.</summary>
    /// <param name="number">Número del punto.</param>
    /// <param name="rowCount">Número de filas N.</param>
    public FlowPointViewModel(int number, int rowCount)
        : this(number, rowCount, [CounterKind.Fca3100])
    {
    }

    /// <summary>Crea un punto con filas vacías, con una lectura por contador.</summary>
    /// <param name="number">Número del punto.</param>
    /// <param name="rowCount">Número de filas N.</param>
    /// <param name="counters">Contadores de la selección.</param>
    public FlowPointViewModel(int number, int rowCount, IReadOnlyList<CounterKind> counters)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentNullException.ThrowIfNull(counters);
        Number = number;
        Counters = counters;
        for (int index = 0; index < rowCount; index++)
        {
            Rows.Add(new SeriesRowViewModel(index + 1, counters));
        }
    }

    /// <summary>Contadores con los que se crean las filas nuevas.</summary>
    public IReadOnlyList<CounterKind> Counters { get; internal set; }

    /// <summary>Filas del punto.</summary>
    public ObservableCollection<SeriesRowViewModel> Rows { get; } = [];

    /// <summary>Condiciones ambientales al inicio del punto (se escriben en la página 3), o <c>null</c>.</summary>
    public AmbientReading? AmbientInitial { get; private set; }

    /// <summary>Condiciones ambientales al final del punto (se escriben en la página 3), o <c>null</c>.</summary>
    public AmbientReading? AmbientFinal { get; private set; }

    /// <summary>Filas completas (con todas sus lecturas).</summary>
    public int CompletedCount => Rows.Count(row => row.IsCompleted);

    /// <summary><c>true</c> si el punto tiene alguna lectura completa de cualquier contador.</summary>
    public bool HasMeasuredRows => Rows.Any(row => row.HasCompletedReading);

    /// <summary>Lecturas completas de cada contador («FCA3100: 3 · Contador FPGA: 2»), para el estado con «Ambos».</summary>
    public string CompletedByCounterText => string.Join(
        " · ",
        Counters.Select(counter => string.Create(
            CultureInfo.CurrentCulture,
            $"{CalibrationDocument.CounterName(counter)}: {Rows.Count(row => row.Reading(counter) is { IsCompleted: true })}")));

    /// <summary>Caudal medio del IBP [L/min] con el primer contador que tenga lecturas completas, o <c>null</c>.</summary>
    public double? MeanUnderTestFlow => ToModel().MeanUnderTestFlow;

    /// <summary>Etiqueta automática: «Punto k · Q = 150,69 L/min» o «Punto k» si aún no se midió.</summary>
    public string Label => CalibrationDocument.PointLabel(Number, MeanUnderTestFlow);

    /// <summary>Filas medidas (con alguna lectura completa) a las que les falta la temperatura o la presión.</summary>
    public int MissingManualRowCount => Rows.Count(row => row.HasCompletedReading && !row.HasValidManualData);

    /// <summary><c>true</c> si el punto necesita la densidad del patrón (masa–volumen) y no está escrita o no es válida.</summary>
    public bool IsDensityMissing => RequiresDensity && !SeriesCompletionValidator.IsValidDensity(DecimalText.ParseOrNull(ReferenceDensityText));

    /// <summary>
    /// <c>true</c> si el punto tiene filas medidas y le faltan datos escritos a mano para calcular (T/P o densidad). La vista
    /// muestra el aviso ámbar en lugar del ✓ aunque la adquisición esté terminada (QA3-005).
    /// </summary>
    public bool HasMissingManualData => HasMeasuredRows && (MissingManualRowCount > 0 || IsDensityMissing);

    /// <summary>Qué falta escribir, en lenguaje del usuario («Faltan T/P en 3 filas y la densidad del patrón»), o <c>null</c>.</summary>
    public string? MissingDataText
    {
        get
        {
            if (!HasMissingManualData)
            {
                return null;
            }

            int rows = MissingManualRowCount;
            string rowsText = rows == 1 ? "Faltan T/P en 1 fila" : string.Create(CultureInfo.CurrentCulture, $"Faltan T/P en {rows} filas");
            return (rows > 0, IsDensityMissing) switch
            {
                (true, true) => rowsText + " y la densidad del patrón",
                (true, false) => rowsText,
                _ => "Falta la densidad del patrón",
            };
        }
    }

    /// <summary>
    /// Estado del punto en lenguaje del usuario: «Sin medir», «2 de 5 filas» mientras se mide y, terminada la adquisición,
    /// «Completo · 5 filas» o lo que falta escribir («Faltan T/P (3)», «Falta la densidad»).
    /// </summary>
    public string StatusText
    {
        get
        {
            if (!IsFinished)
            {
                return !HasMeasuredRows ? "Sin medir" : string.Create(CultureInfo.CurrentCulture, $"{CompletedCount} de {Rows.Count} filas");
            }

            if (!HasMissingManualData)
            {
                int measured = Rows.Count(row => row.HasCompletedReading);
                return measured == 1 ? "Completo · 1 fila" : string.Create(CultureInfo.CurrentCulture, $"Completo · {measured} filas");
            }

            int rows = MissingManualRowCount;
            string missingRows = string.Create(CultureInfo.CurrentCulture, $"Faltan T/P ({rows})");
            return (rows > 0, IsDensityMissing) switch
            {
                (true, true) => missingRows + " y densidad",
                (true, false) => missingRows,
                _ => "Falta la densidad",
            };
        }
    }

    /// <summary>Error de la densidad para mostrar junto al campo (escrita y no válida), o <c>null</c>.</summary>
    public string? ReferenceDensityError =>
        string.IsNullOrWhiteSpace(ReferenceDensityText) || SeriesCompletionValidator.IsValidDensity(DecimalText.ParseOrNull(ReferenceDensityText))
            ? null
            : string.Create(
                CultureInfo.CurrentCulture,
                $"Escribe la densidad en kg/m³, entre {SeriesCompletionValidator.MinDensity:0} y {SeriesCompletionValidator.MaxDensity:0}.");

    /// <summary>Crea el punto a partir del modelo (borrador recuperado).</summary>
    /// <param name="number">Número del punto.</param>
    /// <param name="point">Punto guardado.</param>
    /// <param name="counters">Contadores de la calibración.</param>
    /// <returns>ViewModel.</returns>
    public static FlowPointViewModel FromModel(int number, FlowPointDocument point, IReadOnlyList<CounterKind> counters)
    {
        ArgumentNullException.ThrowIfNull(point);
        var viewModel = new FlowPointViewModel(number, rowCount: 0, counters)
        {
            IsFinished = point.IsFinished,
            ReferenceDensityText = DecimalText.Format(point.ReferenceDensity),
            AmbientInitial = point.AmbientInitial,
            AmbientFinal = point.AmbientFinal,
        };
        foreach (PointRow row in point.Rows)
        {
            viewModel.Rows.Add(SeriesRowViewModel.FromModel(row));
        }

        return viewModel;
    }

    /// <summary>Convierte el punto al modelo (para autoguardar, exportar y calcular).</summary>
    /// <returns>Punto.</returns>
    public FlowPointDocument ToModel() => new(
        Rows.Select(row => row.ToModel()).ToList(),
        IsFinished,
        DecimalText.ParseOrNull(ReferenceDensityText),
        AmbientInitial,
        AmbientFinal);

    /// <summary>Guarda el ambiente del punto (lo escribe el usuario en la página 3).</summary>
    /// <param name="initial">Ambiente inicial.</param>
    /// <param name="final">Ambiente final.</param>
    /// <returns><c>true</c> si cambió algo.</returns>
    internal bool SetAmbient(AmbientReading? initial, AmbientReading? final)
    {
        if (Equals(initial, AmbientInitial) && Equals(final, AmbientFinal))
        {
            return false;
        }

        AmbientInitial = initial;
        AmbientFinal = final;
        OnPropertyChanged(nameof(AmbientInitial));
        OnPropertyChanged(nameof(AmbientFinal));
        return true;
    }

    /// <summary>
    /// Borra los datos escritos a mano del punto (densidad y ambiente), al restablecerlo: la nueva medición no debe usar
    /// datos de la que se borró (QA3-003).
    /// </summary>
    internal void ClearManualData()
    {
        ReferenceDensityText = string.Empty;
        SetAmbient(null, null);
    }

    /// <summary>Avisa de que cambiaron las filas o sus datos escritos a mano (contadores, etiqueta y estado).</summary>
    internal void RefreshSummary()
    {
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(HasMeasuredRows));
        OnPropertyChanged(nameof(CompletedByCounterText));
        OnPropertyChanged(nameof(MeanUnderTestFlow));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(MissingManualRowCount));
        OnPropertyChanged(nameof(HasMissingManualData));
        OnPropertyChanged(nameof(MissingDataText));
        OnPropertyChanged(nameof(StatusText));
    }
}
