using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.InstrumentLibrary;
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
    bool IsValid)
{
    /// <summary>Crea el renglón a partir del cálculo de un punto.</summary>
    /// <param name="index">Índice del punto.</param>
    /// <param name="point">Cálculo.</param>
    /// <returns>Renglón.</returns>
    public static PointSummaryRow From(int index, PointCalculation point)
    {
        ArgumentNullException.ThrowIfNull(point);
        return point.Outcome is { IsValid: true } outcome
            ? new PointSummaryRow(
                index, point.Number, point.Label, outcome.Rows.Count, outcome.Point.Caudal, outcome.MeterFactor, outcome.MeterFactorUncertainty,
                outcome.ErrorPercent, outcome.ErrorUncertaintyPercentPoints, outcome.CorrectedKFactor, outcome.ReportedUncertaintyPercent, "Calculado", true)
            : new PointSummaryRow(
                index, point.Number, point.Label, point.Series.CompletedRows.Count(), null, null, null, null, null, null, null,
                point.ErrorMessage ?? MultiPointCalculation.EngineFailedMessage, false);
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

/// <summary>
/// Estado compartido por las páginas 2 y 3: calibración medida (todos los puntos), biblioteca de instrumentos, datos
/// comunes del cálculo, resultado del motor para cada punto y punto seleccionado (su detalle y su presupuesto). Cada
/// cambio de datos vuelve a ejecutar el motor para todos los puntos (es rápido: como mucho 10).
/// </summary>
public sealed partial class CalibrationWorkspace : ObservableObject
{
    private readonly ICalibrationCalculator _calculator;
    private readonly IInstrumentLibraryService _library;
    private readonly TimeProvider _timeProvider;
    private IReadOnlyList<PointCalculation> _points = [];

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

    /// <summary>Resultado de cada punto, en orden.</summary>
    public IReadOnlyList<PointCalculation> Points => _points;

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

    /// <summary><c>true</c> si todos los puntos tienen resultado válido.</summary>
    public bool AllPointsValid => _points.Count > 0 && _points.All(point => point.IsValid);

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

        if (_points.Count <= 1)
        {
            return ErrorMessage;
        }

        return string.Join(
            "\n",
            _points.Where(point => !point.IsValid).Select(point => $"• Punto {point.Number}: {point.ErrorMessage ?? MultiPointCalculation.EngineFailedMessage}"));
    }

    /// <summary>Vuelve a ejecutar el motor para todos los puntos con los datos actuales.</summary>
    public void Recalculate()
    {
        if (Calibration is null || Inputs is null || Library is null)
        {
            return;
        }

        IReadOnlyList<PointCalculation> points = _calculator.CalculateAll(Calibration, Inputs, Library);
        _points = LibraryWarning is { } warning
            ? points.Select(point => point.Outcome is { } outcome ? point with { Outcome = outcome with { Warnings = [warning, .. outcome.Warnings] } } : point).ToList()
            : points;
        PointSummaries = _points.Select((point, index) => PointSummaryRow.From(index, point)).ToList();
        if (SelectedPointIndex >= _points.Count)
        {
            SelectedPointIndex = 0;
        }

        ApplySelection();
        OnPropertyChanged(nameof(Points));
        OnPropertyChanged(nameof(PointSummaries));
        OnPropertyChanged(nameof(HasMultiplePoints));
        OnPropertyChanged(nameof(AllPointsValid));

        // La tabla resumen se acaba de sustituir: se vuelve a indicar la selección para que la vista la recupere.
        OnPropertyChanged(nameof(SelectedPointIndex));
        Recalculated?.Invoke(this, EventArgs.Empty);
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
