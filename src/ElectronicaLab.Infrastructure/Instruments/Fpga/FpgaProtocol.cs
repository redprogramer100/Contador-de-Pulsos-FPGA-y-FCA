using System.Globalization;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Infrastructure.Instruments.Fpga;

/// <summary>
/// Protocolo ASCII del contador FPGA IBMETRO (firmware v1.3, guía <c>docs/guia_programa_csharp.md</c> del proyecto del
/// contador). Funciones puras: interpretar líneas con las expresiones de la guía §6 (cultura invariante; el tiempo con
/// <see cref="decimal"/> para conservar los 9 decimales) y construir comandos (≤ 63 caracteres).
/// </summary>
public static partial class FpgaProtocol
{
    /// <summary>Longitud máxima de una línea de comando (más larga: <c>ERR 5</c>).</summary>
    public const int MaxCommandLength = 63;

    /// <summary>Valor máximo de un contador de 40 bits.</summary>
    public const long MaxCount = (1L << 40) - 1;

    /// <summary>Compuerta mínima de <c>GATE</c> [ms].</summary>
    public const long MinGateMilliseconds = 1;

    /// <summary>Compuerta máxima de <c>GATE</c> [ms] (30 días).</summary>
    public const long MaxGateMilliseconds = 2_592_000_000;

    /// <summary>Ventana mínima de frecuencia (<c>FREQ:GATE</c>) [ms].</summary>
    public const int MinFrequencyGateMilliseconds = 1;

    /// <summary>Ventana máxima de frecuencia (<c>FREQ:GATE</c>) [ms].</summary>
    public const int MaxFrequencyGateMilliseconds = 40_000;

    /// <summary>Número de canales lógicos del firmware.</summary>
    public const int ChannelCount = 4;

    /// <summary>Fuente física máxima de <c>CH:SRC</c>.</summary>
    public const int MaxSource = 11;

    /// <summary>Filtro de ruido máximo de <c>CH:FILT</c> [ciclos de 10 ns] (2550 ns).</summary>
    public const int MaxFilterCycles = 255;

    /// <summary>Prefijo que identifica al contador en <c>*IDN?</c> (fabricante y modelo).</summary>
    public const string IdentityPrefix = "IBMETRO,CONTADOR-FPGA";

    /// <summary>Respuesta de los comandos que no devuelven datos.</summary>
    public const string Ok = "OK";

    /// <summary>Alarmas que invalidan una lectura (desborde de contador y PLL desenganchado).</summary>
    public const FpgaAlarms InvalidatingAlarms = FpgaAlarms.CounterOverflow | FpgaAlarms.PllUnlocked;

    /// <summary><c>true</c> si la respuesta a <c>*IDN?</c> es la del contador IBMETRO.</summary>
    /// <param name="response">Respuesta.</param>
    /// <returns><c>true</c> si empieza por <see cref="IdentityPrefix"/>.</returns>
    public static bool IsCounterIdentity(string? response) =>
        response is not null && response.Trim().StartsWith(IdentityPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>true</c> si la línea es <c>OK</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <returns><c>true</c> si es OK.</returns>
    public static bool IsOk(string? line) => string.Equals(line?.Trim(), Ok, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>true</c> si la línea es un mensaje espontáneo (empieza por <c>!</c>).</summary>
    /// <param name="line">Línea.</param>
    /// <returns><c>true</c> si es espontáneo.</returns>
    public static bool IsSpontaneous(string line) => line.Length > 0 && line[0] == '!';

    /// <summary>Interpreta <c>ERR n</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <param name="code">Código (puede no estar definido en <see cref="FpgaErrorCode"/>).</param>
    /// <returns><c>true</c> si la línea es un error.</returns>
    public static bool TryParseError(string? line, out FpgaErrorCode code)
    {
        Match match = RxErr().Match(line?.Trim() ?? string.Empty);
        code = match.Success ? (FpgaErrorCode)int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : default;
        return match.Success;
    }

    /// <summary>Mensaje en español para un <c>ERR n</c>.</summary>
    /// <param name="code">Código.</param>
    /// <param name="command">Comando que lo produjo.</param>
    /// <returns>Mensaje.</returns>
    public static string ErrorMessage(FpgaErrorCode code, string command) => code switch
    {
        FpgaErrorCode.UnknownCommand => $"El contador FPGA no reconoce el comando «{command}» (ERR 1). ¿El firmware es la v1.2 o posterior?",
        FpgaErrorCode.InvalidArgument => $"El contador FPGA rechazó un valor de «{command}» (ERR 2: fuera de rango o canal inexistente).",
        FpgaErrorCode.ManualMode => "El selector del contador FPGA está en MANUAL (ERR 3). Ponlo en AUTO y vuelve a intentar.",
        FpgaErrorCode.Busy => "El contador FPGA ya está midiendo (ERR 4: ocupado). Espera a que termine o pulsa Parar.",
        FpgaErrorCode.LineTooLong => $"El comando «{command}» es demasiado largo para el contador FPGA (ERR 5).",
        _ => $"El contador FPGA respondió ERR {(int)code} a «{command}».",
    };

    /// <summary>Tipo de falla para un <c>ERR n</c>: modo manual y ocupado son estados, el resto es un rechazo.</summary>
    /// <param name="code">Código.</param>
    /// <returns>Tipo de falla.</returns>
    public static InstrumentErrorKind ErrorKind(FpgaErrorCode code) =>
        code is FpgaErrorCode.ManualMode or FpgaErrorCode.Busy ? InstrumentErrorKind.InvalidState : InstrumentErrorKind.InstrumentRejected;

    /// <summary>Interpreta <c>CNT …</c>, <c>FIN …</c> o <c>!FIN …</c> (conteo coherente de los canales).</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Conteo (canales ausentes = 0).</returns>
    /// <exception cref="InstrumentException">Si el formato no es el esperado (<c>InvalidResponse</c>).</exception>
    public static FpgaCounts ParseCounts(string line)
    {
        Match match = RxCnt().Match(line?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            throw Invalid("conteo", line);
        }

        decimal seconds = ParseSeconds(match.Groups[2].Value, line);
        var counts = new long[ChannelCount];
        var seen = new HashSet<int>();
        foreach (Match channel in RxCh().Matches(match.Groups[3].Value))
        {
            int number = int.Parse(channel.Groups[1].Value, CultureInfo.InvariantCulture);
            if (number < 1 || !seen.Add(number)
                || !long.TryParse(channel.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long value)
                || value > MaxCount)
            {
                throw Invalid("conteo", line);
            }

            // El firmware puede compilarse con hasta 8 canales; la app usa C1..C4.
            if (number <= ChannelCount)
            {
                counts[number - 1] = value;
            }
        }

        return new FpgaCounts(seconds, counts[0], counts[1], counts[2], counts[3]);
    }

    /// <summary>Interpreta <c>FRQn=&lt;f&gt; N=&lt;n&gt; M=&lt;m&gt;</c> o <c>FRQn=NAN</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Frecuencia sin corregir; con N y M se calcula N·10⁸/M (más decimales que los 3 impresos).</returns>
    /// <exception cref="InstrumentException">Si el formato no es el esperado.</exception>
    public static FpgaFrequency ParseFrequency(string line)
    {
        Match match = RxFrq().Match(line?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            throw Invalid("frecuencia", line);
        }

        int channel = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (match.Groups[2].Value == "NAN")
        {
            return new FpgaFrequency(channel, null, null, null);
        }

        double printed = double.Parse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!match.Groups[3].Success)
        {
            return new FpgaFrequency(channel, printed, null, null);
        }

        if (!long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long edges)
            || !long.TryParse(match.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long cycles))
        {
            throw Invalid("frecuencia", line);
        }

        double hz = cycles > 0 ? edges * 100_000_000d / cycles : printed;
        return new FpgaFrequency(channel, hz, edges, cycles);
    }

    /// <summary>Interpreta <c>STAT EST=… MODO=… CH=… T=… REST=… ALM=…</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Estado.</returns>
    /// <exception cref="InstrumentException">Si el formato no es el esperado.</exception>
    public static FpgaStatus ParseStatus(string line)
    {
        Match match = RxStat().Match(line?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            throw Invalid("estado", line);
        }

        FpgaMeasurementState state = match.Groups[1].Value.ToUpperInvariant() switch
        {
            "IDLE" => FpgaMeasurementState.Idle,
            "ARM" => FpgaMeasurementState.Armed,
            "CONT" => FpgaMeasurementState.Counting,
            "FIN" => FpgaMeasurementState.Finished,
            _ => throw Invalid("estado", line),
        };
        FpgaMode mode = ParseModeWord(match.Groups[2].Value) ?? throw Invalid("estado", line);
        int[] channels = match.Groups[3].Value.Length == 0
            ? []
            : match.Groups[3].Value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(item => int.Parse(item, CultureInfo.InvariantCulture))
                .ToArray();
        decimal seconds = ParseSeconds(match.Groups[4].Value, line);
        if (!long.TryParse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long remaining))
        {
            throw Invalid("estado", line);
        }

        return new FpgaStatus(state, mode, channels, seconds, remaining, ParseAlarmBits(match.Groups[6].Value));
    }

    /// <summary>Interpreta <c>ALM bbbbbbbb</c> (respuesta de <c>ALM?</c>) o <c>!ALM bbbbbbbb</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Alarmas.</returns>
    /// <exception cref="InstrumentException">Si el formato no es el esperado.</exception>
    public static FpgaAlarms ParseAlarmLine(string line)
    {
        Match match = RxAlm().Match(line?.Trim() ?? string.Empty);
        return match.Success ? ParseAlarmBits(match.Groups[1].Value) : throw Invalid("alarmas", line);
    }

    /// <summary>Convierte 8 bits («00100010», b7 a la izquierda) en alarmas. Los bits 6 y 7 se ignoran.</summary>
    /// <param name="bits">Texto binario de 8 caracteres.</param>
    /// <returns>Alarmas.</returns>
    public static FpgaAlarms ParseAlarmBits(string bits)
    {
        ArgumentNullException.ThrowIfNull(bits);
        if (bits.Length != 8 || bits.Any(c => c is not ('0' or '1')))
        {
            throw Invalid("alarmas", bits);
        }

        int value = Convert.ToInt32(bits, 2);
        const int knownBits = (int)(FpgaAlarms.CounterOverflow | FpgaAlarms.SignalLoss | FpgaAlarms.UartReceiveError
            | FpgaAlarms.InvalidCommand | FpgaAlarms.TransmitBufferFull | FpgaAlarms.PllUnlocked);
        return (FpgaAlarms)(value & knownBits);
    }

    /// <summary>Interpreta <c>!MODO AUTO</c> / <c>!MODO MAN</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Modo, o <c>null</c> si no es un mensaje de modo.</returns>
    public static FpgaMode? ParseModeMessage(string line)
    {
        Match match = RxModo().Match(line?.Trim() ?? string.Empty);
        return match.Success ? ParseModeWord(match.Groups[1].Value) : null;
    }

    /// <summary>Interpreta <c>!WARN REST=&lt;ms&gt;</c>.</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Milisegundos que faltan, o <c>null</c> si no es un aviso.</returns>
    public static long? ParseWarning(string line)
    {
        Match match = RxWarn().Match(line?.Trim() ?? string.Empty);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long ms) ? ms : null;
    }

    /// <summary>Interpreta <c>CHn SRC=s EDGE=e FILT=f</c> (respuesta de <c>CH? n</c>).</summary>
    /// <param name="line">Línea.</param>
    /// <returns>Canal, fuente, flanco y filtro.</returns>
    /// <exception cref="InstrumentException">Si el formato no es el esperado.</exception>
    public static (int Channel, int Source, FpgaEdge Edge, int FilterCycles) ParseChannel(string line)
    {
        Match match = RxCfg().Match(line?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            throw Invalid("configuración de canal", line);
        }

        FpgaEdge edge = match.Groups[3].Value switch
        {
            "R" => FpgaEdge.Rising,
            "F" => FpgaEdge.Falling,
            "B" => FpgaEdge.Both,
            _ => FpgaEdge.Off,
        };
        return (
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            edge,
            int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Letra del flanco para <c>CH:EDGE</c>.</summary>
    /// <param name="edge">Flanco.</param>
    /// <returns>R, F, B u O.</returns>
    public static char EdgeLetter(FpgaEdge edge) => edge switch
    {
        FpgaEdge.Rising => 'R',
        FpgaEdge.Falling => 'F',
        FpgaEdge.Both => 'B',
        FpgaEdge.Off => 'O',
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    /// <summary>Comando <c>GATE &lt;ms&gt; &lt;lista&gt;</c>.</summary>
    /// <param name="milliseconds">Duración (1 .. 2 592 000 000).</param>
    /// <param name="channels">Canales (1..4, sin repetir).</param>
    /// <returns>Comando.</returns>
    public static string Gate(long milliseconds, IReadOnlyList<int> channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, MinGateMilliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(milliseconds, MaxGateMilliseconds);
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Count == 0 || channels.Any(channel => channel is < 1 or > ChannelCount) || channels.Distinct().Count() != channels.Count)
        {
            throw new ArgumentException("Lista de canales inválida.", nameof(channels));
        }

        return Checked(string.Create(CultureInfo.InvariantCulture, $"GATE {milliseconds} {string.Join(',', channels)}"));
    }

    /// <summary>
    /// Comandos de un solo canal (<c>CH:SRC</c>, <c>CH:EDGE</c>, <c>CH:FILT</c>; diagnóstico «Probar filtro»).
    /// </summary>
    /// <param name="channel">Canal (rangos del firmware).</param>
    /// <returns>Comandos en orden.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Canal, fuente o filtro fuera de rango.</exception>
    public static IReadOnlyList<string> BuildChannelSequence(FpgaChannelSettings channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentOutOfRangeException.ThrowIfLessThan(channel.Channel, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel.Channel, ChannelCount);
        ArgumentOutOfRangeException.ThrowIfNegative(channel.Source);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel.Source, MaxSource);
        ArgumentOutOfRangeException.ThrowIfNegative(channel.FilterCycles);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel.FilterCycles, MaxFilterCycles);
        return
        [
            Checked(string.Create(CultureInfo.InvariantCulture, $"CH:SRC {channel.Channel} {channel.Source}")),
            Checked(string.Create(CultureInfo.InvariantCulture, $"CH:EDGE {channel.Channel} {EdgeLetter(channel.Edge)}")),
            Checked(string.Create(CultureInfo.InvariantCulture, $"CH:FILT {channel.Channel} {channel.FilterCycles}")),
        ];
    }

    /// <summary>
    /// Secuencia de configuración que se envía al conectar, al reconectar y al reaplicar (cada comando responde OK). Desde
    /// el firmware v1.3 el <c>CH:SRC 1 1</c> / <c>CH:SRC 2 3</c> ya es el valor de encendido, pero se sigue enviando porque
    /// es inocuo y cubre otra elección de fuente. El <c>CH:FILT</c> sí es imprescindible: la placa no lo guarda.
    /// </summary>
    /// <param name="settings">Configuración validada.</param>
    /// <returns>Comandos en orden.</returns>
    public static IReadOnlyList<string> BuildConfigureSequence(FpgaCounterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var commands = new List<string>();
        foreach (FpgaChannelSettings channel in new[] { settings.Reference, settings.UnderTest })
        {
            // CH:SRC primero: con los BNC a 5 V el patrón va en la fuente 1 y el IBP en la 3 (otra elección se pierde al apagar).
            commands.Add(Checked(string.Create(CultureInfo.InvariantCulture, $"CH:SRC {channel.Channel} {channel.Source}")));
        }

        foreach (FpgaChannelSettings channel in new[] { settings.Reference, settings.UnderTest })
        {
            commands.Add(Checked(string.Create(CultureInfo.InvariantCulture, $"CH:EDGE {channel.Channel} {EdgeLetter(channel.Edge)}")));
            commands.Add(Checked(string.Create(CultureInfo.InvariantCulture, $"CH:FILT {channel.Channel} {channel.FilterCycles}")));
        }

        commands.Add(Checked(string.Create(CultureInfo.InvariantCulture, $"FREQ:GATE {settings.FrequencyGateMilliseconds}")));
        commands.Add("GATE:DEL 0");
        commands.Add("ALM:CLR");
        return commands;
    }

    private static string Checked(string command) =>
        command.Length <= MaxCommandLength ? command : throw new ArgumentException($"Comando de más de {MaxCommandLength} caracteres: {command}");

    private static decimal ParseSeconds(string text, string? line) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal seconds)
            ? seconds
            : throw Invalid("tiempo", line);

    private static FpgaMode? ParseModeWord(string word) => word.ToUpperInvariant() switch
    {
        "AUTO" => FpgaMode.Auto,
        "MAN" => FpgaMode.Manual,
        _ => null,
    };

    private static InstrumentException Invalid(string what, string? line) => new(
        InstrumentErrorKind.InvalidResponse,
        $"Respuesta de {what} del contador FPGA con formato inesperado: «{Shorten(line)}».");

    private static string Shorten(string? line)
    {
        string text = line ?? string.Empty;
        return text.Length <= 80 ? text : text[..80] + "…";
    }

    [GeneratedRegex(@"^(CNT|FIN|!FIN) T=(\d+\.\d{9})((?: C\d=\d+)+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RxCnt();

    [GeneratedRegex(@"C(\d)=(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex RxCh();

    [GeneratedRegex(@"^FRQ(\d)=(NAN|\d+\.\d{3})(?: N=(\d+) M=(\d+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex RxFrq();

    [GeneratedRegex(@"^STAT EST=(\w+) MODO=(\w+) CH=([\d,]*) T=(\d+\.\d{9}) REST=(\d+) ALM=([01]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex RxStat();

    [GeneratedRegex(@"^!?ALM ([01]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex RxAlm();

    [GeneratedRegex(@"^!WARN REST=(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RxWarn();

    [GeneratedRegex(@"^!MODO (AUTO|MAN)$", RegexOptions.CultureInvariant)]
    private static partial Regex RxModo();

    [GeneratedRegex(@"^CH(\d) SRC=(\d+) EDGE=([RFBO]) FILT=(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RxCfg();

    [GeneratedRegex(@"^ERR (\d)$", RegexOptions.CultureInvariant)]
    private static partial Regex RxErr();
}
