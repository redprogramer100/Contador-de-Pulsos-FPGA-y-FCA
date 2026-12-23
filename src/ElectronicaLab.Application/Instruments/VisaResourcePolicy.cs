using System.Text.RegularExpressions;

namespace ElectronicaLab.Application.Instruments;

/// <summary>
/// Lista blanca de recursos VISA que la app puede abrir (QA4-001). VISA también abre puertos serie (<c>ASRLn::INSTR</c>)
/// y NI-VISA crea alias como <c>COM11</c>: COM11 es la CNC del laboratorio y no se abre nunca. Por eso solo se aceptan
/// instrumentos USBTMC con su nombre canónico <c>USB&lt;n&gt;::0x&lt;vid&gt;::0x&lt;pid&gt;::&lt;serie&gt;[::&lt;interfaz&gt;]::INSTR</c>
/// (sin distinguir mayúsculas). Se rechaza todo lo demás: <c>ASRL*</c>, <c>COM*</c>, <c>TCPIP*</c>, <c>GPIB*</c>, alias,
/// nombres con espacios, vacíos o nulos. La regla es fija en el código a propósito, como <c>ForbiddenSerialPorts</c>.
/// La aplican la búsqueda (no ofrece otros recursos), el cliente del FCA3100 y la fábrica VISA (última barrera antes de <c>viOpen</c>).
/// </summary>
public static partial class VisaResourcePolicy
{
    /// <summary>Mensaje para el usuario cuando se intenta usar un recurso no permitido.</summary>
    public const string Message =
        "Solo se pueden abrir instrumentos conectados por USB (recurso «USB0::0x0699::…::INSTR»). Los puertos serie (ASRL/COM), " +
        "las direcciones de red o GPIB y los alias no se abren nunca: COM11 es la CNC del laboratorio. Pulsa «Buscar» y elige el FCA3100 de la lista.";

    /// <summary><c>true</c> si el recurso se puede abrir por VISA.</summary>
    /// <param name="resourceName">Recurso tal como se pasará a <c>viOpen</c> (no se recorta: con espacios se rechaza).</param>
    /// <returns><c>true</c> solo para un recurso USBTMC <c>::INSTR</c> bien formado.</returns>
    public static bool IsAllowed(string? resourceName) =>
        !string.IsNullOrEmpty(resourceName) && UsbInstrumentPattern().IsMatch(resourceName);

    /// <summary>Lanza <see cref="InstrumentException"/> si el recurso no está permitido.</summary>
    /// <param name="resourceName">Recurso VISA.</param>
    /// <exception cref="InstrumentException">Si <see cref="IsAllowed"/> es <c>false</c> (tipo <see cref="InstrumentErrorKind.InvalidState"/>, no se reintenta).</exception>
    public static void ThrowIfNotAllowed(string? resourceName)
    {
        if (!IsAllowed(resourceName))
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, Message);
        }
    }

    // \z (y no $) para que un salto de línea final no cuele; sin espacios en ningún campo.
    [GeneratedRegex(@"\AUSB[0-9]*::0x[0-9A-F]{4}::0x[0-9A-F]{4}::[A-Z0-9_.\-]+(::[0-9]+)?::INSTR\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UsbInstrumentPattern();
}
