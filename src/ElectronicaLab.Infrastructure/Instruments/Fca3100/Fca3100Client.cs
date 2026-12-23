using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Infrastructure.Instruments.Visa;
using ElectronicaLab.Infrastructure.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Infrastructure.Instruments.Fca3100;

/// <summary>
/// Cliente SCPI del FCA3100 sobre <see cref="IScpiTransport"/>. Una sola operación a la vez (semáforo); las llamadas
/// VISA, que bloquean, se ejecutan fuera del hilo de UI. Ante un fallo de comunicación cierra la sesión y pasa a
/// <see cref="InstrumentConnectionState.Error"/> (nunca deja un estado "armado" falso); reconectar = volver a conectar.
/// También implementa <see cref="IFca3100GateControl"/> (ADR 0012): la apertura partida en preparar (lo lento) y abrir
/// con un solo <c>TOT:GATE ON</c>, para arrancar a la vez que el contador FPGA. <see cref="OpenGateAsync"/> envía
/// exactamente los mismos comandos que las dos fases seguidas.
/// </summary>
public sealed partial class Fca3100Client : IFca3100Client, IFca3100GateControl
{
    private const int MaxErrorQueueReads = 32;
    private const int MaxLoggedResponseLength = 120;

    private readonly IScpiTransportFactory _factory;
    private readonly Fca3100Options _options;
    private readonly TimeProvider _timeProvider;
    private readonly IAuditLog _auditLog;
    private readonly ISessionService _sessionService;
    private readonly ILogger<Fca3100Client> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IScpiTransport? _transport;
    private bool _disposed;
    private bool _gateOpen;
    private bool _gatePrepared;
    private long _gateOpenedTimestamp;

    /// <summary>Crea el cliente.</summary>
    /// <param name="factory">VISA real o simulador.</param>
    /// <param name="options">Tiempos e intentos.</param>
    /// <param name="timeProvider">Reloj (esperas de reintento y compuerta).</param>
    /// <param name="auditLog">Auditoría de conexión y desconexión.</param>
    /// <param name="sessionService">Usuario que conecta.</param>
    /// <param name="logger">Log técnico (comandos enviados; no hay datos sensibles en SCPI).</param>
    public Fca3100Client(
        IScpiTransportFactory factory,
        IOptions<Fca3100Options> options,
        TimeProvider timeProvider,
        IAuditLog auditLog,
        ISessionService sessionService,
        ILogger<Fca3100Client> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _factory = factory;
        _options = options.Value;
        _timeProvider = timeProvider;
        _auditLog = auditLog;
        _sessionService = sessionService;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler? StateChanged;

    /// <inheritdoc />
    public event EventHandler<ScpiLogEntry>? CommandLogged;

    /// <inheritdoc />
    public InstrumentConnectionState State { get; private set; }

    /// <inheritdoc />
    public InstrumentIdentity? Identity { get; private set; }

    /// <inheritdoc />
    public string? ResourceName { get; private set; }

    /// <inheritdoc />
    public Fca3100Settings? ArmedSettings { get; private set; }

    /// <inheritdoc />
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public bool IsSimulated => _factory.IsSimulated;

    private TimeSpan BaseTimeout => TimeSpan.FromMilliseconds(_options.TimeoutMilliseconds);

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> FindInstrumentsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Note(ScpiDirection.Info, "Buscando instrumentos VISA (" + Fca3100Scpi.UsbSearchExpression + ")…");
            IReadOnlyList<string> all = await Task.Run(() => _factory.FindResources(Fca3100Scpi.UsbSearchExpression), cancellationToken).ConfigureAwait(false);
            List<string> tektronix = all.Where(VisaResourcePolicy.IsAllowed).Where(Fca3100Scpi.IsTektronixUsb).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Note(ScpiDirection.Info, $"{tektronix.Count} instrumento(s) Tektronix de {all.Count} recurso(s) USB.");
            return tektronix;
        }
        catch (InstrumentException ex)
        {
            Note(ScpiDirection.Error, ex.Message);
            LogFailure(ex.Kind, ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<InstrumentIdentity> ConnectAsync(string resourceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        // Primera barrera antes de tocar VISA (QA4-001): solo recursos USB ::INSTR; COM11/ASRL11 (CNC) nunca llegan a viOpen.
        // Se valida el texto tal cual, sin recortar: un recurso con espacios se rechaza.
        if (!VisaResourcePolicy.IsAllowed(resourceName))
        {
            Note(ScpiDirection.Error, VisaResourcePolicy.Message);
            LogResourceRejected();
            throw new InstrumentException(InstrumentErrorKind.InvalidState, VisaResourcePolicy.Message);
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CloseTransport();
            ArmedSettings = null;
            Identity = null;
            LastError = null;
            SetState(InstrumentConnectionState.Connecting);
            for (int attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IScpiTransport? transport = null;
                try
                {
                    Note(ScpiDirection.Info, $"Abriendo {resourceName} (intento {attempt} de {_options.ConnectAttempts})…");
                    (transport, InstrumentIdentity identity) = await Task.Run(
                        () =>
                        {
                            IScpiTransport opened = _factory.Open(resourceName, BaseTimeout);
                            try
                            {
                                Send(opened, "*CLS");
                                return (opened, InstrumentIdentity.Parse(Query(opened, "*IDN?")));
                            }
                            catch
                            {
                                opened.Dispose();
                                throw;
                            }
                        },
                        cancellationToken).ConfigureAwait(false);

                    _transport = transport;
                    ResourceName = resourceName;
                    Identity = identity;
                    if (!identity.Model.Contains("CA3", StringComparison.OrdinalIgnoreCase))
                    {
                        Note(ScpiDirection.Error, $"Aviso: el equipo se identifica como «{identity.Model}», no como FCA3000/FCA3100.");
                    }

                    SetState(InstrumentConnectionState.Connected);
                    LogConnected(identity.Model, identity.SerialNumber, resourceName);
                    await AuditAsync(AuditEventType.InstrumentConnected, identity, resourceName).ConfigureAwait(false);
                    return identity;
                }
                catch (InstrumentException ex) when (IsTransient(ex) && attempt < _options.ConnectAttempts)
                {
                    transport?.Dispose();
                    Note(ScpiDirection.Error, ex.Message);
                    TimeSpan delay = TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt - 1));
                    await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (InstrumentException ex)
        {
            Fail(ex);
            throw;
        }
        catch (OperationCanceledException)
        {
            CloseTransport();
            Note(ScpiDirection.Info, "Conexión cancelada.");
            SetState(InstrumentConnectionState.Disconnected);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_transport is null)
            {
                if (State != InstrumentConnectionState.Disconnected)
                {
                    SetState(InstrumentConnectionState.Disconnected);
                }

                return;
            }

            InstrumentIdentity? identity = Identity;
            string? resource = ResourceName;
            await Task.Run(CloseGateAndTransport, CancellationToken.None).ConfigureAwait(false);
            ArmedSettings = null;
            Identity = null;
            LastError = null;
            Note(ScpiDirection.Info, "Desconectado.");
            SetState(InstrumentConnectionState.Disconnected);
            LogDisconnected(resource ?? string.Empty);
            if (identity is not null && resource is not null)
            {
                await AuditAsync(AuditEventType.InstrumentDisconnected, identity, resource).ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ArmAsync(Fca3100Settings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Fca3100ValidationResult validation = Fca3100SettingsValidator.Validate(settings);
        if (!validation.IsValid)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, string.Join(" ", validation.Errors));
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IScpiTransport transport = RequireTransport();
            _gatePrepared = false;
            await Task.Run(() => ApplyAndArm(transport, settings, cancellationToken), cancellationToken).ConfigureAwait(false);
            _gateOpen = false;
            ArmedSettings = settings;
            LastError = null;
            SetState(InstrumentConnectionState.Armed);
            LogArmed(settings.Mode);
        }
        catch (InstrumentException ex)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Fca3100TestReading> TestReadAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IScpiTransport transport = RequireTransport();
            if (State != InstrumentConnectionState.Armed || ArmedSettings is null)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidState, "Primero aplica la configuración y arma el equipo.");
            }

            Fca3100Settings settings = ArmedSettings;
            _gatePrepared = false;
            return settings.Mode == Fca3100Mode.Totalize
                ? await TestTotalizeAsync(transport, settings, cancellationToken).ConfigureAwait(false)
                : await Task.Run(() => TestFrequency(transport, settings), cancellationToken).ConfigureAwait(false);
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task OpenGateAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (IScpiTransport transport, Fca3100Settings armed) = RequireArmed();
            if (_gateOpen)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidState, "La compuerta de conteo ya está abierta.");
            }

            // Volver a armar en conteo deja los registros a cero aunque el equipo estuviera en frecuencia.
            Fca3100Settings totalize = armed with { Mode = Fca3100Mode.Totalize };
            _gatePrepared = false;
            await Task.Run(
                () =>
                {
                    ApplyAndArm(transport, totalize, cancellationToken);
                    Send(transport, "TOT:GATE ON");
                },
                cancellationToken).ConfigureAwait(false);
            _gateOpenedTimestamp = _timeProvider.GetTimestamp();
            _gateOpen = true;
            ArmedSettings = totalize;
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task PrepareGateAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (IScpiTransport transport, Fca3100Settings armed) = RequireArmed();
            if (_gateOpen)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidState, "La compuerta de conteo ya está abierta.");
            }

            // Lo mismo que la primera mitad de OpenGateAsync: conteo A+B con los registros a cero y la compuerta cerrada.
            Fca3100Settings totalize = armed with { Mode = Fca3100Mode.Totalize };
            _gatePrepared = false;
            await Task.Run(() => ApplyAndArm(transport, totalize, cancellationToken), cancellationToken).ConfigureAwait(false);
            ArmedSettings = totalize;
            _gatePrepared = true;
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<long> StartPreparedGateAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IScpiTransport transport = RequireArmed().Transport;
            if (_gateOpen)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidState, "La compuerta de conteo ya está abierta.");
            }

            if (!_gatePrepared)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidState, "Prepara la compuerta del FCA3100 antes de abrirla.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Un solo comando y el instante justo después de entregarlo a VISA (para la diferencia de arranque).
            long opened = await Task.Run(
                () =>
                {
                    Send(transport, "TOT:GATE ON");
                    return _timeProvider.GetTimestamp();
                },
                CancellationToken.None).ConfigureAwait(false);
            _gateOpenedTimestamp = opened;
            _gateOpen = true;
            _gatePrepared = false;
            return opened;
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Fca3100Counts> ReadCountsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IScpiTransport transport = RequireOpenGate();
            string response = await Task.Run(() => Query(transport, "FETC:ARR? -1"), cancellationToken).ConfigureAwait(false);
            (long a, long b) = Fca3100Scpi.ParseTotalize(response);
            return new Fca3100Counts(a, b);
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Fca3100GateResult> CloseGateAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IScpiTransport transport = RequireOpenGate();

            // Una vez decidido el cierre no se cancela a medias: la compuerta no puede quedar abierta.
            await Task.Run(() => Send(transport, "TOT:GATE OFF"), CancellationToken.None).ConfigureAwait(false);
            TimeSpan duration = _timeProvider.GetElapsedTime(_gateOpenedTimestamp);
            _gateOpen = false;
            string response = await Task.Run(() => Query(transport, "FETC:ARR? -1"), CancellationToken.None).ConfigureAwait(false);
            (long a, long b) = Fca3100Scpi.ParseTotalize(response);
            Note(ScpiDirection.Info, string.Create(CultureInfo.InvariantCulture, $"Conteo: A = {a} pulsos, B = {b} pulsos en {duration.TotalSeconds:0.###} s."));
            return new Fca3100GateResult(a, b, duration);
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<double?> MeasureFrequencyAsync(CounterInput input, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (IScpiTransport transport, Fca3100Settings armed) = RequireArmed();
            if (_gateOpen)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidState, "Cierra la compuerta de conteo antes de medir la frecuencia.");
            }

            Fca3100Settings totalize = armed with { Mode = Fca3100Mode.Totalize };
            Fca3100Settings frequency = armed with { Mode = Fca3100Mode.Frequency, FrequencyInput = input };
            _gatePrepared = false;
            double? result = await Task.Run(
                () =>
                {
                    ApplyAndArm(transport, frequency, cancellationToken);
                    double? hz = ReadFrequencyOrNull(transport);

                    // Siempre se vuelve a conteo A+B: el equipo queda listo para la siguiente compuerta.
                    ApplyAndArm(transport, totalize, CancellationToken.None);
                    return hz;
                },
                cancellationToken).ConfigureAwait(false);
            ArmedSettings = totalize;
            Note(ScpiDirection.Info, result is null
                ? $"Frecuencia del canal {input}: sin señal."
                : string.Create(CultureInfo.InvariantCulture, $"Frecuencia del canal {input}: {result.Value:0.######} Hz."));
            return result;
        }
        catch (InstrumentException ex) when (ex.Kind != InstrumentErrorKind.InvalidState)
        {
            HandleOperationFailure(ex);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Cierre de la app: nunca dejar la sesión VISA abierta. Sin esperar al semáforo indefinidamente.
        bool acquired = _lock.Wait(TimeSpan.FromSeconds(5));
        try
        {
            if (_transport is not null)
            {
                CloseGateAndTransport();
                LogDisconnected(ResourceName ?? string.Empty);
            }
        }
        finally
        {
            if (acquired)
            {
                _lock.Release();
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private static bool IsTransient(InstrumentException ex) => ex.Kind is InstrumentErrorKind.Timeout or InstrumentErrorKind.Communication;

    private static string Truncate(string text) => text.Length <= MaxLoggedResponseLength ? text : text[..MaxLoggedResponseLength] + "…";

    private async Task<Fca3100TestReading> TestTotalizeAsync(IScpiTransport transport, Fca3100Settings settings, CancellationToken cancellationToken)
    {
        var gate = TimeSpan.FromMilliseconds(_options.TestGateMilliseconds);
        await Task.Run(() => Send(transport, "TOT:GATE ON"), cancellationToken).ConfigureAwait(false);
        string response;
        try
        {
            await Task.Delay(gate, _timeProvider, cancellationToken).ConfigureAwait(false);
            response = await Task.Run(() => Query(transport, "FETC:ARR? -1"), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // Siempre se cierra la compuerta, también si se canceló durante la espera.
            await Task.Run(() => Send(transport, "TOT:GATE OFF"), CancellationToken.None).ConfigureAwait(false);
        }

        (long a, long b) = Fca3100Scpi.ParseTotalize(response);

        // Se vuelve a armar para dejar los registros a cero y el equipo listo para TOT:GATE ON.
        await Task.Run(() => ApplyAndArm(transport, settings, cancellationToken), cancellationToken).ConfigureAwait(false);
        Note(ScpiDirection.Info, $"Lectura de prueba: A = {a} pulsos, B = {b} pulsos en {gate.TotalSeconds:0.###} s. Registros puestos a cero.");
        return new Fca3100TestReading(Fca3100Mode.Totalize, a, b, null, null, gate);
    }

    private Fca3100TestReading TestFrequency(IScpiTransport transport, Fca3100Settings settings)
    {
        string channel = settings.FrequencyInput.ToString();
        string noSignal = $"No se midió ninguna señal en el canal {channel} ({settings.For(settings.FrequencyInput).Role}). Revisa el cable, que el medidor gire y el nivel de disparo.";
        double? hz;
        try
        {
            hz = Fca3100Scpi.ParseFrequency(Query(transport, "READ?"));
        }
        catch (InstrumentException ex) when (ex.Kind == InstrumentErrorKind.Timeout)
        {
            // Sin señal el equipo espera un disparo: se limpia y se sigue armado (no es una falla de comunicación).
            transport.Clear();
            Send(transport, "*CLS");
            throw new InstrumentException(InstrumentErrorKind.InvalidState, noSignal, ex);
        }

        if (hz is null)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, noSignal);
        }

        Note(ScpiDirection.Info, $"Lectura de prueba: f({channel}) = {hz.Value:0.######} Hz.");
        return new Fca3100TestReading(Fca3100Mode.Frequency, null, null, hz, settings.FrequencyInput, TimeSpan.FromSeconds(settings.ApertureSeconds));
    }

    private void ApplyAndArm(IScpiTransport transport, Fca3100Settings settings, CancellationToken cancellationToken)
    {
        // En frecuencia la respuesta tarda al menos la apertura: el tiempo de espera la incluye.
        transport.Timeout = settings.Mode == Fca3100Mode.Frequency
            ? BaseTimeout + TimeSpan.FromSeconds(settings.ApertureSeconds)
            : BaseTimeout;
        foreach (string command in Fca3100Scpi.BuildArmSequence(settings))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Send(transport, command);
        }

        var errors = new List<string>();
        for (int i = 0; i < MaxErrorQueueReads; i++)
        {
            string response = Query(transport, "SYST:ERR?");
            if (Fca3100Scpi.IsNoError(response))
            {
                break;
            }

            errors.Add(response);
        }

        if (errors.Count > 0)
        {
            throw new InstrumentException(
                InstrumentErrorKind.InstrumentRejected,
                "El FCA3100 rechazó la configuración: " + string.Join("; ", errors) + ". Revisa los valores y vuelve a aplicar.");
        }
    }

    private void Send(IScpiTransport transport, string command)
    {
        Note(ScpiDirection.Sent, command);
        LogCommand(command);
        transport.Write(command);
    }

    private string Query(IScpiTransport transport, string command)
    {
        Send(transport, command);
        string response = transport.Read().Trim();
        Note(ScpiDirection.Received, Truncate(response));
        return response;
    }

    private double? ReadFrequencyOrNull(IScpiTransport transport)
    {
        try
        {
            return Fca3100Scpi.ParseFrequency(Query(transport, "READ?"));
        }
        catch (InstrumentException ex) when (ex.Kind == InstrumentErrorKind.Timeout)
        {
            // Sin señal el equipo espera un disparo: se limpia y se sigue (no es una falla de comunicación).
            transport.Clear();
            Send(transport, "*CLS");
            return null;
        }
    }

    private (IScpiTransport Transport, Fca3100Settings Armed) RequireArmed()
    {
        IScpiTransport transport = RequireTransport();
        if (State != InstrumentConnectionState.Armed || ArmedSettings is null)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, "Primero aplica la configuración y arma el equipo.");
        }

        return (transport, ArmedSettings);
    }

    private IScpiTransport RequireOpenGate()
    {
        IScpiTransport transport = RequireArmed().Transport;
        if (!_gateOpen)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, "La compuerta de conteo no está abierta.");
        }

        return transport;
    }

    private IScpiTransport RequireTransport()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _transport ?? throw new InstrumentException(InstrumentErrorKind.InvalidState, "No hay un FCA3100 conectado. Busca el equipo y pulsa Conectar.");
    }

    private void HandleOperationFailure(InstrumentException ex)
    {
        if (IsTransient(ex))
        {
            // Falla de bus: la sesión no es fiable. Se cierra y hay que reconectar.
            CloseTransport();
            ArmedSettings = null;
            Fail(new InstrumentException(ex.Kind, ex.Message + " Se cerró la conexión: pulsa Conectar para reintentar.", ex));
            return;
        }

        if (ex.Kind == InstrumentErrorKind.InstrumentRejected)
        {
            ArmedSettings = null;
            Fail(ex);
            return;
        }

        Note(ScpiDirection.Error, ex.Message);
    }

    private void Fail(InstrumentException ex)
    {
        LastError = ex.Message;
        Note(ScpiDirection.Error, ex.Message);
        LogFailure(ex.Kind, ex);
        SetState(InstrumentConnectionState.Error);
    }

    private void CloseGateAndTransport()
    {
        if (_transport is null)
        {
            return;
        }

        if (ArmedSettings?.Mode == Fca3100Mode.Totalize)
        {
            try
            {
                Send(_transport, "TOT:GATE OFF");
            }
            catch (InstrumentException ex)
            {
                LogFailure(ex.Kind, ex);
            }
        }

        CloseTransport();
    }

    private void CloseTransport()
    {
        IScpiTransport? transport = _transport;
        _transport = null;
        _gateOpen = false;
        _gatePrepared = false;
        ResourceName = null;
        transport?.Dispose();
    }

    private void SetState(InstrumentConnectionState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Note(ScpiDirection direction, string text) =>
        CommandLogged?.Invoke(this, new ScpiLogEntry(_timeProvider.GetLocalNow(), direction, text));

    private async Task AuditAsync(AuditEventType type, InstrumentIdentity identity, string resource)
    {
        var user = _sessionService.Current;
        string detail = $"{identity.Model} serie {identity.SerialNumber} · {resource}";
        await _auditLog.WriteAsync(new AuditEvent(type, user?.UserId, user?.UserName, Detail: detail.Length > 250 ? detail[..250] : detail)).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "FCA3100 SCPI → {Command}")]
    private partial void LogCommand(string command);

    [LoggerMessage(Level = LogLevel.Information, Message = "FCA3100 conectado: {Model} serie {Serial} en {Resource}.")]
    private partial void LogConnected(string model, string serial, string resource);

    [LoggerMessage(Level = LogLevel.Information, Message = "FCA3100 desconectado ({Resource}).")]
    private partial void LogDisconnected(string resource);

    [LoggerMessage(Level = LogLevel.Information, Message = "FCA3100 armado en modo {Mode}.")]
    private partial void LogArmed(Fca3100Mode mode);

    // Sin el texto del recurso: puede venir escrito a mano o de un archivo y no aporta al diagnóstico.
    [LoggerMessage(Level = LogLevel.Warning, Message = "FCA3100: se rechazó un recurso VISA que no es USB ::INSTR (lista blanca, QA4-001).")]
    private partial void LogResourceRejected();

    [LoggerMessage(Level = LogLevel.Warning, Message = "FCA3100: falla {Kind}.")]
    private partial void LogFailure(InstrumentErrorKind kind, Exception exception);
}
