using System.Globalization;
using System.Threading.Channels;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Infrastructure.Instruments.Serial;
using ElectronicaLab.Infrastructure.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Infrastructure.Instruments.Fpga;

/// <summary>
/// Cliente del contador FPGA IBMETRO por línea serie (arquitectura de la guía del contador §7):
/// <list type="bullet">
/// <item>un <b>hilo lector</b> por conexión que lee líneas todo el tiempo: las que empiezan por <c>!</c> son mensajes
/// espontáneos (<c>!FIN</c> completa la espera de la compuerta, <c>!ALM</c> acumula alarmas, <c>!MODO</c> actualiza el
/// modo y, si pasa a MAN con una compuerta abierta, la invalida; <c>!WARN</c> se registra) y el resto son respuestas;</item>
/// <item><b>un comando a la vez</b> (<see cref="SemaphoreSlim"/>); antes de cada uno se descartan respuestas huérfanas;
/// <c>FREQ?</c> sin canal espera 4 líneas salvo <c>ERR</c>;</item>
/// <item>tiempos de espera explícitos (reloj real: son de comunicación) y, ante un fallo de E/S o un tiempo agotado, se
/// cierra el puerto y se pasa a <see cref="InstrumentConnectionState.Error"/> (nunca queda un «conectado» falso);</item>
/// <item>nunca abre un puerto de <see cref="ForbiddenSerialPorts"/> (se comprueba antes de llamar a la fábrica).</item>
/// </list>
/// La cancelación solo se atiende <b>antes</b> de enviar un comando: una vez enviado se espera su respuesta para no
/// desincronizar el diálogo ni dejar una compuerta abierta sin saberlo.
/// </summary>
public sealed partial class FpgaCounterClient : IFpgaCounterClient
{
    /// <summary>Motivo con el que termina la espera de la compuerta si se borra el contador (CLR) durante la medición.</summary>
    public const string GateClearedMessage = "Se borró el contador FPGA durante la medición (Borrar alarmas). La lectura del FPGA no vale: repite la fila.";

    /// <summary>Motivo con el que termina la espera de la compuerta si el selector pasa a MANUAL durante la medición.</summary>
    public const string ManualDuringGateMessage = "Se movió el selector del contador FPGA a MANUAL durante la medición: esta lectura no vale. Ponlo en AUTO y repite la fila.";

    private const int MaxLoggedLength = 120;
    private static readonly TimeSpan ReaderPollInterval = TimeSpan.FromMilliseconds(250);

    private readonly ISerialLineTransportFactory _factory;
    private readonly FpgaOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly IAuditLog _auditLog;
    private readonly ISessionService _sessionService;
    private readonly ILogger<FpgaCounterClient> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly object _sync = new();
    private Session? _session;
    private bool _disposed;
    private FpgaMode _mode;
    private FpgaAlarms _alarms;
    private TaskCompletionSource<FpgaCounts>? _gateWait;
    private FpgaAlarms _gateAlarms;
    private bool _gateActive;

    // La compuerta de la app se olvidó por un !MODO MAN o un ERR 3: si alguien espera su !FIN después, se le explica la
    // causa (MANUAL) en vez de «no hay ninguna compuerta abierta» (QA7-004). Se borra al abrir otra compuerta.
    private bool _gateLostToManual;
    private long _gateMilliseconds;

    /// <summary>Crea el cliente.</summary>
    /// <param name="factory">Puerto serie real o simulador.</param>
    /// <param name="options">Tiempos e intentos.</param>
    /// <param name="timeProvider">Reloj (timestamps de apertura, espera del fin de compuerta y reintentos).</param>
    /// <param name="auditLog">Auditoría de conexión y desconexión.</param>
    /// <param name="sessionService">Usuario que conecta.</param>
    /// <param name="logger">Log técnico (comandos; el protocolo no lleva datos sensibles).</param>
    public FpgaCounterClient(
        ISerialLineTransportFactory factory,
        IOptions<FpgaOptions> options,
        TimeProvider timeProvider,
        IAuditLog auditLog,
        ISessionService sessionService,
        ILogger<FpgaCounterClient> logger)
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
    public string? PortName { get; private set; }

    /// <inheritdoc />
    public FpgaCounterSettings? AppliedSettings { get; private set; }

    /// <inheritdoc />
    public FpgaMode Mode
    {
        get
        {
            lock (_sync)
            {
                return _mode;
            }
        }
    }

    /// <inheritdoc />
    public FpgaAlarms Alarms
    {
        get
        {
            lock (_sync)
            {
                return _alarms;
            }
        }
    }

    /// <inheritdoc />
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public bool IsSimulated => _factory.IsSimulated;

    /// <inheritdoc />
    public bool IsGateOpen => IsGateActive();

    private TimeSpan ResponseTimeout => TimeSpan.FromMilliseconds(_options.TimeoutMilliseconds);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SerialPortCandidate>> FindPortsAsync(CancellationToken cancellationToken = default)
    {
        // No abre ningún puerto: solo enumera. Se vuelve a filtrar aquí por si una fábrica olvidara hacerlo.
        IReadOnlyList<SerialPortCandidate> ports = await Task.Run(_factory.FindPorts, cancellationToken).ConfigureAwait(false);
        List<SerialPortCandidate> allowed = ports
            .Where(port => !ForbiddenSerialPorts.IsForbidden(port.PortName))
            .OrderByDescending(port => port.IsFtdiCounterCandidate)
            .ToList();
        Note(ScpiDirection.Info, $"{allowed.Count} puerto(s) serie disponibles ({allowed.Count(port => port.IsFtdiCounterCandidate)} FT232RL).");
        return allowed;
    }

    /// <inheritdoc />
    public async Task<InstrumentIdentity> ConnectAsync(string portName, FpgaCounterSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(portName))
        {
            throw Refuse(new InstrumentException(InstrumentErrorKind.InvalidState, "Elige el puerto del contador FPGA."));
        }

        // Primera barrera antes de tocar la fábrica: COM11 (CNC) no se intenta abrir nunca.
        if (ForbiddenSerialPorts.IsForbidden(portName))
        {
            throw Refuse(new InstrumentException(InstrumentErrorKind.InvalidState, ForbiddenSerialPorts.Message));
        }

        FpgaSettingsValidationResult validation = FpgaCounterSettingsValidator.Validate(settings);
        if (!validation.IsValid)
        {
            throw Refuse(new InstrumentException(InstrumentErrorKind.InvalidState, string.Join(" ", validation.Errors)));
        }

        string port = portName.Trim().ToUpperInvariant();
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CloseSession();
            Identity = null;
            AppliedSettings = null;
            LastError = null;
            ResetDeviceState();
            SetState(InstrumentConnectionState.Connecting);

            // Solo se reintenta ABRIR el puerto (QA4-008). Si el equipo no contesta al *IDN?, se cierra sin volver a
            // abrirlo ni enviarle nada más: la guía del contador pide no insistir con un equipo desconocido.
            Session session = await OpenSessionWithRetriesAsync(port, cancellationToken).ConfigureAwait(false);
            InstrumentIdentity identity = await IdentifyAndConfigureAsync(session, port, settings).ConfigureAwait(false);
            Identity = identity;
            AppliedSettings = settings;
            SetState(InstrumentConnectionState.Connected);
            LogConnected(identity.Model, port);
            await AuditAsync(AuditEventType.InstrumentConnected, identity, port).ConfigureAwait(false);
            return identity;
        }
        catch (InstrumentException ex)
        {
            CloseSession();
            Fail(ex);
            throw;
        }
        catch (OperationCanceledException)
        {
            CloseSession();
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
            Session? session = _session;
            InstrumentIdentity? identity = Identity;
            string? port = PortName;
            if (session is null)
            {
                if (State != InstrumentConnectionState.Disconnected)
                {
                    SetState(InstrumentConnectionState.Disconnected);
                }

                return;
            }

            await CancelGateBestEffortAsync(session).ConfigureAwait(false);
            CloseSession();
            Identity = null;
            AppliedSettings = null;
            LastError = null;
            ResetDeviceState();
            Note(ScpiDirection.Info, "Desconectado.");
            SetState(InstrumentConnectionState.Disconnected);
            LogDisconnected(port ?? string.Empty);
            if (identity is not null && port is not null)
            {
                await AuditAsync(AuditEventType.InstrumentDisconnected, identity, port).ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ApplySettingsAsync(FpgaCounterSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        FpgaSettingsValidationResult validation = FpgaCounterSettingsValidator.Validate(settings);
        if (!validation.IsValid)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, string.Join(" ", validation.Errors));
        }

        await RunAsync(
            async session =>
            {
                if (IsGateActive())
                {
                    throw new InstrumentException(InstrumentErrorKind.InvalidState, "No se puede cambiar la configuración del contador FPGA con una medición en curso.");
                }

                await ConfigureAsync(session, settings).ConfigureAwait(false);
                AppliedSettings = settings;
                LastError = null;
                if (State != InstrumentConnectionState.Connected)
                {
                    SetState(InstrumentConnectionState.Connected);
                }

                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ApplyChannelAsync(FpgaChannelSettings channel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        IReadOnlyList<string> commands;
        try
        {
            commands = FpgaProtocol.BuildChannelSequence(channel);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, "Configuración de canal fuera de los rangos del contador FPGA.", ex);
        }

        await RunAsync(
            async session =>
            {
                if (IsGateActive())
                {
                    throw new InstrumentException(InstrumentErrorKind.InvalidState, "No se puede cambiar un canal del contador FPGA con una medición en curso.");
                }

                foreach (string command in commands)
                {
                    await ExpectOkAsync(session, command).ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<FpgaStatus> ReadStatusAsync(CancellationToken cancellationToken = default) =>
        RunAsync(ReadStatusCoreAsync, cancellationToken);

    /// <inheritdoc />
    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        RunAsync(
            async session =>
            {
                await ExpectOkAsync(session, "CLR").ConfigureAwait(false);
                await ExpectOkAsync(session, "ALM:CLR").ConfigureAwait(false);
                lock (_sync)
                {
                    _alarms = FpgaAlarms.None;
                    _gateActive = false;

                    // Un CLR con la compuerta abierta invalida SOLO la lectura del FPGA: es un fallo del equipo, no un
                    // «Parar» del usuario (una cancelación haría descartar también la lectura del FCA3100; QA4-002).
                    FailGateWait(_gateWait, new InstrumentException(InstrumentErrorKind.InvalidState, GateClearedMessage));
                    _gateWait = null;
                    _gateLostToManual = false;
                }

                RaiseStateChanged();
                return true;
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task<(long SentTimestamp, TimeSpan AcknowledgeLatency)> StartGateAsync(long milliseconds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, FpgaProtocol.MinGateMilliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, FpgaProtocol.MaxGateMilliseconds);
        return await RunAsync(
            async session =>
            {
                FpgaCounterSettings settings = AppliedSettings
                    ?? throw new InstrumentException(InstrumentErrorKind.InvalidState, "El contador FPGA no tiene la configuración aplicada. Vuelve a conectar.");
                if (IsGateActive())
                {
                    throw new InstrumentException(InstrumentErrorKind.InvalidState, "Ya hay una compuerta abierta en el contador FPGA.");
                }

                string command = FpgaProtocol.Gate(milliseconds, [settings.Reference.Channel, settings.UnderTest.Channel]);
                cancellationToken.ThrowIfCancellationRequested();

                // La espera del !FIN se crea ANTES de enviar GATE: con compuertas cortas el !FIN puede llegar enseguida.
                var wait = new TaskCompletionSource<FpgaCounts>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_sync)
                {
                    _gateWait = wait;
                    _gateLostToManual = false;
                    _gateAlarms = FpgaAlarms.None;
                    _gateMilliseconds = milliseconds;
                }

                IReadOnlyList<string> lines;
                long sent;
                try
                {
                    (lines, sent) = await ExecuteAsync(session, command, 1, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    ForgetGateWait(wait);
                    throw;
                }

                TimeSpan latency = _timeProvider.GetElapsedTime(sent);
                if (FpgaProtocol.IsOk(lines[0]))
                {
                    lock (_sync)
                    {
                        _gateActive = true;
                    }

                    return (sent, latency);
                }

                ForgetGateWait(wait);
                throw ResponseError(command, lines[0]);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<FpgaCounts> ReadCountsAsync(CancellationToken cancellationToken = default) =>
        RunAsync(
            async session => FpgaProtocol.ParseCounts(await QueryAsync(session, "COUNT?").ConfigureAwait(false)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<(FpgaCounts Final, FpgaAlarms Alarms)> WaitForGateEndAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<FpgaCounts>? wait;
        bool lostToManual;
        lock (_sync)
        {
            wait = _gateWait;
            lostToManual = _gateLostToManual;
            _gateLostToManual = false;
        }

        if (wait is null)
        {
            throw new InstrumentException(
                InstrumentErrorKind.InvalidState,
                lostToManual ? ManualDuringGateMessage : "No hay ninguna compuerta abierta en el contador FPGA.");
        }

        FpgaCounts final;
        using (var timeoutSource = new CancellationTokenSource(timeout, _timeProvider))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token, cancellationToken))
        {
            try
            {
                final = await wait.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // No llegó el !FIN a tiempo (p. ej. se perdió en una reconexión): se pregunta al equipo si ya cerró.
                final = await RunAsync(RecoverFinalAsync, CancellationToken.None).ConfigureAwait(false);
            }
        }

        // Las alarmas se mantienen hasta ALM:CLR: ALM? da todas las aparecidas en la compuerta, también las que llegan
        // en un !ALM después del !FIN (el orden de los mensajes simultáneos es WARN, FIN, ALM, MODO).
        FpgaAlarms alarms = await RunAsync(
            async session => FpgaProtocol.ParseAlarmLine(await QueryAsync(session, "ALM?").ConfigureAwait(false)),
            CancellationToken.None).ConfigureAwait(false);
        lock (_sync)
        {
            alarms |= _gateAlarms;
            _alarms |= alarms;
            _gateActive = false;
            if (ReferenceEquals(_gateWait, wait))
            {
                _gateWait = null;
            }
        }

        RaiseStateChanged();
        Note(ScpiDirection.Info, string.Create(
            CultureInfo.InvariantCulture,
            $"Fin de compuerta: T = {final.ElapsedSeconds} s, C1 = {final.Channel1}, C2 = {final.Channel2}, alarmas = {alarms}."));
        return (final, alarms);
    }

    /// <inheritdoc />
    public Task<FpgaChannelSettings> ReadChannelAsync(int channel, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channel, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel, FpgaProtocol.ChannelCount);
        return RunAsync(
            async session =>
            {
                string command = string.Create(CultureInfo.InvariantCulture, $"CH? {channel}");
                (int number, int source, FpgaEdge edge, int filter) = FpgaProtocol.ParseChannel(await QueryAsync(session, command).ConfigureAwait(false));
                if (number != channel)
                {
                    throw new InstrumentException(InstrumentErrorKind.InvalidResponse, $"El contador FPGA respondió por el canal {number} al pedir el {channel}.");
                }

                FpgaCounterSettings? applied = AppliedSettings;
                string role = applied?.Reference.Channel == channel ? applied.Reference.Role
                    : applied?.UnderTest.Channel == channel ? applied.UnderTest.Role
                    : $"C{channel}";
                return new FpgaChannelSettings(channel, role, source, edge, filter);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<FpgaFrequency> MeasureFrequencyAsync(int channel, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channel, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel, FpgaProtocol.ChannelCount);
        return RunAsync(
            async session =>
            {
                string command = string.Create(CultureInfo.InvariantCulture, $"FREQ? {channel}");
                FpgaFrequency frequency = FpgaProtocol.ParseFrequency(await QueryAsync(session, command).ConfigureAwait(false));
                return frequency.Channel == channel
                    ? frequency
                    : throw new InstrumentException(InstrumentErrorKind.InvalidResponse, $"El contador FPGA respondió la frecuencia del canal {frequency.Channel} al pedir el {channel}.");
            },
            cancellationToken);
    }

    /// <summary>Frecuencia de los 4 canales con un solo <c>FREQ?</c> (4 líneas; diagnóstico).</summary>
    /// <param name="cancellationToken">Cancelación (antes de enviar).</param>
    /// <returns>Frecuencias de C1..C4 sin corregir.</returns>
    /// <exception cref="InstrumentException">Si falla la comunicación o el equipo responde <c>ERR</c>.</exception>
    public Task<IReadOnlyList<FpgaFrequency>> MeasureAllFrequenciesAsync(CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<FpgaFrequency>>(
            async session =>
            {
                (IReadOnlyList<string> lines, _) = await ExecuteAsync(session, "FREQ?", FpgaProtocol.ChannelCount, cancellationToken).ConfigureAwait(false);
                if (lines.Count != FpgaProtocol.ChannelCount)
                {
                    throw ResponseError("FREQ?", lines[^1]);
                }

                return lines.Select(FpgaProtocol.ParseFrequency).ToList();
            },
            cancellationToken);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Cierre de la app: el puerto no puede quedar abierto. Sin esperar al semáforo indefinidamente.
        bool acquired = _lock.Wait(TimeSpan.FromSeconds(5));
        try
        {
            Session? session = _session;
            if (session is not null)
            {
                if (IsGateActive() && session.IsUsable)
                {
                    try
                    {
                        // Sin esperar la respuesta: solo se intenta no dejar una medición abierta.
                        session.Transport.WriteLine("CLR");
                    }
                    catch (InstrumentException ex)
                    {
                        LogFailure(ex.Kind, ex);
                    }
                }

                CloseSession();
                LogDisconnected(PortName ?? string.Empty);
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

    private static string Truncate(string text) => text.Length <= MaxLoggedLength ? text : text[..MaxLoggedLength] + "…";

    private InstrumentException ResponseError(string command, string response)
    {
        if (!FpgaProtocol.TryParseError(response, out FpgaErrorCode code))
        {
            return new InstrumentException(InstrumentErrorKind.InvalidResponse, $"Respuesta inesperada del contador FPGA a «{command}»: «{Truncate(response)}».");
        }

        if (code == FpgaErrorCode.ManualMode)
        {
            // ERR 3: el selector está en MAN aunque no haya llegado (o se haya perdido) el !MODO. Igual que con el !MODO MAN,
            // la compuerta de la app deja de valer (QA6-002).
            EnterManualMode();
        }

        return new InstrumentException(FpgaProtocol.ErrorKind(code), FpgaProtocol.ErrorMessage(code, command));
    }

    /// <summary>
    /// Marca la espera del <c>!FIN</c> como fallida y deja la excepción observada (QA7-005): si nadie llega a esperarla
    /// (p. ej. un <c>GATE</c> rechazado con <c>ERR 3</c> justo después de crearla), el recolector no la informaría como
    /// «excepción no observada». Quien sí la espere recibe la excepción igual.
    /// </summary>
    /// <param name="wait">Espera, o <c>null</c> si no había.</param>
    /// <param name="exception">Motivo.</param>
    private static void FailGateWait(TaskCompletionSource<FpgaCounts>? wait, InstrumentException exception)
    {
        if (wait is not null && wait.TrySetException(exception))
        {
            _ = wait.Task.Exception;
        }
    }

    private void ForgetGateWait(TaskCompletionSource<FpgaCounts> wait)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_gateWait, wait))
            {
                _gateWait = null;
            }
        }
    }

    private async Task<Session> OpenSessionWithRetriesAsync(string port, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Note(ScpiDirection.Info, $"Abriendo {port} (intento {attempt} de {_options.ConnectAttempts})…");
                return await Task.Run(() => OpenSession(port), CancellationToken.None).ConfigureAwait(false);
            }
            catch (InstrumentException ex) when (IsTransient(ex) && attempt < _options.ConnectAttempts)
            {
                Note(ScpiDirection.Error, ex.Message);
                TimeSpan delay = TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt - 1));
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Un solo *IDN? con su tiempo de espera; un fallo aquí no se reintenta (ver QA4-008).
    private async Task<string> QueryIdentityOnceAsync(Session session, string port)
    {
        try
        {
            return await QueryAsync(session, "*IDN?").ConfigureAwait(false);
        }
        catch (InstrumentException ex) when (ex.Kind == InstrumentErrorKind.Timeout)
        {
            throw new InstrumentException(
                InstrumentErrorKind.Timeout,
                string.Create(
                    CultureInfo.CurrentCulture,
                    $"El equipo del puerto {port} no respondió a la identificación (*IDN?) en {_options.TimeoutMilliseconds} ms. Se cerró el puerto sin enviarle nada más. Comprueba que sea el contador FPGA (USB Serial Port, FT232R) y que esté encendido, y vuelve a pulsar «Conectar»."),
                ex);
        }
    }

    private async Task<InstrumentIdentity> IdentifyAndConfigureAsync(Session session, string port, FpgaCounterSettings settings)
    {
        try
        {
            string identityLine = await QueryIdentityOnceAsync(session, port).ConfigureAwait(false);
            if (!FpgaProtocol.IsCounterIdentity(identityLine))
            {
                // Otro equipo en ese puerto: se cierra sin enviarle nada más.
                throw new InstrumentException(
                    InstrumentErrorKind.InvalidResponse,
                    $"El equipo del puerto {port} no es el contador FPGA (respondió «{Truncate(identityLine)}»). Elige otro puerto.");
            }

            InstrumentIdentity identity = InstrumentIdentity.Parse(identityLine);
            if (!string.Equals(identityLine.Trim(), IFpgaCounterClient.ExpectedIdentity, StringComparison.OrdinalIgnoreCase))
            {
                Note(ScpiDirection.Error, $"Aviso: el contador se identifica como «{identityLine.Trim()}»; se esperaba «{IFpgaCounterClient.ExpectedIdentity}».");
            }

            _session = session;
            PortName = port;
            await ConfigureAsync(session, settings).ConfigureAwait(false);
            return identity;
        }
        catch
        {
            if (ReferenceEquals(_session, session))
            {
                _session = null;
                PortName = null;
            }

            session.Stop();
            throw;
        }
    }

    private Session OpenSession(string port)
    {
        ISerialLineTransport transport = _factory.Open(port);
        var session = new Session(transport);
        session.Reader = new Thread(() => ReadLoop(session))
        {
            IsBackground = true,
            Name = "Lector contador FPGA " + port,
        };
        session.Reader.Start();
        return session;
    }

    private async Task ConfigureAsync(Session session, FpgaCounterSettings settings)
    {
        // Se usa al conectar, al reconectar y al reaplicar (ApplySettingsAsync): así el CH:FILT, que la placa no guarda, se
        // reenvía siempre. La app no envía nunca *RST al contador (lo pondría a 0); FpgaPulseCounter además lo comprueba con
        // CH? antes de cada fila y reaplica si la placa se apagó.
        foreach (string command in FpgaProtocol.BuildConfigureSequence(settings))
        {
            await ExpectOkAsync(session, command).ConfigureAwait(false);
        }

        await ReadStatusCoreAsync(session).ConfigureAwait(false);
    }

    private async Task<FpgaStatus> ReadStatusCoreAsync(Session session)
    {
        FpgaStatus status = FpgaProtocol.ParseStatus(await QueryAsync(session, "STAT?").ConfigureAwait(false));
        bool changed;
        lock (_sync)
        {
            changed = _mode != status.Mode || _alarms != status.Alarms;
            _mode = status.Mode;
            _alarms = status.Alarms;
        }

        if (changed)
        {
            RaiseStateChanged();
        }

        return status;
    }

    private async Task<FpgaCounts> RecoverFinalAsync(Session session)
    {
        FpgaStatus status = await ReadStatusCoreAsync(session).ConfigureAwait(false);
        if (status.State != FpgaMeasurementState.Finished)
        {
            throw new InstrumentException(
                InstrumentErrorKind.Timeout,
                $"El contador FPGA no avisó el fin de la compuerta a tiempo (estado {status.State}). La lectura no vale: revisa el cable USB y repite la fila.");
        }

        FpgaCounts final = FpgaProtocol.ParseCounts(await QueryAsync(session, "FINAL?").ConfigureAwait(false));
        long expected;
        lock (_sync)
        {
            expected = _gateMilliseconds;
        }

        if (final.ElapsedSeconds != expected / 1000m)
        {
            throw new InstrumentException(
                InstrumentErrorKind.InvalidResponse,
                string.Create(CultureInfo.InvariantCulture, $"La última medición cerrada del contador FPGA duró {final.ElapsedSeconds} s y no {expected / 1000m} s: no es la de esta fila."));
        }

        Note(ScpiDirection.Info, "No llegó el !FIN: el conteo final se recuperó con FINAL?.");
        LogFinRecovered();
        return final;
    }

    private async Task CancelGateBestEffortAsync(Session session)
    {
        if (!IsGateActive() || !session.IsUsable || Mode == FpgaMode.Manual)
        {
            return;
        }

        try
        {
            await ExpectOkAsync(session, "CLR").ConfigureAwait(false);
        }
        catch (InstrumentException ex)
        {
            LogFailure(ex.Kind, ex);
        }
    }

    // Ejecuta una operación con el semáforo tomado y la conexión exigida; los fallos de comunicación cierran el puerto.
    private async Task<T> RunAsync<T>(Func<Session, Task<T>> operation, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Session session = RequireSession();
            return await operation(session).ConfigureAwait(false);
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

    private Session RequireSession()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Session session = _session
            ?? throw new InstrumentException(InstrumentErrorKind.InvalidState, "No hay un contador FPGA conectado. Elige el puerto y pulsa Conectar.");
        if (session.Fault is { } fault)
        {
            throw new InstrumentException(InstrumentErrorKind.Communication, fault.Message, fault);
        }

        return session;
    }

    private async Task ExpectOkAsync(Session session, string command)
    {
        string response = await QueryAsync(session, command).ConfigureAwait(false);
        if (!FpgaProtocol.IsOk(response))
        {
            throw ResponseError(command, response);
        }
    }

    // Comando de una línea de respuesta. Un ERR en una consulta se convierte en excepción.
    private async Task<string> QueryAsync(Session session, string command)
    {
        (IReadOnlyList<string> lines, _) = await ExecuteAsync(session, command, 1, CancellationToken.None).ConfigureAwait(false);
        string line = lines[0];
        if (command.EndsWith('?') && FpgaProtocol.TryParseError(line, out _))
        {
            throw ResponseError(command, line);
        }

        return line;
    }

    // Envía un comando y espera sus líneas (1, o 4 para FREQ? sin canal; se corta en ERR). Requiere el semáforo.
    private async Task<(IReadOnlyList<string> Lines, long SentTimestamp)> ExecuteAsync(
        Session session, string command, int expectedLines, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (session.Responses.Reader.TryRead(out string? orphan))
        {
            Note(ScpiDirection.Error, "Respuesta descartada (sin comando pendiente): " + Truncate(orphan));
        }

        Note(ScpiDirection.Sent, command);
        LogCommand(command);
        long sent = await Task.Run(
            () =>
            {
                session.Transport.WriteLine(command);
                return _timeProvider.GetTimestamp();
            },
            CancellationToken.None).ConfigureAwait(false);

        var lines = new List<string>(expectedLines);
        for (int i = 0; i < expectedLines; i++)
        {
            string line = await ReadResponseAsync(session, command).ConfigureAwait(false);
            Note(ScpiDirection.Received, Truncate(line));
            lines.Add(line);
            if (FpgaProtocol.TryParseError(line, out _))
            {
                break;
            }
        }

        return (lines, sent);
    }

    private async Task<string> ReadResponseAsync(Session session, string command)
    {
        // Tiempo de comunicación en reloj real (no el de la medición). El token cancela la lectura pendiente del canal,
        // así una respuesta tardía no se la lleva una lectura abandonada: queda huérfana y se descarta en el próximo comando.
        using var timeout = new CancellationTokenSource(ResponseTimeout);
        try
        {
            return await session.Responses.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            throw new InstrumentException(
                InstrumentErrorKind.Timeout,
                $"El contador FPGA no respondió a «{command}» en {_options.TimeoutMilliseconds} ms.",
                ex);
        }
        catch (ChannelClosedException ex)
        {
            throw new InstrumentException(
                InstrumentErrorKind.Communication,
                session.Fault?.Message ?? "Se cerró la comunicación con el contador FPGA.",
                ex);
        }
    }

    private void ReadLoop(Session session)
    {
        while (!session.Stopping)
        {
            string? line;
            try
            {
                line = session.Transport.ReadLine(ReaderPollInterval);
            }
            catch (InstrumentException ex)
            {
                OnReaderFault(session, ex);
                return;
            }

            if (line is null)
            {
                continue;
            }

            line = line.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (FpgaProtocol.IsSpontaneous(line))
            {
                HandleSpontaneous(line);
            }
            else
            {
                session.Responses.Writer.TryWrite(line);
            }
        }
    }

    private void HandleSpontaneous(string line)
    {
        Note(ScpiDirection.Received, Truncate(line));
        try
        {
            if (line.StartsWith("!FIN", StringComparison.OrdinalIgnoreCase))
            {
                FpgaCounts counts = FpgaProtocol.ParseCounts(line);
                TaskCompletionSource<FpgaCounts>? wait;
                lock (_sync)
                {
                    wait = _gateWait;
                }

                wait?.TrySetResult(counts);
            }
            else if (line.StartsWith("!ALM", StringComparison.OrdinalIgnoreCase))
            {
                FpgaAlarms alarms = FpgaProtocol.ParseAlarmLine(line);
                lock (_sync)
                {
                    _alarms |= alarms;
                    _gateAlarms |= alarms;
                }

                LogAlarm(alarms);
                RaiseStateChanged();
            }
            else if (FpgaProtocol.ParseModeMessage(line) is { } mode)
            {
                if (mode == FpgaMode.Manual)
                {
                    EnterManualMode();
                }
                else
                {
                    lock (_sync)
                    {
                        _mode = mode;
                    }

                    RaiseStateChanged();
                }
            }
            else if (FpgaProtocol.ParseWarning(line) is null)
            {
                Note(ScpiDirection.Error, "Mensaje desconocido del contador FPGA: " + Truncate(line));
            }
        }
        catch (InstrumentException ex)
        {
            // Una línea corrupta no tumba el hilo lector; si era el !FIN, la espera lo recupera con FINAL?.
            Note(ScpiDirection.Error, ex.Message);
            LogFailure(ex.Kind, ex);
        }
    }

    private void OnReaderFault(Session session, InstrumentException ex)
    {
        TaskCompletionSource<FpgaCounts>? wait;
        lock (_sync)
        {
            if (session.Stopping)
            {
                return;
            }

            session.Fault = ex;
            wait = _gateWait;
        }

        session.Responses.Writer.TryComplete(ex);
        FailGateWait(wait, new InstrumentException(ex.Kind, ex.Message + " La lectura no vale.", ex));
        session.Transport.Dispose();
        LastError = ex.Message + " Pulsa Conectar para reintentar.";
        Note(ScpiDirection.Error, LastError);
        LogFailure(ex.Kind, ex);
        SetState(InstrumentConnectionState.Error);
    }

    private void HandleOperationFailure(InstrumentException ex)
    {
        if (IsTransient(ex))
        {
            // Falla de comunicación: el diálogo ya no es fiable. Se cierra el puerto y hay que reconectar.
            CloseSession();
            AppliedSettings = null;
            Fail(new InstrumentException(ex.Kind, ex.Message + " Se cerró la conexión: pulsa Conectar para reintentar.", ex));
            return;
        }

        Note(ScpiDirection.Error, ex.Message);
    }

    private InstrumentException Refuse(InstrumentException ex)
    {
        LastError = ex.Message;
        Note(ScpiDirection.Error, ex.Message);
        RaiseStateChanged();
        return ex;
    }

    private void Fail(InstrumentException ex)
    {
        LastError = ex.Message;
        Note(ScpiDirection.Error, ex.Message);
        LogFailure(ex.Kind, ex);
        SetState(InstrumentConnectionState.Error);
    }

    /// <summary>
    /// Selector en MANUAL (por <c>!MODO MAN</c> o por un <c>ERR 3</c>): la compuerta de la app deja de valer y se olvida
    /// (QA6-002). Si quedara marcada como abierta, ninguna reconfiguración se admitiría («medición en curso») y la placa
    /// no se podría restaurar aunque la guía §3.5 admite <c>CH:</c> en MAN. La medición que el firmware siga contando se
    /// cancela con el <c>CLR</c> que se envía al preparar la siguiente fila (ya en AUTO).
    /// </summary>
    private void EnterManualMode()
    {
        TaskCompletionSource<FpgaCounts>? wait;
        lock (_sync)
        {
            _mode = FpgaMode.Manual;
            _gateActive = false;
            wait = _gateWait;
            _gateWait = null;
            _gateLostToManual |= wait is not null;
        }

        FailGateWait(wait, new InstrumentException(InstrumentErrorKind.InvalidState, ManualDuringGateMessage));
        RaiseStateChanged();
    }

    private bool IsGateActive()
    {
        lock (_sync)
        {
            return _gateActive;
        }
    }

    private void ResetDeviceState()
    {
        lock (_sync)
        {
            _mode = FpgaMode.Unknown;
            _alarms = FpgaAlarms.None;
            _gateActive = false;
            _gateWait?.TrySetCanceled();
            _gateWait = null;
            _gateLostToManual = false;
        }
    }

    private void CloseSession()
    {
        Session? session = _session;
        _session = null;
        PortName = null;
        TaskCompletionSource<FpgaCounts>? wait;
        lock (_sync)
        {
            wait = _gateWait;
            _gateWait = null;
            _gateActive = false;
            _gateLostToManual = false;
        }

        FailGateWait(wait, new InstrumentException(InstrumentErrorKind.Communication, "Se cerró la conexión con el contador FPGA durante la medición. La lectura no vale."));
        session?.Stop();
    }

    private void SetState(InstrumentConnectionState state)
    {
        State = state;
        RaiseStateChanged();
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void Note(ScpiDirection direction, string text) =>
        CommandLogged?.Invoke(this, new ScpiLogEntry(_timeProvider.GetLocalNow(), direction, text));

    private async Task AuditAsync(AuditEventType type, InstrumentIdentity identity, string port)
    {
        var user = _sessionService.Current;
        string detail = $"contador=FPGA; puerto={port}; {identity.Manufacturer} {identity.Model} {identity.SerialNumber} v{identity.Firmware}";
        await _auditLog.WriteAsync(new AuditEvent(type, user?.UserId, user?.UserName, Detail: detail.Length > 250 ? detail[..250] : detail)).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "FPGA → {Command}")]
    private partial void LogCommand(string command);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contador FPGA conectado: {Model} en {Port}.")]
    private partial void LogConnected(string model, string port);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contador FPGA desconectado ({Port}).")]
    private partial void LogDisconnected(string port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Contador FPGA: alarma {Alarms}.")]
    private partial void LogAlarm(FpgaAlarms alarms);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Contador FPGA: no llegó el !FIN; conteo recuperado con FINAL?.")]
    private partial void LogFinRecovered();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Contador FPGA: falla {Kind}.")]
    private partial void LogFailure(InstrumentErrorKind kind, Exception exception);

    // Una conexión abierta: el puerto, su hilo lector y la cola de respuestas (los mensajes ! no pasan por ella).
    private sealed class Session(ISerialLineTransport transport)
    {
        private volatile bool _stopping;
        private volatile InstrumentException? _fault;

        public ISerialLineTransport Transport { get; } = transport;

        public Channel<string> Responses { get; } = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

        public Thread? Reader { get; set; }

        public bool Stopping => _stopping;

        public InstrumentException? Fault
        {
            get => _fault;
            set => _fault = value;
        }

        public bool IsUsable => !_stopping && _fault is null && Transport.IsOpen;

        public void Stop()
        {
            _stopping = true;
            Transport.Dispose();
            Responses.Writer.TryComplete();
            if (Reader is { } reader && reader != Thread.CurrentThread)
            {
                reader.Join(TimeSpan.FromSeconds(1));
            }
        }
    }
}
