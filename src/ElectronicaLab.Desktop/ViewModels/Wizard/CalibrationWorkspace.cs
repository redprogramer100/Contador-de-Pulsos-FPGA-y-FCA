using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>Instrumento de la biblioteca para elegir en una lista.</summary>
/// <param name="Code">Código (p. ej. "FL PR 02").</param>
/// <param name="Display">Texto de la lista (código, descripción y vencimiento).</param>
/// <param name="IsExpired"><c>true</c> si el certificado está vencido en la fecha de la calibración.</param>
public sealed record InstrumentOption(string Code, string Display, bool IsExpired)
{
    /// <summary>Texto para listas y lectores de pantalla.</summary>
    /// <returns><see cref="Display"/>.</returns>
    public override string ToString() => Display;
}

/// <summary>Renglón de la tabla resumen por punto de caudal (páginas 2 y 3).</summary>
/// <param name="Index">Índice del punto (0..n−1).</param>
/// <param name="Number">Número del punto.</param>
/// <param name="Label">Etiqueta («Punto k · Q = … L/min»).</param>
/// <param name="RowCount">Filas que entraron en el cálculo.</param>
/// <param name="Flow">Caudal del punto que informa el motor (IBP) [L/min], o <c>null</c>.</param>
/// <param name="MeterFactor">MF, o <c>null</c>.</param>
/// <param name="MeterFactorUncertainty">U(MF), o <c>null</c>.</param>
/// <param name="ErrorPercent">E = (1 − MF)·100 [%], o <c>null</c>.</param>
/// <param name="ErrorUncertaintyPercentPoints">U(E) [puntos %], o <c>null</c>.</param>
/// <param name="CorrectedKFactor">KF corregido [pulsos/L], o <c>null</c>.</param>
/// <param name="UncertaintyPercent">U relativa informada [%], o <c>null</c>.</param>
/// <param name="StatusText">«Calculado» o el motivo por el que no se pudo calcular.</param>
/// <param name="IsValid"><c>true</c> si el punto se calculó.</param>
/// <param name="CounterName">Contador («FCA3100» / «Contador FPGA») en la tabla con los dos; <c>null</c> en la de uno.</param>
public sealed record PointSummaryRow(
    int Index,
    int Number,
    string Label,
    int RowCount,
    double? Flow,
    double? MeterFactor,
    double? MeterFactorUncertainty,
    double? ErrorPercent,
    double? ErrorUncertaintyPercentPoints,
    double? CorrectedKFactor,
    double? UncertaintyPercent,
    string StatusText,
    bool IsValid,
    string? CounterName = null)
{
    /// <summary>Crea el renglón a partir del cálculo de un punto.</summary>
    /// <param name="index">Índice del punto.</param>
    /// <param name="point">Cálculo.</param>
    /// <returns>Renglón.</returns>
    public static PointSummaryRow From(int index, PointCalculation point) => From(index, point, null);

    /// <summary>Crea el renglón a partir del cálculo de un punto con un contador.</summary>
    /// <param name="index">Índice del punto.</param>
    /// <param name="point">Cálculo.</param>
    /// <param name="counterName">Nombre del contador, o <c>null</c>.</param>
    /// <returns>Renglón.</returns>
    public static PointSummaryRow From(int index, PointCalculation point, string? counterName)
    {
        ArgumentNullException.ThrowIfNull(point);
        return point.Outcome is { IsValid: true } outcome
            ? new PointSummaryRow(
                index, point.Number, point.Label, outcome.Rows.Count, outcome.Point.Caudal, outcome.MeterFactor, outcome.MeterFactorUncertainty,
                outcome.ErrorPercent, outcome.ErrorUncertaintyPercentPoints, outcome.CorrectedKFactor, outcome.ReportedUncertaintyPercent, "Calculado", true, counterName)
            : new PointSummaryRow(
                index, point.Number, point.Label, point.Series.CompletedRows.Count(), null, null, null, null, null, null, null,
                point.ErrorMessage ?? MultiPointCalculation.EngineFailedMessage, false, counterName);
    }
}

/// <summary>El usuario escribió el ambiente de un punto en la página 3 (para guardarlo en el borrador de la página 1).</summary>
/// <param name="PointIndex">Índice del punto.</param>
/// <param name="Initial">Ambiente inicial.</param>
/// <param name="Final">Ambiente final.</param>
public sealed class PointAmbientChangedEventArgs(int PointIndex, AmbientReading? Initial, AmbientReading? Final) : EventArgs
{
    /// <summary>Índice del punto.</summary>
    public int PointIndex { get; } = PointIndex;

    /// <summary>Ambiente inicial.</summary>
    public AmbientReading? Initial { get; } = Initial;

    /// <summary>Ambiente final.</summary>
    public AmbientReading? Final { get; } = Final;
}

/// <summary>Renglón de la tabla de diferencias entre contadores por punto (pasos 2 y 3, solo con «Ambos»).</summary>
/// <param name="Number">Punto.</param>
/// <param name="MeterFactorFca">MF del FCA3100, o <c>null</c>.</param>
/// <param name="MeterFactorFpga">MF del FPGA, o <c>null</c>.</param>
/// <param name="MeterFactorDifference">MF FPGA − MF FCA3100, o <c>null</c>.</param>
/// <param name="ErrorPercentFca">E del FCA3100 [%], o <c>null</c>.</param>
/// <param name="ErrorPercentFpga">E del FPGA [%], o <c>null</c>.</param>
/// <param name="ErrorDifference">E FPGA − E FCA3100 [puntos %], o <c>null</c>.</param>
/// <param name="ReferencePulsesPercent">Media de la diferencia de pulsos del patrón [%], o <c>null</c>.</param>
/// <param name="UnderTestPulsesPercent">Media de la diferencia de pulsos del IBP [%], o <c>null</c>.</param>
/// <param name="ReferenceFrequencyPpm">Media de la diferencia de frecuencia del patrón [ppm], o <c>null</c>.</param>
/// <param name="UnderTestFrequencyPpm">Media de la diferencia de frecuencia del IBP [ppm], o <c>null</c>.</param>
/// <param name="ComparedRows">Filas simultáneas comparadas.</param>
/// <param name="NonSimultaneousRows">Filas excluidas por no ser simultáneas.</param>
public sealed record CounterComparisonRow(
    int Number,
    double? MeterFactorFca,
    double? MeterFactorFpga,
    double? MeterFactorDifference,
    double? ErrorPercentFca,
    double? ErrorPercentFpga,
    double? ErrorDifference,
    double? ReferencePulsesPercent,
    double? UnderTestPulsesPercent,
    double? ReferenceFrequencyPpm,
    double? UnderTestFrequencyPpm,
    int ComparedRows,
    int NonSimultaneousRows)
{
    /// <summary>Crea el renglón a partir de la comparación de un punto.</summary>
    /// <param name="point">Comparación.</param>
    /// <returns>Renglón.</returns>
    public static CounterComparisonRow From(CounterPointComparison point)
    {
        ArgumentNullException.ThrowIfNull(point);
        return new CounterComparisonRow(
            point.PointNumber,
            point.MeterFactorFca,
            point.MeterFactorFpga,
            Difference(point.MeterFactorFca, point.MeterFactorFpga),
            point.ErrorPercentFca,
            point.ErrorPercentFpga,
            Difference(point.ErrorPercentFca, point.ErrorPercentFpga),
            Mean(point.Rows.Select(row => row.ReferencePulsesDifferencePercent)),
            Mean(point.Rows.Select(row => row.UnderTestPulsesDifferencePercent)),
            Mean(point.Rows.Select(row => row.ReferenceFrequencyPpm)),
            Mean(point.Rows.Select(row => row.UnderTestFrequencyPpm)),
            point.Rows.Count,
            point.NonSimultaneousRows);
    }

    private static double? Difference(double? fca, double? fpga) => fca is { } a && fpga is { } b ? b - a : null;

    private static double? Mean(IEnumerable<double?> values)
    {
        List<double> present = values.Where(value => value is not null).Select(value => value!.Value).ToList();
        return present.Count == 0 ? null : present.Average();
    }
}

/// <summary>Renglón de la tabla de validación FPGA frente al FCA3100 (información secundaria).</summary>
/// <param name="Quantity">Magnitud.</param>
/// <param name="Count">Filas.</param>
/// <param name="Mean">Media, o <c>null</c>.</param>
/// <param name="StandardDeviation">Desviación estándar, o <c>null</c>.</param>
public sealed record ValidationRow(string Quantity, int Count, double? Mean, double? StandardDeviation);

/// <summary>
/// Estado compartido por las páginas 2 y 3: calibración medida (todos los puntos), biblioteca de instrumentos, datos
/// comunes del cálculo, resultado del motor para cada punto y cada contador, contador y punto seleccionados (su detalle y
/// su presupuesto), y con «Ambos» la comparación entre contadores y la validación del FPGA. Cada cambio de datos vuelve a
/// ejecutar el motor para todos los puntos de todos los contadores (es rápido: como mucho 10 × 2).
/// </summary>
public sealed partial class CalibrationWorkspace : ObservableObject
{
    private readonly ICalibrationCalculator _calculator;
    private readonly IInstrumentLibraryService _library;
    private readonly TimeProvider _timeProvider;
    private IReadOnlyList<PointCalculation> _points = [];
    private List<CounterCalculation> _calculations = [];
    private CounterKind _selectedCounter = CounterKind.Fca3100;

    /// <summary>Datos comunes del cálculo (patrón, sensores, T. de referencia, k, piso). El ambiente va en cada punto.</summary>
    [ObservableProperty]
    private CalibrationInputs? _inputs;

    /// <summary>Resultado del punto seleccionado, o <c>null</c> si no se pudo calcular.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutcome))]
    private CalibrationOutcome? _outcome;

    /// <summary>Por qué no se pudo calcular el punto seleccionado, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Aviso de la biblioteca cargada (archivo no válido sustituido por la de fábrica, o datos dañados corregidos al
    /// leerla; QA2-001, QA2-003), o <c>null</c>. También se añade al principio de los avisos de cada punto.
    /// </summary>
    [ObservableProperty]
    private string? _libraryWarning;

    /// <summary>Crea el estado.</summary>
    /// <param name="calculator">Motor (ADR 0009).</param>
    /// <param name="library">Biblioteca de instrumentos.</param>
    /// <param name="timeProvider">Fecha de la calibración (vigencia de certificados).</param>
    public CalibrationWorkspace(ICalibrationCalculator calculator, IInstrumentLibraryService library, TimeProvider timeProvider)
    {
        _calculator = calculator;
        _library = library;
        _timeProvider = timeProvider;
    }

    /// <summary>Se dispara después de cada cálculo y de cada cambio de punto seleccionado (haya salido bien o no).</summary>
    public event EventHandler? Recalculated;

    /// <summary>Se dispara cuando cambia el ambiente de un punto (la página 1 lo guarda en el borrador).</summary>
    public event EventHandler<PointAmbientChangedEventArgs>? PointAmbientChanged;

    /// <summary>Biblioteca cargada, o <c>null</c> antes de la página 2.</summary>
    public BibliotecaInstrumentos? Library { get; private set; }

    /// <summary>Calibración con la que se calcula.</summary>
    public CalibrationDocument? Calibration { get; private set; }

    /// <summary>Serie del punto seleccionado.</summary>
    public SeriesDocument? Series => SelectedPoint?.Series;

    /// <summary>Resultado de cada punto con el contador seleccionado, en orden.</summary>
    public IReadOnlyList<PointCalculation> Points => _points;

    /// <summary>Resultados de todos los contadores (uno con un contador; FCA3100 y FPGA con «Ambos»).</summary>
    public IReadOnlyList<CounterCalculation> Calculations => _calculations;

    /// <summary>Contadores de la calibración.</summary>
    public IReadOnlyList<CounterKind> Counters => Calibration?.SelectedCounters ?? [CounterKind.Fca3100];

    /// <summary><c>true</c> con «Ambos» (las páginas muestran el selector de contador y la tabla de diferencias).</summary>
    public bool HasMultipleCounters => Counters.Count > 1;

    /// <summary>Contador cuyo detalle (filas, presupuesto) se muestra. Los contadores que no están en la calibración se ignoran.</summary>
    public CounterKind SelectedCounter
    {
        get => _selectedCounter;
        set
        {
            if (value == _selectedCounter || !Counters.Contains(value))
            {
                return;
            }

            _selectedCounter = value;
            ApplyCounter();
            OnPropertyChanged(nameof(SelectedCounter));
            OnPropertyChanged(nameof(SelectedCounterName));
            Recalculated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Nombre del contador seleccionado.</summary>
    public string SelectedCounterName => CalibrationDocument.CounterName(_selectedCounter);

    /// <summary>Tabla resumen con un renglón por punto y contador (con «Ambos»; con un contador es igual a <see cref="PointSummaries"/>).</summary>
    public IReadOnlyList<PointSummaryRow> CounterSummaries { get; private set; } = [];

    /// <summary>Comparación entre contadores (solo con «Ambos»), o <c>null</c>.</summary>
    public CounterComparisonReport? Comparison { get; private set; }

    /// <summary>Tabla de diferencias por punto (vacía con un contador).</summary>
    public IReadOnlyList<CounterComparisonRow> ComparisonRows { get; private set; } = [];

    /// <summary>Diferencias fila a fila (solo filas simultáneas).</summary>
    public IReadOnlyList<CounterRowDifference> ComparisonRowDifferences { get; private set; } = [];

    /// <summary><c>true</c> si hay comparación entre contadores.</summary>
    public bool HasComparison => Comparison is not null;

    /// <summary>Tolerancia de la validación FPGA frente al FCA3100 [ppm] (la de <c>fpga.json</c>; la fija el asistente).</summary>
    public double ValidationTolerancePpm { get; set; } = CounterComparison.DefaultTolerancePpm;

    /// <summary>Tabla de la validación (frecuencias, pulsos y diferencia de arranque).</summary>
    public IReadOnlyList<ValidationRow> ValidationRows { get; private set; } = [];

    /// <summary>«Cumple: |media| ≤ 50 ppm en patrón e IBP» / «No cumple…» / «Sin filas simultáneas», o vacío con un contador.</summary>
    public string ValidationVerdictText { get; private set; } = string.Empty;

    /// <summary>
    /// Veredicto de la validación calculado de <see cref="CounterValidationSummary.WithinTolerance"/> (no del texto; QA4-005).
    /// </summary>
    public CounterValidationVerdict ValidationVerdict { get; private set; } = CounterValidationVerdict.NotApplicable;

    /// <summary><c>true</c> solo si la validación cumple (para disparadores de la vista).</summary>
    public bool ValidationPasses => ValidationVerdict == CounterValidationVerdict.Passes;

    /// <summary><c>true</c> solo si la validación no cumple (para disparadores de la vista).</summary>
    public bool ValidationFails => ValidationVerdict == CounterValidationVerdict.Fails;

    /// <summary>«Corrección sugerida para el FPGA: −16,0 ppm (escríbela a mano en «Conexión contador FPGA»)», o vacío.</summary>
    public string SuggestedCorrectionText { get; private set; } = string.Empty;

    /// <summary>Tabla resumen: un renglón por punto.</summary>
    public IReadOnlyList<PointSummaryRow> PointSummaries { get; private set; } = [];

    /// <summary>Índice del punto seleccionado (0..n−1). Los valores fuera de rango se ignoran.</summary>
    public int SelectedPointIndex { get; private set; }

    /// <summary>Cálculo del punto seleccionado, o <c>null</c> si todavía no se calculó.</summary>
    public PointCalculation? SelectedPoint => SelectedPointIndex < _points.Count ? _points[SelectedPointIndex] : null;

    /// <summary>Ambiente del punto seleccionado (inicial), o <c>null</c>.</summary>
    public AmbientReading? SelectedAmbientInitial =>
        Calibration is { } calibration && SelectedPointIndex < calibration.Points.Count ? calibration.Points[SelectedPointIndex].AmbientInitial : null;

    /// <summary>Ambiente del punto seleccionado (final), o <c>null</c>.</summary>
    public AmbientReading? SelectedAmbientFinal =>
        Calibration is { } calibration && SelectedPointIndex < calibration.Points.Count ? calibration.Points[SelectedPointIndex].AmbientFinal : null;

    /// <summary><c>true</c> si hay más de un punto.</summary>
    public bool HasMultiplePoints => _points.Count > 1;

    /// <summary><c>true</c> si el punto seleccionado tiene resultado válido.</summary>
    public bool HasOutcome => Outcome is { IsValid: true };

    /// <summary><c>true</c> si todos los puntos de todos los contadores tienen resultado válido.</summary>
    public bool AllPointsValid => _calculations.Count > 0 && _calculations.All(calculation => calculation.Points.Count > 0 && calculation.Points.All(point => point.IsValid));

    /// <summary>Fecha de la calibración (hoy).</summary>
    public DateTime CalibrationDate => _timeProvider.GetLocalNow().Date;

    /// <summary>Recibe la calibración de la página 1, carga la biblioteca la primera vez y calcula todos los puntos.</summary>
    /// <param name="calibration">Calibración validada.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    public async Task PrepareAsync(CalibrationDocument calibration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        BibliotecaInstrumentos library = Library ?? await LoadLibraryAsync(cancellationToken).ConfigureAwait(true);
        bool methodChanged = Calibration is not null && Calibration.Settings.Method != calibration.Settings.Method;
        Calibration = calibration;
        if (Inputs is null || methodChanged)
        {
            Inputs = CalibrationInputs.DefaultsFor(library, calibration.Settings.Method, CalibrationDate);
        }

        if (SelectedPointIndex >= calibration.Points.Count)
        {
            SelectedPointIndex = 0;
        }

        if (!calibration.SelectedCounters.Contains(_selectedCounter))
        {
            _selectedCounter = calibration.SelectedCounters[0];
            OnPropertyChanged(nameof(SelectedCounter));
            OnPropertyChanged(nameof(SelectedCounterName));
        }

        OnPropertyChanged(nameof(Counters));
        OnPropertyChanged(nameof(HasMultipleCounters));
        Recalculate();
    }

    /// <summary>Recibe una serie de un solo punto (compatibilidad).</summary>
    /// <param name="series">Serie validada.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    public Task PrepareAsync(SeriesDocument series, CancellationToken cancellationToken = default) =>
        PrepareAsync(CalibrationDocument.FromSeries(series), cancellationToken);

    /// <summary>
    /// Vuelve a leer la biblioteca (alguien la cambió en «Configuración de patrones») y recalcula las páginas 2 y 3 con los
    /// mismos datos y las mismas filas medidas. Si la biblioteca todavía no se había cargado no hace nada: se leerá al
    /// pasar a la página 2.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si se recargó.</returns>
    public async Task<bool> ReloadLibraryAsync(CancellationToken cancellationToken = default)
    {
        if (Library is null)
        {
            return false;
        }

        await LoadLibraryAsync(cancellationToken).ConfigureAwait(true);
        Recalculate();
        return true;
    }

    /// <summary>Cambia los datos comunes del cálculo y recalcula.</summary>
    /// <param name="change">Cambio a aplicar.</param>
    public void UpdateInputs(Func<CalibrationInputs, CalibrationInputs> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Inputs is null)
        {
            return;
        }

        Inputs = change(Inputs);
        Recalculate();
    }

    /// <summary>
    /// Cambia los datos comunes y el ambiente del punto seleccionado con un solo recálculo; si el ambiente cambió, lo
    /// avisa con <see cref="PointAmbientChanged"/>.
    /// </summary>
    /// <param name="change">Cambio de los datos comunes.</param>
    /// <param name="initial">Ambiente inicial del punto seleccionado.</param>
    /// <param name="final">Ambiente final del punto seleccionado.</param>
    public void UpdateInputsAndSelectedAmbient(Func<CalibrationInputs, CalibrationInputs> change, AmbientReading? initial, AmbientReading? final)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Inputs is null || Calibration is null || SelectedPointIndex >= Calibration.Points.Count)
        {
            return;
        }

        Inputs = change(Inputs);
        FlowPointDocument point = Calibration.Points[SelectedPointIndex];
        bool ambientChanged = !Equals(point.AmbientInitial, initial) || !Equals(point.AmbientFinal, final);
        if (ambientChanged)
        {
            List<FlowPointDocument> points = [.. Calibration.Points];
            points[SelectedPointIndex] = point with { AmbientInitial = initial, AmbientFinal = final };
            Calibration = Calibration with { Points = points };
        }

        Recalculate();
        if (ambientChanged)
        {
            PointAmbientChanged?.Invoke(this, new PointAmbientChangedEventArgs(SelectedPointIndex, initial, final));
        }
    }

    /// <summary>Elige el punto cuyo detalle (filas y presupuesto) se muestra. Los índices fuera de rango se ignoran.</summary>
    /// <param name="index">Índice del punto.</param>
    public void SelectPoint(int index)
    {
        if (index < 0 || index >= _points.Count || index == SelectedPointIndex)
        {
            return;
        }

        SelectedPointIndex = index;
        ApplySelection();
        OnPropertyChanged(nameof(SelectedPointIndex));
        Recalculated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opciones de patrón (todos los de la biblioteca, con su vencimiento).</summary>
    /// <returns>Lista.</returns>
    public IReadOnlyList<InstrumentOption> StandardOptions() => Library is null
        ? []
        : Library.Patrones.Select(standard => new InstrumentOption(
                standard.Codigo,
                $"{standard.Codigo} · {standard.Descripcion} · {(standard.EsMasico ? "másico" : "volumétrico")} · vence {standard.ProximaCalibracion:dd/MM/yyyy}",
                !standard.EstaVigente(CalibrationDate)))
            .ToList();

    /// <summary>Opciones de sensor de la biblioteca con la unidad indicada (sin la estación ambiental).</summary>
    /// <param name="unit">Unidad del certificado ("°C" para temperatura, "Pa" para presión).</param>
    /// <returns>Lista.</returns>
    public IReadOnlyList<InstrumentOption> SensorOptions(string unit)
    {
        if (Library is null)
        {
            return [];
        }

        string[] station = [Library.CodigoEstacionTemperatura, Library.CodigoEstacionHumedad, Library.CodigoEstacionPresion];
        return Library.Auxiliares
            .Where(sensor => string.Equals(sensor.Unidad, unit, StringComparison.Ordinal) && !station.Contains(sensor.Codigo, StringComparer.Ordinal))
            .Select(sensor => ToOption(sensor))
            .ToList();
    }

    /// <summary>Explica qué puntos no se pudieron calcular (para el botón «Siguiente» de la página 2), o <c>null</c> si todos están bien.</summary>
    /// <returns>Mensaje o <c>null</c>.</returns>
    public string? DescribeInvalidPoints()
    {
        if (AllPointsValid)
        {
            return null;
        }

        if (_points.Count <= 1 && !HasMultipleCounters)
        {
            return ErrorMessage;
        }

        return string.Join(
            "\n",
            _calculations.SelectMany(calculation => calculation.Points
                .Where(point => !point.IsValid)
                .Select(point => $"• Punto {point.Number}{(HasMultipleCounters ? " (" + CalibrationDocument.CounterName(calculation.Counter) + ")" : string.Empty)}: {point.ErrorMessage ?? MultiPointCalculation.EngineFailedMessage}")));
    }

    /// <summary>Vuelve a ejecutar el motor para todos los puntos con los datos actuales.</summary>
    public void Recalculate()
    {
        if (Calibration is null || Inputs is null || Library is null)
        {
            return;
        }

        string? warning = LibraryWarning;
        _calculations = _calculator.CalculateAllCounters(Calibration, Inputs, Library)
            .Select(calculation => warning is null
                ? calculation
                : calculation with
                {
                    Points = calculation.Points
                        .Select(point => point.Outcome is { } outcome ? point with { Outcome = outcome with { Warnings = [warning, .. outcome.Warnings] } } : point)
                        .ToList(),
                })
            .ToList();
        bool several = _calculations.Count > 1;
        CounterSummaries = _calculations[0].Points
            .SelectMany((_, index) => _calculations
                .Where(calculation => index < calculation.Points.Count)
                .Select(calculation => PointSummaryRow.From(index, calculation.Points[index], several ? CalibrationDocument.CounterName(calculation.Counter) : null)))
            .ToList();
        BuildComparison();
        ApplyCounter();
        OnPropertyChanged(nameof(Calculations));
        OnPropertyChanged(nameof(CounterSummaries));
        OnPropertyChanged(nameof(Comparison));
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(ComparisonRowDifferences));
        OnPropertyChanged(nameof(HasComparison));
        OnPropertyChanged(nameof(ValidationRows));
        OnPropertyChanged(nameof(ValidationVerdictText));
        OnPropertyChanged(nameof(ValidationVerdict));
        OnPropertyChanged(nameof(ValidationPasses));
        OnPropertyChanged(nameof(ValidationFails));
        OnPropertyChanged(nameof(SuggestedCorrectionText));
        OnPropertyChanged(nameof(AllPointsValid));

        // La tabla resumen se acaba de sustituir: se vuelve a indicar la selección para que la vista la recupere.
        OnPropertyChanged(nameof(SelectedPointIndex));
        Recalculated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pone como resultados por punto los del contador seleccionado.</summary>
    private void ApplyCounter()
    {
        _points = _calculations.FirstOrDefault(calculation => calculation.Counter == _selectedCounter)?.Points
            ?? (_calculations.Count > 0 ? _calculations[0].Points : []);
        PointSummaries = _points.Select((point, index) => PointSummaryRow.From(index, point)).ToList();
        if (SelectedPointIndex >= _points.Count)
        {
            SelectedPointIndex = 0;
        }

        ApplySelection();
        OnPropertyChanged(nameof(Points));
        OnPropertyChanged(nameof(PointSummaries));
        OnPropertyChanged(nameof(HasMultiplePoints));
    }

    private void BuildComparison()
    {
        Comparison = Calibration is { Counters: CounterSelection.Both } calibration
            ? CounterComparison.Build(calibration, _calculations, ValidationTolerancePpm > 0 ? ValidationTolerancePpm : CounterComparison.DefaultTolerancePpm)
            : null;
        if (Comparison is not { } comparison)
        {
            ComparisonRows = [];
            ComparisonRowDifferences = [];
            ValidationRows = [];
            ValidationVerdictText = string.Empty;
            ValidationVerdict = CounterValidationVerdict.NotApplicable;
            SuggestedCorrectionText = string.Empty;
            return;
        }

        ComparisonRows = comparison.Points.Select(CounterComparisonRow.From).ToList();
        ComparisonRowDifferences = comparison.Points.SelectMany(point => point.Rows).ToList();
        CounterValidationSummary validation = comparison.Validation;
        ValidationRows =
        [
            new("Frecuencia del patrón, FPGA − FCA3100 [ppm]", validation.ReferenceFrequencyPpm.Count, validation.ReferenceFrequencyPpm.Mean, validation.ReferenceFrequencyPpm.StandardDeviation),
            new("Frecuencia del IBP, FPGA − FCA3100 [ppm]", validation.UnderTestFrequencyPpm.Count, validation.UnderTestFrequencyPpm.Mean, validation.UnderTestFrequencyPpm.StandardDeviation),
            new("Pulsos del patrón, diferencia [%]", validation.ReferencePulsesPercent.Count, validation.ReferencePulsesPercent.Mean, validation.ReferencePulsesPercent.StandardDeviation),
            new("Pulsos del IBP, diferencia [%]", validation.UnderTestPulsesPercent.Count, validation.UnderTestPulsesPercent.Mean, validation.UnderTestPulsesPercent.StandardDeviation),
            new("Diferencia de arranque [ms]", validation.StartSkewMilliseconds.Count, validation.StartSkewMilliseconds.Mean, validation.StartSkewMilliseconds.StandardDeviation),
        ];
        string tolerance = validation.TolerancePpm.ToString("0.##", CultureInfo.CurrentCulture);
        ValidationVerdict = validation.WithinTolerance switch
        {
            true => CounterValidationVerdict.Passes,
            false => CounterValidationVerdict.Fails,
            _ => CounterValidationVerdict.NoSimultaneousRows,
        };
        ValidationVerdictText = validation.WithinTolerance switch
        {
            true => $"Cumple: la media de la diferencia de frecuencia está dentro de ±{tolerance} ppm en el patrón y en el IBP.",
            false => $"No cumple: la media de la diferencia de frecuencia supera ±{tolerance} ppm en el patrón o en el IBP.",
            _ => "Sin filas medidas a la vez con los dos contadores: no hay validación.",
        };
        SuggestedCorrectionText = validation.SuggestedCorrectionPpm is { } suggested
            ? string.Create(CultureInfo.CurrentCulture, $"Corrección sugerida para el FPGA: {suggested:0.0} ppm. Es orientativa: si la quieres usar, escríbela a mano en «Conexión contador FPGA» y vuelve a medir.")
            : string.Empty;
    }

    private void ApplySelection()
    {
        PointCalculation? selected = SelectedPoint;
        Outcome = selected?.Outcome;
        ErrorMessage = selected?.ErrorMessage;
        OnPropertyChanged(nameof(SelectedPoint));
        OnPropertyChanged(nameof(Series));
        OnPropertyChanged(nameof(SelectedAmbientInitial));
        OnPropertyChanged(nameof(SelectedAmbientFinal));
    }

    private async Task<BibliotecaInstrumentos> LoadLibraryAsync(CancellationToken cancellationToken)
    {
        InstrumentLibraryLoadResult loaded = await _library.LoadAsync(cancellationToken).ConfigureAwait(true);
        Library = loaded.Library;
        LibraryWarning = loaded.UsedDefaultsBecauseInvalid
            ? "instrumentos.json no es válido: se está calculando con la biblioteca de fábrica. Revisa los patrones en «Configuración de patrones» o restaura una copia anterior antes de usar estos resultados."
            : loaded.HasWarning
                ? "Se corrigieron datos dañados de instrumentos.json al leerlo; revisa los patrones en «Configuración de patrones»."
                : null;
        return loaded.Library;
    }

    private InstrumentOption ToOption(InstrumentoAuxiliar sensor) => new(
        sensor.Codigo,
        $"{sensor.Codigo} · {sensor.Descripcion} · vence {sensor.ProximaCalibracion:dd/MM/yyyy}",
        !sensor.EstaVigente(CalibrationDate));
}
