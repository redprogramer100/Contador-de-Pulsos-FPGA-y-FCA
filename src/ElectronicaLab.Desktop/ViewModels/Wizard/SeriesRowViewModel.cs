using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Una fila de la tabla de mediciones. Los valores medidos y calculados son de solo lectura; temperatura y presión se
/// escriben a mano como texto (coma o punto decimal) y se validan al vuelo. La densidad del patrón es un dato de la serie
/// (<see cref="AcquisitionPageViewModel.ReferenceDensityText"/>).
/// </summary>
public sealed partial class SeriesRowViewModel : ObservableObject
{
    private const double Percent = 100;

    /// <summary>Estado.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsCompleted), nameof(IsRunning))]
    private SeriesRowStatus _status = SeriesRowStatus.Pending;

    /// <summary>Pulsos del patrón (en vivo durante la compuerta).</summary>
    [ObservableProperty]
    private long? _referencePulses;

    /// <summary>Pulsos del IBP (en vivo durante la compuerta).</summary>
    [ObservableProperty]
    private long? _underTestPulses;

    /// <summary>Frecuencia del patrón medida por el FCA3100 al terminar el conteo [Hz].</summary>
    [ObservableProperty]
    private double? _referenceFrequencyHz;

    /// <summary>Frecuencia del IBP medida por el FCA3100 al terminar el conteo [Hz].</summary>
    [ObservableProperty]
    private double? _underTestFrequencyHz;

    /// <summary>Valores calculados (o <c>null</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceFlow), nameof(UnderTestFlow), nameof(ReferenceQuantity), nameof(UnderTestVolume))]
    private RowComputation? _computed;

    /// <summary>Progreso de la compuerta [0–100].</summary>
    [ObservableProperty]
    private double _progressPercent;

    /// <summary>Texto de progreso ("faltan 12 s") o la nota de la fila.</summary>
    [ObservableProperty]
    private string? _progressText;

    /// <summary>Temperatura del agua en el patrón [°C] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceTemperatureInvalid))]
    private string _referenceTemperatureText = string.Empty;

    /// <summary>Temperatura del agua en el IBP [°C] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnderTestTemperatureInvalid))]
    private string _underTestTemperatureText = string.Empty;

    /// <summary>Presión de línea en el patrón [kPa] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferencePressureInvalid))]
    private string _referencePressureText = string.Empty;

    /// <summary>Presión de línea en el IBP [kPa] (texto manual).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnderTestPressureInvalid))]
    private string _underTestPressureText = string.Empty;

    /// <summary>Crea una fila vacía.</summary>
    /// <param name="number">Número (1..N).</param>
    public SeriesRowViewModel(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        Number = number;
    }

    /// <summary>Número de fila.</summary>
    public int Number { get; private set; }

    /// <summary>Tiempo real de compuerta [s] (0 si no se midió).</summary>
    public double GateSeconds { get; private set; }

    /// <summary>Nota de la fila (motivo de invalidez), o <c>null</c>.</summary>
    public string? Note { get; private set; }

    /// <summary>Caudal del patrón [kg/min o L/min].</summary>
    public double? ReferenceFlow => Computed?.ReferenceFlowPerMinute;

    /// <summary>Caudal del IBP [L/min].</summary>
    public double? UnderTestFlow => Computed?.UnderTestFlowLitersPerMinute;

    /// <summary>Masa o volumen bruto del patrón [kg o L].</summary>
    public double? ReferenceQuantity => Computed?.ReferenceQuantity;

    /// <summary>Volumen bruto del IBP [L].</summary>
    public double? UnderTestVolume => Computed?.UnderTestVolumeLiters;

    /// <summary><c>true</c> si la fila está medida y calculada.</summary>
    public bool IsCompleted => Status == SeriesRowStatus.Completed && Computed is not null;

    /// <summary><c>true</c> mientras se mide esta fila.</summary>
    public bool IsRunning => Status == SeriesRowStatus.Running;

    /// <summary>Estado en lenguaje del usuario.</summary>
    public string StatusText => Status switch
    {
        SeriesRowStatus.Running => "Midiendo",
        SeriesRowStatus.Completed => "Completa",
        SeriesRowStatus.Invalid => "Inválida",
        _ => "Pendiente",
    };

    /// <summary><c>true</c> si la temperatura del patrón está escrita y no es válida.</summary>
    public bool ReferenceTemperatureInvalid => IsInvalid(ReferenceTemperatureText, SeriesCompletionValidator.IsValidTemperature);

    /// <summary><c>true</c> si la temperatura del IBP está escrita y no es válida.</summary>
    public bool UnderTestTemperatureInvalid => IsInvalid(UnderTestTemperatureText, SeriesCompletionValidator.IsValidTemperature);

    /// <summary><c>true</c> si la presión del patrón está escrita y no es válida.</summary>
    public bool ReferencePressureInvalid => IsInvalid(ReferencePressureText, SeriesCompletionValidator.IsValidPressure);

    /// <summary><c>true</c> si la presión del IBP está escrita y no es válida.</summary>
    public bool UnderTestPressureInvalid => IsInvalid(UnderTestPressureText, SeriesCompletionValidator.IsValidPressure);

    /// <summary>Crea la fila a partir del modelo (borrador recuperado).</summary>
    /// <param name="row">Fila guardada.</param>
    /// <returns>ViewModel.</returns>
    public static SeriesRowViewModel FromModel(SeriesRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var viewModel = new SeriesRowViewModel(row.Number)
        {
            ReferenceTemperatureText = DecimalText.Format(row.ReferenceTemperatureCelsius),
            UnderTestTemperatureText = DecimalText.Format(row.UnderTestTemperatureCelsius),
            ReferencePressureText = DecimalText.Format(row.ReferencePressureKilopascal),
            UnderTestPressureText = DecimalText.Format(row.UnderTestPressureKilopascal),
        };
        if (row.IsCompleted)
        {
            viewModel.SetMeasured(row.ReferencePulses, row.UnderTestPulses, row.GateSeconds, row.ReferenceFrequencyHz, row.UnderTestFrequencyHz, row.Computed!);
        }

        return viewModel;
    }

    /// <summary>
    /// <c>true</c> si la temperatura y la presión del patrón y del IBP están escritas y son válidas (las mismas reglas que
    /// <see cref="SeriesCompletionValidator.Validate"/> al pulsar «Siguiente»).
    /// </summary>
    public bool HasValidManualData =>
        SeriesCompletionValidator.IsValidTemperature(DecimalText.ParseOrNull(ReferenceTemperatureText))
        && SeriesCompletionValidator.IsValidTemperature(DecimalText.ParseOrNull(UnderTestTemperatureText))
        && SeriesCompletionValidator.IsValidPressure(DecimalText.ParseOrNull(ReferencePressureText))
        && SeriesCompletionValidator.IsValidPressure(DecimalText.ParseOrNull(UnderTestPressureText));

    /// <summary>Convierte la fila al modelo (para autoguardar, exportar y calcular).</summary>
    /// <returns>Fila.</returns>
    public SeriesRow ToModel() => new(
        Number,
        Status,
        IsCompleted ? ReferencePulses ?? 0 : 0,
        IsCompleted ? UnderTestPulses ?? 0 : 0,
        IsCompleted ? GateSeconds : 0,
        IsCompleted ? ReferenceFrequencyHz : null,
        IsCompleted ? UnderTestFrequencyHz : null,
        IsCompleted ? Computed : null,
        DecimalText.ParseOrNull(ReferenceTemperatureText),
        DecimalText.ParseOrNull(UnderTestTemperatureText),
        DecimalText.ParseOrNull(ReferencePressureText),
        DecimalText.ParseOrNull(UnderTestPressureText),
        Note);

    /// <summary>Cambia el número (al renumerar tras «Terminar»).</summary>
    /// <param name="number">Número nuevo.</param>
    internal void Renumber(int number)
    {
        Number = number;
        OnPropertyChanged(nameof(Number));
    }

    /// <summary>Marca la fila como en curso y borra lo medido antes.</summary>
    internal void BeginMeasuring()
    {
        ClearMeasurement();
        Status = SeriesRowStatus.Running;
        ProgressText = "Abriendo compuerta…";
    }

    /// <summary>Muestra una lectura en vivo (solo si la fila sigue en curso).</summary>
    /// <param name="progress">Lectura.</param>
    /// <param name="gate">Tiempo de medición T.</param>
    internal void ApplyProgress(RowProgress progress, TimeSpan gate)
    {
        if (!IsRunning)
        {
            return;
        }

        ReferencePulses = progress.ReferencePulses;
        UnderTestPulses = progress.UnderTestPulses;
        ProgressPercent = gate > TimeSpan.Zero ? Math.Clamp(progress.Elapsed / gate * Percent, 0, Percent) : 0;
        ProgressText = progress.Remaining > TimeSpan.Zero
            ? string.Create(CultureInfo.CurrentCulture, $"Contando… faltan {Math.Ceiling(progress.Remaining.TotalSeconds):0} s")
            : "Midiendo frecuencia de A y B…";
    }

    /// <summary>Completa la fila con la adquisición y las fórmulas de la planilla.</summary>
    /// <param name="acquisition">Datos crudos.</param>
    /// <param name="settings">Configuración de la serie (KF).</param>
    internal void Complete(RowAcquisition acquisition, SeriesSettings settings)
    {
        double seconds = acquisition.GateDuration.TotalSeconds;
        RowComputation computed = RowCalculator.Compute(acquisition.ReferencePulses, acquisition.UnderTestPulses, seconds, settings.ReferenceKFactor, settings.UnderTestKFactor);
        SetMeasured(acquisition.ReferencePulses, acquisition.UnderTestPulses, seconds, acquisition.ReferenceFrequencyHz, acquisition.UnderTestFrequencyHz, computed);
    }

    /// <summary>Deja la fila inválida con su motivo (se vuelve a medir al continuar).</summary>
    /// <param name="reason">Motivo para el usuario.</param>
    internal void MarkInvalid(string reason)
    {
        ClearMeasurement();
        Status = SeriesRowStatus.Invalid;
        Note = reason;
        ProgressText = reason;
    }

    /// <summary>Descarta lo medido y deja la fila pendiente («Parar»).</summary>
    internal void ResetToPending()
    {
        ClearMeasurement();
        Status = SeriesRowStatus.Pending;
    }

    private static bool IsInvalid(string text, Func<double?, bool> isValid) =>
        !string.IsNullOrWhiteSpace(text) && !isValid(DecimalText.ParseOrNull(text));

    private void SetMeasured(long referencePulses, long underTestPulses, double gateSeconds, double? referenceHz, double? underTestHz, RowComputation computed)
    {
        ReferencePulses = referencePulses;
        UnderTestPulses = underTestPulses;
        GateSeconds = gateSeconds;
        ReferenceFrequencyHz = referenceHz;
        UnderTestFrequencyHz = underTestHz;
        Computed = computed;
        Note = null;
        ProgressPercent = Percent;
        ProgressText = null;
        Status = SeriesRowStatus.Completed;
    }

    private void ClearMeasurement()
    {
        ReferencePulses = null;
        UnderTestPulses = null;
        ReferenceFrequencyHz = null;
        UnderTestFrequencyHz = null;
        Computed = null;
        GateSeconds = 0;
        Note = null;
        ProgressPercent = 0;
        ProgressText = null;
    }
}
