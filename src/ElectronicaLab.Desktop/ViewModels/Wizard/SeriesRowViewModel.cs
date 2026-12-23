using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Una fila de la tabla de mediciones: una lectura por contador elegido (<see cref="Readings"/>; con «Ambos», FCA3100 y
/// FPGA) y los datos del agua escritos a mano una sola vez (temperatura y presión del patrón y del IBP, como texto con coma
/// o punto, validados al vuelo). Las propiedades de medición sin contador (<see cref="ReferencePulses"/>,
/// <see cref="UnderTestFlow"/>…) son las de la primera lectura, para la tabla de un solo contador. La densidad del patrón es
/// un dato del punto (<see cref="AcquisitionPageViewModel.ReferenceDensityText"/>).
/// </summary>
public sealed partial class SeriesRowViewModel : ObservableObject
{
    private static readonly IReadOnlyList<CounterKind> DefaultCounters = [CounterKind.Fca3100];

    private List<CounterReadingViewModel> _readings = [];

    /// <summary>Temperatura del agua en el patrón [°C] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceTemperatureInvalid), nameof(HasValidManualData))]
    private string _referenceTemperatureText = string.Empty;

    /// <summary>Temperatura del agua en el IBP [°C] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnderTestTemperatureInvalid), nameof(HasValidManualData))]
    private string _underTestTemperatureText = string.Empty;

    /// <summary>Presión de línea en el patrón [kPa] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferencePressureInvalid), nameof(HasValidManualData))]
    private string _referencePressureText = string.Empty;

    /// <summary>Presión de línea en el IBP [kPa] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnderTestPressureInvalid), nameof(HasValidManualData))]
    private string _underTestPressureText = string.Empty;

    /// <summary>
    /// Diferencia de arranque FPGA − FCA3100 [ms] si las dos lecturas se tomaron a la vez; <c>null</c> con un contador o si
    /// una lectura se repitió sola («fila no simultánea»).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSimultaneous), nameof(IsNonSimultaneous), nameof(StartSkewText))]
    private double? _startSkewMilliseconds;

    /// <summary>Crea una fila vacía del FCA3100 (un solo contador).</summary>
    /// <param name="number">Número (1..N).</param>
    public SeriesRowViewModel(int number)
        : this(number, DefaultCounters)
    {
    }

    /// <summary>Crea una fila vacía con una lectura por contador.</summary>
    /// <param name="number">Número (1..N).</param>
    /// <param name="counters">Contadores de la selección (FCA3100 y luego FPGA).</param>
    public SeriesRowViewModel(int number, IReadOnlyList<CounterKind> counters)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentNullException.ThrowIfNull(counters);
        Number = number;
        SetReadings(counters.Select(counter => new CounterReadingViewModel(counter)));
    }

    /// <summary>Número de fila.</summary>
    public int Number { get; private set; }

    /// <summary>Lecturas de la fila, una por contador, en el orden FCA3100, FPGA.</summary>
    public IReadOnlyList<CounterReadingViewModel> Readings => _readings;

    /// <summary>Primera lectura (la del FCA3100 con «Ambos»; la única con un contador).</summary>
    public CounterReadingViewModel Primary => _readings[0];

    /// <summary>Lectura del FCA3100, o <c>null</c> si no se mide con él (la vista oculta su grupo de columnas).</summary>
    public CounterReadingViewModel? Fca3100Reading => Reading(CounterKind.Fca3100);

    /// <summary>Lectura del contador FPGA, o <c>null</c> si no se mide con él.</summary>
    public CounterReadingViewModel? FpgaReading => Reading(CounterKind.Fpga);

    /// <summary>
    /// Estado de la fila: «midiendo» si alguna lectura se mide, completa si lo están todas, inválida si alguna falló y
    /// pendiente en otro caso (también con una lectura completa y la otra por medir).
    /// </summary>
    public SeriesRowStatus Status => _readings.Any(reading => reading.IsRunning)
        ? SeriesRowStatus.Running
        : _readings.All(reading => reading.IsCompleted)
            ? SeriesRowStatus.Completed
            : _readings.Any(reading => reading.IsInvalid) ? SeriesRowStatus.Invalid : SeriesRowStatus.Pending;

    /// <summary>Pulsos del patrón de la primera lectura (en vivo durante la compuerta).</summary>
    public long? ReferencePulses => Primary.ReferencePulses;

    /// <summary>Pulsos del IBP de la primera lectura.</summary>
    public long? UnderTestPulses => Primary.UnderTestPulses;

    /// <summary>Frecuencia del patrón de la primera lectura [Hz].</summary>
    public double? ReferenceFrequencyHz => Primary.ReferenceFrequencyHz;

    /// <summary>Frecuencia del IBP de la primera lectura [Hz].</summary>
    public double? UnderTestFrequencyHz => Primary.UnderTestFrequencyHz;

    /// <summary>Valores calculados de la primera lectura (o <c>null</c>).</summary>
    public RowComputation? Computed => Primary.Computed;

    /// <summary>Tiempo real de compuerta de la primera lectura [s] (0 si no se midió).</summary>
    public double GateSeconds => Primary.GateSeconds;

    /// <summary>Caudal del patrón de la primera lectura [kg/min o L/min].</summary>
    public double? ReferenceFlow => Primary.ReferenceFlow;

    /// <summary>Caudal del IBP de la primera lectura [L/min].</summary>
    public double? UnderTestFlow => Primary.UnderTestFlow;

    /// <summary>Masa o volumen bruto del patrón de la primera lectura [kg o L].</summary>
    public double? ReferenceQuantity => Primary.ReferenceQuantity;

    /// <summary>Volumen bruto del IBP de la primera lectura [L].</summary>
    public double? UnderTestVolume => Primary.UnderTestVolume;

    /// <summary>Progreso de la compuerta [0–100] (el de la lectura que se está midiendo).</summary>
    public double ProgressPercent => Active.ProgressPercent;

    /// <summary>Texto de progreso o la nota (de la lectura que se está midiendo, o de la que tiene aviso).</summary>
    public string? ProgressText => Active.ProgressText ?? _readings.Select(reading => reading.ProgressText).FirstOrDefault(text => text is not null);

    /// <summary>Notas de las lecturas (motivo de invalidez o avisos), con el contador delante si hay varios; o <c>null</c>.</summary>
    public string? Note
    {
        get
        {
            List<string> notes = _readings
                .Where(reading => !string.IsNullOrWhiteSpace(reading.Note))
                .Select(reading => _readings.Count > 1 ? $"{reading.CounterName}: {reading.Note}" : reading.Note!)
                .ToList();
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    /// <summary><c>true</c> si todas las lecturas de la fila están medidas y calculadas.</summary>
    public bool IsCompleted => _readings.All(reading => reading.IsCompleted);

    /// <summary><c>true</c> si al menos una lectura está completa (la fila tiene datos que usar en algún contador).</summary>
    public bool HasCompletedReading => _readings.Any(reading => reading.IsCompleted);

    /// <summary><c>true</c> mientras se mide alguna lectura de esta fila.</summary>
    public bool IsRunning => Status == SeriesRowStatus.Running;

    /// <summary>Contadores cuya lectura falta (pendiente o inválida): al pulsar «Iniciar» solo se miden esos.</summary>
    public IReadOnlyList<CounterKind> PendingCounters => _readings.Where(reading => !reading.IsCompleted).Select(reading => reading.Counter).ToList();

    /// <summary><c>true</c> si las lecturas completas se tomaron en el mismo ciclo.</summary>
    public bool IsSimultaneous => StartSkewMilliseconds is not null;

    /// <summary>
    /// <c>true</c> con «Ambos» si la fila está completa pero una lectura se repitió sola: no entra en la tabla de diferencias
    /// (la vista muestra un icono con <see cref="NonSimultaneousToolTip"/>).
    /// </summary>
    public bool IsNonSimultaneous => _readings.Count > 1 && HasCompletedReading && StartSkewMilliseconds is null;

    /// <summary>Explicación de una fila no simultánea.</summary>
    public const string NonSimultaneousToolTip = "Fila no simultánea: una lectura se repitió con un solo contador. No se usa en la tabla de diferencias entre contadores.";

    /// <summary>«3,4 ms» (diferencia de arranque) o vacío.</summary>
    public string StartSkewText => StartSkewMilliseconds is { } skew ? string.Create(CultureInfo.CurrentCulture, $"{skew:0.0} ms") : string.Empty;

    /// <summary>Estado en lenguaje del usuario (con «Ambos», dice qué lectura falta).</summary>
    public string StatusText
    {
        get
        {
            if (_readings.Count > 1 && Status is SeriesRowStatus.Pending or SeriesRowStatus.Invalid && HasCompletedReading)
            {
                string missing = string.Join(" y ", _readings.Where(reading => !reading.IsCompleted).Select(reading => reading.CounterName));
                return $"Falta {missing}";
            }

            return Status switch
            {
                SeriesRowStatus.Running => "Midiendo",
                SeriesRowStatus.Completed => "Completa",
                SeriesRowStatus.Invalid => "Inválida",
                _ => "Pendiente",
            };
        }
    }

    /// <summary><c>true</c> si la temperatura del patrón está escrita y no es válida.</summary>
    public bool ReferenceTemperatureInvalid => IsInvalid(ReferenceTemperatureText, SeriesCompletionValidator.IsValidTemperature);

    /// <summary><c>true</c> si la temperatura del IBP está escrita y no es válida.</summary>
    public bool UnderTestTemperatureInvalid => IsInvalid(UnderTestTemperatureText, SeriesCompletionValidator.IsValidTemperature);

    /// <summary><c>true</c> si la presión del patrón está escrita y no es válida.</summary>
    public bool ReferencePressureInvalid => IsInvalid(ReferencePressureText, SeriesCompletionValidator.IsValidPressure);

    /// <summary><c>true</c> si la presión del IBP está escrita y no es válida.</summary>
    public bool UnderTestPressureInvalid => IsInvalid(UnderTestPressureText, SeriesCompletionValidator.IsValidPressure);

    /// <summary>
    /// <c>true</c> si la temperatura y la presión del patrón y del IBP están escritas y son válidas (las mismas reglas que
    /// <see cref="CalibrationCompletionValidator.Validate"/> al pulsar «Siguiente»).
    /// </summary>
    public bool HasValidManualData =>
        SeriesCompletionValidator.IsValidTemperature(DecimalText.ParseOrNull(ReferenceTemperatureText))
        && SeriesCompletionValidator.IsValidTemperature(DecimalText.ParseOrNull(UnderTestTemperatureText))
        && SeriesCompletionValidator.IsValidPressure(DecimalText.ParseOrNull(ReferencePressureText))
        && SeriesCompletionValidator.IsValidPressure(DecimalText.ParseOrNull(UnderTestPressureText));

    /// <summary>Lectura de la vista activa para el progreso (la que se mide o, si no, la primera).</summary>
    private CounterReadingViewModel Active => _readings.FirstOrDefault(reading => reading.IsRunning) ?? Primary;

    /// <summary>Crea la fila a partir del modelo (borrador recuperado).</summary>
    /// <param name="row">Fila guardada.</param>
    /// <returns>ViewModel.</returns>
    public static SeriesRowViewModel FromModel(PointRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var viewModel = new SeriesRowViewModel(row.Number, row.Readings.Select(reading => reading.Counter).ToList())
        {
            ReferenceTemperatureText = DecimalText.Format(row.ReferenceTemperatureCelsius),
            UnderTestTemperatureText = DecimalText.Format(row.UnderTestTemperatureCelsius),
            ReferencePressureText = DecimalText.Format(row.ReferencePressureKilopascal),
            UnderTestPressureText = DecimalText.Format(row.UnderTestPressureKilopascal),
            StartSkewMilliseconds = row.StartSkewMilliseconds,
        };
        viewModel.SetReadings(row.Readings.Select(CounterReadingViewModel.FromModel));
        return viewModel;
    }

    /// <summary>Lectura de un contador, o <c>null</c> si la fila no la tiene.</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Lectura o <c>null</c>.</returns>
    public CounterReadingViewModel? Reading(CounterKind counter) => _readings.FirstOrDefault(reading => reading.Counter == counter);

    /// <summary>Convierte la fila al modelo (para autoguardar, exportar y calcular).</summary>
    /// <returns>Fila.</returns>
    public PointRow ToModel() => new(
        Number,
        _readings.Select(reading => reading.ToModel()).ToList(),
        DecimalText.ParseOrNull(ReferenceTemperatureText),
        DecimalText.ParseOrNull(UnderTestTemperatureText),
        DecimalText.ParseOrNull(ReferencePressureText),
        DecimalText.ParseOrNull(UnderTestPressureText),
        StartSkewMilliseconds);

    /// <summary>Cambia el número (al renumerar tras «Terminar»).</summary>
    /// <param name="number">Número nuevo.</param>
    internal void Renumber(int number)
    {
        Number = number;
        OnPropertyChanged(nameof(Number));
    }

    /// <summary>
    /// Cambia los contadores de la fila (al elegir otra selección antes de medir): las lecturas vuelven a estar pendientes y
    /// los datos escritos a mano se conservan.
    /// </summary>
    /// <param name="counters">Contadores nuevos.</param>
    internal void SetCounters(IReadOnlyList<CounterKind> counters)
    {
        ArgumentNullException.ThrowIfNull(counters);
        if (_readings.Select(reading => reading.Counter).SequenceEqual(counters))
        {
            return;
        }

        SetReadings(counters.Select(counter => new CounterReadingViewModel(counter)));
        StartSkewMilliseconds = null;
    }

    /// <summary>Marca como en curso las lecturas de los contadores indicados (las demás no cambian).</summary>
    /// <param name="counters">Contadores que van a medir esta fila.</param>
    internal void BeginMeasuring(IReadOnlyList<CounterKind> counters)
    {
        foreach (CounterKind counter in counters)
        {
            Reading(counter)?.BeginMeasuring();
        }

        StartSkewMilliseconds = null;
    }

    /// <summary>Muestra una lectura en vivo de un contador.</summary>
    /// <param name="progress">Lectura en vivo.</param>
    /// <param name="gate">Tiempo de medición T.</param>
    internal void ApplyProgress(CounterRowProgress progress, TimeSpan gate) => Reading(progress.Counter)?.ApplyProgress(progress.Progress, gate);

    /// <summary>Descarta lo que se estaba midiendo en los contadores indicados («Parar»).</summary>
    /// <param name="counters">Contadores.</param>
    internal void ResetToPending(IReadOnlyList<CounterKind> counters)
    {
        foreach (CounterKind counter in counters)
        {
            Reading(counter)?.ResetToPending();
        }
    }

    private static bool IsInvalid(string text, Func<double?, bool> isValid) =>
        !string.IsNullOrWhiteSpace(text) && !isValid(DecimalText.ParseOrNull(text));

    private void SetReadings(IEnumerable<CounterReadingViewModel> readings)
    {
        foreach (CounterReadingViewModel old in _readings)
        {
            old.PropertyChanged -= OnReadingPropertyChanged;
        }

        _readings = readings.ToList();
        if (_readings.Count == 0)
        {
            throw new ArgumentException("La fila necesita al menos un contador.", nameof(readings));
        }

        foreach (CounterReadingViewModel reading in _readings)
        {
            reading.PropertyChanged += OnReadingPropertyChanged;
        }

        // Todas las propiedades derivadas cambian a la vez (null = «todas» en INotifyPropertyChanged).
        OnPropertyChanged(string.Empty);
    }

    private void OnReadingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CounterReadingViewModel.Status):
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(HasCompletedReading));
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(IsNonSimultaneous));
                OnPropertyChanged(nameof(PendingCounters));
                OnPropertyChanged(nameof(Note));
                break;
            case nameof(CounterReadingViewModel.ProgressPercent):
                OnPropertyChanged(nameof(ProgressPercent));
                break;
            case nameof(CounterReadingViewModel.ProgressText):
                OnPropertyChanged(nameof(ProgressText));
                break;
            default:
                // Pulsos, frecuencias, cálculos y tiempo de la primera lectura se muestran con su mismo nombre en la fila.
                if (ReferenceEquals(sender, Primary) && e.PropertyName is { Length: > 0 } name)
                {
                    OnPropertyChanged(name);
                }

                break;
        }
    }
}
