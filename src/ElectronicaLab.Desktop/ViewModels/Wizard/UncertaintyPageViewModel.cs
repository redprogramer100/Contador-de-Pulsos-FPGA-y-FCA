using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Calculo;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>Una fila del presupuesto de incertidumbre (como en la planilla).</summary>
/// <param name="Source">Fuente (magnitud de entrada).</param>
/// <param name="Unit">Unidad.</param>
/// <param name="Origin">Origen (certificado, equipo, mediciones…).</param>
/// <param name="Distribution">Tipo y distribución en texto.</param>
/// <param name="StandardUncertainty">u(xi).</param>
/// <param name="SensitivityCoefficient">Coeficiente de sensibilidad ci.</param>
/// <param name="Contribution">Contribución ci·u(xi).</param>
/// <param name="SharePercent">Aporte a la varianza [%].</param>
/// <param name="IsIncluded"><c>false</c> si la planilla la deja fuera de la suma.</param>
public sealed record BudgetLine(
    string Source,
    string Unit,
    string Origin,
    string Distribution,
    double StandardUncertainty,
    double SensitivityCoefficient,
    double Contribution,
    double SharePercent,
    bool IsIncluded);

/// <summary>
/// Página 3 del asistente: sensores de temperatura y presión de la biblioteca, temperatura de referencia, k y piso de CMC
/// (comunes a todos los puntos); condiciones ambientales al inicio y al final del punto seleccionado (la planilla las toma
/// por bloque); tabla resumen por punto con MF ± U y E ± U; presupuesto de incertidumbre del punto seleccionado (fuente,
/// u, ci, contribución), uc, k, U; avisos del motor y exportación a Excel de todos los puntos. Si se cambia de punto con
/// el ambiente a medio escribir, lo escrito se conserva para ese punto y se avisa de que no se usa (QA3-008).
/// </summary>
public sealed partial class UncertaintyPageViewModel : ObservableObject, IDisposable
{
    /// <summary>Temperatura ambiente admitida [°C].</summary>
    public const double MaxAmbientTemperature = 50;

    /// <summary>Presión atmosférica mínima admitida [hPa] (el laboratorio está a gran altura: ~650 hPa).</summary>
    public const double MinAmbientPressure = 300;

    /// <summary>Presión atmosférica máxima admitida [hPa].</summary>
    public const double MaxAmbientPressure = 1100;

    /// <summary>Factor de cobertura mínimo.</summary>
    public const double MinCoverageFactor = 1;

    /// <summary>Factor de cobertura máximo.</summary>
    public const double MaxCoverageFactor = 3;

    private const double MaxHumidity = 100;
    private const double MaxReferenceTemperature = 40;
    private const string TemperatureUnit = "°C";
    private const string PressureUnit = "Pa";

    private static readonly IReadOnlyList<FileTypeOption> ExcelOnly = [new("Libro de Excel", ICalibrationExporter.ExcelExtension)];

    private readonly ICalibrationExporter _exporter;
    private readonly IFileDialogService _files;
    private readonly IDialogService _dialogs;
    private readonly IExportHeaderSource _headerSource;
    private readonly ILogger _logger;
    private readonly Dictionary<int, AmbientTexts> _incompleteAmbient = [];
    private bool _activating;
    private int _ambientLoadedFor = -1;
    private int _incompleteAmbientPointCount = -1;

    /// <summary>Sensor de temperatura del patrón.</summary>
    [ObservableProperty]
    private InstrumentOption? _referenceTemperatureSensor;

    /// <summary>Sensor de temperatura del IBP.</summary>
    [ObservableProperty]
    private InstrumentOption? _underTestTemperatureSensor;

    /// <summary>Sensor de presión del patrón.</summary>
    [ObservableProperty]
    private InstrumentOption? _referencePressureSensor;

    /// <summary>Sensor de presión del IBP.</summary>
    [ObservableProperty]
    private InstrumentOption? _underTestPressureSensor;

    /// <summary>Temperatura ambiente al inicio [°C].</summary>
    [ObservableProperty]
    private string _initialTemperatureText = string.Empty;

    /// <summary>Humedad relativa al inicio [%HR].</summary>
    [ObservableProperty]
    private string _initialHumidityText = string.Empty;

    /// <summary>Presión atmosférica al inicio [hPa].</summary>
    [ObservableProperty]
    private string _initialPressureText = string.Empty;

    /// <summary>Temperatura ambiente al final [°C].</summary>
    [ObservableProperty]
    private string _finalTemperatureText = string.Empty;

    /// <summary>Humedad relativa al final [%HR].</summary>
    [ObservableProperty]
    private string _finalHumidityText = string.Empty;

    /// <summary>Presión atmosférica al final [hPa].</summary>
    [ObservableProperty]
    private string _finalPressureText = string.Empty;

    /// <summary>Temperatura de referencia [°C].</summary>
    [ObservableProperty]
    private string _referenceTemperatureText = DecimalText.Format(CalibrationInputs.DefaultReferenceTemperatureCelsius);

    /// <summary>Factor de cobertura k.</summary>
    [ObservableProperty]
    private string _coverageFactorText = DecimalText.Format(CalibrationInputs.DefaultCoverageFactor);

    /// <summary>Aplicar el piso de CMC de la planilla.</summary>
    [ObservableProperty]
    private bool _applyUncertaintyFloor = true;

    /// <summary>Problemas en los datos escritos (no se recalcula hasta corregirlos), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _inputErrorText;

    /// <summary>
    /// Aviso de puntos cuyo ambiente quedó a medio escribir al cambiar de punto: no se usa en el cálculo, pero lo escrito se
    /// conserva y vuelve a aparecer al elegir ese punto (QA3-008). <c>null</c> si no hay ninguno.
    /// </summary>
    [ObservableProperty]
    private string? _incompleteAmbientText;

    /// <summary>Crea la página.</summary>
    /// <param name="workspace">Estado compartido.</param>
    /// <param name="exporter">Exportación a Excel.</param>
    /// <param name="files">Diálogo de guardado.</param>
    /// <param name="dialogs">Mensajes.</param>
    /// <param name="headerSource">Cabecera de la exportación.</param>
    /// <param name="logger">Log técnico.</param>
    public UncertaintyPageViewModel(
        CalibrationWorkspace workspace,
        ICalibrationExporter exporter,
        IFileDialogService files,
        IDialogService dialogs,
        IExportHeaderSource headerSource,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;
        _exporter = exporter;
        _files = files;
        _dialogs = dialogs;
        _headerSource = headerSource;
        _logger = logger;
        Workspace.Recalculated += OnRecalculated;
    }

    /// <summary>Estado compartido.</summary>
    public CalibrationWorkspace Workspace { get; }

    /// <summary>Sensores de temperatura de la biblioteca.</summary>
    public ObservableCollection<InstrumentOption> TemperatureSensors { get; } = [];

    /// <summary>Sensores de presión de la biblioteca.</summary>
    public ObservableCollection<InstrumentOption> PressureSensors { get; } = [];

    /// <summary>Tabla resumen: un renglón por punto de caudal (MF ± U, E ± U, KF, U %).</summary>
    public IReadOnlyList<PointSummaryRow> PointSummaries => Workspace.PointSummaries;

    /// <summary><c>true</c> si hay más de un punto de caudal.</summary>
    public bool HasMultiplePoints => Workspace.HasMultiplePoints;

    /// <summary><c>true</c> con «Ambos»: la página muestra el selector de contador, el resumen por contador y la tabla de diferencias.</summary>
    public bool HasMultipleCounters => Workspace.HasMultipleCounters;

    /// <summary>Contadores de la calibración (opciones del selector).</summary>
    public IReadOnlyList<CounterKind> Counters => Workspace.Counters;

    /// <summary>Contador cuyo detalle se muestra; compartido entre las páginas 2 y 3.</summary>
    public CounterKind SelectedCounter
    {
        get => Workspace.SelectedCounter;
        set => Workspace.SelectedCounter = value;
    }

    /// <summary>Resumen por punto y contador (MF ± U y E ± U de cada contador).</summary>
    public IReadOnlyList<PointSummaryRow> CounterSummaries => Workspace.CounterSummaries;

    /// <summary>Tabla de diferencias entre contadores por punto (pulsos, frecuencia en ppm, MF y E).</summary>
    public IReadOnlyList<CounterComparisonRow> ComparisonRows => Workspace.ComparisonRows;

    /// <summary><c>true</c> si hay comparación entre contadores.</summary>
    public bool HasComparison => Workspace.HasComparison;

    /// <summary>Diferencias fila a fila entre contadores (validación, información secundaria).</summary>
    public IReadOnlyList<CounterRowDifference> ComparisonRowDifferences => Workspace.ComparisonRowDifferences;

    /// <summary>Tabla de la validación FPGA frente al FCA3100 (media y desviación por magnitud).</summary>
    public IReadOnlyList<ValidationRow> ValidationRows => Workspace.ValidationRows;

    /// <summary>Veredicto de la validación frente a la tolerancia.</summary>
    public string ValidationVerdictText => Workspace.ValidationVerdictText;

    /// <summary>Veredicto de la validación como valor (no deducido del texto; QA4-005).</summary>
    public CounterValidationVerdict ValidationVerdict => Workspace.ValidationVerdict;

    /// <summary><c>true</c> solo si la validación cumple (disparador de color «correcto»).</summary>
    public bool ValidationPasses => Workspace.ValidationPasses;

    /// <summary><c>true</c> solo si la validación no cumple (disparador de color «peligro»).</summary>
    public bool ValidationFails => Workspace.ValidationFails;

    /// <summary>Corrección sugerida en ppm (se aplica a mano), o vacío.</summary>
    public string SuggestedCorrectionText => Workspace.SuggestedCorrectionText;

    /// <summary>Punto cuyo presupuesto y ambiente se muestran (índice en <see cref="PointSummaries"/>); compartido con la página 2.</summary>
    public int SelectedPointIndex
    {
        get => Workspace.SelectedPointIndex;
        set => Workspace.SelectPoint(value);
    }

    /// <summary>Título del detalle: «Punto 2 · Q = 150,69 L/min».</summary>
    public string SelectedPointTitle => Workspace.SelectedPoint?.Label ?? string.Empty;

    /// <summary>Resultado del punto seleccionado, o <c>null</c>.</summary>
    public CalibrationOutcome? Outcome => Workspace.Outcome;

    /// <summary>Presupuesto de incertidumbre de MF.</summary>
    public IReadOnlyList<BudgetLine> Budget => Workspace.Outcome?.Point.Presupuesto.Fuentes.Select(ToLine).ToList() ?? [];

    /// <summary>Presupuesto del punto (uc, k, U), o <c>null</c>.</summary>
    public Presupuesto? Totals => Workspace.Outcome?.Point.Presupuesto;

    /// <summary>Avisos del motor (p. ej. patrón o sensores vencidos).</summary>
    public IReadOnlyList<string> Warnings => Workspace.Outcome?.Warnings ?? [];

    /// <summary><c>true</c> si hay avisos.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Por qué no se pudo calcular, o <c>null</c>.</summary>
    public string? ErrorMessage => Workspace.ErrorMessage;

    /// <summary>"MF = 0,99512 ± 0,00080".</summary>
    public string MeterFactorResultText => Workspace.Outcome is { IsValid: true } outcome
        ? string.Create(CultureInfo.CurrentCulture, $"MF = {outcome.MeterFactor:0.00000} ± {outcome.MeterFactorUncertainty:0.00000}")
        : "MF = —";

    /// <summary>"E = 0,488 % ± 0,080 %".</summary>
    public string ErrorResultText => Workspace.Outcome is { IsValid: true } outcome
        ? string.Create(CultureInfo.CurrentCulture, $"E = {outcome.ErrorPercent:0.000} % ± {outcome.ErrorUncertaintyPercentPoints:0.000} %")
        : "E = —";

    /// <summary>Nota sobre la incertidumbre informada (k y piso).</summary>
    public string CoverageText => Workspace.Outcome is { IsValid: true } outcome
        ? string.Create(CultureInfo.CurrentCulture, $"U con k = {outcome.Point.Presupuesto.FactorCobertura:0.##}; U relativa informada {outcome.ReportedUncertaintyPercent:0.000} %")
            + (outcome.Point.Presupuesto.PisoAplicado ? " (se aplicó el piso de CMC de la planilla)." : ".")
        : string.Empty;

    /// <summary>Carga las listas de sensores y los datos actuales (al entrar en la página).</summary>
    public void Activate()
    {
        CalibrationInputs? inputs = Workspace.Inputs;
        _activating = true;
        try
        {
            Fill(TemperatureSensors, Workspace.SensorOptions(TemperatureUnit));
            Fill(PressureSensors, Workspace.SensorOptions(PressureUnit));
            if (inputs is not null)
            {
                ReferenceTemperatureSensor = Find(TemperatureSensors, inputs.ReferenceTemperatureSensorCode);
                UnderTestTemperatureSensor = Find(TemperatureSensors, inputs.UnderTestTemperatureSensorCode);
                ReferencePressureSensor = Find(PressureSensors, inputs.ReferencePressureSensorCode);
                UnderTestPressureSensor = Find(PressureSensors, inputs.UnderTestPressureSensorCode);
                ApplyUncertaintyFloor = inputs.ApplyUncertaintyFloor;
                CoverageFactorText = DecimalText.Format(inputs.CoverageFactor);
                ReferenceTemperatureText = DecimalText.Format(inputs.ReferenceTemperatureCelsius);
            }

            // Si en la página 1 se añadieron o quitaron puntos, los números ya no corresponden: se descarta lo pendiente.
            if (_incompleteAmbientPointCount != PointSummaries.Count)
            {
                _incompleteAmbient.Clear();
                _incompleteAmbientPointCount = PointSummaries.Count;
            }

            LoadSelectedAmbient();
        }
        finally
        {
            _activating = false;
        }

        RestoreIncompleteAmbientError();
        UpdateIncompleteAmbientText();
        RaiseResultsChanged();
    }

    /// <inheritdoc />
    public void Dispose() => Workspace.Recalculated -= OnRecalculated;

    /// <summary>Valida lo escrito y, si todo es válido, recalcula. Lo llaman los cambios de cada campo.</summary>
    [RelayCommand]
    internal void ApplyInputs()
    {
        if (_activating || Workspace.Inputs is null)
        {
            return;
        }

        var problems = new List<string>();
        AmbientReading? initial = ParseAmbient(InitialTemperatureText, InitialHumidityText, InitialPressureText, "al inicio", problems);
        AmbientReading? final = ParseAmbient(FinalTemperatureText, FinalHumidityText, FinalPressureText, "al final", problems);
        double? reference = DecimalText.ParseOrNull(ReferenceTemperatureText);
        if (reference is not (> 0 and <= MaxReferenceTemperature))
        {
            problems.Add(string.Create(CultureInfo.CurrentCulture, $"La temperatura de referencia debe estar entre 0 y {MaxReferenceTemperature:0} °C."));
        }

        double? coverage = DecimalText.ParseOrNull(CoverageFactorText);
        if (coverage is not (>= MinCoverageFactor and <= MaxCoverageFactor))
        {
            problems.Add(string.Create(CultureInfo.CurrentCulture, $"El factor de cobertura k debe estar entre {MinCoverageFactor:0} y {MaxCoverageFactor:0}."));
        }

        if (problems.Count > 0)
        {
            InputErrorText = string.Join(" ", problems);
            return;
        }

        InputErrorText = null;
        if (_incompleteAmbient.Remove(Workspace.SelectedPointIndex))
        {
            UpdateIncompleteAmbientText();
        }

        Workspace.UpdateInputsAndSelectedAmbient(
            inputs => inputs with
            {
                ReferenceTemperatureSensorCode = ReferenceTemperatureSensor?.Code ?? inputs.ReferenceTemperatureSensorCode,
                UnderTestTemperatureSensorCode = UnderTestTemperatureSensor?.Code ?? inputs.UnderTestTemperatureSensorCode,
                ReferencePressureSensorCode = ReferencePressureSensor?.Code ?? inputs.ReferencePressureSensorCode,
                UnderTestPressureSensorCode = UnderTestPressureSensor?.Code ?? inputs.UnderTestPressureSensorCode,
                ReferenceTemperatureCelsius = reference!.Value,
                CoverageFactor = coverage!.Value,
                ApplyUncertaintyFloor = ApplyUncertaintyFloor,
            },
            initial,
            final);
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (Workspace is not { AllPointsValid: true, Calibration: { } calibration, Inputs: { } inputs })
        {
            string detail = Workspace.HasMultiplePoints && Workspace.DescribeInvalidPoints() is { } invalid ? "\n\n" + invalid : string.Empty;
            _dialogs.ShowMessage("Nada que exportar", "Todavía no hay un resultado válido en todos los puntos. Revisa los datos y los avisos." + detail, DialogKind.Warning);
            return;
        }

        string? path = _files.PickSavePath("calibracion-" + Workspace.CalibrationDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture), ExcelOnly);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var results = new CalibrationResultsExport(
                calibration, _headerSource.Create(), _headerSource.CreateCounters(calibration), inputs, Workspace.Calculations, Workspace.Comparison);
            await _exporter.ExportResultsAsync(results, path).ConfigureAwait(true);
            string counters = Workspace.HasMultipleCounters ? " con los dos contadores, la comparación entre ellos" : string.Empty;
            _dialogs.ShowMessage(
                "Resultados exportados",
                $"Se guardaron el resumen, las mediciones, MF y error y el presupuesto de incertidumbre de {Workspace.Points.Count} punto(s) de caudal{counters} y las gráficas en:\n{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LogExportFailed(ex);
            _dialogs.ShowMessage("No se pudo exportar", "No se pudo guardar el archivo. Si está abierto en Excel, ciérralo; si no, elige otra carpeta e inténtalo de nuevo.", DialogKind.Error);
        }
    }

    partial void OnReferenceTemperatureSensorChanged(InstrumentOption? value) => ApplyInputs();

    partial void OnUnderTestTemperatureSensorChanged(InstrumentOption? value) => ApplyInputs();

    partial void OnReferencePressureSensorChanged(InstrumentOption? value) => ApplyInputs();

    partial void OnUnderTestPressureSensorChanged(InstrumentOption? value) => ApplyInputs();

    partial void OnApplyUncertaintyFloorChanged(bool value) => ApplyInputs();

    partial void OnInitialTemperatureTextChanged(string value) => ApplyInputs();

    partial void OnInitialHumidityTextChanged(string value) => ApplyInputs();

    partial void OnInitialPressureTextChanged(string value) => ApplyInputs();

    partial void OnFinalTemperatureTextChanged(string value) => ApplyInputs();

    partial void OnFinalHumidityTextChanged(string value) => ApplyInputs();

    partial void OnFinalPressureTextChanged(string value) => ApplyInputs();

    partial void OnReferenceTemperatureTextChanged(string value) => ApplyInputs();

    partial void OnCoverageFactorTextChanged(string value) => ApplyInputs();

    /// <summary>Muestra en los campos el ambiente del punto seleccionado (al entrar en la página o al cambiar de punto).</summary>
    private void LoadSelectedAmbient()
    {
        bool previous = _activating;
        _activating = true;
        try
        {
            SetAmbientTexts(Workspace.SelectedAmbientInitial, isInitial: true);
            SetAmbientTexts(Workspace.SelectedAmbientFinal, isInitial: false);
            _ambientLoadedFor = Workspace.SelectedPointIndex;
            InputErrorText = null;
        }
        finally
        {
            _activating = previous;
        }
    }

    private void SetAmbientTexts(AmbientReading? reading, bool isInitial)
    {
        string temperature = reading is null ? string.Empty : DecimalText.Format(reading.TemperatureCelsius);
        string humidity = reading is null ? string.Empty : DecimalText.Format(reading.HumidityPercent);
        string pressure = reading is null ? string.Empty : DecimalText.Format(reading.PressureHectopascal);
        if (isInitial)
        {
            InitialTemperatureText = temperature;
            InitialHumidityText = humidity;
            InitialPressureText = pressure;
        }
        else
        {
            FinalTemperatureText = temperature;
            FinalHumidityText = humidity;
            FinalPressureText = pressure;
        }
    }

    private static AmbientReading? ParseAmbient(string temperatureText, string humidityText, string pressureText, string when, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(temperatureText) && string.IsNullOrWhiteSpace(humidityText) && string.IsNullOrWhiteSpace(pressureText))
        {
            return null;
        }

        double? temperature = DecimalText.ParseOrNull(temperatureText, allowNegative: true);
        double? humidity = DecimalText.ParseOrNull(humidityText);
        double? pressure = DecimalText.ParseOrNull(pressureText);
        bool valid = temperature is >= 0 and <= MaxAmbientTemperature && humidity is >= 0 and <= MaxHumidity && pressure is >= MinAmbientPressure and <= MaxAmbientPressure;
        if (!valid)
        {
            problems.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"Condiciones ambientales {when}: escribe temperatura (0–{MaxAmbientTemperature:0} °C), humedad (0–100 %HR) y presión ({MinAmbientPressure:0}–{MaxAmbientPressure:0} hPa), o deja las tres vacías."));
            return null;
        }

        return new AmbientReading(temperature!.Value, humidity!.Value, pressure!.Value);
    }

    private static void Fill(ObservableCollection<InstrumentOption> target, IReadOnlyList<InstrumentOption> options)
    {
        target.Clear();
        foreach (InstrumentOption option in options)
        {
            target.Add(option);
        }
    }

    private static InstrumentOption? Find(IEnumerable<InstrumentOption> options, string code) => options.FirstOrDefault(option => option.Code == code);

    private static BudgetLine ToLine(FuenteIncertidumbre source) => new(
        source.Nombre,
        source.Unidad == "adimensional" ? "—" : source.Unidad,
        source.Origen,
        (source.Tipo == TipoEvaluacion.A ? "A, " : "B, ") + source.Distribucion switch
        {
            Distribucion.Uniforme => "rectangular",
            Distribucion.Triangular => "triangular",
            Distribucion.NormalK1 => "normal k=1",
            Distribucion.NormalK2 => "normal k=2",
            Distribucion.NormalK3 => "normal k=3",
            _ => "repetibilidad",
        },
        source.IncertidumbreTipica,
        source.Ci,
        source.Contribucion,
        source.AportePorcentual,
        source.IncluidaEnSuma);

    private void OnRecalculated(object? sender, EventArgs e)
    {
        // Al cambiar de punto, los campos de ambiente pasan a ser los del punto nuevo; lo escrito a medias en el anterior se
        // guarda aparte para no perderlo (QA3-008).
        if (_ambientLoadedFor >= 0 && _ambientLoadedFor != Workspace.SelectedPointIndex)
        {
            KeepIfIncomplete(_ambientLoadedFor);
            LoadSelectedAmbient();
            RestoreIncompleteAmbientError();
            UpdateIncompleteAmbientText();
        }

        RaiseResultsChanged();
    }

    /// <summary>Si el ambiente escrito para <paramref name="pointIndex"/> no es válido, guarda el texto tal cual.</summary>
    private void KeepIfIncomplete(int pointIndex)
    {
        var problems = new List<string>();
        _ = ParseAmbient(InitialTemperatureText, InitialHumidityText, InitialPressureText, "al inicio", problems);
        _ = ParseAmbient(FinalTemperatureText, FinalHumidityText, FinalPressureText, "al final", problems);
        if (problems.Count > 0)
        {
            _incompleteAmbient[pointIndex] = new AmbientTexts(
                InitialTemperatureText, InitialHumidityText, InitialPressureText, FinalTemperatureText, FinalHumidityText, FinalPressureText);
        }
        else
        {
            _incompleteAmbient.Remove(pointIndex);
        }
    }

    /// <summary>Si el punto elegido tenía un ambiente a medio escribir, vuelve a mostrar lo escrito y su error.</summary>
    private void RestoreIncompleteAmbientError()
    {
        if (!_incompleteAmbient.TryGetValue(Workspace.SelectedPointIndex, out AmbientTexts? texts))
        {
            return;
        }

        bool previous = _activating;
        _activating = true;
        try
        {
            InitialTemperatureText = texts.InitialTemperature;
            InitialHumidityText = texts.InitialHumidity;
            InitialPressureText = texts.InitialPressure;
            FinalTemperatureText = texts.FinalTemperature;
            FinalHumidityText = texts.FinalHumidity;
            FinalPressureText = texts.FinalPressure;
        }
        finally
        {
            _activating = previous;
        }

        ApplyInputs();
    }

    private void UpdateIncompleteAmbientText()
    {
        List<int> others = _incompleteAmbient.Keys.Where(index => index != Workspace.SelectedPointIndex).Order().Select(index => index + 1).ToList();
        IncompleteAmbientText = others.Count switch
        {
            0 => null,
            1 => $"El ambiente del punto {others[0]} está a medio escribir y no se usa en el cálculo. Lo escrito se conserva: elige ese punto para completarlo o borrarlo.",
            _ => $"El ambiente de los puntos {string.Join(", ", others)} está a medio escribir y no se usa en el cálculo. Lo escrito se conserva: elige cada punto para completarlo o borrarlo.",
        };
    }

    private void RaiseResultsChanged()
    {
        OnPropertyChanged(nameof(PointSummaries));
        OnPropertyChanged(nameof(HasMultiplePoints));
        OnPropertyChanged(nameof(HasMultipleCounters));
        OnPropertyChanged(nameof(Counters));
        OnPropertyChanged(nameof(SelectedCounter));
        OnPropertyChanged(nameof(CounterSummaries));
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(HasComparison));
        OnPropertyChanged(nameof(ComparisonRowDifferences));
        OnPropertyChanged(nameof(ValidationRows));
        OnPropertyChanged(nameof(ValidationVerdictText));
        OnPropertyChanged(nameof(ValidationVerdict));
        OnPropertyChanged(nameof(ValidationPasses));
        OnPropertyChanged(nameof(ValidationFails));
        OnPropertyChanged(nameof(SuggestedCorrectionText));
        OnPropertyChanged(nameof(SelectedPointIndex));
        OnPropertyChanged(nameof(SelectedPointTitle));
        OnPropertyChanged(nameof(Outcome));
        OnPropertyChanged(nameof(Budget));
        OnPropertyChanged(nameof(Totals));
        OnPropertyChanged(nameof(Warnings));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(MeterFactorResultText));
        OnPropertyChanged(nameof(ErrorResultText));
        OnPropertyChanged(nameof(CoverageText));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron exportar los resultados.")]
    private partial void LogExportFailed(Exception exception);

    /// <summary>Texto de los seis campos de ambiente de un punto, tal como se escribió.</summary>
    private sealed record AmbientTexts(
        string InitialTemperature,
        string InitialHumidity,
        string InitialPressure,
        string FinalTemperature,
        string FinalHumidity,
        string FinalPressure);
}
