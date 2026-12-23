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
/// Panel «Conexión contador FPGA»: buscar el puerto serie (FT232RL), conectar, ver modo AUTO/MAN y alarmas, cambiar el
/// filtro de los canales, la ventana de frecuencia, el factor de corrección de la base de tiempo [ppm] y la tolerancia de la
/// validación, y hacer una lectura de prueba de 1 s. La conexión vive en <see cref="IFpgaCounterClient"/> (singleton): cerrar
/// el panel no desconecta el contador. El puerto de la CNC (<see cref="ForbiddenSerialPorts"/>) nunca se ofrece ni se abre.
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

    private readonly IFpgaCounterClient _client;
    private readonly IFpgaCounterSettingsStore _settingsStore;
    private readonly IInstrumentSettingsAudit _audit;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<FpgaConnectionViewModel> _logger;
    private CancellationTokenSource _cancellation = new();
    private FpgaCounterSettings _savedSettings = FpgaCounterSettings.Default;
    private bool _disposed;

    /// <summary>Puerto elegido.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private SerialPortCandidate? _selectedPort;

    /// <summary>Estado de la conexión.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsConnected))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(TestReadCommand), nameof(ClearAlarmsCommand), nameof(ReadStatusCommand))]
    private InstrumentConnectionState _state;

    /// <summary>Operación en curso.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(RefreshPortsCommand), nameof(ConnectCommand), nameof(DisconnectCommand), nameof(TestReadCommand), nameof(ClearAlarmsCommand),
        nameof(ReadStatusCommand), nameof(SaveSettingsCommand), nameof(CancelCommand))]
    private bool _isBusy;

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
    private string _correctionPpmText = string.Empty;

    /// <summary>Tolerancia de la validación FPGA frente al FCA3100 [ppm] (texto).</summary>
    [ObservableProperty]
    private string _toleranceText = string.Empty;

    /// <summary>Filtro antirrebote del canal del patrón [ciclos de 10 ns] (texto).</summary>
    [ObservableProperty]
    private string _referenceFilterText = string.Empty;

    /// <summary>Filtro antirrebote del canal del IBP [ciclos de 10 ns] (texto).</summary>
    [ObservableProperty]
    private string _underTestFilterText = string.Empty;

    /// <summary>Ventana de la medida de frecuencia [ms] (texto).</summary>
    [ObservableProperty]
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
    public FpgaConnectionViewModel(
        IFpgaCounterClient client,
        IFpgaCounterSettingsStore settingsStore,
        IInstrumentSettingsAudit audit,
        IUiDispatcher dispatcher,
        ILogger<FpgaConnectionViewModel> logger)
    {
        _client = client;
        _settingsStore = settingsStore;
        _audit = audit;
        _dispatcher = dispatcher;
        _logger = logger;
        _client.StateChanged += OnClientStateChanged;
        _client.CommandLogged += OnCommandLogged;
        LoadSettings(FpgaCounterSettings.Default);
        SyncFromClient();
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
            & int.TryParse(ReferenceFilterText, NumberStyles.Integer, CultureInfo.CurrentCulture, out int referenceFilter)
            & int.TryParse(UnderTestFilterText, NumberStyles.Integer, CultureInfo.CurrentCulture, out int underTestFilter)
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
        });
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private Task DisconnectAsync() => RunAsync("Desconectando…", async token =>
    {
        await _client.DisconnectAsync(token).ConfigureAwait(true);
        TestResultText = null;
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

    private FpgaCounterSettings? ValidateForm()
    {
        ErrorMessage = null;
        FpgaCounterSettings? settings = BuildSettings();
        if (settings is null)
        {
            ErrorMessage = "Revisa los números: el factor de corrección y la tolerancia admiten decimales (coma o punto); el filtro y la ventana de frecuencia son números enteros.";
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
        ReferenceFilterText = settings.Reference.FilterCycles.ToString(CultureInfo.CurrentCulture);
        UnderTestFilterText = settings.UnderTest.FilterCycles.ToString(CultureInfo.CurrentCulture);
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
    }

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
}
