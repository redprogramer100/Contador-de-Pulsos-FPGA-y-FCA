using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Panel «Conexión contador FPGA»: buscar el puerto serie (FT232RL), conectar, ver modo AUTO/MAN, alarmas y el estado de la
/// placa (<c>CH?</c>), cambiar el filtro de ruido de cada canal (en ns, con la frecuencia máxima que deja pasar), la ventana
/// de frecuencia, el factor de corrección de la base de tiempo [ppm] y la tolerancia de la validación, hacer una lectura de
/// prueba de 1 s y la prueba «Probar filtro». Avisa si la señal medida se acerca al límite del filtro. La conexión vive en
/// <see cref="IFpgaCounterClient"/> (singleton): cerrar el panel no desconecta el contador. El puerto de la CNC
/// (<see cref="ForbiddenSerialPorts"/>) nunca se ofrece ni se abre.
/// </summary>
public sealed partial class FpgaConnectionViewModel : ObservableObject, IDialogViewModel, IDisposable
{
    /// <summary>Líneas máximas del registro de comandos.</summary>
    public const int MaxLogLines = 200;

    /// <summary>Indicación con el contador desconectado (al abrir el panel o si se pierde la conexión).</summary>
    public const string DisconnectedHint = "Conecta el contador FPGA por USB (FT232RL), pon el selector en AUTO y pulsa «Buscar».";

    /// <summary>Duración de la lectura de prueba [ms].</summary>
    public const int TestGateMilliseconds = 1000;

    /// <summary>Margen para esperar el fin de la lectura de prueba.</summary>
    public static readonly TimeSpan TestGateMargin = TimeSpan.FromSeconds(3);

    /// <summary>Duración por defecto de «Probar filtro» [s].</summary>
    public const int DefaultFilterTestSeconds = 10;

    /// <summary>Duración máxima de «Probar filtro» [s].</summary>
    public const int MaxFilterTestSeconds = 600;

    // Decimales con que se muestran los ppm (formato «0.###»).
    private const int PpmDisplayDecimals = 3;

    private readonly IFpgaCounterClient _client;
    private readonly IFpgaCounterSettingsStore _settingsStore;
    private readonly IInstrumentSettingsAudit _audit;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<FpgaConnectionViewModel> _logger;
    private readonly FpgaFilterLimitMonitor? _filterLimitMonitor;
    private readonly FpgaFilterTestRunner _filterTestRunner;
    private readonly FpgaBoardRestorer _boardRestorer;
    private readonly FpgaFilterTestHistory? _filterTestHistory;
    private CancellationTokenSource _cancellation = new();
    private FpgaCounterSettings _savedSettings = FpgaCounterSettings.Default;
    private double? _lastReferenceHz;
    private double? _lastUnderTestHz;
    private bool _syncingFilter;
    private bool _disposed;

    /// <summary>Puerto elegido.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private SerialPortCandidate? _selectedPort;

    /// <summary>Estado de la conexión.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsConnected))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(TestReadCommand), nameof(ClearAlarmsCommand), nameof(ReadStatusCommand), nameof(RunFilterTestCommand), nameof(RestoreBoardCommand))]
    private InstrumentConnectionState _state;

    /// <summary>Operación en curso.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(RefreshPortsCommand), nameof(ConnectCommand), nameof(DisconnectCommand), nameof(TestReadCommand), nameof(ClearAlarmsCommand),
        nameof(ReadStatusCommand), nameof(SaveSettingsCommand), nameof(CancelCommand), nameof(RunFilterTestCommand), nameof(RestoreBoardCommand))]
    private bool _isBusy;

    /// <summary>
    /// <c>true</c> mientras la página de adquisición mide (lo fija quien abre el panel, como en el FCA3100): «Probar filtro»
    /// y «Restaurar configuración de la placa» no se permiten porque cambian la configuración de los canales.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunFilterTestCommand), nameof(RestoreBoardCommand))]
    private bool _isMeasurementInProgress;

    /// <summary>Qué se está haciendo.</summary>
    [ObservableProperty]
    private string? _busyText;

    /// <summary>Identidad («ElectronicaLab,ContadorFPGA,…»), o vacío.</summary>
    [ObservableProperty]
    private string _identityText = string.Empty;

    /// <summary>Modo del selector («AUTO» o «MANUAL: ponlo en AUTO para medir»).</summary>
    [ObservableProperty]
    private string _modeText = string.Empty;

    /// <summary>Alarmas activas en lenguaje del usuario, o «Sin alarmas».</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlarms))]
    private string _alarmsText = string.Empty;

    /// <summary>Factor de corrección de la base de tiempo [ppm] (texto; coma o punto; negativo si el FPGA mide frecuencias de menos: si mide 16 ppm de menos, −16).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSettings), nameof(FilterTestTargetText))]
    private string _correctionPpmText = string.Empty;

    /// <summary>Tolerancia de la validación FPGA frente al FCA3100 [ppm] (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSettings), nameof(FilterTestTargetText))]
    private string _toleranceText = string.Empty;

    /// <summary>
    /// Filtro de ruido del canal del patrón en ciclos de 10 ns (texto). Se mantiene para la vista anterior; se sincroniza con
    /// <see cref="ReferenceFilterNs"/>, que es el que manda.
    /// </summary>
    [ObservableProperty]
    private string _referenceFilterText = string.Empty;

    /// <summary>Filtro de ruido del canal del IBP en ciclos de 10 ns (texto; vista anterior, ver <see cref="UnderTestFilterNs"/>).</summary>
    [ObservableProperty]
    private string _underTestFilterText = string.Empty;

    /// <summary>Filtro de ruido del canal del patrón [ns] (texto, 0 a 2550; se redondea a múltiplos de 10 ns).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSettings), nameof(FilterTestTargetText))]
    private string _referenceFilterNs = string.Empty;

    /// <summary>Filtro de ruido del canal del IBP [ns] (texto, 0 a 2550; se redondea a múltiplos de 10 ns).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSettings), nameof(FilterTestTargetText))]
    private string _underTestFilterNs = string.Empty;

    /// <summary>Opción elegida en la lista de filtros del patrón (Personalizado si el valor no es de la lista).</summary>
    [ObservableProperty]
    private FpgaFilterPreset? _selectedReferenceFilterPreset;

    /// <summary>Opción elegida en la lista de filtros del IBP.</summary>
    [ObservableProperty]
    private FpgaFilterPreset? _selectedUnderTestFilterPreset;

    /// <summary>Frecuencia máxima que deja pasar el filtro del patrón («máx. ≈ 2,5 MHz»), o vacío si el valor no es válido.</summary>
    [ObservableProperty]
    private string _referenceMaxFrequencyText = string.Empty;

    /// <summary>Frecuencia máxima que deja pasar el filtro del IBP.</summary>
    [ObservableProperty]
    private string _underTestMaxFrequencyText = string.Empty;

    /// <summary>Error del valor del filtro del patrón, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _referenceFilterError;

    /// <summary>Error del valor del filtro del IBP, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _underTestFilterError;

    /// <summary>
    /// Estado de la placa leído con <c>CH?</c> tras conectar o restaurar («Firmware 1.0 · CH1 BNC1 5 V · flanco subida ·
    /// filtro 200 ns | CH2 …»), o <c>null</c> si no está conectado.
    /// </summary>
    [ObservableProperty]
    private string? _boardSummaryText;

    /// <summary>
    /// Aviso si la frecuencia medida de un canal supera el 50 % de la que deja pasar su filtro, o <c>null</c>. Solo avisa.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilterLimitWarning))]
    private string? _filterLimitWarningText;

    /// <summary>Duración de cada pasada de «Probar filtro» [s] (texto, 1 a 600; por defecto 10; la prueba hace dos pasadas).</summary>
    [ObservableProperty]
    private string _filterTestDurationText = DefaultFilterTestSeconds.ToString(CultureInfo.CurrentCulture);

    /// <summary><c>true</c> mientras corre «Probar filtro» (se cancela con <see cref="CancelCommand"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClose))]
    private bool _isFilterTestRunning;

    /// <summary>
    /// Resultado de la última prueba del filtro (veredicto por entrada, cuentas y restauración), o <c>null</c>. Se conserva
    /// durante la sesión: al reabrir el panel se muestra el último («Última prueba (10:32): …»).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilterTestResult))]
    private string? _filterTestResultText;

    /// <summary><c>true</c> si la última prueba del filtro pasó y la configuración quedó restaurada y comprobada.</summary>
    [ObservableProperty]
    private bool _filterTestPasses;

    /// <summary>Ventana de la medida de frecuencia [ms] (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedSettings), nameof(FilterTestTargetText))]
    private string _frequencyGateText = string.Empty;

    /// <summary>Mensaje informativo, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _infoMessage;

    /// <summary>Mensaje de error, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>Advertencias de la configuración, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _warningMessage;

    /// <summary>Resultado de la última lectura de prueba, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _testResultText;

    /// <summary>Crea el panel.</summary>
    /// <param name="client">Cliente del contador FPGA (singleton).</param>
    /// <param name="settingsStore">Persistencia de <c>fpga.json</c>.</param>
    /// <param name="audit">Auditoría de los cambios de ppm, tolerancia y puerto.</param>
    /// <param name="dispatcher">Hilo de UI (los eventos del cliente llegan desde hilos de fondo).</param>
    /// <param name="logger">Log técnico.</param>
    /// <param name="filterLimitMonitor">Aviso de límite del filtro compartido con la página de adquisición, o <c>null</c>.</param>
    /// <param name="filterTestHistory">Último resultado de «Probar filtro» de la sesión (se muestra al reabrir), o <c>null</c>.</param>
    public FpgaConnectionViewModel(
        IFpgaCounterClient client,
        IFpgaCounterSettingsStore settingsStore,
        IInstrumentSettingsAudit audit,
        IUiDispatcher dispatcher,
        ILogger<FpgaConnectionViewModel> logger,
        FpgaFilterLimitMonitor? filterLimitMonitor = null,
        FpgaFilterTestHistory? filterTestHistory = null)
    {
        _client = client;
        _settingsStore = settingsStore;
        _audit = audit;
        _dispatcher = dispatcher;
        _logger = logger;
        _filterLimitMonitor = filterLimitMonitor;
        _filterTestRunner = new FpgaFilterTestRunner(client);
        _boardRestorer = new FpgaBoardRestorer(client);
        _filterTestHistory = filterTestHistory;
        _client.StateChanged += OnClientStateChanged;
        _client.CommandLogged += OnCommandLogged;
        if (_filterLimitMonitor is not null)
        {
            _filterLimitMonitor.Changed += OnFilterLimitChanged;
            FilterLimitWarningText = _filterLimitMonitor.WarningText;
        }

        LoadSettings(FpgaCounterSettings.Default);
        SyncFromClient();
        ShowLastFilterTest();
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Puertos serie disponibles (sin el de la CNC; primero los FT232RL).</summary>
    public ObservableCollection<SerialPortCandidate> Ports { get; } = [];

    /// <summary>Registro de comandos (lo más reciente arriba).</summary>
    public ObservableCollection<string> Log { get; } = [];

    /// <summary><c>true</c> si el contador es el simulador (Fpga:Simulate).</summary>
    public bool IsSimulated => _client.IsSimulated;

    /// <summary><c>true</c> si está conectado.</summary>
    public bool IsConnected => State == InstrumentConnectionState.Connected;

    /// <summary><c>true</c> si hay alarmas activas.</summary>
    public bool HasAlarms => _client.Alarms != FpgaAlarms.None;

    /// <summary>Opciones de la lista «Filtro de ruido»: Apagado, 100 ns, 200 ns (recomendado), 1 µs y Personalizado.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Propiedad de instancia para el enlace de datos de la vista.")]
    public IReadOnlyList<FpgaFilterPreset> FilterPresets => FpgaNoiseFilter.Presets;

    /// <summary><c>true</c> si hay aviso de límite del filtro.</summary>
    public bool HasFilterLimitWarning => FilterLimitWarningText is not null;

    /// <summary><c>true</c> si hay resultado de «Probar filtro».</summary>
    public bool HasFilterTestResult => FilterTestResultText is not null;

    /// <summary>
    /// <c>false</c> mientras corre «Probar filtro»: la vista no debe cerrarse sin avisar (al cerrar se cancela la prueba y la
    /// placa se restaura en segundo plano, pero el usuario no vería el resultado hasta reabrir el panel; QA6-004).
    /// </summary>
    public bool CanClose => !IsFilterTestRunning;

    /// <summary>
    /// <c>true</c> si el formulario (filtros, ppm, tolerancia o ventana de frecuencia) difiere de lo guardado o tiene un valor
    /// que no se puede leer. «Probar filtro» prueba siempre lo guardado (QA6-005).
    /// </summary>
    public bool HasUnsavedSettings => BuildSettings() is not { } form || !SameFormValues(form, _savedSettings);

    /// <summary>
    /// Qué filtro probará «Probar filtro» («Se probará el filtro guardado: patrón 200 ns, IBP 200 ns.») y, si hay cambios sin
    /// guardar, el aviso de que no se prueban (QA6-005).
    /// </summary>
    public string FilterTestTargetText
    {
        get
        {
            FpgaCounterSettings tested = _client.AppliedSettings ?? _savedSettings;
            string text = $"Se probará el filtro guardado: patrón {DescribeTestedFilter(tested, FpgaFilterTestInput.Reference)}, IBP {DescribeTestedFilter(tested, FpgaFilterTestInput.UnderTest)}.";
            return HasUnsavedSettings
                ? text + " Los cambios sin guardar no se prueban: pulsa «Guardar» antes si quieres probarlos."
                : text;
        }
    }

    /// <summary>Estado en lenguaje del usuario.</summary>
    public string StateText => State switch
    {
        InstrumentConnectionState.Disconnected => "Desconectado",
        InstrumentConnectionState.Connecting => "Conectando…",
        InstrumentConnectionState.Connected => _client.PortName is { } port ? $"Conectado en {port}" : "Conectado",
        InstrumentConnectionState.Error => "Error",
        _ => string.Empty,
    };

    /// <summary>Configuración actual del formulario (sin validar), o <c>null</c> si algún número no se puede leer.</summary>
    /// <returns>Configuración o <c>null</c>.</returns>
    internal FpgaCounterSettings? BuildSettings()
    {
        bool valid = DecimalText.TryParse(CorrectionPpmText, out double ppm, allowNegative: true) & DecimalText.TryParse(ToleranceText, out double tolerance)
            & FpgaNoiseFilter.TryParseNanoseconds(ReferenceFilterNs, out int referenceFilter, out _)
            & FpgaNoiseFilter.TryParseNanoseconds(UnderTestFilterNs, out int underTestFilter, out _)
            & int.TryParse(FrequencyGateText, NumberStyles.Integer, CultureInfo.CurrentCulture, out int frequencyGate);
        return valid
            ? _savedSettings with
            {
                Reference = _savedSettings.Reference with { FilterCycles = referenceFilter },
                UnderTest = _savedSettings.UnderTest with { FilterCycles = underTestFilter },
                FrequencyGateMilliseconds = frequencyGate,
                TimeBaseCorrectionPpm = ppm,
                ValidationTolerancePpm = tolerance,
                LastPortName = FirstPortName(SelectedPort?.PortName, _client.PortName, _savedSettings.LastPortName),
            }
            : null;
    }

    /// <summary>Texto de las alarmas para el usuario.</summary>
    /// <param name="alarms">Bits de alarma.</param>
    /// <returns>Texto («Sin alarmas» si no hay).</returns>
    internal static string DescribeAlarms(FpgaAlarms alarms)
    {
        if (alarms == FpgaAlarms.None)
        {
            return "Sin alarmas";
        }

        var parts = new List<string>();
        AddAlarm(parts, alarms, FpgaAlarms.CounterOverflow, "desborde de contador");
        AddAlarm(parts, alarms, FpgaAlarms.SignalLoss, "pérdida de señal");
        AddAlarm(parts, alarms, FpgaAlarms.UartReceiveError, "error de recepción UART");
        AddAlarm(parts, alarms, FpgaAlarms.InvalidCommand, "comando inválido");
        AddAlarm(parts, alarms, FpgaAlarms.TransmitBufferFull, "búfer de transmisión lleno");
        AddAlarm(parts, alarms, FpgaAlarms.PllUnlocked, "PLL de 100 MHz sin enganche");
        return "Alarmas: " + string.Join(", ", parts) + ".";
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.StateChanged -= OnClientStateChanged;
        _client.CommandLogged -= OnCommandLogged;
        if (_filterLimitMonitor is not null)
        {
            _filterLimitMonitor.Changed -= OnFilterLimitChanged;
        }

        _cancellation.Cancel();
        _cancellation.Dispose();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            _savedSettings = await _settingsStore.LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSettingsFailed(ex);
            _savedSettings = FpgaCounterSettings.Default;
        }

        LoadSettings(_client.AppliedSettings ?? _savedSettings);
        SyncFromClient();
        NotifySavedSettingsChanged();

        // Siempre se fija (también a null): al reabrir no queda un aviso de una sesión anterior (QA4-006).
        InfoMessage = DescribeStateHint(State);
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task RefreshPortsAsync() => RunAsync("Buscando puertos…", async token =>
    {
        IReadOnlyList<SerialPortCandidate> found = await _client.FindPortsAsync(token).ConfigureAwait(true);
        Ports.Clear();
        foreach (SerialPortCandidate port in found.Where(candidate => !IsForbidden(candidate.PortName)))
        {
            Ports.Add(port);
        }

        SelectedPort = Ports.FirstOrDefault(port => string.Equals(port.PortName, _savedSettings.LastPortName, StringComparison.OrdinalIgnoreCase))
            ?? Ports.FirstOrDefault(port => port.IsFtdiCounterCandidate)
            ?? Ports.FirstOrDefault();
        // Ya conectado, «Elige el puerto…» contradice al estado «Conectado en COMx» (QA4-006).
        InfoMessage = IsConnected ? DescribeStateHint(State)
            : Ports.Count == 0
                ? "No se encontró ningún puerto serie. Revisa el cable USB del contador FPGA y que Windows lo reconozca (Administrador de dispositivos → Puertos COM)."
                : "Elige el puerto del contador FPGA y pulsa «Conectar».";
    });

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync()
    {
        FpgaCounterSettings? settings = ValidateForm();
        if (settings is null || SelectedPort is not { } port)
        {
            return Task.CompletedTask;
        }

        return RunAsync("Conectando…", async token =>
        {
            InstrumentIdentity identity = await _client.ConnectAsync(port.PortName, settings, token).ConfigureAwait(true);
            InfoMessage = $"Conectado a {identity.Manufacturer} {identity.Model} en {port.PortName}.";
            await SaveAndAuditAsync(settings with { LastPortName = port.PortName }).ConfigureAwait(true);
            await RefreshBoardSummaryAsync(token).ConfigureAwait(true);
            await CheckFilterLimitAsync(token).ConfigureAwait(true);
        });
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private Task DisconnectAsync() => RunAsync("Desconectando…", async token =>
    {
        await _client.DisconnectAsync(token).ConfigureAwait(true);
        TestResultText = null;
        BoardSummaryText = null;
        _lastReferenceHz = null;
        _lastUnderTestHz = null;
        _filterLimitMonitor?.Clear();
        FilterLimitWarningText = null;
        InfoMessage = "Contador FPGA desconectado.";
    });

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task SaveSettingsAsync()
    {
        FpgaCounterSettings? settings = ValidateForm();
        if (settings is null)
        {
            return Task.CompletedTask;
        }

        return RunAsync("Guardando la configuración…", async token =>
        {
            if (IsConnected)
            {
                await _client.ApplySettingsAsync(settings, token).ConfigureAwait(true);
            }

            await SaveAndAuditAsync(settings).ConfigureAwait(true);
            if (IsConnected)
            {
                // Con el filtro nuevo, la última frecuencia medida puede quedar cerca del límite (o dejar de estarlo).
                await RefreshBoardSummaryAsync(token).ConfigureAwait(true);
                ReportFilterLimit(settings);
            }

            InfoMessage = IsConnected
                ? "Configuración guardada y aplicada al contador FPGA."
                : "Configuración guardada: se aplicará al conectar el contador FPGA.";
        });
    }

    [RelayCommand(CanExecute = nameof(CanUseDevice))]
    private Task ReadStatusAsync() => RunAsync("Leyendo el estado…", async token =>
    {
        FpgaStatus status = await _client.ReadStatusAsync(token).ConfigureAwait(true);
        InfoMessage = status.Mode == FpgaMode.Manual ? "El selector está en MANUAL: ponlo en AUTO para medir desde la aplicación." : "Estado leído.";
    });

    [RelayCommand(CanExecute = nameof(CanUseDevice))]
    private Task ClearAlarmsAsync() => RunAsync("Borrando alarmas…", async token =>
    {
        await _client.ClearAsync(token).ConfigureAwait(true);
        await _client.ReadStatusAsync(token).ConfigureAwait(true);
        InfoMessage = "Conteos a cero y alarmas borradas.";
    });

    [RelayCommand(CanExecute = nameof(CanUseDevice))]
    private Task TestReadAsync() => RunAsync("Lectura de prueba de 1 s…", async token =>
    {
        FpgaCounterSettings applied = _client.AppliedSettings ?? _savedSettings;
        await _client.StartGateAsync(TestGateMilliseconds, token).ConfigureAwait(true);
        (FpgaCounts final, FpgaAlarms alarms) = await _client
            .WaitForGateEndAsync(TimeSpan.FromMilliseconds(TestGateMilliseconds) + TestGateMargin, token)
            .ConfigureAwait(true);
        TestResultText = string.Create(
            CultureInfo.CurrentCulture,
            $"Conteo en {final.ElapsedSeconds:0.######} s → patrón (C{applied.Reference.Channel}): {ChannelCount(final, applied.Reference.Channel):N0} pulsos · IBP (C{applied.UnderTest.Channel}): {ChannelCount(final, applied.UnderTest.Channel):N0} pulsos")
            + (alarms == FpgaAlarms.None ? string.Empty : " · " + DescribeAlarms(alarms));
        await CheckFilterLimitAsync(token).ConfigureAwait(true);
    });

    /// <summary>
    /// «Probar filtro» (análisis de la señal §4) en dos pasadas de <see cref="FilterTestDurationText"/> s: los dos canales en
    /// la entrada del patrón y después en la del IBP, C1 sin filtro y C2 con el filtro guardado del canal de esa entrada
    /// (200 ns si no hay; ver <see cref="FilterTestTargetText"/>), y comparación de cuentas. Siempre restaura la configuración
    /// guardada y la comprueba con <c>CH?</c>; queda en la auditoría y en el historial de la sesión. Se cancela con
    /// <see cref="CancelCommand"/>.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunFilterTest))]
    private Task RunFilterTestAsync()
    {
        ErrorMessage = null;
        if (!TryParseFilterTestDuration(FilterTestDurationText, out TimeSpan duration))
        {
            ErrorMessage = string.Create(CultureInfo.CurrentCulture, $"La duración de la prueba del filtro debe ser un número de segundos entre 1 y {MaxFilterTestSeconds}.");
            return Task.CompletedTask;
        }

        return RunAsync(string.Create(CultureInfo.CurrentCulture, $"Probando el filtro (2 pasadas de {duration.TotalSeconds:0.#} s: patrón e IBP)…"), async token =>
        {
            IsFilterTestRunning = true;
            FilterTestResultText = null;
            FilterTestPasses = false;
            try
            {
                FpgaFilterTestResult result = await _filterTestRunner.RunAsync(duration, null, token).ConfigureAwait(true);
                FilterTestPasses = IsVerifiedPass(result);
                FilterTestResultText = result.Describe();
                if (result.Restore.Channels.Count > 0)
                {
                    BoardSummaryText = FpgaBoardDescriptions.DescribeBoard(_client.Identity?.Firmware, result.Restore.Channels);
                }

                // Antes de auditar: si el usuario cerró el panel durante la prueba, lo verá al reabrirlo.
                _filterTestHistory?.Record(result);
                await _audit.FpgaFilterTestedAsync(result, CancellationToken.None).ConfigureAwait(true);
            }
            finally
            {
                IsFilterTestRunning = false;
            }
        });
    }

    /// <summary>
    /// «Restaurar configuración de la placa»: <c>CLR</c> si hay una compuerta abierta (un <c>ERR 3</c> en MANUAL se tolera),
    /// reaplica la configuración en uso (<see cref="IFpgaCounterClient.AppliedSettings"/>, o la guardada si no hay ninguna
    /// aplicada): fuente, flanco y filtro de los dos canales, los comprueba con <c>CH?</c>, actualiza
    /// <see cref="BoardSummaryText"/> y lo audita. El resultado va a <see cref="InfoMessage"/> (comprobado) o a
    /// <see cref="ErrorMessage"/> (no se pudo comprobar).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRestoreBoard))]
    private Task RestoreBoardAsync() => RunAsync("Restaurando la configuración de la placa…", async token =>
    {
        // La configuración EN USO (la del cliente, con su ppm), igual que «Probar filtro» (QA7-001): lo leído del disco
        // puede ser el valor por defecto (fpga.json ilegible) o el anterior a un «Guardar» que falló al escribir.
        FpgaCounterSettings? applied = _client.AppliedSettings;
        FpgaCounterSettings saved = applied ?? _savedSettings;
        bool clearFirst = _client.IsGateOpen;
        try
        {
            FpgaStatus status = await _client.ReadStatusAsync(token).ConfigureAwait(true);
            clearFirst |= status.State is FpgaMeasurementState.Armed or FpgaMeasurementState.Counting;
        }
        catch (InstrumentException ex)
        {
            // Sin el estado se envía CLR igual: si no había medición, solo pone los conteos a cero.
            LogBoardReadFailed(ex);
            clearFirst = true;
        }

        FpgaRestoreOutcome outcome = await _boardRestorer.RestoreAsync(saved, clearFirst).ConfigureAwait(true);
        if (outcome.Channels.Count > 0)
        {
            BoardSummaryText = FpgaBoardDescriptions.DescribeBoard(_client.Identity?.Firmware, outcome.Channels);
        }

        await _audit.FpgaBoardRestoredAsync(saved, outcome, CancellationToken.None).ConfigureAwait(true);
        if (outcome.Verified)
        {
            InfoMessage = (applied is not null
                    ? "Se restauró en la placa la configuración en uso (fuente, flanco y filtro de los dos canales, comprobados con CH?)."
                    : "Se restauró en la placa la configuración guardada en el disco, porque no había ninguna aplicada en esta conexión (fuente, flanco y filtro de los dos canales, comprobados con CH?).")
                + (_client.Mode == FpgaMode.Manual ? " El selector está en MANUAL: ponlo en AUTO para medir." : string.Empty);
        }
        else
        {
            ErrorMessage = "No se pudo restaurar la configuración de la placa: " + (outcome.Problem ?? "la placa no la confirmó con CH?.")
                + " Revisa el cable USB y que la placa esté encendida; si sigue igual, desconecta y vuelve a conectar el contador FPGA.";
        }
    });

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
        _cancellation = new CancellationTokenSource();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));

    private static long ChannelCount(FpgaCounts counts, int channel) => channel switch
    {
        1 => counts.Channel1,
        2 => counts.Channel2,
        3 => counts.Channel3,
        _ => counts.Channel4,
    };

    private static void AddAlarm(List<string> parts, FpgaAlarms alarms, FpgaAlarms flag, string text)
    {
        if ((alarms & flag) != 0)
        {
            parts.Add(text);
        }
    }

    // Misma regla que el cliente (COM11 y variantes como «\\.\COM11»): el puerto de la CNC ni siquiera se ofrece.
    private static bool IsForbidden(string portName) => ForbiddenSerialPorts.IsForbidden(portName);

    private static string? FirstPortName(params string?[] candidates) => candidates.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));

    private bool IsIdle() => !IsBusy;

    private bool CanConnect() => !IsBusy && SelectedPort is not null && State is InstrumentConnectionState.Disconnected or InstrumentConnectionState.Error;

    private bool CanDisconnect() => !IsBusy && State is InstrumentConnectionState.Connected or InstrumentConnectionState.Error;

    private bool CanUseDevice() => !IsBusy && IsConnected;

    private bool CanRunFilterTest() => CanUseDevice() && !IsMeasurementInProgress && _client.Mode == FpgaMode.Auto;

    // En MANUAL también se admite: los CH: se aceptan en MAN (guía §3.5) y es justo cuando puede hacer falta (QA6-002).
    private bool CanRestoreBoard() => CanUseDevice() && !IsMeasurementInProgress;

    private static bool IsVerifiedPass(FpgaFilterTestResult result) =>
        result.Status == FpgaFilterTestStatus.Completed && result.Passes && result.Restore.Verified;

    /// <summary>Mismos valores del formulario (los ppm se comparan con los 3 decimales que se muestran).</summary>
    private static bool SameFormValues(FpgaCounterSettings form, FpgaCounterSettings saved) =>
        form.Reference.FilterCycles == saved.Reference.FilterCycles
        && form.UnderTest.FilterCycles == saved.UnderTest.FilterCycles
        && form.FrequencyGateMilliseconds == saved.FrequencyGateMilliseconds
        && Math.Round(form.TimeBaseCorrectionPpm, PpmDisplayDecimals) == Math.Round(saved.TimeBaseCorrectionPpm, PpmDisplayDecimals)
        && Math.Round(form.ValidationTolerancePpm, PpmDisplayDecimals) == Math.Round(saved.ValidationTolerancePpm, PpmDisplayDecimals);

    /// <summary>Filtro que se probará en una entrada («200 ns», o «200 ns (el canal no tiene filtro guardado)»).</summary>
    private static string DescribeTestedFilter(FpgaCounterSettings settings, FpgaFilterTestInput input)
    {
        int cycles = FpgaFilterTestRunner.DefaultFilterCycles(settings, input);
        int own = input == FpgaFilterTestInput.Reference ? settings.Reference.FilterCycles : settings.UnderTest.FilterCycles;
        string duration = FpgaNoiseFilter.DescribeDuration(cycles);
        return own == cycles ? duration : duration + " (el canal no tiene filtro guardado)";
    }

    private static bool TryParseFilterTestDuration(string? text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (!DecimalText.TryParse(text, out double seconds) || seconds is < 1 or > MaxFilterTestSeconds)
        {
            return false;
        }

        duration = TimeSpan.FromSeconds(Math.Round(seconds, 3));
        return true;
    }

    private static FpgaFilterPreset PresetFor(int? cycles) =>
        FpgaNoiseFilter.Presets.FirstOrDefault(preset => cycles is not null && preset.Cycles == cycles)
        ?? FpgaNoiseFilter.Presets.First(preset => preset.IsCustom);

    /// <summary>Interpreta el filtro escrito en ns: ciclos, texto de la frecuencia máxima y error.</summary>
    private static (int? Cycles, string MaxFrequencyText, string? Error) DescribeFilterInput(string? text)
    {
        if (!FpgaNoiseFilter.TryParseNanoseconds(text, out int cycles, out string? error))
        {
            return (null, string.Empty, error);
        }

        string maxText = FpgaNoiseFilter.DescribeMaxFrequency(cycles);
        string normalized = FpgaNoiseFilter.ToNanoseconds(cycles).ToString(CultureInfo.CurrentCulture);
        string typed = (text ?? string.Empty).Trim();

        // Si el usuario escribió algo que no es múltiplo de 10 ns, se le dice qué se aplicará sin cambiarle el texto.
        if (!string.Equals(typed, normalized, StringComparison.Ordinal) && !string.Equals(typed, normalized + " ns", StringComparison.OrdinalIgnoreCase))
        {
            maxText += string.Create(CultureInfo.CurrentCulture, $" · se usará {normalized} ns");
        }

        return (cycles, maxText, null);
    }

    private FpgaCounterSettings? ValidateForm()
    {
        ErrorMessage = null;
        FpgaCounterSettings? settings = BuildSettings();
        if (settings is null)
        {
            ErrorMessage = "Revisa los números: el factor de corrección y la tolerancia admiten decimales (coma o punto); el filtro de ruido va en nanosegundos, de 0 a 2550; la ventana de frecuencia es un número entero de milisegundos.";
            return null;
        }

        FpgaSettingsValidationResult validation = FpgaCounterSettingsValidator.Validate(settings);
        WarningMessage = validation.Warnings.Count == 0 ? null : string.Join(Environment.NewLine, validation.Warnings);
        if (!validation.IsValid)
        {
            ErrorMessage = string.Join(Environment.NewLine, validation.Errors);
            return null;
        }

        return settings;
    }

    private async Task SaveAndAuditAsync(FpgaCounterSettings settings)
    {
        FpgaCounterSettings previous = _savedSettings;
        await _settingsStore.SaveAsync(settings).ConfigureAwait(true);
        _savedSettings = settings;
        NotifySavedSettingsChanged();

        // Cambiar los ppm cambia todos los tiempos del FPGA: queda en la auditoría con el valor anterior y el nuevo.
        await _audit.FpgaSettingsChangedAsync(previous, settings).ConfigureAwait(true);
    }

    private async Task RunAsync(string busyText, Func<CancellationToken, Task> action)
    {
        ErrorMessage = null;
        IsBusy = true;
        BusyText = busyText;
        try
        {
            await action(_cancellation.Token).ConfigureAwait(true);
        }
        catch (InstrumentException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (OperationCanceledException)
        {
            InfoMessage = "Operación cancelada.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSettingsFailed(ex);
            ErrorMessage = "No se pudo guardar la configuración en el disco. Inténtalo de nuevo.";
        }
        finally
        {
            // Se sincroniza ANTES de quitar «ocupado»: el cambio de estado de la propia operación no debe pisar el
            // mensaje que esa operación acaba de escribir (ver OnStateChanged).
            SyncFromClient();
            IsBusy = false;
            BusyText = null;
        }
    }

    /// <summary>Indicación coherente con el estado (QA4-006), o <c>null</c> si no hay nada que indicar.</summary>
    /// <param name="state">Estado de la conexión.</param>
    /// <returns>Texto para <see cref="InfoMessage"/> o <c>null</c>.</returns>
    private string? DescribeStateHint(InstrumentConnectionState state) => state switch
    {
        InstrumentConnectionState.Disconnected => DisconnectedHint,
        InstrumentConnectionState.Connected => _client.PortName is { } port
            ? $"Conectado en {port}. Para cambiar de puerto, primero pulsa «Desconectar»."
            : "Conectado. Para cambiar de puerto, primero pulsa «Desconectar».",

        // En error lo explica ErrorMessage; mientras conecta, el indicador de progreso.
        _ => null,
    };

    // Un cambio de estado que no viene de una operación del panel (p. ej. se pierde el USB o se conecta desde otro
    // sitio) deja obsoleto el mensaje anterior («Conectado a …», «Elige el puerto…»): se sustituye (QA4-006).
    partial void OnStateChanged(InstrumentConnectionState value)
    {
        if (!IsBusy)
        {
            InfoMessage = DescribeStateHint(value);
        }
    }

    private void LoadSettings(FpgaCounterSettings settings)
    {
        CorrectionPpmText = settings.TimeBaseCorrectionPpm.ToString("0.###", CultureInfo.CurrentCulture);
        ToleranceText = settings.ValidationTolerancePpm.ToString("0.###", CultureInfo.CurrentCulture);
        ReferenceFilterNs = FpgaNoiseFilter.ToNanoseconds(Math.Clamp(settings.Reference.FilterCycles, 0, FpgaNoiseFilter.MaxCycles)).ToString(CultureInfo.CurrentCulture);
        UnderTestFilterNs = FpgaNoiseFilter.ToNanoseconds(Math.Clamp(settings.UnderTest.FilterCycles, 0, FpgaNoiseFilter.MaxCycles)).ToString(CultureInfo.CurrentCulture);
        FrequencyGateText = settings.FrequencyGateMilliseconds.ToString(CultureInfo.CurrentCulture);
    }

    private void SyncFromClient()
    {
        State = _client.State;
        IdentityText = _client.Identity is { } identity ? $"{identity.Manufacturer} {identity.Model} · {identity.SerialNumber} · {identity.Firmware}" : string.Empty;
        ModeText = _client.Mode switch
        {
            FpgaMode.Auto => "AUTO",
            FpgaMode.Manual => "MANUAL: ponlo en AUTO para medir",
            _ => IsConnected ? "Desconocido" : string.Empty,
        };
        AlarmsText = IsConnected ? DescribeAlarms(_client.Alarms) : string.Empty;
        if (State == InstrumentConnectionState.Error && !string.IsNullOrEmpty(_client.LastError) && string.IsNullOrEmpty(ErrorMessage))
        {
            ErrorMessage = _client.LastError;
        }

        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(HasAlarms));

        // El modo AUTO/MAN llega por !MODO: habilita o no «Probar filtro».
        RunFilterTestCommand.NotifyCanExecuteChanged();
        RestoreBoardCommand.NotifyCanExecuteChanged();

        // Al conectar o desconectar cambia la configuración aplicada, que es la que se prueba.
        OnPropertyChanged(nameof(FilterTestTargetText));
    }

    private void NotifySavedSettingsChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedSettings));
        OnPropertyChanged(nameof(FilterTestTargetText));
    }

    /// <summary>Al abrir el panel, el último resultado de «Probar filtro» de la sesión (QA6-004).</summary>
    private void ShowLastFilterTest()
    {
        if (_filterTestHistory?.Last is not { } last)
        {
            return;
        }

        string time = _filterTestHistory.RecordedAt is { } at ? at.ToString("HH:mm", CultureInfo.CurrentCulture) : string.Empty;
        FilterTestPasses = IsVerifiedPass(last);
        FilterTestResultText = string.Create(CultureInfo.CurrentCulture, $"Última prueba ({time}): {last.Describe()}");
    }

    partial void OnReferenceFilterNsChanged(string value) => ApplyFilterNs(value, isReference: true);

    partial void OnUnderTestFilterNsChanged(string value) => ApplyFilterNs(value, isReference: false);

    partial void OnReferenceFilterTextChanged(string value) => ApplyLegacyFilterCycles(value, isReference: true);

    partial void OnUnderTestFilterTextChanged(string value) => ApplyLegacyFilterCycles(value, isReference: false);

    partial void OnSelectedReferenceFilterPresetChanged(FpgaFilterPreset? value) => ApplyPreset(value, isReference: true);

    partial void OnSelectedUnderTestFilterPresetChanged(FpgaFilterPreset? value) => ApplyPreset(value, isReference: false);

    /// <summary>El valor en ns manda: actualiza la opción de la lista, la frecuencia máxima, el error y el texto en ciclos.</summary>
    private void ApplyFilterNs(string value, bool isReference)
    {
        if (_syncingFilter)
        {
            return;
        }

        _syncingFilter = true;
        try
        {
            (int? cycles, string maxText, string? error) = DescribeFilterInput(value);
            FpgaFilterPreset preset = PresetFor(cycles);
            string cyclesText = cycles?.ToString(CultureInfo.CurrentCulture) ?? value;
            if (isReference)
            {
                SelectedReferenceFilterPreset = preset;
                ReferenceMaxFrequencyText = maxText;
                ReferenceFilterError = error;
                ReferenceFilterText = cyclesText;
            }
            else
            {
                SelectedUnderTestFilterPreset = preset;
                UnderTestMaxFrequencyText = maxText;
                UnderTestFilterError = error;
                UnderTestFilterText = cyclesText;
            }
        }
        finally
        {
            _syncingFilter = false;
        }
    }

    /// <summary>La vista anterior escribe ciclos de 10 ns: se pasan a ns (un texto no numérico se deja tal cual para que dé error).</summary>
    private void ApplyLegacyFilterCycles(string value, bool isReference)
    {
        if (_syncingFilter)
        {
            return;
        }

        string ns = int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out int cycles)
            ? ((long)cycles * FpgaNoiseFilter.CycleNanoseconds).ToString(CultureInfo.CurrentCulture)
            : value;
        if (isReference)
        {
            ReferenceFilterNs = ns;
        }
        else
        {
            UnderTestFilterNs = ns;
        }
    }

    /// <summary>Elegir una opción de la lista escribe su valor en ns; «Personalizado» deja el valor actual para editarlo.</summary>
    private void ApplyPreset(FpgaFilterPreset? preset, bool isReference)
    {
        if (_syncingFilter || preset?.Cycles is not { } cycles)
        {
            return;
        }

        string ns = FpgaNoiseFilter.ToNanoseconds(cycles).ToString(CultureInfo.CurrentCulture);
        if (isReference)
        {
            ReferenceFilterNs = ns;
        }
        else
        {
            UnderTestFilterNs = ns;
        }
    }

    /// <summary>Lee <c>CH?</c> de los dos canales y arma <see cref="BoardSummaryText"/>; un fallo no interrumpe la operación.</summary>
    private async Task RefreshBoardSummaryAsync(CancellationToken token)
    {
        FpgaCounterSettings settings = _client.AppliedSettings ?? _savedSettings;
        try
        {
            FpgaChannelSettings? reference = await _client.ReadChannelAsync(settings.Reference.Channel, token).ConfigureAwait(true);
            FpgaChannelSettings? underTest = await _client.ReadChannelAsync(settings.UnderTest.Channel, token).ConfigureAwait(true);
            List<FpgaChannelSettings> channels = new[] { reference, underTest }.OfType<FpgaChannelSettings>().ToList();
            BoardSummaryText = channels.Count == 0 ? null : FpgaBoardDescriptions.DescribeBoard(_client.Identity?.Firmware, channels);
        }
        catch (InstrumentException ex)
        {
            LogBoardReadFailed(ex);
            BoardSummaryText = "No se pudo leer la configuración de la placa (CH?).";
        }
    }

    /// <summary>
    /// Mide la frecuencia de los dos canales (<c>FREQ?</c>) y actualiza el aviso de límite del filtro. Justo después de
    /// cambiar el filtro la placa descarta la ventana en curso y puede responder NAN: entonces no se avisa (se vuelve a
    /// comprobar con la lectura de prueba y con cada fila medida).
    /// </summary>
    private async Task CheckFilterLimitAsync(CancellationToken token)
    {
        FpgaCounterSettings? settings = _client.AppliedSettings;
        if (settings is null)
        {
            return;
        }

        try
        {
            FpgaFrequency? reference = await _client.MeasureFrequencyAsync(settings.Reference.Channel, token).ConfigureAwait(true);
            FpgaFrequency? underTest = await _client.MeasureFrequencyAsync(settings.UnderTest.Channel, token).ConfigureAwait(true);
            _lastReferenceHz = reference?.Hz;
            _lastUnderTestHz = underTest?.Hz;
        }
        catch (InstrumentException ex)
        {
            LogBoardReadFailed(ex);
            return;
        }

        ReportFilterLimit(settings);
    }

    private void ReportFilterLimit(FpgaCounterSettings settings) =>
        FilterLimitWarningText = _filterLimitMonitor?.Report(settings, _lastReferenceHz, _lastUnderTestHz)
            ?? FpgaBoardDescriptions.DescribeFilterLimits(settings, _lastReferenceHz, _lastUnderTestHz);

    private void OnFilterLimitChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (!_disposed && _filterLimitMonitor is not null)
        {
            FilterLimitWarningText = _filterLimitMonitor.WarningText;
        }
    });

    private void OnClientStateChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            SyncFromClient();
        }
    });

    private void OnCommandLogged(object? sender, ScpiLogEntry entry) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        string arrow = entry.Direction switch
        {
            ScpiDirection.Sent => "→",
            ScpiDirection.Received => "←",
            ScpiDirection.Error => "✕",
            _ => "·",
        };
        Log.Insert(0, string.Create(CultureInfo.InvariantCulture, $"{entry.Timestamp:HH:mm:ss.fff}  {arrow} {entry.Text}"));
        while (Log.Count > MaxLogLines)
        {
            Log.RemoveAt(Log.Count - 1);
        }
    });

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer o guardar fpga.json.")]
    private partial void LogSettingsFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer el estado de los canales o la frecuencia del contador FPGA.")]
    private partial void LogBoardReadFailed(Exception exception);
}
