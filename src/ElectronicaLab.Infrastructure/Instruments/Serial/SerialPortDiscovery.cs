using System.Globalization;
using System.IO.Ports;
using System.Security;
using ElectronicaLab.Application.Instruments.Fpga;
using Microsoft.Win32;

namespace ElectronicaLab.Infrastructure.Instruments.Serial;

/// <summary>
/// Búsqueda de puertos serie <b>sin abrir ninguno</b>: nombres de <see cref="SerialPort.GetPortNames"/> y, para reconocer el
/// FT232RL del contador (VID 0403, PID 6001), la clave de solo lectura
/// <c>HKLM\SYSTEM\CurrentControlSet\Enum\FTDIBUS\VID_0403+PID_6001*\*\Device Parameters\PortName</c>. Sin
/// <c>System.Management</c>. Los puertos de <see cref="ForbiddenSerialPorts"/> no se devuelven nunca.
/// </summary>
public static class SerialPortDiscovery
{
    /// <summary>Prefijo del identificador del FT232RL en el bus FTDI.</summary>
    public const string FtdiCounterDevicePrefix = "VID_0403+PID_6001";

    private const string FtdiBusKey = @"SYSTEM\CurrentControlSet\Enum\FTDIBUS";
    private const string DefaultFtdiDescription = "USB Serial Port (FT232R)";

    /// <summary>Puertos del sistema, primero los FT232RL y después el resto por número.</summary>
    /// <returns>Puertos (sin los prohibidos).</returns>
    public static IReadOnlyList<SerialPortCandidate> Discover() => Build(SerialPort.GetPortNames(), ReadFtdiCounterPorts());

    /// <summary>Combina la lista del sistema con los FT232RL conocidos (función pura, para las pruebas).</summary>
    /// <param name="systemPorts">Nombres que da el sistema (pueden venir repetidos o con espacios).</param>
    /// <param name="ftdiCounterPorts">Puerto → descripción de los FT232RL registrados (pueden no estar conectados).</param>
    /// <returns>Puertos presentes y permitidos, primero los FT232RL.</returns>
    public static IReadOnlyList<SerialPortCandidate> Build(IEnumerable<string> systemPorts, IReadOnlyDictionary<string, string?> ftdiCounterPorts)
    {
        ArgumentNullException.ThrowIfNull(systemPorts);
        ArgumentNullException.ThrowIfNull(ftdiCounterPorts);
        var ftdi = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach ((string port, string? description) in ftdiCounterPorts)
        {
            ftdi[port.Trim()] = description;
        }

        return systemPorts
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(name => !ForbiddenSerialPorts.IsForbidden(name))
            .Select(name => ftdi.TryGetValue(name, out string? description)
                ? new SerialPortCandidate(name, description ?? DefaultFtdiDescription, true)
                : new SerialPortCandidate(name, null, false))
            .OrderByDescending(candidate => candidate.IsFtdiCounterCandidate)
            .ThenBy(candidate => PortNumber(candidate.PortName))
            .ThenBy(candidate => candidate.PortName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int PortNumber(string name) =>
        name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(name.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number
            : int.MaxValue;

    private static Dictionary<string, string?> ReadFtdiCounterPorts()
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey? bus = Registry.LocalMachine.OpenSubKey(FtdiBusKey, writable: false);
            if (bus is null)
            {
                return result;
            }

            foreach (string deviceName in bus.GetSubKeyNames())
            {
                if (!deviceName.StartsWith(FtdiCounterDevicePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using RegistryKey? device = bus.OpenSubKey(deviceName, writable: false);
                if (device is null)
                {
                    continue;
                }

                foreach (string instanceName in device.GetSubKeyNames())
                {
                    using RegistryKey? instance = device.OpenSubKey(instanceName, writable: false);
                    using RegistryKey? parameters = instance?.OpenSubKey("Device Parameters", writable: false);
                    if (parameters?.GetValue("PortName") is string portName && !string.IsNullOrWhiteSpace(portName))
                    {
                        result[portName.Trim()] = instance?.GetValue("FriendlyName") as string;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Sin permiso para leer el registro: se ofrecen los puertos sin marcar el FT232RL.
        }

        return result;
    }
}
