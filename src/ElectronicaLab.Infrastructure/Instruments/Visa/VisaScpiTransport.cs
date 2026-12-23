using System.Globalization;
using System.Text;
using ElectronicaLab.Application.Instruments;

namespace ElectronicaLab.Infrastructure.Instruments.Visa;

/// <summary>
/// Fábrica de sesiones VISA reales. El gestor de recursos por defecto se abre la primera vez que se usa (así la app arranca
/// aunque VISA no esté instalado) y se cierra al liberar la fábrica.
/// </summary>
public sealed class VisaScpiTransportFactory : IScpiTransportFactory, IDisposable
{
    /// <summary>Mensaje cuando falta la biblioteca VISA.</summary>
    public const string DriverMissingMessage =
        "VISA no está instalado o está incompleto en este equipo. Instala NI-VISA (o TekVISA / Keysight IO Libraries), reinicia y vuelve a intentarlo.";

    private readonly object _gate = new();
    private uint _resourceManager;
    private bool _disposed;

    /// <inheritdoc />
    public bool IsSimulated => false;

    /// <inheritdoc />
    public IReadOnlyList<string> FindResources(string expression)
    {
        uint rm = GetResourceManager();
        var description = new byte[VisaNative.DescriptionLength];
        int status = VisaNative.FindRsrc(rm, expression, out uint findList, out uint total, description);
        if (status == VisaNative.ErrorResourceNotFound)
        {
            return [];
        }

        VisaScpiTransport.ThrowIfError(rm, status, "buscar instrumentos");
        var resources = new List<string>((int)total) { VisaNative.FromCString(description) };
        try
        {
            for (uint i = 1; i < total; i++)
            {
                if (VisaNative.FindNext(findList, description) < 0)
                {
                    break;
                }

                resources.Add(VisaNative.FromCString(description));
            }
        }
        finally
        {
            _ = VisaNative.Close(findList);
        }

        return resources;
    }

    /// <inheritdoc />
    public IScpiTransport Open(string resourceName, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        // Última barrera antes de viOpen (QA4-001): VISA abre también puertos serie (ASRL11::INSTR o el alias COM11 = CNC).
        VisaResourcePolicy.ThrowIfNotAllowed(resourceName);
        uint rm = GetResourceManager();
        int status = VisaNative.Open(rm, resourceName, 0, (uint)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue), out uint instrument);
        if (status == VisaNative.ErrorResourceNotFound)
        {
            throw new InstrumentException(InstrumentErrorKind.NotFound, $"No se encontró el instrumento «{resourceName}». Comprueba el cable USB y que el equipo esté encendido.");
        }

        VisaScpiTransport.ThrowIfError(rm, status, "abrir la sesión");
        return new VisaScpiTransport(instrument, resourceName, timeout);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_resourceManager != 0)
            {
                _ = VisaNative.Close(_resourceManager);
                _resourceManager = 0;
            }
        }
    }

    private uint GetResourceManager()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_resourceManager != 0)
            {
                return _resourceManager;
            }

            try
            {
                int status = VisaNative.OpenDefaultRM(out uint rm);
                if (status < 0)
                {
                    // P. ej. 0xBFFF009E (VI_ERROR_LIBRARY_NFOUND): solo están los componentes compartidos IVI (visa64.dll),
                    // sin una implementación VISA real (NI-VISA, TekVISA, Keysight) que traiga el controlador USBTMC.
                    throw new InstrumentException(
                        InstrumentErrorKind.DriverMissing,
                        string.Create(CultureInfo.InvariantCulture, $"{DriverMissingMessage} (VISA respondió 0x{status:X8} al iniciar)."));
                }

                _resourceManager = rm;
                return rm;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new InstrumentException(InstrumentErrorKind.DriverMissing, DriverMissingMessage, ex);
            }
        }
    }
}

/// <summary>Sesión VISA abierta con un instrumento (mensajes SCPI terminados en <c>\n</c>).</summary>
internal sealed class VisaScpiTransport : IScpiTransport
{
    private const int ChunkSize = 4096;
    private const int MaxResponseBytes = 1 << 20;
    private uint _instrument;
    private TimeSpan _timeout;

    public VisaScpiTransport(uint instrument, string resourceName, TimeSpan timeout)
    {
        _instrument = instrument;
        ResourceName = resourceName;
        Timeout = timeout;
    }

    public string ResourceName { get; }

    public TimeSpan Timeout
    {
        get => _timeout;
        set
        {
            _timeout = value;
            ThrowIfError(Session, VisaNative.SetAttribute(Session, VisaNative.AttrTimeoutValue, (ulong)Math.Clamp(value.TotalMilliseconds, 1, int.MaxValue)), "fijar el tiempo de espera");
        }
    }

    private uint Session => _instrument != 0 ? _instrument : throw new ObjectDisposedException(nameof(VisaScpiTransport));

    public void Write(string command)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(command + "\n");
        ThrowIfError(Session, VisaNative.Write(Session, bytes, (uint)bytes.Length, out _), "enviar un comando");
    }

    public string Read()
    {
        var buffer = new byte[ChunkSize];
        var response = new List<byte>();
        int status;
        do
        {
            status = VisaNative.Read(Session, buffer, ChunkSize, out uint read);
            ThrowIfError(Session, status, "leer la respuesta");
            response.AddRange(buffer.AsSpan(0, (int)Math.Min(read, ChunkSize)).ToArray());
            if (response.Count > MaxResponseBytes)
            {
                throw new InstrumentException(InstrumentErrorKind.InvalidResponse, "La respuesta del equipo es demasiado larga.");
            }
        }
        while (status == VisaNative.SuccessMaxCount);

        return Encoding.ASCII.GetString(response.ToArray()).TrimEnd('\n', '\r');
    }

    public void Clear() => ThrowIfError(Session, VisaNative.Clear(Session), "limpiar el instrumento");

    public void Dispose()
    {
        if (_instrument != 0)
        {
            _ = VisaNative.Close(_instrument);
            _instrument = 0;
        }
    }

    /// <summary>Convierte un estado VISA negativo en <see cref="InstrumentException"/>.</summary>
    /// <param name="session">Sesión para pedir la descripción (0 si no hay).</param>
    /// <param name="status">Estado.</param>
    /// <param name="action">Qué se intentaba (para el mensaje).</param>
    internal static void ThrowIfError(uint session, int status, string action)
    {
        if (status >= 0)
        {
            return;
        }

        if (status == VisaNative.ErrorTimeout)
        {
            throw new InstrumentException(InstrumentErrorKind.Timeout, $"El equipo no respondió a tiempo al {action}.");
        }

        string detail = string.Empty;
        if (session != 0)
        {
            var description = new byte[VisaNative.DescriptionLength];
            if (VisaNative.StatusDesc(session, status, description) >= 0)
            {
                detail = " (" + VisaNative.FromCString(description) + ")";
            }
        }

        throw new InstrumentException(InstrumentErrorKind.Communication, $"Falla de comunicación VISA al {action}: 0x{status:X8}{detail}.");
    }
}
