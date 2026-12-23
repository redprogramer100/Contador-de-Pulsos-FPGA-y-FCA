using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Domain.Measurement;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Página 1 del asistente: conexión con el FCA3100, configuración común (método, KF, T y N) y puntos de caudal, cada uno
/// con su tabla de N filas. El usuario ajusta a mano el caudal de la línea; «Iniciar» mide las filas pendientes del punto
/// seleccionado (conteo A+B durante T y después frecuencia de A y B); «Parar» descarta la fila en curso; «Terminar» cierra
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

    private static readonly IReadOnlyList<FileTypeOption> ExportFileTypes =
    [
        new("Libro de Excel", ICalibrationExporter.ExcelExtension),
        new("CSV separado por punto y coma", ICalibrationExporter.CsvExtension),
    ];

    private readonly IFca3100Client _client;
    private readonly IRowAcquirer _acquirer;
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
    private CancellationTokenSource? _measurementCancellation;
    private Task? _measurementTask;
    private SeriesSettings? _lockedSettings;
    private FlowPointViewModel _selectedPoint;
    private bool _loading;
    private bool _disposed;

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
    [NotifyPropertyChangedFor(nameof(CanEditSettings), nameof(CanChangePoint))]
    [NotifyCanExecuteChangedFor(
        nameof(StartCommand), nameof(StopCommand), nameof(ResetCommand), nameof(ExportCommand), nameof(FinishCommand),
        nameof(AddPointCommand), nameof(RemovePointCommand), nameof(ResetAllCommand))]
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

    /// <summary>Crea la página.</summary>
    /// <param name="connection">Tarjeta de conexión (reutiliza el ViewModel del panel «Conexión FCA3100»).</param>
    /// <param name="client">Contador (estado antes de iniciar).</param>
    /// <param name="acquirer">Secuencia de una fila.</param>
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
    public AcquisitionPageViewModel(
        Fca3100ConnectionViewModel connection,
        IFca3100Client client,
        IRowAcquirer acquirer,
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
        ILogger<AcquisitionPageViewModel> logger)
    {
        Connection = connection;
        _client = client;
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
        _selectedPoint = AddPoint(new FlowPointViewModel(1, DefaultRowCount));
    }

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
        string? instrumentProblem = SeriesSettingsValidator.DescribeInstrumentProblem(_client.State, _client.LastError);
        if (instrumentProblem is not null)
        {
            problems.Add(instrumentProblem);
        }

        if (_lockedSettings is null)
        {
            problems.AddRange(SeriesSettingsValidator.Validate(ReferenceKFactorText, UnderTestKFactorText, GateSecondsText, RowCountText));
        }

        if (problems.Count > 0)
        {
            _dialogs.ShowMessage("No se puede iniciar", "Antes de iniciar la medición:\n\n• " + string.Join("\n• ", problems), DialogKind.Warning);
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
            OnPropertyChanged(nameof(CanEditSettings));
            IReadOnlyList<string> notes = SeriesSettingsValidator.ProcedureNotes(settings);
            ProcedureNotesText = notes.Count == 0 ? null : string.Join(" ", notes);
        }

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
        int completed = point.CompletedCount;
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
        foreach (SeriesRowViewModel row in point.Rows.Where(row => !row.IsCompleted).ToList())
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
        int completed = point.CompletedCount;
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
            .Select(point => (point.Number, point.CompletedCount))
            .ToList();
        foreach (FlowPointViewModel point in Points.ToList())
        {
            DetachPoint(point);
            Points.Remove(point);
        }

        _selectedPoint = AddPoint(new FlowPointViewModel(1, ParsedRowCountOrDefault()));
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
        FlowPointViewModel point = AddPoint(new FlowPointViewModel(Points.Count + 1, _lockedSettings!.RowCount));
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
        int completed = point.CompletedCount;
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
            await _exporter.ExportSeriesAsync(document, _headerSource.Create(), path).ConfigureAwait(true);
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

    [RelayCommand]
    private async Task OpenInstrumentSettingsAsync()
    {
        _windows.ShowFca3100ConnectionDialog();

        // El diálogo pudo cambiar y guardar la configuración: la tarjeta la vuelve a leer.
        await Connection.LoadCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private bool CanStart() => !IsMeasuring && !_selectedPoint.IsFinished;

    private bool CanFinish() => _selectedPoint.CompletedCount > 0 && !_selectedPoint.IsFinished;

    private bool CanReset() => !IsMeasuring;

    private bool CanResetAll() => !IsMeasuring && (Points.Count > 1 || Points.Any(point => point.HasMeasuredRows));

    private bool CanAddPoint() =>
        !IsMeasuring && _lockedSettings is not null && Points.Count < CalibrationDocument.MaxPoints && Points.All(point => point.IsFinished);

    private bool CanRemovePoint() => !IsMeasuring && Points.Count > 1;

    private bool CanExport() => !IsMeasuring && _lockedSettings is not null;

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
            CurrentRowNumber = row.Number;
            StatusText = string.Create(CultureInfo.CurrentCulture, $"{prefix}Midiendo la fila {row.Number} de {point.Rows.Count}…");
            row.BeginMeasuring();
            try
            {
                RowAcquisition acquisition = await _acquirer.AcquireAsync(gate, progress => OnProgress(row, progress, gate), cancellationToken).ConfigureAwait(true);
                string? missingPulses = DescribeMissingPulses(acquisition);
                if (missingPulses is not null)
                {
                    row.MarkInvalid(missingPulses);
                    await SaveDraftAsync().ConfigureAwait(true);
                    StatusText = $"{prefix}La fila {row.Number} quedó inválida: {missingPulses}";
                    _dialogs.ShowMessage("Fila sin pulsos", $"La fila {row.Number}{ofPoint} quedó inválida y no se usará en los cálculos.\n\n{missingPulses}", DialogKind.Warning);
                    return;
                }

                row.Complete(acquisition, settings);
                point.RefreshSummary();
                RefreshCounters();
                await SaveDraftAsync().ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                row.ResetToPending();
                StatusText = $"{prefix}Medición detenida. Se descartó la fila {row.Number}; pulsa «Iniciar» para continuar desde ella.";
                return;
            }
            catch (InstrumentException ex)
            {
                LogRowFailed(ex, row.Number);
                row.MarkInvalid("Falla de comunicación: " + ex.Message);
                await SaveDraftAsync().ConfigureAwait(true);
                StatusText = $"{prefix}La fila {row.Number} quedó inválida por una falla de comunicación.";
                _dialogs.ShowMessage(
                    "Falla de comunicación con el FCA3100",
                    $"La fila {row.Number}{ofPoint} quedó inválida y no se usará en los cálculos.\n\n{ex.Message}\n\nRevisa el cable USB y vuelve a conectar y armar el equipo; después pulsa «Iniciar» para repetir la fila.",
                    DialogKind.Error);
                return;
            }
        }

        await ClosePointAsync(point).ConfigureAwait(true);
    }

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
            (HasMultiplePoints ? $"Medición del punto {point.Number} finalizada" : "Medición finalizada") + $" con {point.CompletedCount} fila(s) completa(s).\n\n" +
            "Completa en la tabla la temperatura y la presión del patrón y del IBP de cada fila" +
            (IsMassVolume ? ", escribe la densidad del patrón del punto junto a los KF" : string.Empty) + ".\n\n" +
            (canAddMore ? "Para medir otro caudal: ajusta la línea de flujo al nuevo caudal, pulsa «Siguiente caudal» y después «Iniciar».\n\n" : string.Empty) +
            "Cuando hayas medido todos los caudales, pulsa «Siguiente».");
    }

    private void OnProgress(SeriesRowViewModel row, RowProgress progress, TimeSpan gate) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        row.ApplyProgress(progress, gate);

        // Una calibración en curso cuenta como actividad: no se cierra la sesión a mitad de medición (ADR 0003).
        _sessionService.RecordActivity();
    });

    private static string? DescribeMissingPulses(RowAcquisition acquisition) => (acquisition.ReferencePulses, acquisition.UnderTestPulses) switch
    {
        (0, 0) => "No llegaron pulsos ni del patrón (A) ni del IBP (B). Revisa que haya caudal y las conexiones de las señales.",
        (0, _) => "No llegaron pulsos del patrón (entrada A). Revisa la conexión y el nivel de disparo de la entrada A.",
        (_, 0) => "No llegaron pulsos del IBP (entrada B). Revisa la conexión y el nivel de disparo de la entrada B.",
        _ => null,
    };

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
        return settings is null ? null : new CalibrationDocument(settings, Points.Select(point => point.ToModel()).ToList());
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
        ProcedureNotesText = null;
        OnPropertyChanged(nameof(CanEditSettings));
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
            foreach (FlowPointViewModel point in Points.ToList())
            {
                DetachPoint(point);
                Points.Remove(point);
            }

            for (int index = 0; index < draft.Points.Count; index++)
            {
                AddPoint(FlowPointViewModel.FromModel(index + 1, draft.Points[index]));
            }

            // Se vuelve al último punto: es donde el usuario estaba trabajando.
            _selectedPoint = Points[^1];
            _lockedSettings = draft.Settings;
            OnPropertyChanged(nameof(CanEditSettings));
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
            var row = new SeriesRowViewModel(point.Rows.Count + 1);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falla de comunicación al medir la fila {RowNumber}.")]
    private partial void LogRowFailed(Exception exception, int rowNumber);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo guardar o borrar el borrador de la serie.")]
    private partial void LogDraftFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo exportar la serie.")]
    private partial void LogExportFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron aplicar los factores K de la serie.")]
    private partial void LogKFactorsFailed(Exception exception);
}
