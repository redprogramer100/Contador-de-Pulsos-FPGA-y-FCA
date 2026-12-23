using System.Globalization;
using ElectronicaLab.Application.Instruments;

namespace ElectronicaLab.Infrastructure.Instruments.Fca3100;

/// <summary>
/// Comandos y respuestas SCPI del FCA3000/FCA3100 (manual del programador, Tektronix 077-0493-01). Funciones puras:
/// se prueban sin equipo. Orden: <c>*RST</c> y <c>CONF</c> primero (CONF puede cambiar cualquier ajuste), después
/// las entradas (atenuación antes que el nivel) y al final la adquisición y el armado.
/// </summary>
public static class Fca3100Scpi
{
    /// <summary>Id. de fabricante USB de Tektronix.</summary>
    public const int TektronixUsbVendorId = 0x0699;

    /// <summary>Expresión VISA para buscar instrumentos USB.</summary>
    public const string UsbSearchExpression = "USB?*INSTR";

    /// <summary>Valor SCPI que significa "sin dato" (9.91E37).</summary>
    public const double ScpiNotANumber = 9.91e37;

    /// <summary>Secuencia de configuración y armado.</summary>
    /// <param name="settings">Configuración validada.</param>
    /// <returns>Comandos en orden.</returns>
    public static IReadOnlyList<string> BuildArmSequence(Fca3100Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var commands = new List<string> { "*RST", "*CLS" };
        commands.Add(settings.Mode == Fca3100Mode.Totalize
            ? "CONF:TOT:CONT (@1),(@2)"
            : Invariant($"CONF:FREQ (@{(int)settings.FrequencyInput})"));
        AddInput(commands, "INP", settings.ChannelA);
        AddInput(commands, "INP2", settings.ChannelB);
        if (settings.Mode == Fca3100Mode.Frequency)
        {
            commands.Add(Invariant($"ACQ:APER {settings.ApertureSeconds:G9}"));
        }

        commands.Add("FORM ASC");
        if (settings.Mode == Fca3100Mode.Totalize)
        {
            // Conteo continuo con la compuerta cerrada: listo para TOT:GATE ON.
            commands.Add("INIT:CONT ON");
            commands.Add("TOT:GATE OFF");
        }
        else
        {
            commands.Add("INIT:CONT OFF");
        }

        return commands;
    }

    /// <summary><c>true</c> si la respuesta de <c>SYST:ERR?</c> indica "sin errores" (código 0).</summary>
    /// <param name="response">Respuesta, p. ej. <c>0,"No error"</c>.</param>
    /// <returns>Resultado.</returns>
    public static bool IsNoError(string response)
    {
        string code = (response ?? string.Empty).Split(',', 2)[0].Trim();
        return int.TryParse(code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) && value == 0;
    }

    /// <summary>Interpreta el resultado de totalizar A y B (<c>FETC:ARR? -1</c> → "a,b").</summary>
    /// <param name="response">Respuesta.</param>
    /// <returns>Pulsos de A y B.</returns>
    /// <exception cref="InstrumentException">Si no hay dos números válidos.</exception>
    public static (long PulsesA, long PulsesB) ParseTotalize(string response)
    {
        string[] parts = (response ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !TryParseNumber(parts[0], out double a) || !TryParseNumber(parts[1], out double b) || a < 0 || b < 0)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidResponse, "La respuesta del conteo no tiene dos valores válidos (A y B).");
        }

        return ((long)Math.Round(a), (long)Math.Round(b));
    }

    /// <summary>Interpreta una frecuencia en ASCII. <c>null</c> si el equipo devolvió "sin dato" (9.91E37).</summary>
    /// <param name="response">Respuesta.</param>
    /// <returns>Frecuencia [Hz] o <c>null</c>.</returns>
    /// <exception cref="InstrumentException">Si no es un número.</exception>
    public static double? ParseFrequency(string response)
    {
        string first = (response ?? string.Empty).Split(',', 2)[0].Trim();
        if (!TryParseNumber(first, out double value))
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidResponse, "La respuesta de frecuencia no es un número.");
        }

        return value >= ScpiNotANumber * 0.99 || value < 0 ? null : value;
    }

    /// <summary><c>true</c> si el recurso VISA es un instrumento USB de Tektronix (segundo campo = 0x0699).</summary>
    /// <param name="resourceName">Recurso, p. ej. <c>USB0::0x0699::0x3001::C012345::INSTR</c>.</param>
    /// <returns>Resultado.</returns>
    public static bool IsTektronixUsb(string resourceName)
    {
        string[] parts = (resourceName ?? string.Empty).Split("::");
        if (parts.Length < 3 || !parts[0].StartsWith("USB", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string vid = parts[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? parts[1][2..] : parts[1];
        return int.TryParse(vid, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int id) && id == TektronixUsbVendorId;
    }

    private static void AddInput(List<string> commands, string prefix, ChannelInputSettings input)
    {
        commands.Add(Invariant($"{prefix}:ATT {input.Attenuation}"));
        commands.Add(input.Impedance == InputImpedance.FiftyOhm ? $"{prefix}:IMP 50" : $"{prefix}:IMP 1E6");
        commands.Add(input.Coupling == InputCoupling.AC ? $"{prefix}:COUP AC" : $"{prefix}:COUP DC");
        commands.Add($"{prefix}:LEV:AUTO OFF");
        commands.Add(Invariant($"{prefix}:LEV {input.TriggerLevelVolts:0.###}"));
        commands.Add(input.Slope == TriggerSlope.Negative ? $"{prefix}:SLOP NEG" : $"{prefix}:SLOP POS");
        commands.Add(input.AnalogFilter ? $"{prefix}:FILT ON" : $"{prefix}:FILT OFF");
        if (input.DigitalFilter)
        {
            commands.Add(Invariant($"{prefix}:FILT:DIG:FREQ {input.DigitalFilterMaxHz:G9}"));
        }

        commands.Add(input.DigitalFilter ? $"{prefix}:FILT:DIG ON" : $"{prefix}:FILT:DIG OFF");
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
