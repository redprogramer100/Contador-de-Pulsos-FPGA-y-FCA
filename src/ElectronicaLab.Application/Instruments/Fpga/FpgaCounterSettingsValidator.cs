using System.Globalization;

namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>Resultado de validar la configuración del FPGA: los errores impiden aplicarla; las advertencias solo se muestran.</summary>
/// <param name="Errors">Errores.</param>
/// <param name="Warnings">Advertencias.</param>
public sealed record FpgaSettingsValidationResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    /// <summary><c>true</c> si no hay errores.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Validación de la configuración del contador FPGA antes de enviar nada (rangos de la guía del firmware v1.3 §3.3–§3.5).
/// </summary>
public static class FpgaCounterSettingsValidator
{
    /// <summary>Canales lógicos del firmware.</summary>
    public const int ChannelCount = 4;

    /// <summary>Fuente física máxima (<c>CH:SRC n 0..11</c>).</summary>
    public const int MaxSource = 11;

    /// <summary>Filtro máximo (<c>CH:FILT n 0..255</c>).</summary>
    public const int MaxFilterCycles = 255;

    /// <summary>Ventana de frecuencia mínima [ms].</summary>
    public const int MinFrequencyGateMilliseconds = 1;

    /// <summary>Ventana de frecuencia máxima [ms].</summary>
    public const int MaxFrequencyGateMilliseconds = 40_000;

    /// <summary>Tolerancia máxima admitida para la validación frente al FCA3100 [ppm].</summary>
    public const double MaxValidationTolerancePpm = 10_000;

    /// <summary>Valida la configuración completa.</summary>
    /// <param name="settings">Configuración.</param>
    /// <returns>Errores y advertencias en español.</returns>
    public static FpgaSettingsValidationResult Validate(FpgaCounterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<string>();
        var warnings = new List<string>();
        if (settings.Reference is null || settings.UnderTest is null)
        {
            errors.Add("Falta la configuración del canal del patrón o del IBP.");
            return new FpgaSettingsValidationResult(errors, warnings);
        }

        ValidateChannel("patrón", settings.Reference, errors, warnings);
        ValidateChannel("IBP", settings.UnderTest, errors, warnings);
        if (settings.Reference.Channel == settings.UnderTest.Channel)
        {
            errors.Add("El patrón y el IBP deben usar canales distintos del contador FPGA.");
        }

        if (settings.Reference.Source == settings.UnderTest.Source)
        {
            errors.Add("El patrón y el IBP no pueden medir la misma entrada física (fuente).");
        }

        if (settings.FrequencyGateMilliseconds is < MinFrequencyGateMilliseconds or > MaxFrequencyGateMilliseconds)
        {
            errors.Add("La ventana de frecuencia debe estar entre 1 y 40 000 ms.");
        }

        if (!double.IsFinite(settings.TimeBaseCorrectionPpm) || Math.Abs(settings.TimeBaseCorrectionPpm) > FpgaCounterSettings.MaxCorrectionPpm)
        {
            errors.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"El factor de corrección de la base de tiempo debe estar entre −{FpgaCounterSettings.MaxCorrectionPpm:0} y +{FpgaCounterSettings.MaxCorrectionPpm:0} ppm."));
        }

        if (!double.IsFinite(settings.ValidationTolerancePpm) || settings.ValidationTolerancePpm <= 0 || settings.ValidationTolerancePpm > MaxValidationTolerancePpm)
        {
            errors.Add("La tolerancia de la validación debe ser mayor que 0 y no superar 10 000 ppm.");
        }

        if (settings.LastPortName is not null && ForbiddenSerialPorts.IsForbidden(settings.LastPortName))
        {
            errors.Add(ForbiddenSerialPorts.Message);
        }

        return new FpgaSettingsValidationResult(errors, warnings);
    }

    private static void ValidateChannel(string role, FpgaChannelSettings channel, List<string> errors, List<string> warnings)
    {
        if (channel.Channel is < 1 or > ChannelCount)
        {
            errors.Add($"Canal del {role}: debe ser C1, C2, C3 o C4.");
        }

        if (channel.Source is < 0 or > MaxSource)
        {
            errors.Add($"Canal del {role}: la fuente física debe estar entre 0 y 11.");
        }

        if (channel.FilterCycles is < 0 or > MaxFilterCycles)
        {
            errors.Add($"Canal del {role}: el filtro de ruido debe estar entre 0 y 2550 ns (0 a 255 ciclos de 10 ns).");
        }

        if (string.IsNullOrWhiteSpace(channel.Role))
        {
            errors.Add($"Canal del {role}: falta el rótulo.");
        }

        if (!Enum.IsDefined(channel.Edge) || channel.Edge == FpgaEdge.Off)
        {
            errors.Add($"Canal del {role}: el flanco no puede estar apagado (no contaría pulsos).");
        }
        else if (channel.Edge == FpgaEdge.Both)
        {
            warnings.Add($"Canal del {role}: con «ambos flancos» se cuenta el doble de pulsos; no lo uses para calibrar.");
        }
    }
}
