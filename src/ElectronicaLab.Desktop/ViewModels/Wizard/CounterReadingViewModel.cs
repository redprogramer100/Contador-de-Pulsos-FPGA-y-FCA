using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Lectura de un contador en una fila de la tabla del paso 1 (un grupo de columnas por contador: pulsos, tiempo, caudales,
/// frecuencias y progreso en vivo). Los datos del agua no están aquí: son de la fila (<see cref="SeriesRowViewModel"/>).
/// </summary>
public sealed partial class CounterReadingViewModel : ObservableObject
{
    private const double Percent = 100;

    /// <summary>Estado.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsCompleted), nameof(IsRunning), nameof(IsInvalid))]
    private SeriesRowStatus _status = SeriesRowStatus.Pending;

    /// <summary>Pulsos del patrón (en vivo durante la compuerta).</summary>
    [ObservableProperty]
    private long? _referencePulses;

    /// <summary>Pulsos del IBP (en vivo durante la compuerta).</summary>
    [ObservableProperty]
    private long? _underTestPulses;

    /// <summary>Frecuencia del patrón medida por el contador al terminar el conteo [Hz] (FPGA: ya corregida).</summary>
    [ObservableProperty]
    private double? _referenceFrequencyHz;

    /// <summary>Frecuencia del IBP medida por el contador al terminar el conteo [Hz] (FPGA: ya corregida).</summary>
    [ObservableProperty]
    private double? _underTestFrequencyHz;

    /// <summary>Valores calculados (o <c>null</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceFlow), nameof(UnderTestFlow), nameof(ReferenceQuantity), nameof(UnderTestVolume), nameof(IsCompleted))]
    private RowComputation? _computed;

    /// <summary>Progreso de la compuerta [0–100].</summary>
    [ObservableProperty]
    private double _progressPercent;

    /// <summary>Texto de progreso («faltan 12 s») o la nota de la lectura.</summary>
    [ObservableProperty]
    private string? _progressText;

    /// <summary>Crea una lectura pendiente.</summary>
    /// <param name="counter">Contador.</param>
    public CounterReadingViewModel(CounterKind counter)
    {
        Counter = counter;
    }

    /// <summary>Contador.</summary>
    public CounterKind Counter { get; }

    /// <summary>Nombre del contador para el usuario («FCA3100» o «Contador FPGA»).</summary>
    public string CounterName => CalibrationDocument.CounterName(Counter);

    /// <summary>Tiempo de compuerta usado en los cálculos [s] (FPGA: corregido con el factor ppm; 0 si no se midió).</summary>
    public double GateSeconds { get; private set; }

    /// <summary>Tiempo de compuerta tal como lo dio el equipo o el PC [s].</summary>
    public double RawGateSeconds { get; private set; }

    /// <summary>Factor ppm aplicado a esta lectura (0 en el FCA3100).</summary>
    public double TimeBaseCorrectionPpm { get; private set; }

    /// <summary>Hora del PC en que se abrió la compuerta, o <c>null</c>.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>Nota (motivo de invalidez o avisos del equipo), o <c>null</c>.</summary>
    public string? Note { get; private set; }

    /// <summary>Caudal del patrón [kg/min o L/min].</summary>
    public double? ReferenceFlow => Computed?.ReferenceFlowPerMinute;

    /// <summary>Caudal del IBP [L/min].</summary>
    public double? UnderTestFlow => Computed?.UnderTestFlowLitersPerMinute;

    /// <summary>Masa o volumen bruto del patrón [kg o L].</summary>
    public double? ReferenceQuantity => Computed?.ReferenceQuantity;

    /// <summary>Volumen bruto del IBP [L].</summary>
    public double? UnderTestVolume => Computed?.UnderTestVolumeLiters;

    /// <summary><c>true</c> si la lectura está medida y calculada.</summary>
    public bool IsCompleted => Status == SeriesRowStatus.Completed && Computed is not null;

    /// <summary><c>true</c> mientras se mide.</summary>
    public bool IsRunning => Status == SeriesRowStatus.Running;

    /// <summary><c>true</c> si quedó inválida (se repite al continuar).</summary>
    public bool IsInvalid => Status == SeriesRowStatus.Invalid;

    /// <summary>Estado en lenguaje del usuario.</summary>
    public string StatusText => Status switch
    {
        SeriesRowStatus.Running => "Midiendo",
        SeriesRowStatus.Completed => "Completa",
        SeriesRowStatus.Invalid => "Inválida",
        _ => "Pendiente",
    };

    /// <summary>Crea la lectura a partir del modelo (borrador recuperado).</summary>
    /// <param name="reading">Lectura guardada.</param>
    /// <returns>ViewModel.</returns>
    public static CounterReadingViewModel FromModel(CounterReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var viewModel = new CounterReadingViewModel(reading.Counter);
        if (reading.IsCompleted)
        {
            viewModel.SetMeasured(
                reading.ReferencePulses, reading.UnderTestPulses, reading.GateSeconds, reading.RawGateSeconds, reading.TimeBaseCorrectionPpm,
                reading.ReferenceFrequencyHz, reading.UnderTestFrequencyHz, reading.Computed!, reading.StartedAt, reading.Note);
        }

        return viewModel;
    }

    /// <summary>Convierte la lectura al modelo (para autoguardar, exportar y calcular).</summary>
    /// <returns>Lectura.</returns>
    public CounterReading ToModel() => IsCompleted
        ? new CounterReading(
            Counter, Status, ReferencePulses ?? 0, UnderTestPulses ?? 0, GateSeconds, RawGateSeconds, TimeBaseCorrectionPpm,
            ReferenceFrequencyHz, UnderTestFrequencyHz, Computed, StartedAt, Note)
        : CounterReading.Pending(Counter) with { Status = Status, Note = Note };

    /// <summary>Marca la lectura como en curso y borra lo medido antes.</summary>
    internal void BeginMeasuring()
    {
        ClearMeasurement();
        Status = SeriesRowStatus.Running;
        ProgressText = "Abriendo compuerta…";
    }

    /// <summary>Muestra una lectura en vivo (solo si la lectura sigue en curso).</summary>
    /// <param name="progress">Lectura en vivo.</param>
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
            : "Midiendo frecuencias…";
    }

    /// <summary>Completa la lectura con lo que entregó el contador y las fórmulas de la planilla.</summary>
    /// <param name="acquisition">Datos crudos (tiempo ya corregido en el FPGA).</param>
    /// <param name="gate">Resultado de la compuerta (tiempo crudo, ppm y avisos), o <c>null</c>.</param>
    /// <param name="start">Instante de apertura, o <c>null</c>.</param>
    /// <param name="settings">Configuración de la serie (KF).</param>
    internal void Complete(RowAcquisition acquisition, CounterGateResult? gate, CounterGateStart? start, SeriesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(acquisition);
        ArgumentNullException.ThrowIfNull(settings);
        double seconds = acquisition.GateDuration.TotalSeconds;
        RowComputation computed = RowCalculator.Compute(acquisition.ReferencePulses, acquisition.UnderTestPulses, seconds, settings.ReferenceKFactor, settings.UnderTestKFactor);
        string? note = gate is { Warnings.Count: > 0 } ? string.Join(" ", gate.Warnings) : null;
        SetMeasured(
            acquisition.ReferencePulses, acquisition.UnderTestPulses, seconds, gate?.RawDuration.TotalSeconds ?? seconds, gate?.TimeBaseCorrectionPpm ?? 0,
            acquisition.ReferenceFrequencyHz, acquisition.UnderTestFrequencyHz, computed, start?.StartedAt, note);
    }

    /// <summary>Deja la lectura inválida con su motivo (se vuelve a medir al continuar).</summary>
    /// <param name="reason">Motivo para el usuario.</param>
    internal void MarkInvalid(string reason)
    {
        ClearMeasurement();
        Status = SeriesRowStatus.Invalid;
        Note = reason;
        ProgressText = reason;
    }

    /// <summary>Descarta lo medido y deja la lectura pendiente («Parar»).</summary>
    internal void ResetToPending()
    {
        ClearMeasurement();
        Status = SeriesRowStatus.Pending;
    }

    private void SetMeasured(
        long referencePulses,
        long underTestPulses,
        double gateSeconds,
        double rawGateSeconds,
        double ppm,
        double? referenceHz,
        double? underTestHz,
        RowComputation computed,
        DateTimeOffset? startedAt,
        string? note)
    {
        ReferencePulses = referencePulses;
        UnderTestPulses = underTestPulses;
        GateSeconds = gateSeconds;
        RawGateSeconds = rawGateSeconds;
        TimeBaseCorrectionPpm = ppm;
        StartedAt = startedAt;
        ReferenceFrequencyHz = referenceHz;
        UnderTestFrequencyHz = underTestHz;
        Computed = computed;
        Note = note;
        ProgressPercent = Percent;
        ProgressText = note;
        Status = SeriesRowStatus.Completed;
        OnPropertyChanged(nameof(GateSeconds));
    }

    private void ClearMeasurement()
    {
        ReferencePulses = null;
        UnderTestPulses = null;
        ReferenceFrequencyHz = null;
        UnderTestFrequencyHz = null;
        Computed = null;
        GateSeconds = 0;
        RawGateSeconds = 0;
        TimeBaseCorrectionPpm = 0;
        StartedAt = null;
        Note = null;
        ProgressPercent = 0;
        ProgressText = null;
        OnPropertyChanged(nameof(GateSeconds));
    }
}
