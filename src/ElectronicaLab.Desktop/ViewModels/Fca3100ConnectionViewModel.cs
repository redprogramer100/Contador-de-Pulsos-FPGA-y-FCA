using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Panel "Conexión FCA3100": buscar el equipo por VISA, conectar, configurar las entradas A (patrón) y B (IBP), armar en
/// conteo o frecuencia y hacer una lectura de prueba. La conexión vive en <see cref="IFca3100Client"/> (singleton): cerrar
/// el panel no desconecta el equipo.
/// </summary>
public sealed partial class Fca3100ConnectionViewModel : ObservableObject, IDialogViewModel, IDisposable
{
    /// <summary>Líneas máximas del registro de comandos.</summary>
    public const int MaxLogLines = 200;

    private readonly IFca3100Client _client;
    private readonly IFca3100SettingsStore _settingsStore;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<Fca3100ConnectionViewModel> _logger;
    private CancellationTokenSource _cancellation = new();
    private bool _disposed;

    /// <summary>
    /// Recurso VISA elegido de la lista de «Buscar» (<see cref="Resources"/>). Solo se puede conectar a un recurso que pase
    /// <see cref="VisaResourcePolicy"/> (USB ::INSTR): nunca a un puerto serie como COM11, la CNC (QA4-001).
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private string _resourceName = string.Empty;

    /// <summary>
    /// <c>true</c> mientras el asistente mide (lo fija la página de adquisición). Bloquea Buscar, Conectar, Desconectar,
    /// Aplicar y armar, Lectura de prueba y Restaurar: cualquiera de ellos estropearía la fila en curso (QA4-002).
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ApplyAndArmCommand), nameof(TestReadCommand), nameof(RestoreDefaultsCommand))]
    private bool _isMeasurementInProgress;

    /// <summary>Estado de la conexión.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsConnected), nameof(IsArmed))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ApplyAndArmCommand), nameof(TestReadCommand))]
    private InstrumentConnectionState _state;

    /// <summary>Operación en curso.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ApplyAndArmCommand), nameof(TestReadCommand), nameof(CancelCommand), nameof(RestoreDefaultsCommand))]
    private bool _isBusy;

    /// <summary>Qué se está haciendo (texto del indicador de progreso).</summary>
    [ObservableProperty]
    private string? _busyText;

    /// <summary>Identidad del equipo (o <c>null</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdentity))]
    private InstrumentIdentity? _identity;

    /// <summary>Modo de armado.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFrequencyMode))]
    private Fca3100Mode _mode;

    /// <summary>Canal medido en frecuencia.</summary>
    [ObservableProperty]
    private CounterInput _frequencyInput;

    /// <summary>Apertura en segundos (texto con coma o punto).</summary>
    [ObservableProperty]
    private string _apertureText = string.Empty;

    /// <summary>Mensaje informativo (o <c>null</c>).</summary>
    [ObservableProperty]
    private string? _infoMessage;

    /// <summary>Mensaje de error (o <c>null</c>).</summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>Advertencias de la configuración (o <c>null</c>).</summary>
    [ObservableProperty]
    private string? _warningMessage;

    /// <summary>Resultado de la última lectura de prueba (o <c>null</c>).</summary>
    [ObservableProperty]
    private string? _testResultText;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="client">Cliente del FCA3100.</param>
    /// <param name="settingsStore">Configuración guardada.</param>
    /// <param name="dispatcher">Hilo de UI (los eventos del cliente llegan desde hilos de fondo).</param>
    /// <param name="logger">Log técnico.</param>
    public Fca3100ConnectionViewModel(IFca3100Client client, IFca3100SettingsStore settingsStore, IUiDispatcher dispatcher, ILogger<Fca3100ConnectionViewModel> logger)
    {
        _client = client;
        _settingsStore = settingsStore;
        _dispatcher = dispatcher;
        _logger = logger;
        ChannelA = new ChannelSettingsViewModel(CounterInput.A, Fca3100Settings.Default.ChannelA);
        ChannelB = new ChannelSettingsViewModel(CounterInput.B, Fca3100Settings.Default.ChannelB);
        LoadSettings(Fca3100Settings.Default);
        _client.StateChanged += OnClientStateChanged;
        _client.CommandLogged += OnCommandLogged;
        SyncFromClient();
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Recursos VISA encontrados.</summary>
    public ObservableCollection<string> Resources { get; } = [];

    /// <summary>Últimos comandos y respuestas (el más reciente primero).</summary>
    public ObservableCollection<string> LogLines { get; } = [];

    /// <summary>Entrada A.</summary>
    public ChannelSettingsViewModel ChannelA { get; }

    /// <summary>Entrada B.</summary>
    public ChannelSettingsViewModel ChannelB { get; }

    /// <summary><c>true</c> si se usa el simulador SCPI (rótulo "MODO SIMULACIÓN").</summary>
    public bool IsSimulated => _client.IsSimulated;

    /// <summary><c>true</c> si hay identidad leída.</summary>
    public bool HasIdentity => Identity is not null;

    /// <summary><c>true</c> con sesión abierta.</summary>
    public bool IsConnected => State is InstrumentConnectionState.Connected or InstrumentConnectionState.Armed
        || (State == InstrumentConnectionState.Error && !string.IsNullOrEmpty(_client.ResourceName));

    /// <summary><c>true</c> si el equipo quedó armado.</summary>
    public bool IsArmed => State == InstrumentConnectionState.Armed;

    /// <summary><c>true</c> en modo frecuencia (muestra canal y apertura).</summary>
    public bool IsFrequencyMode => Mode == Fca3100Mode.Frequency;

    /// <summary>Estado en lenguaje del usuario.</summary>
    public string StateText => State switch
    {
        InstrumentConnectionState.Disconnected => "Desconectado",
        InstrumentConnectionState.Connecting => "Conectando…",
        InstrumentConnectionState.Connected => "Conectado (sin armar)",
        InstrumentConnectionState.Armed => _client.ArmedSettings?.Mode == Fca3100Mode.Frequency
            ? "Armado · Frecuencia"
            : "Armado · Conteo A+B (compuerta cerrada)",
        InstrumentConnectionState.Error => "Error",
        _ => string.Empty,
    };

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

    /// <summary>Configuración actual del formulario.</summary>
    /// <returns>Configuración (sin validar).</returns>
    internal Fca3100Settings BuildSettings() => new(
        ChannelA.ToSettings(),
        ChannelB.ToSettings(),
        Mode,
        FrequencyInput,
        ChannelSettingsViewModel.ParseNumber(ApertureText),
        string.IsNullOrWhiteSpace(ResourceName) ? null : ResourceName.Trim());

    [RelayCommand]
    private async Task LoadAsync()
    {
        Fca3100Settings settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
        LoadSettings(settings);

        // El almacén ya descarta un LastResource no permitido; se comprueba otra vez por si llega de otra implementación.
        if (string.IsNullOrEmpty(_client.ResourceName) && VisaResourcePolicy.IsAllowed(settings.LastResource))
        {
            ResourceName = settings.LastResource!;
            OfferResource(ResourceName);
        }

        SyncFromClient();
        if (State == InstrumentConnectionState.Disconnected)
        {
            InfoMessage = "Conecta el FCA3100 por USB, enciéndelo y pulsa «Buscar».";
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task SearchAsync() => RunAsync("Buscando instrumentos…", async token =>
    {
        // La lista (no editable) solo ofrece recursos USB ::INSTR: un ASRL/COM nunca aparece aunque VISA lo devuelva.
        List<string> found = (await _client.FindInstrumentsAsync(token).ConfigureAwait(true)).Where(VisaResourcePolicy.IsAllowed).ToList();

        // Al vaciar la lista, la ComboBox enlazada pone la selección a null: se recuerda la elegida antes de buscar.
        string? previous = ResourceName;
        Resources.Clear();
        foreach (string resource in found)
        {
            Resources.Add(resource);
        }

        if (found.Count == 0)
        {
            InfoMessage = "No se encontró ningún instrumento Tektronix por USB. Revisa el cable, que el equipo esté encendido y que Windows lo reconozca (Administrador de dispositivos → USB Test and Measurement Device).";
        }
        else
        {
            ResourceName = previous is not null && found.Contains(previous, StringComparer.OrdinalIgnoreCase)
                ? found.First(resource => string.Equals(resource, previous, StringComparison.OrdinalIgnoreCase))
                : found[0];

            InfoMessage = found.Count == 1 ? "Se encontró 1 instrumento. Pulsa «Conectar»." : $"Se encontraron {found.Count} instrumentos. Elige uno y pulsa «Conectar».";
        }
    });

    [RelayCommand]
    private void SelectResource(string? resource)
    {
        if (VisaResourcePolicy.IsAllowed(resource))
        {
            ResourceName = resource!;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync() => RunAsync("Conectando…", async token =>
    {
        InstrumentIdentity identity = await _client.ConnectAsync(ResourceName, token).ConfigureAwait(true);
        InfoMessage = $"Conectado a {identity.Manufacturer} {identity.Model}. Revisa la configuración y pulsa «Aplicar configuración y armar».";
        await SaveAsync().ConfigureAwait(true);
    });

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private Task DisconnectAsync() => RunAsync("Desconectando…", async token =>
    {
        await _client.DisconnectAsync(token).ConfigureAwait(true);
        TestResultText = null;
        InfoMessage = "Equipo desconectado. El panel frontal del FCA3100 vuelve a estar disponible.";
    });

    [RelayCommand(CanExecute = nameof(CanArm))]
    private Task ApplyAndArmAsync()
    {
        Fca3100Settings settings = BuildSettings();
        Fca3100ValidationResult validation = Fca3100SettingsValidator.Validate(settings);
        WarningMessage = validation.Warnings.Count == 0 ? null : string.Join(Environment.NewLine, validation.Warnings);
        if (!validation.IsValid)
        {
            ErrorMessage = string.Join(Environment.NewLine, validation.Errors);
            return Task.CompletedTask;
        }

        return RunAsync("Aplicando configuración…", async token =>
        {
            await _client.ArmAsync(settings, token).ConfigureAwait(true);
            TestResultText = null;
            InfoMessage = settings.Mode == Fca3100Mode.Totalize
                ? "Listo para contar: A y B en totalizado continuo con la compuerta cerrada (registros en cero)."
                : string.Create(CultureInfo.CurrentCulture, $"Listo para medir la frecuencia del canal {settings.FrequencyInput} con apertura de {settings.ApertureSeconds:0.######} s.");
            await SaveAsync().ConfigureAwait(true);
        });
    }

    [RelayCommand(CanExecute = nameof(CanTestRead))]
    private Task TestReadAsync() => RunAsync("Lectura de prueba…", async token =>
    {
        Fca3100TestReading reading = await _client.TestReadAsync(token).ConfigureAwait(true);
        TestResultText = DescribeReading(reading);
    });

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
        _cancellation = new CancellationTokenSource();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void RestoreDefaults()
    {
        LoadSettings(Fca3100Settings.Default with { LastResource = ResourceName });
        WarningMessage = null;
        ErrorMessage = null;
        InfoMessage = "Se restauró la configuración por defecto para señales de 0–5 V. Pulsa «Aplicar configuración y armar» para enviarla y guardarla.";
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));

    /// <summary>Texto de la lectura de prueba (cultura de la app).</summary>
    /// <param name="reading">Lectura.</param>
    /// <returns>Texto.</returns>
    internal static string DescribeReading(Fca3100TestReading reading) => reading.Mode == Fca3100Mode.Totalize
        ? string.Create(CultureInfo.CurrentCulture, $"Conteo en {reading.Duration.TotalSeconds:0.###} s → A: {reading.PulsesA:N0} pulsos · B: {reading.PulsesB:N0} pulsos")
        : string.Create(CultureInfo.CurrentCulture, $"Frecuencia del canal {reading.FrequencyInput}: {reading.FrequencyHz:#,##0.######} Hz");

    private bool IsIdle() => !IsBusy && !IsMeasurementInProgress;

    private bool CanConnect() => IsIdle() && VisaResourcePolicy.IsAllowed(ResourceName) && State is InstrumentConnectionState.Disconnected or InstrumentConnectionState.Error;

    private bool CanDisconnect() => IsIdle() && IsConnected;

    private bool CanArm() => IsIdle() && IsConnected;

    private bool CanTestRead() => IsIdle() && State == InstrumentConnectionState.Armed;

    // La lista no es editable: el recurso restaurado (o el de la conexión actual) se añade para que se vea seleccionado.
    private void OfferResource(string resource)
    {
        if (VisaResourcePolicy.IsAllowed(resource) && !Resources.Contains(resource, StringComparer.OrdinalIgnoreCase))
        {
            Resources.Add(resource);
        }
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
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(ex);
            ErrorMessage = "No se pudo guardar la configuración en el disco. El equipo sí quedó configurado.";
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
            SyncFromClient();
        }
    }

    private async Task SaveAsync()
    {
        Fca3100Settings settings = BuildSettings();
        if (Fca3100SettingsValidator.Validate(settings).IsValid)
        {
            await _settingsStore.SaveAsync(settings).ConfigureAwait(true);
        }
    }

    private void LoadSettings(Fca3100Settings settings)
    {
        ChannelA.Load(settings.ChannelA);
        ChannelB.Load(settings.ChannelB);
        Mode = settings.Mode;
        FrequencyInput = settings.FrequencyInput;
        ApertureText = settings.ApertureSeconds.ToString("0.######", CultureInfo.CurrentCulture);
    }

    private void SyncFromClient()
    {
        State = _client.State;
        Identity = _client.Identity;
        if (!string.IsNullOrEmpty(_client.ResourceName))
        {
            ResourceName = _client.ResourceName;
            OfferResource(ResourceName);
        }

        if (State == InstrumentConnectionState.Error && !string.IsNullOrEmpty(_client.LastError) && string.IsNullOrEmpty(ErrorMessage))
        {
            ErrorMessage = _client.LastError;
        }

        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(StateText));
        DisconnectCommand.NotifyCanExecuteChanged();
        ApplyAndArmCommand.NotifyCanExecuteChanged();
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
        // Lo más reciente arriba: siempre visible sin desplazar.
        LogLines.Insert(0, string.Create(CultureInfo.InvariantCulture, $"{entry.Timestamp:HH:mm:ss.fff}  {arrow} {entry.Text}"));
        while (LogLines.Count > MaxLogLines)
        {
            LogLines.RemoveAt(LogLines.Count - 1);
        }
    });

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo guardar fca3100.json.")]
    private partial void LogSaveFailed(Exception exception);
}
