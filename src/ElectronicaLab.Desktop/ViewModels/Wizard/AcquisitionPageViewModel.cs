using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Domain.Measurement;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Página 1 del asistente: contador o contadores con los que se mide (FCA3100, contador FPGA o ambos a la vez; ADR 0012),
/// configuración común (método, KF, T y N) y puntos de caudal, cada uno con su tabla de N filas. El usuario ajusta a mano el
/// caudal de la línea; «Iniciar» mide las filas pendientes del punto seleccionado con todos los contadores elegidos a la vez
/// (conteo patrón+IBP durante T y después frecuencias); si un contador falla, la lectura del otro se conserva y al volver a
/// pulsar «Iniciar» solo se repite la que falta (fila «no simultánea»). «Parar» descarta la fila en curso; «Terminar» cierra
/// el punto con las filas completas; «Siguiente caudal» crea el punto siguiente (antes se hace una copia automática del
/// borrador); «Restablecer» borra las filas y los datos escritos a mano del punto seleccionado, «Eliminar punto» lo quita y
/// «Restablecer todo» empieza una calibración nueva. Los borrados de filas medidas se auditan (QA3-004).
/// </summary>
public sealed partial class AcquisitionPageViewModel : ObservableObject, IDisposable
{
    /// <summary>Tiempo de medición por defecto [s] (mínimo del procedimiento DMIC-LFL-PE-04).</summary>
    public const double DefaultGateSeconds = SeriesSettingsValidator.ProcedureMinGateSeconds;

    /// <summary>Número de medidas por defecto.</summary>
    public const int DefaultRowCount = 5;

    /// <summary>Método por defecto de una serie nueva.</summary>
    public const CalibrationMethod DefaultMethod = CalibrationMethod.VolumeVolume;

    /// <summary>Diferencia a partir de la cual dos factores ppm se consideran distintos.</summary>
    private const double PpmComparisonTolerance = 1e-9;

    private static readonly IReadOnlyList<FileTypeOption> ExportFileTypes =
    [
        new("Libro de Excel", ICalibrationExporter.ExcelExtension),
        new("CSV separado por punto y coma", ICalibrationExporter.CsvExtension),
    ];

    private static readonly IReadOnlyList<CounterOption> AvailableCounterOptions =
    [
        new(CounterSelection.Fca3100, "FCA3100"),
        new(CounterSelection.Fpga, "Contador FPGA"),
        new(CounterSelection.Both, "Ambos (FCA3100 y FPGA a la vez)"),
    ];

    private readonly IFca3100Client _client;
    private readonly IReadOnlyList<IPulseCounter> _counters;
    private readonly IFpgaCounterClient? _fpgaClient;
    private readonly IMultiCounterRowAcquirer _acquirer;
    private readonly ICalibrationService _calibration;
    private readonly ICalibrationPointAudit _pointAudit;
    private readonly ISeriesDraftStore _draftStore;
    private readonly ICalibrationExporter _exporter;
    private readonly IFileDialogService _files;
    private readonly IDialogService _dialogs;
    private readonly ISessionService _sessionService;
    private readonly IUiDispatcher _dispatcher;
    private readonly IWindowService _windows;
    private readonly IExportHeaderSource _headerSource;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AcquisitionPageViewModel> _logger;
    private readonly FpgaFilterLimitMonitor? _filterLimitMonitor;
    private List<FpgaMeasurementTrace> _fpgaConfigurations = [];
    private bool _hasUnrecordedFpgaRows;
    private CancellationTokenSource? _measurementCancellation;
    private Task? _measurementTask;
    private SeriesSettings? _lockedSettings;
    private FlowPointViewModel _selectedPoint;
    private bool _loading;
    private bool _disposed;
    private CounterSelection _selectedCounterSelection = CounterSelection.Fca3100;

    /// <summary>Método de calibración (por defecto volumen–volumen; un borrador recuperado conserva el suyo).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMassVolume), nameof(ReferenceKFactorUnit), nameof(ReferenceFlowHeader), nameof(ReferenceQuantityHeader))]
    private CalibrationMethod _method = DefaultMethod;

    /// <summary>KF del patrón (texto; coma o punto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferenceKFactorError))]
    private string _referenceKFactorText = string.Empty;

    /// <summary>KF del IBP (texto; coma o punto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnderTestKFactorError))]
    private string _underTestKFactorText = string.Empty;

    /// <summary>Tiempo de medición T [s] (texto).</summary>
    [ObservableProperty]
    private string _gateSecondsText = DefaultGateSeconds.ToString(CultureInfo.CurrentCulture);

    /// <summary>Número de medidas N (texto).</summary>
    [ObservableProperty]
    private string _rowCountText = DefaultRowCount.ToString(CultureInfo.CurrentCulture);

    /// <summary><c>true</c> mientras se mide.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditSettings), nameof(CanChangePoint), nameof(IsCounterSelectionLocked))]
    [NotifyCanExecuteChangedFor(
        nameof(StartCommand), nameof(StopCommand), nameof(ResetCommand), nameof(ExportCommand), nameof(FinishCommand),
        nameof(AddPointCommand), nameof(RemovePointCommand), nameof(ResetAllCommand),
        nameof(OpenInstrumentSettingsCommand), nameof(OpenFpgaSettingsCommand))]
    private bool _isMeasuring;

    /// <summary>Qué está pasando, en lenguaje del usuario.</summary>
    [ObservableProperty]
    private string? _statusText = "Configura la serie, conecta y arma el FCA3100, ajusta el caudal de la línea y pulsa «Iniciar».";

    /// <summary>Información (p. ej. borrador recuperado), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _infoText;

    /// <summary>Avisos del procedimiento (T o N menores que los mínimos), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _procedureNotesText;

    /// <summary>Fila que se está midiendo (0 si ninguna).</summary>
    [ObservableProperty]
    private int _currentRowNumber;

    /// <summary>Diferencia de arranque de la última fila medida con los dos contadores («FPGA − FCA3100: 3,4 ms»), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _lastStartSkewText;

    /// <summary>Estado del FCA3100 para el chip del paso 1 («Listo para medir» o qué falta).</summary>
    [ObservableProperty]
    private string _fca3100StatusText = string.Empty;

    /// <summary>Estado del contador FPGA para el chip del paso 1.</summary>
    [ObservableProperty]
    private string _fpgaStatusText = string.Empty;

    /// <summary><c>true</c> si el FCA3100 está listo para medir (para disparadores de la vista, en vez de buscar «Listo» en el texto; QA4-005).</summary>
    [ObservableProperty]
    private bool _isFca3100Ready;

    /// <summary><c>true</c> si el contador FPGA está listo para medir (en vez de buscar «Listo» en <see cref="FpgaStatusText"/>; QA4-005).</summary>
    [ObservableProperty]
    private bool _isFpgaReady;

    /// <summary>Crea la página.</summary>
    /// <param name="connection">Tarjeta de conexión (reutiliza el ViewModel del panel «Conexión FCA3100»).</param>
    /// <param name="client">FCA3100 (estado antes de iniciar).</param>
    /// <param name="counters">Contadores registrados (FCA3100 y FPGA; estado de cada uno).</param>
    /// <param name="fpgaClient">Contador FPGA (factor ppm aplicado), o <c>null</c> si no está registrado.</param>
    /// <param name="acquirer">Secuencia de una fila con uno o varios contadores.</param>
    /// <param name="calibration">Guarda y audita los KF.</param>
    /// <param name="pointAudit">Audita la creación y la eliminación de puntos de caudal.</param>
    /// <param name="draftStore">Autoguardado del borrador.</param>
    /// <param name="exporter">Exportación a Excel/CSV.</param>
    /// <param name="files">Diálogo de guardado.</param>
    /// <param name="dialogs">Mensajes y confirmaciones.</param>
    /// <param name="sessionService">Actividad mientras se mide (no cerrar la sesión por inactividad).</param>
    /// <param name="dispatcher">Hilo de UI (las lecturas en vivo llegan desde hilos de fondo).</param>
    /// <param name="windows">Diálogo de configuración detallada del FCA3100.</param>
    /// <param name="headerSource">Cabecera de la exportación.</param>
    /// <param name="timeProvider">Reloj (nombre del archivo exportado).</param>
    /// <param name="logger">Log técnico.</param>
    /// <param name="filterLimitMonitor">Aviso de límite del filtro de ruido del FPGA (compartido con su panel), o <c>null</c>.</param>
    public AcquisitionPageViewModel(
        Fca3100ConnectionViewModel connection,
        IFca3100Client client,
        IEnumerable<IPulseCounter> counters,
        IFpgaCounterClient? fpgaClient,
        IMultiCounterRowAcquirer acquirer,
        ICalibrationService calibration,
        ICalibrationPointAudit pointAudit,
        ISeriesDraftStore draftStore,
        ICalibrationExporter exporter,
        IFileDialogService files,
        IDialogService dialogs,
        ISessionService sessionService,
        IUiDispatcher dispatcher,
        IWindowService windows,
        IExportHeaderSource headerSource,
        TimeProvider timeProvider,
        ILogger<AcquisitionPageViewModel> logger,
        FpgaFilterLimitMonitor? filterLimitMonitor = null)
    {
        Connection = connection;
        _client = client;
        _counters = counters.ToList();
        _fpgaClient = fpgaClient;
        _acquirer = acquirer;
        _calibration = calibration;
        _pointAudit = pointAudit;
        _draftStore = draftStore;
        _exporter = exporter;
        _files = files;
        _dialogs = dialogs;
        _sessionService = sessionService;
        _dispatcher = dispatcher;
        _windows = windows;
        _headerSource = headerSource;
        _timeProvider = timeProvider;
        _logger = logger;
        _filterLimitMonitor = filterLimitMonitor;
        if (_filterLimitMonitor is not null)
        {
            _filterLimitMonitor.Changed += OnFilterLimitChanged;
        }

        _selectedPoint = AddPoint(new FlowPointViewModel(1, DefaultRowCount, SelectedCounters));
        foreach (IPulseCounter counter in _counters)
        {
            counter.StateChanged += OnCounterStateChanged;
        }

        RefreshCounterStatus();
    }

    /// <summary>Opciones del selector de contador del paso 1.</summary>
    public static IReadOnlyList<CounterOption> CounterOptions => AvailableCounterOptions;

    /// <summary>
    /// Contador o contadores con los que se mide. Se fija al medir la primera fila (como método, KF, T y N): mientras está
    /// bloqueado la asignación se ignora. Cambiarlo antes de medir rehace las lecturas vacías de todas las filas.
    /// </summary>
    public CounterSelection SelectedCounterSelection
    {
        get => _selectedCounterSelection;
        set
        {
            if (value == _selectedCounterSelection || !Enum.IsDefined(value))
            {
                return;
            }

            if (IsCounterSelectionLocked && !_loading)
            {
                OnPropertyChanged(nameof(SelectedCounterSelection));
                return;
            }

            _selectedCounterSelection = value;
            foreach (FlowPointViewModel point in Points)
            {
                ApplyCounters(point);
            }

            OnPropertyChanged(nameof(SelectedCounterSelection));
            OnPropertyChanged(nameof(UsesFca3100));
            OnPropertyChanged(nameof(UsesFpga));
            OnPropertyChanged(nameof(FilterLimitWarningText));
            OnPropertyChanged(nameof(HasFilterLimitWarning));
            OnPropertyChanged(nameof(UsesBothCounters));
            OnPropertyChanged(nameof(IsAnySimulated));
            OnPropertyChanged(nameof(SimulationWarningText));
            OnPropertyChanged(nameof(Rows));
        }
    }

    /// <summary>Contadores de la selección, en orden FCA3100, FPGA.</summary>
    public IReadOnlyList<CounterKind> SelectedCounters => CalibrationDocument.CountersOf(_selectedCounterSelection);

    /// <summary><c>true</c> si no se puede cambiar el contador (hay filas medidas o se está midiendo).</summary>
    public bool IsCounterSelectionLocked => !CanEditSettings;

    /// <summary><c>true</c> si se mide con el FCA3100 (la vista muestra su chip y sus columnas).</summary>
    public bool UsesFca3100 => SelectedCounters.Contains(CounterKind.Fca3100);

    /// <summary><c>true</c> si se mide con el contador FPGA.</summary>
    public bool UsesFpga => SelectedCounters.Contains(CounterKind.Fpga);

    /// <summary>
    /// Aviso de que la señal de un canal del FPGA supera el 50 % de la frecuencia que deja pasar su filtro de ruido (puede
    /// perder pulsos), o <c>null</c>. Solo si se mide con el FPGA; no bloquea «Iniciar». Se actualiza con el panel del
    /// contador y con cada fila medida.
    /// </summary>
    public string? FilterLimitWarningText => UsesFpga ? _filterLimitMonitor?.WarningText : null;

    /// <summary><c>true</c> si hay <see cref="FilterLimitWarningText"/>.</summary>
    public bool HasFilterLimitWarning => FilterLimitWarningText is not null;

    /// <summary><c>true</c> con «Ambos» (la tabla muestra un grupo de columnas por contador).</summary>
    public bool UsesBothCounters => _selectedCounterSelection == CounterSelection.Both;

    /// <summary>
    /// <c>true</c> si alguno de los contadores elegidos (FCA3100, FPGA o los dos con «Ambos») es el simulador: sus pulsos son
    /// inventados (QA4-004). Sustituye, para el aviso del paso 1, a <c>Connection.IsSimulated</c>, que solo mira el FCA3100.
    /// </summary>
    public bool IsAnySimulated => SimulatedCounters().Count > 0;

    /// <summary>
    /// Aviso «MODO SIMULACIÓN» que dice qué contador elegido es simulado («Contador FPGA en MODO SIMULACIÓN: …»), o
    /// <c>null</c> si ninguno lo es.
    /// </summary>
    public string? SimulationWarningText => SimulatedCounters() switch
    {
        [] => null,
        [CounterKind.Fca3100] => "FCA3100 en MODO SIMULACIÓN: los pulsos y las frecuencias del FCA3100 los genera el simulador, no son una medición real.",
        [CounterKind.Fpga] => "Contador FPGA en MODO SIMULACIÓN: los pulsos y las frecuencias del contador FPGA los genera el simulador, no son una medición real.",
        _ => "FCA3100 y contador FPGA en MODO SIMULACIÓN: los pulsos y las frecuencias de los dos contadores los genera el simulador, no son una medición real.",
    };

    /// <summary>
    /// Tolerancia de la validación FPGA frente al FCA3100 [ppm]: la aplicada en el contador FPGA (de <c>fpga.json</c>) o
    /// la de fábrica si no está conectado.
    /// </summary>
    public double ValidationTolerancePpm => _fpgaClient?.AppliedSettings?.ValidationTolerancePpm ?? CounterComparison.DefaultTolerancePpm;

    /// <summary>Conexión con el FCA3100 (estado, Buscar, Conectar, Armar).</summary>
    public Fca3100ConnectionViewModel Connection { get; }

    /// <summary>Puntos de caudal en el orden en que se midieron (máximo <see cref="MaxPoints"/>).</summary>
    public ObservableCollection<FlowPointViewModel> Points { get; } = [];

    /// <summary>
    /// Punto seleccionado: su tabla es la que se ve y la que mide «Iniciar». Mientras se mide no se puede cambiar
    /// (la asignación se ignora). <c>null</c> se ignora (lo envían las listas al quitar elementos).
    /// </summary>
    public FlowPointViewModel? SelectedPoint
    {
        get => _selectedPoint;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedPoint))
            {
                return;
            }

            if (IsMeasuring || !Points.Contains(value))
            {
                // Se rechaza el cambio: la vista vuelve a leer el punto que se está midiendo.
                OnPropertyChanged(nameof(SelectedPoint));
                return;
            }

            _selectedPoint = value;
            RaiseSelectedPointChanged();
            StatusText = DescribeSelectedPoint();
        }
    }

    /// <summary>Índice del punto seleccionado (0..n−1).</summary>
    public int SelectedPointIndex => Points.IndexOf(_selectedPoint);

    /// <summary>Número máximo de puntos de caudal (los 10 bloques de la planilla). En XAML: <c>{x:Static}</c>.</summary>
    public static int MaxPoints => CalibrationDocument.MaxPoints;

    /// <summary><c>true</c> si hay más de un punto (la vista muestra la lista de puntos destacada).</summary>
    public bool HasMultiplePoints => Points.Count > 1;

    /// <summary>
    /// Rótulo del botón «Restablecer»: con varios puntos dice que actúa solo sobre el punto elegido («Restablecer punto»;
    /// QA3-006).
    /// </summary>
    public string ResetLabel => HasMultiplePoints ? "Restablecer punto" : "Restablecer";

    /// <summary>«Punto 2 de 3».</summary>
    public string PointsSummary => string.Create(CultureInfo.CurrentCulture, $"Punto {_selectedPoint.Number} de {Points.Count}");

    /// <summary><c>true</c> si se puede elegir otro punto (no mientras se mide).</summary>
    public bool CanChangePoint => !IsMeasuring;

    /// <summary>Filas de la tabla del punto seleccionado.</summary>
    public ObservableCollection<SeriesRowViewModel> Rows => _selectedPoint.Rows;

    /// <summary>
    /// Densidad que indica el patrón en el punto seleccionado [kg/m³] (texto; solo masa–volumen). La planilla usa un valor
    /// por bloque (celdas <c>'Protocol RP'!G21</c>, <c>G38</c>…); se puede escribir antes, durante o después de medir.
    /// </summary>
    public string ReferenceDensityText
    {
        get => _selectedPoint.ReferenceDensityText;
        set => _selectedPoint.ReferenceDensityText = value;
    }

    /// <summary><c>true</c> si el punto seleccionado está cerrado (N filas completas o «Terminar»).</summary>
    public bool IsFinished => _selectedPoint.IsFinished;

    /// <summary><c>true</c> en masa–volumen (muestra el campo de densidad del patrón).</summary>
    public bool IsMassVolume => Method == CalibrationMethod.MassVolume;

    /// <summary><c>true</c> si se pueden cambiar método, KF, T y N (sin filas medidas en ningún punto y sin medir).</summary>
    public bool CanEditSettings => !IsMeasuring && _lockedSettings is null;

    /// <summary>Unidad del KF del patrón.</summary>
    public string ReferenceKFactorUnit => SeriesUnits.ReferenceKFactor(Method);

    /// <summary>Cabecera de la columna de caudal del patrón (con unidad).</summary>
    public string ReferenceFlowHeader => $"Caudal patrón [{SeriesUnits.ReferenceFlow(Method)}]";

    /// <summary>Cabecera de la columna de cantidad del patrón (con unidad).</summary>
    public string ReferenceQuantityHeader => $"{SeriesUnits.ReferenceQuantityLabel(Method)} [{SeriesUnits.ReferenceQuantity(Method)}]";

    /// <summary>Error del KF del patrón para mostrar junto al campo, o <c>null</c>.</summary>
    public string? ReferenceKFactorError => DescribeKFactorError(ReferenceKFactorText);

    /// <summary>Error del KF del IBP para mostrar junto al campo, o <c>null</c>.</summary>
    public string? UnderTestKFactorError => DescribeKFactorError(UnderTestKFactorText);

    /// <summary>Error de la densidad del punto seleccionado para mostrar junto al campo (escrita y no válida), o <c>null</c>.</summary>
    public string? ReferenceDensityError => _selectedPoint.ReferenceDensityError;

    /// <summary>Filas completas del punto seleccionado.</summary>
    public int CompletedCount => _selectedPoint.CompletedCount;

    /// <summary>Resumen "3 de 5 filas completas" del punto seleccionado.</summary>
    public string CompletedSummary => string.Create(CultureInfo.CurrentCulture, $"{CompletedCount} de {Rows.Count} filas completas");

    /// <summary>Calibración actual (configuración fijada al iniciar y todos los puntos), o <c>null</c> si la configuración no es válida.</summary>
    public CalibrationDocument? CurrentDocument => BuildDocument();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _measurementCancellation?.Cancel();
        if (_filterLimitMonitor is not null)
        {
            _filterLimitMonitor.Changed -= OnFilterLimitChanged;
        }

        foreach (IPulseCounter counter in _counters)
        {
            counter.StateChanged -= OnCounterStateChanged;
        }

        foreach (FlowPointViewModel point in Points)
        {
            DetachPoint(point);
        }

        Connection.Dispose();
    }

    /// <summary>
    /// Comprueba si se puede pasar a la página 2: en cada punto, filas medidas con T y P válidas y, en masa–volumen, la
    /// densidad del patrón. Los mensajes dicen el punto y la fila.
    /// </summary>
    /// <returns>Problemas; vacía si se puede avanzar.</returns>
    public IReadOnlyList<string> ValidateForNext()
    {
        if (IsMeasuring)
        {
            return ["Hay una medición en curso: espera a que termine o pulsa «Parar»."];
        }

        CalibrationDocument? document = BuildDocument();
        return document is null || _lockedSettings is null
            ? ["Todavía no hay ninguna fila medida: pulsa «Iniciar»."]
            : CalibrationCompletionValidator.Validate(document);
    }

    /// <summary>Guarda el ambiente de un punto (escrito en la página 3) y autoguarda el borrador.</summary>
    /// <param name="index">Índice del punto.</param>
    /// <param name="initial">Ambiente inicial.</param>
    /// <param name="final">Ambiente final.</param>
    /// <returns>Tarea.</returns>
    public async Task SetPointAmbientAsync(int index, AmbientReading? initial, AmbientReading? final)
    {
        if (index >= 0 && index < Points.Count && Points[index].SetAmbient(initial, final))
        {
            await SaveDraftAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Detiene la medición en curso y espera a que termine (al cerrar sesión).</summary>
    /// <returns>Tarea.</returns>
    public async Task StopAndWaitAsync()
    {
        _measurementCancellation?.Cancel();
        if (_measurementTask is { } running)
        {
            await running.ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        await Connection.LoadCommand.ExecuteAsync(null).ConfigureAwait(true);
        if (_calibration.LastChange is { } last)
        {
            ReferenceKFactorText = DecimalText.Format(last.Factors.ReferencePulsesPerLiter);
            UnderTestKFactorText = DecimalText.Format(last.Factors.UnderTestPulsesPerLiter);
        }

        SeriesDraftOpenResult opened = await OpenDraftAsync().ConfigureAwait(true);
        if (opened.Draft is { HasMeasuredRows: true } draft)
        {
            RestoreDraft(draft);
        }
        else if (opened.Status is SeriesDraftOpenStatus.Unreadable or SeriesDraftOpenStatus.NewerVersion)
        {
            WarnDraftNotOpened(opened);
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var problems = new List<string>();
        problems.AddRange(DescribeCounterProblems(_selectedPoint));

        if (_lockedSettings is null)
        {
            problems.AddRange(SeriesSettingsValidator.Validate(ReferenceKFactorText, UnderTestKFactorText, GateSecondsText, RowCountText));
        }

        if (problems.Count > 0)
        {
            _dialogs.ShowMessage("No se puede iniciar", "Antes de iniciar la medición:\n\n• " + string.Join("\n• ", problems), DialogKind.Warning);
            return;
        }

        if (DescribeCorrectionChange(_selectedPoint) is { } correctionChange)
        {
            _dialogs.ShowMessage("No se puede iniciar", correctionChange, DialogKind.Warning);
            return;
        }

        SeriesSettings settings = _lockedSettings ?? ParseSettings()!;
        if (_lockedSettings is null && !await TrySaveKFactorsAsync(settings).ConfigureAwait(true))
        {
            return;
        }

        if (_lockedSettings is null)
        {
            foreach (FlowPointViewModel candidate in Points)
            {
                ResizeRows(candidate, settings.RowCount);
            }

            _lockedSettings = settings;
            RaiseSettingsLockChanged();
            IReadOnlyList<string> notes = SeriesSettingsValidator.ProcedureNotes(settings);
            ProcedureNotesText = notes.Count == 0 ? null : string.Join(" ", notes);
        }

        RecordFpgaConfiguration();
        InfoText = null;
        FlowPointViewModel point = _selectedPoint;
        using var cancellation = new CancellationTokenSource();
        _measurementCancellation = cancellation;
        IsMeasuring = true;
        try
        {
            _measurementTask = RunSequenceAsync(point, settings, cancellation.Token);
            await _measurementTask.ConfigureAwait(true);
        }
        finally
        {
            _measurementCancellation = null;
            _measurementTask = null;
            CurrentRowNumber = 0;
            IsMeasuring = false;
            point.RefreshSummary();
            RefreshCounters();
        }
    }

    [RelayCommand(CanExecute = nameof(IsMeasuring))]
    private void Stop()
    {
        StatusText = "Deteniendo…";
        _measurementCancellation?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanFinish))]
    private async Task FinishAsync()
    {
        FlowPointViewModel point = _selectedPoint;
        int completed = MeasuredRowCount(point);
        int pending = point.Rows.Count - completed;
        string subject = HasMultiplePoints ? $"el punto {point.Number}" : "la serie";
        string message = pending == 0
            ? $"Se cerrará {subject} con todas sus filas. ¿Terminar la medición?"
            : $"Se cerrará {subject} con {completed} fila(s) completa(s). Las {pending} fila(s) sin medir se quitarán de la tabla" +
              (IsMeasuring ? " y se descartará la fila que se está midiendo" : string.Empty) + ". ¿Terminar la medición?";
        if (!_dialogs.Confirm("Terminar la medición", message, "Terminar", "Seguir midiendo"))
        {
            return;
        }

        await StopAndWaitAsync().ConfigureAwait(true);
        // Con «Ambos» se conservan las filas con una sola lectura completa: valen para ese contador (no para la comparación).
        foreach (SeriesRowViewModel row in point.Rows.Where(row => !row.HasCompletedReading).ToList())
        {
            RemoveRow(point, row);
        }

        for (int index = 0; index < point.Rows.Count; index++)
        {
            point.Rows[index].Renumber(index + 1);
        }

        await ClosePointAsync(point).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    private async Task ResetAsync()
    {
        FlowPointViewModel point = _selectedPoint;
        int number = point.Number;
        int completed = MeasuredRowCount(point);
        bool several = HasMultiplePoints;
        string title = several ? "Restablecer el punto" : "Restablecer la tabla";
        string message = several
            ? $"Se borrarán las filas medidas del punto {number} y sus datos escritos a mano (temperaturas y presiones, densidad del patrón y ambiente). Los demás puntos no cambian. Esta acción no se puede deshacer. ¿Quieres restablecer el punto {number}?"
            : "Se borrarán todas las filas medidas y los datos escritos a mano (temperaturas y presiones, densidad del patrón y ambiente). Esta acción no se puede deshacer. ¿Quieres restablecer la tabla?";
        if (!_dialogs.Confirm(title, message, "Restablecer", "Cancelar", isDestructive: true))
        {
            return;
        }

        // Sin autoguardados sueltos mientras se vacía el punto: se guarda (o se borra el borrador) una vez al final.
        _loading = true;
        try
        {
            ClearRows(point);
            point.IsFinished = false;
            point.ClearManualData();
            ResizeRows(point, _lockedSettings?.RowCount ?? ParsedRowCountOrDefault());
        }
        finally
        {
            _loading = false;
        }

        InfoText = null;
        if (Points.Any(candidate => candidate.HasMeasuredRows))
        {
            await SaveDraftAsync().ConfigureAwait(true);
            StatusText = $"Punto {point.Number} restablecido: ajusta la línea al caudal del punto y pulsa «Iniciar».";
        }
        else
        {
            await UnlockAndDeleteDraftAsync().ConfigureAwait(true);
            StatusText = "Tabla restablecida. Configura la serie y pulsa «Iniciar».";
        }

        RaiseSelectedPointChanged();
        if (completed > 0)
        {
            await _pointAudit.PointResetAsync(number, completed, wholeCalibration: false).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanResetAll))]
    private async Task ResetAllAsync()
    {
        if (!_dialogs.Confirm(
                "Restablecer toda la calibración",
                $"Se borrarán los {Points.Count} puntos de caudal, todas sus filas medidas y los datos escritos a mano. Esta acción no se puede deshacer. ¿Quieres empezar una calibración nueva?",
                "Restablecer todo",
                "Cancelar",
                isDestructive: true))
        {
            return;
        }

        List<(int Number, int Completed)> measured = Points
            .Where(point => point.HasMeasuredRows)
            .Select(point => (point.Number, MeasuredRowCount(point)))
            .ToList();
        foreach (FlowPointViewModel point in Points.ToList())
        {
            DetachPoint(point);
            Points.Remove(point);
        }

        _selectedPoint = AddPoint(new FlowPointViewModel(1, ParsedRowCountOrDefault(), SelectedCounters));
        InfoText = null;
        await UnlockAndDeleteDraftAsync().ConfigureAwait(true);
        RaiseSelectedPointChanged();
        StatusText = "Calibración restablecida. Configura la serie, ajusta el caudal de la línea y pulsa «Iniciar».";
        foreach ((int number, int completed) in measured)
        {
            await _pointAudit.PointResetAsync(number, completed, wholeCalibration: true).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddPoint))]
    private async Task AddPointAsync()
    {
        // Copia automática del borrador tal como quedó al terminar los puntos anteriores, antes de empezar uno nuevo.
        await BackUpDraftAsync().ConfigureAwait(true);
        FlowPointViewModel point = AddPoint(new FlowPointViewModel(Points.Count + 1, _lockedSettings!.RowCount, SelectedCounters));
        _selectedPoint = point;
        RaiseSelectedPointChanged();
        InfoText = null;
        StatusText = $"Punto {point.Number} listo: ajusta la línea de flujo al nuevo caudal y, cuando esté estable, pulsa «Iniciar».";
        await SaveDraftAsync().ConfigureAwait(true);
        await _pointAudit.PointAddedAsync(point.Number, Points.Count).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanRemovePoint))]
    private async Task RemovePointAsync()
    {
        FlowPointViewModel point = _selectedPoint;
        int number = point.Number;
        int completed = MeasuredRowCount(point);
        if (!_dialogs.Confirm(
                "Eliminar el punto",
                $"Se eliminará el punto {number} con sus {completed} fila(s) medida(s) y sus datos escritos a mano; los puntos siguientes se renumeran. Esta acción no se puede deshacer. ¿Eliminar el punto {number}?",
                "Eliminar",
                "Cancelar",
                isDestructive: true))
        {
            return;
        }

        int index = Points.IndexOf(point);
        _selectedPoint = Points[index > 0 ? index - 1 : 1];
        DetachPoint(point);
        Points.Remove(point);
        for (int position = 0; position < Points.Count; position++)
        {
            Points[position].Number = position + 1;
        }

        if (Points.Any(candidate => candidate.HasMeasuredRows))
        {
            await SaveDraftAsync().ConfigureAwait(true);
        }
        else
        {
            await UnlockAndDeleteDraftAsync().ConfigureAwait(true);
        }

        RaiseSelectedPointChanged();
        StatusText = $"Se eliminó el punto {number}. " + DescribeSelectedPoint();
        await _pointAudit.PointRemovedAsync(number, completed, Points.Count).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        CalibrationDocument? document = BuildDocument();
        if (document is null)
        {
            return;
        }

        string suggested = string.Create(CultureInfo.InvariantCulture, $"serie-{_timeProvider.GetLocalNow():yyyyMMdd-HHmm}");
        string? path = _files.PickSavePath(suggested, ExportFileTypes);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            await _exporter.ExportSeriesAsync(document, _headerSource.Create(), _headerSource.CreateCounters(document), path).ConfigureAwait(true);
            _dialogs.ShowMessage("Tabla exportada", $"Se guardaron las mediciones de {document.Points.Count} punto(s) de caudal en:\n{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogExportFailed(ex);
            _dialogs.ShowMessage("No se pudo exportar", "No se pudo guardar el archivo. Si está abierto en Excel, ciérralo; si no, elige otra carpeta e inténtalo de nuevo.", DialogKind.Error);
        }
        catch (NotSupportedException ex)
        {
            _dialogs.ShowMessage("No se pudo exportar", ex.Message, DialogKind.Warning);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenCounterSettings))]
    private async Task OpenInstrumentSettingsAsync()
    {
        // También se comprueba aquí: la barra lateral llama a ExecuteAsync directamente (QA4-002).
        if (!CanOpenCounterSettings())
        {
            return;
        }

        _windows.ShowFca3100ConnectionDialog();

        // El diálogo pudo cambiar y guardar la configuración: la tarjeta la vuelve a leer.
        await Connection.LoadCommand.ExecuteAsync(null).ConfigureAwait(true);
        RefreshCounterStatus();
    }

    [RelayCommand(CanExecute = nameof(CanOpenCounterSettings))]
    private void OpenFpgaSettings()
    {
        if (!CanOpenCounterSettings())
        {
            return;
        }

        // Igual que el FCA3100 (Connection.IsMeasurementInProgress): el panel sabe si la página mide (QA6-007).
        _windows.ShowFpgaConnectionDialog(IsMeasuring);
        RefreshCounterStatus();
    }

    private bool CanStart() => !IsMeasuring && !_selectedPoint.IsFinished;

    // Durante una medición los diálogos de conexión no se abren: «Borrar alarmas», reconectar, desconectar o cambiar la
    // configuración estropearían la fila en curso (QA4-002).
    private bool CanOpenCounterSettings() => !IsMeasuring;

    private bool CanFinish() => _selectedPoint.HasMeasuredRows && !_selectedPoint.IsFinished;

    private bool CanReset() => !IsMeasuring;

    private bool CanResetAll() => !IsMeasuring && (Points.Count > 1 || Points.Any(point => point.HasMeasuredRows));

    private bool CanAddPoint() =>
        !IsMeasuring && _lockedSettings is not null && Points.Count < CalibrationDocument.MaxPoints && Points.All(point => point.IsFinished);

    private bool CanRemovePoint() => !IsMeasuring && Points.Count > 1;

    private bool CanExport() => !IsMeasuring && _lockedSettings is not null;

    partial void OnIsMeasuringChanged(bool value) => Connection.IsMeasurementInProgress = value;

    partial void OnMethodChanged(CalibrationMethod value)
    {
        foreach (FlowPointViewModel point in Points)
        {
            point.RequiresDensity = value == CalibrationMethod.MassVolume;
        }
    }

    partial void OnRowCountTextChanged(string value)
    {
        if (!_loading && _lockedSettings is null && SeriesSettingsValidator.TryParseRowCount(value, out int count))
        {
            foreach (FlowPointViewModel point in Points)
            {
                ResizeRows(point, count);
            }

            RaiseSelectedPointChanged();
        }
    }

    private async Task RunSequenceAsync(FlowPointViewModel point, SeriesSettings settings, CancellationToken cancellationToken)
    {
        TimeSpan gate = TimeSpan.FromSeconds(settings.GateSeconds);
        string prefix = PointPrefix(point);
        string ofPoint = HasMultiplePoints ? $" del punto {point.Number}" : string.Empty;
        foreach (SeriesRowViewModel row in point.Rows.Where(candidate => !candidate.IsCompleted).ToList())
        {
            // Solo los contadores cuya lectura falta: con «Ambos», si uno falló antes, se repite solo ese.
            IReadOnlyList<CounterKind> counters = row.PendingCounters;
            CurrentRowNumber = row.Number;
            StatusText = string.Create(CultureInfo.CurrentCulture, $"{prefix}Midiendo la fila {row.Number} de {point.Rows.Count}{DescribeOnly(row, counters)}…");
            row.BeginMeasuring(counters);
            MultiCounterRowAcquisition acquisition;
            try
            {
                acquisition = await _acquirer.AcquireAsync(counters, gate, progress => OnProgress(row, progress, gate), cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                row.ResetToPending(counters);
                StatusText = $"{prefix}Medición detenida. Se descartó la fila {row.Number}; pulsa «Iniciar» para continuar desde ella.";
                return;
            }

            List<(CounterKind Counter, string Title, string Message, bool Communication)> failures = ApplyOutcomes(row, acquisition, settings);
            if (counters.Count > 1 && failures.Count == 0 && acquisition.StartSkewMilliseconds is { } skew)
            {
                row.StartSkewMilliseconds = skew;
                LastStartSkewText = string.Create(CultureInfo.CurrentCulture, $"Diferencia de arranque FPGA − FCA3100 (fila {row.Number}): {skew:0.0} ms");
            }

            point.RefreshSummary();
            RefreshCounters();
            await SaveDraftAsync().ConfigureAwait(true);
            if (failures.Count > 0)
            {
                ReportFailures(row, failures, prefix, ofPoint);
                return;
            }
        }

        await ClosePointAsync(point).ConfigureAwait(true);
    }

    /// <summary>Completa o invalida cada lectura de la fila según el resultado de su contador.</summary>
    private List<(CounterKind Counter, string Title, string Message, bool Communication)> ApplyOutcomes(SeriesRowViewModel row, MultiCounterRowAcquisition acquisition, SeriesSettings settings)
    {
        var failures = new List<(CounterKind, string, string, bool)>();
        foreach (CounterRowOutcome outcome in acquisition.Outcomes)
        {
            CounterReadingViewModel? reading = row.Reading(outcome.Counter);
            if (reading is null)
            {
                continue;
            }

            if (!outcome.Succeeded)
            {
                LogRowFailed(outcome.Counter, row.Number, outcome.FailureKind);
                string message = outcome.FailureMessage ?? "El contador no respondió.";
                reading.MarkInvalid("Falla de comunicación: " + message);
                failures.Add((outcome.Counter, $"Falla de comunicación con el {CalibrationDocument.CounterName(outcome.Counter)}", message, true));
                continue;
            }

            if (DescribeMissingPulses(outcome.Acquisition!, outcome.Counter) is { } missingPulses)
            {
                reading.MarkInvalid(missingPulses);
                failures.Add((outcome.Counter, "Fila sin pulsos", missingPulses, false));
                continue;
            }

            reading.Complete(outcome.Acquisition!, outcome.Gate, outcome.Start, settings);
        }

        return failures;
    }

    private void ReportFailures(SeriesRowViewModel row, List<(CounterKind Counter, string Title, string Message, bool Communication)> failures, string prefix, string ofPoint)
    {
        bool several = row.Readings.Count > 1;
        bool kept = several && row.HasCompletedReading;
        string subject = several
            ? $"La lectura del {string.Join(" y del ", failures.Select(failure => CalibrationDocument.CounterName(failure.Counter)))} de la fila {row.Number}{ofPoint}"
            : $"La fila {row.Number}{ofPoint}";
        string keptText = kept
            ? $"\n\nLa lectura del {string.Join(" y del ", row.Readings.Where(reading => reading.IsCompleted).Select(reading => reading.CounterName))} sí es válida y se conserva: al pulsar «Iniciar» solo se repite la que falta (la fila quedará como «no simultánea»)."
            : string.Empty;
        string details = string.Join("\n\n", failures.Select(failure => failure.Message));
        bool communication = failures.Any(failure => failure.Communication);
        string advice = !communication
            ? string.Empty
            : failures.Any(failure => failure.Communication && failure.Counter == CounterKind.Fca3100)
                ? "\n\nRevisa el cable USB y vuelve a conectar y armar el equipo; después pulsa «Iniciar» para repetir la fila."
                : "\n\nRevisa el cable USB del contador FPGA y que el selector esté en AUTO; después pulsa «Iniciar» para repetir la lectura.";
        StatusText = communication
            ? $"{prefix}La fila {row.Number} quedó inválida por una falla de comunicación."
            : $"{prefix}La fila {row.Number} quedó inválida: {details}";
        if (kept)
        {
            StatusText = $"{prefix}Falta la lectura del {string.Join(" y del ", failures.Select(failure => CalibrationDocument.CounterName(failure.Counter)))} en la fila {row.Number}; pulsa «Iniciar» para repetir solo esa.";
        }

        string title = failures.Count == 1 ? failures[0].Title : "Falla en la medición";
        _dialogs.ShowMessage(
            title,
            $"{subject} quedó inválida y no se usará en los cálculos.\n\n{details}{advice}{keptText}",
            communication ? DialogKind.Error : DialogKind.Warning);
    }

    private static string DescribeOnly(SeriesRowViewModel row, IReadOnlyList<CounterKind> counters) =>
        row.Readings.Count > counters.Count
            ? " (solo " + string.Join(" y ", counters.Select(CalibrationDocument.CounterName)) + ")"
            : string.Empty;

    private async Task ClosePointAsync(FlowPointViewModel point)
    {
        point.IsFinished = true;
        point.RefreshSummary();
        RefreshCounters();
        await SaveDraftAsync().ConfigureAwait(true);
        bool canAddMore = Points.Count < CalibrationDocument.MaxPoints;
        string density = IsMassVolume ? " y la densidad del patrón" : string.Empty;
        string nextFlow = canAddMore ? "Para medir otro caudal, ajusta la línea y pulsa «Siguiente caudal». " : string.Empty;
        StatusText = (HasMultiplePoints ? $"Punto {point.Number} terminado. " : "Medición finalizada. ")
            + $"Escribe la temperatura y la presión de cada fila{density}. {nextFlow}Cuando termines todos los puntos, pulsa «Siguiente».";
        _dialogs.ShowMessage(
            "Medición finalizada",
            (HasMultiplePoints ? $"Medición del punto {point.Number} finalizada" : "Medición finalizada") + $" con {MeasuredRowCount(point)} fila(s) completa(s).\n\n" +
            "Completa en la tabla la temperatura y la presión del patrón y del IBP de cada fila" +
            (IsMassVolume ? ", escribe la densidad del patrón del punto junto a los KF" : string.Empty) + ".\n\n" +
            (canAddMore ? "Para medir otro caudal: ajusta la línea de flujo al nuevo caudal, pulsa «Siguiente caudal» y después «Iniciar».\n\n" : string.Empty) +
            "Cuando hayas medido todos los caudales, pulsa «Siguiente».");
    }

    private void OnProgress(SeriesRowViewModel row, CounterRowProgress progress, TimeSpan gate) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        row.ApplyProgress(progress, gate);

        // Una calibración en curso cuenta como actividad: no se cierra la sesión a mitad de medición (ADR 0003).
        _sessionService.RecordActivity();
    });

    private static string? DescribeMissingPulses(RowAcquisition acquisition, CounterKind counter) => counter == CounterKind.Fca3100
        ? (acquisition.ReferencePulses, acquisition.UnderTestPulses) switch
        {
            (0, 0) => "No llegaron pulsos ni del patrón (A) ni del IBP (B). Revisa que haya caudal y las conexiones de las señales.",
            (0, _) => "No llegaron pulsos del patrón (entrada A). Revisa la conexión y el nivel de disparo de la entrada A.",
            (_, 0) => "No llegaron pulsos del IBP (entrada B). Revisa la conexión y el nivel de disparo de la entrada B.",
            _ => null,
        }
        : (acquisition.ReferencePulses, acquisition.UnderTestPulses) switch
        {
            (0, 0) => "El contador FPGA no recibió pulsos ni del patrón (C1) ni del IBP (C2). Revisa que haya caudal y los BNC de la placa.",
            (0, _) => "El contador FPGA no recibió pulsos del patrón (canal C1, BNC1). Revisa la conexión.",
            (_, 0) => "El contador FPGA no recibió pulsos del IBP (canal C2, BNC2). Revisa la conexión.",
            _ => null,
        };

    /// <summary>
    /// Problemas de los contadores que deben medir las filas pendientes del punto (con «Ambos», si solo falta la lectura de
    /// uno, el otro no hace falta que esté listo).
    /// </summary>
    private List<string> DescribeCounterProblems(FlowPointViewModel point)
    {
        HashSet<CounterKind> needed = point.Rows.Where(row => !row.IsCompleted).SelectMany(row => row.PendingCounters).ToHashSet();
        var problems = new List<string>();
        foreach (CounterKind counter in SelectedCounters.Where(needed.Contains))
        {
            string? problem = counter == CounterKind.Fca3100
                ? SeriesSettingsValidator.DescribeInstrumentProblem(_client.State, _client.LastError)
                : CounterOf(counter) is { } fpga ? fpga.NotReadyReason : "El contador FPGA no está disponible en esta instalación.";
            if (problem is not null)
            {
                problems.Add(problem);
            }
        }

        return problems;
    }

    /// <summary>
    /// Mensaje si el punto ya tiene lecturas del FPGA con otro factor ppm que el aplicado ahora (no se mezclan factores en un
    /// mismo punto; docs/plan/dos-contadores.md §4.5), o <c>null</c>.
    /// </summary>
    private string? DescribeCorrectionChange(FlowPointViewModel point)
    {
        if (!UsesFpga || _fpgaClient?.AppliedSettings is not { } applied)
        {
            return null;
        }

        CounterReadingViewModel? measured = point.Rows
            .Select(row => row.Reading(CounterKind.Fpga))
            .FirstOrDefault(reading => reading is { IsCompleted: true });
        if (measured is null || Math.Abs(measured.TimeBaseCorrectionPpm - applied.TimeBaseCorrectionPpm) < PpmComparisonTolerance)
        {
            return null;
        }

        string before = measured.TimeBaseCorrectionPpm.ToString("0.###", CultureInfo.CurrentCulture);
        string now = applied.TimeBaseCorrectionPpm.ToString("0.###", CultureInfo.CurrentCulture);
        return $"El factor de corrección del contador FPGA cambió de {before} a {now} ppm. Vuelve a poner {before} ppm o restablece el punto para medir con el nuevo.";
    }

    private IPulseCounter? CounterOf(CounterKind counter) => _counters.FirstOrDefault(candidate => candidate.Kind == counter);

    private static int MeasuredRowCount(FlowPointViewModel point) => point.Rows.Count(row => row.HasCompletedReading);

    private void ApplyCounters(FlowPointViewModel point)
    {
        point.Counters = SelectedCounters;
        foreach (SeriesRowViewModel row in point.Rows)
        {
            row.SetCounters(SelectedCounters);
        }

        point.RefreshSummary();
    }

    private List<CounterKind> SimulatedCounters() =>
        SelectedCounters.Where(kind => CounterOf(kind)?.IsSimulated ?? false).ToList();

    private void RefreshCounterStatus()
    {
        Fca3100StatusText = CounterOf(CounterKind.Fca3100) is { } fca ? fca.NotReadyReason ?? "Listo para medir" : "No disponible";
        FpgaStatusText = CounterOf(CounterKind.Fpga) is { } fpga ? fpga.NotReadyReason ?? "Listo para medir" : "No disponible";
        IsFca3100Ready = CounterOf(CounterKind.Fca3100) is { NotReadyReason: null };
        IsFpgaReady = CounterOf(CounterKind.Fpga) is { NotReadyReason: null };
    }

    /// <summary>
    /// Guarda la configuración del FPGA con que se va a medir (fuente, flanco, filtro y ppm) si es nueva, para el borrador y
    /// los metadatos de la exportación. Si se reanudó un borrador de la v3.0 con filas del FPGA ya medidas, las marca como
    /// «no registradas» para no atribuirles esta configuración (<see cref="CalibrationDocument.WithFpgaTrace"/>, QA7-002).
    /// </summary>
    private void RecordFpgaConfiguration()
    {
        if (!UsesFpga || _fpgaClient?.AppliedSettings is not { } applied || BuildDocument() is not { } document)
        {
            return;
        }

        CalibrationDocument traced = document.WithFpgaTrace(FpgaMeasurementTrace.From(applied));
        _fpgaConfigurations = traced.FpgaConfigurations.ToList();
        _hasUnrecordedFpgaRows = traced.HasUnrecordedFpgaRows;
    }

    private void OnFilterLimitChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            OnPropertyChanged(nameof(FilterLimitWarningText));
            OnPropertyChanged(nameof(HasFilterLimitWarning));
        }
    });

    private void OnCounterStateChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            RefreshCounterStatus();
        }
    });

    private void RaiseSettingsLockChanged()
    {
        OnPropertyChanged(nameof(CanEditSettings));
        OnPropertyChanged(nameof(IsCounterSelectionLocked));
    }

    private async Task<bool> TrySaveKFactorsAsync(SeriesSettings settings)
    {
        var factors = new CalibrationFactors(settings.ReferenceKFactor, settings.UnderTestKFactor);
        if (_calibration.LastChange?.Factors == factors)
        {
            return true;
        }

        try
        {
            // Guarda y audita los KF (CalibrationFactorsChanged, con valores anterior y nuevo).
            await _calibration.ApplyAsync(factors).ConfigureAwait(true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or ArgumentOutOfRangeException or IOException)
        {
            LogKFactorsFailed(ex);
            _dialogs.ShowMessage("No se pudieron guardar los KF", ex is IOException ? "No se pudo guardar en el disco. Inténtalo de nuevo." : ex.Message, DialogKind.Warning);
            return false;
        }
    }

    private SeriesSettings? ParseSettings()
    {
        bool valid = DecimalText.TryParse(ReferenceKFactorText, out double referenceK) & DecimalText.TryParse(UnderTestKFactorText, out double underTestK)
            & DecimalText.TryParse(GateSecondsText, out double gate) & SeriesSettingsValidator.TryParseRowCount(RowCountText, out int rows);
        return valid && referenceK > 0 && underTestK > 0 && gate > 0 ? new SeriesSettings(Method, referenceK, underTestK, gate, rows) : null;
    }

    private int ParsedRowCountOrDefault() => SeriesSettingsValidator.TryParseRowCount(RowCountText, out int count) ? count : DefaultRowCount;

    private CalibrationDocument? BuildDocument()
    {
        SeriesSettings? settings = _lockedSettings ?? ParseSettings();
        return settings is null
            ? null
            : new CalibrationDocument(settings, Points.Select(point => point.ToModel()).ToList())
            {
                Counters = _selectedCounterSelection,
                FpgaConfigurations = _fpgaConfigurations.ToList(),
                HasUnrecordedFpgaRows = _hasUnrecordedFpgaRows,
            };
    }

    private async Task SaveDraftAsync()
    {
        CalibrationDocument? document = BuildDocument();
        if (document is null || _lockedSettings is null)
        {
            return;
        }

        try
        {
            await _draftStore.SaveAsync(document).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // El borrador es una comodidad: si no se puede guardar se registra y se sigue midiendo.
            LogDraftFailed(ex);
        }
    }

    /// <summary>Abre el borrador (con su copia automática); un fallo de disco se registra y se empieza sin borrador.</summary>
    private async Task<SeriesDraftOpenResult> OpenDraftAsync()
    {
        try
        {
            return await _draftStore.OpenAsync().ConfigureAwait(true) ?? SeriesDraftOpenResult.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDraftFailed(ex);
            return SeriesDraftOpenResult.None;
        }
    }

    /// <summary>Copia automática del borrador; si falla se registra y se sigue (la medición no depende de ella).</summary>
    private async Task BackUpDraftAsync()
    {
        try
        {
            await _draftStore.BackUpAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDraftFailed(ex);
        }
    }

    /// <summary>
    /// Avisa de que había un borrador que no se pudo abrir (dañado o de una versión más nueva) y de dónde quedó su copia,
    /// antes de que el primer autoguardado escriba encima (QA3-002, QA3-010).
    /// </summary>
    private void WarnDraftNotOpened(SeriesDraftOpenResult opened)
    {
        string cause = opened.Status == SeriesDraftOpenStatus.NewerVersion
            ? "La medición guardada automáticamente es de una versión más nueva de Electrónica Lab y esta versión no puede abrirla"
            : "La medición guardada automáticamente no se pudo abrir: está dañada (por ejemplo, por un corte de luz) o la tiene abierta otro programa";
        string copy = opened.CopyFileName is { } name
            ? $"No se ha borrado: se conservó una copia como «{name}» en la carpeta «{InstrumentLibraryLoadCheck.BackupFolderName}» de los datos de la aplicación. Si necesitas esas mediciones, avisa al administrador."
            : "No se pudo hacer una copia, así que el archivo no se sobrescribirá mientras no se pueda copiar. Avisa al administrador.";
        InfoText = cause + ". Se empieza una calibración nueva.";
        _dialogs.ShowMessage("No se pudo recuperar la medición guardada", $"{cause}; se empieza una calibración nueva.\n\n{copy}", DialogKind.Warning);
    }

    /// <summary>Sin filas medidas en ningún punto: se vuelve a poder cambiar la configuración y se borra el borrador.</summary>
    private async Task UnlockAndDeleteDraftAsync()
    {
        _lockedSettings = null;
        _fpgaConfigurations = [];
        _hasUnrecordedFpgaRows = false;
        ProcedureNotesText = null;
        LastStartSkewText = null;
        RaiseSettingsLockChanged();
        int rows = ParsedRowCountOrDefault();
        foreach (FlowPointViewModel point in Points)
        {
            point.IsFinished = false;
            ResizeRows(point, rows);
        }

        RefreshCounters();
        try
        {
            await _draftStore.DeleteAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDraftFailed(ex);
        }
    }

    private void RestoreDraft(CalibrationDocument draft)
    {
        _loading = true;
        try
        {
            Method = draft.Settings.Method;
            ReferenceKFactorText = DecimalText.Format(draft.Settings.ReferenceKFactor);
            UnderTestKFactorText = DecimalText.Format(draft.Settings.UnderTestKFactor);
            GateSecondsText = DecimalText.Format(draft.Settings.GateSeconds);
            RowCountText = draft.Settings.RowCount.ToString(CultureInfo.CurrentCulture);
            SelectedCounterSelection = draft.Counters;
            foreach (FlowPointViewModel point in Points.ToList())
            {
                DetachPoint(point);
                Points.Remove(point);
            }

            for (int index = 0; index < draft.Points.Count; index++)
            {
                AddPoint(FlowPointViewModel.FromModel(index + 1, draft.Points[index], draft.SelectedCounters));
            }

            // Se vuelve al último punto: es donde el usuario estaba trabajando.
            _selectedPoint = Points[^1];
            _lockedSettings = draft.Settings;
            _fpgaConfigurations = draft.FpgaConfigurations.ToList();
            _hasUnrecordedFpgaRows = draft.HasUnrecordedFpgaRows;
            RaiseSettingsLockChanged();
            RaiseSelectedPointChanged();
            InfoText = Points.Count == 1
                ? $"Se recuperó la serie guardada automáticamente ({CompletedSummary}). Pulsa «Restablecer» para empezar una nueva."
                : $"Se recuperó la calibración guardada automáticamente ({Points.Count} puntos de caudal). Pulsa «Restablecer todo» para empezar una nueva.";
            StatusText = IsFinished
                ? "Serie terminada: completa los datos manuales y pulsa «Siguiente caudal» o «Siguiente»."
                : "Pulsa «Iniciar» para continuar con las filas pendientes.";
        }
        finally
        {
            _loading = false;
        }
    }

    private string DescribeSelectedPoint()
    {
        FlowPointViewModel point = _selectedPoint;
        return point.IsFinished
            ? $"Punto {point.Number} terminado: puedes revisar y completar la temperatura y la presión de sus filas."
            : point.HasMeasuredRows
                ? $"Punto {point.Number}: pulsa «Iniciar» para continuar con sus filas pendientes."
                : $"Punto {point.Number}: ajusta la línea al caudal del punto y pulsa «Iniciar».";
    }

    private string PointPrefix(FlowPointViewModel point) => HasMultiplePoints ? $"Punto {point.Number} · " : string.Empty;

    private FlowPointViewModel AddPoint(FlowPointViewModel point)
    {
        point.RequiresDensity = IsMassVolume;
        point.PropertyChanged += OnPointPropertyChanged;
        foreach (SeriesRowViewModel row in point.Rows)
        {
            row.PropertyChanged += OnRowPropertyChanged;
        }

        Points.Add(point);
        RefreshCounters();
        return point;
    }

    private void DetachPoint(FlowPointViewModel point)
    {
        point.PropertyChanged -= OnPointPropertyChanged;
        foreach (SeriesRowViewModel row in point.Rows)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
        }
    }

    private void ResizeRows(FlowPointViewModel point, int count)
    {
        while (point.Rows.Count > count)
        {
            RemoveRow(point, point.Rows[^1]);
        }

        while (point.Rows.Count < count)
        {
            var row = new SeriesRowViewModel(point.Rows.Count + 1, point.Counters);
            row.PropertyChanged += OnRowPropertyChanged;
            point.Rows.Add(row);
        }

        point.RefreshSummary();
        RefreshCounters();
    }

    private void RemoveRow(FlowPointViewModel point, SeriesRowViewModel row)
    {
        row.PropertyChanged -= OnRowPropertyChanged;
        point.Rows.Remove(row);
    }

    private void ClearRows(FlowPointViewModel point)
    {
        foreach (SeriesRowViewModel row in point.Rows.ToList())
        {
            RemoveRow(point, row);
        }
    }

    private void OnPointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool isSelected = ReferenceEquals(sender, _selectedPoint);
        switch (e.PropertyName)
        {
            case nameof(FlowPointViewModel.ReferenceDensityText):
                if (isSelected)
                {
                    OnPropertyChanged(nameof(ReferenceDensityText));
                    OnPropertyChanged(nameof(ReferenceDensityError));
                }

                if (!_loading)
                {
                    _ = SaveDraftAsync();
                }

                break;
            case nameof(FlowPointViewModel.IsFinished):
                if (isSelected)
                {
                    OnPropertyChanged(nameof(IsFinished));
                }

                RefreshCounters();
                break;
            case nameof(FlowPointViewModel.Number):
                OnPropertyChanged(nameof(PointsSummary));
                break;
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool isManualField = e.PropertyName is nameof(SeriesRowViewModel.ReferenceTemperatureText) or nameof(SeriesRowViewModel.UnderTestTemperatureText)
            or nameof(SeriesRowViewModel.ReferencePressureText) or nameof(SeriesRowViewModel.UnderTestPressureText);
        if (!isManualField)
        {
            return;
        }

        // El estado de la pestaña («Completo» o «Faltan T/P») depende de lo escrito (QA3-005).
        if (sender is SeriesRowViewModel row)
        {
            Points.FirstOrDefault(point => point.Rows.Contains(row))?.RefreshSummary();
        }
        if (!_loading)
        {
            _ = SaveDraftAsync();
        }
    }

    /// <summary>Avisa a la vista de que cambió el punto seleccionado (tabla, densidad, estado y mandos).</summary>
    private void RaiseSelectedPointChanged()
    {
        OnPropertyChanged(nameof(SelectedPoint));
        OnPropertyChanged(nameof(SelectedPointIndex));
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(ReferenceDensityText));
        OnPropertyChanged(nameof(ReferenceDensityError));
        OnPropertyChanged(nameof(IsFinished));
        RefreshCounters();
    }

    private void RefreshCounters()
    {
        // El constructor llama a AddPoint antes de que exista el punto seleccionado.
        if (_selectedPoint is null)
        {
            return;
        }

        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(CompletedSummary));
        OnPropertyChanged(nameof(HasMultiplePoints));
        OnPropertyChanged(nameof(ResetLabel));
        OnPropertyChanged(nameof(PointsSummary));
        StartCommand.NotifyCanExecuteChanged();
        FinishCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        AddPointCommand.NotifyCanExecuteChanged();
        RemovePointCommand.NotifyCanExecuteChanged();
        ResetAllCommand.NotifyCanExecuteChanged();
    }

    private static string? DescribeKFactorError(string text) =>
        string.IsNullOrWhiteSpace(text) || (DecimalText.TryParse(text, out double value) && value > 0)
            ? null
            : "Escribe un número mayor que cero, con coma o punto decimal y sin separador de miles.";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falla del contador {Counter} al medir la fila {RowNumber} ({FailureKind}).")]
    private partial void LogRowFailed(CounterKind counter, int rowNumber, InstrumentErrorKind? failureKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo guardar o borrar el borrador de la serie.")]
    private partial void LogDraftFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo exportar la serie.")]
    private partial void LogExportFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron aplicar los factores K de la serie.")]
    private partial void LogKFactorsFailed(Exception exception);
}
