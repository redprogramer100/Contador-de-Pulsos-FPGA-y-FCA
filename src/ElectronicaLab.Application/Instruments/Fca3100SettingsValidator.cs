using System.Globalization;

namespace ElectronicaLab.Application.Instruments;

/// <summary>Resultado de validar la configuración: los errores impiden armar; las advertencias solo se muestran.</summary>
/// <param name="Errors">Errores.</param>
/// <param name="Warnings">Advertencias.</param>
public sealed record Fca3100ValidationResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    /// <summary><c>true</c> si no hay errores.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Validación de rangos del FCA3100 antes de enviar nada al equipo (datos del manual del programador).</summary>
public static class Fca3100SettingsValidator
{
    /// <summary>Frecuencia mínima del filtro digital [Hz].</summary>
    public const double MinDigitalFilterHz = 1;

    /// <summary>Frecuencia máxima del filtro digital [Hz].</summary>
    public const double MaxDigitalFilterHz = 50e6;

    /// <summary>Valida la configuración completa.</summary>
    /// <param name="settings">Configuración.</param>
    /// <returns>Errores y advertencias en español.</returns>
    public static Fca3100ValidationResult Validate(Fca3100Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<string>();
        var warnings = new List<string>();
        ValidateChannel("A", settings.ChannelA, errors, warnings);
        ValidateChannel("B", settings.ChannelB, errors, warnings);

        if (settings.Mode == Fca3100Mode.Frequency
            && (!double.IsFinite(settings.ApertureSeconds)
                || settings.ApertureSeconds < Fca3100Settings.MinApertureSeconds
                || settings.ApertureSeconds > Fca3100Settings.MaxApertureSeconds))
        {
            errors.Add("La apertura debe estar entre 20 ns y 1000 s.");
        }

        if (!Enum.IsDefined(settings.FrequencyInput))
        {
            errors.Add("El canal de frecuencia debe ser A o B.");
        }

        if (settings.LastResource is not null && !VisaResourcePolicy.IsAllowed(settings.LastResource))
        {
            errors.Add(VisaResourcePolicy.Message);
        }

        return new Fca3100ValidationResult(errors, warnings);
    }

    private static void ValidateChannel(string name, ChannelInputSettings channel, List<string> errors, List<string> warnings)
    {
        double limit = channel.TriggerLevelLimitVolts;
        if (!double.IsFinite(channel.TriggerLevelVolts) || Math.Abs(channel.TriggerLevelVolts) > limit)
        {
            errors.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"Canal {name}: el nivel de disparo debe estar entre −{limit:0} V y +{limit:0} V con atenuación {channel.Attenuation}x."));
        }

        if (channel.Impedance == InputImpedance.FiftyOhm)
        {
            warnings.Add($"Canal {name}: con 50 Ω la entrada se daña por encima de 12 Vrms y carga la salida de tu acondicionador. Usa 1 MΩ salvo que sepas que lo necesitas.");
        }

        if (channel.Coupling == InputCoupling.AC)
        {
            warnings.Add($"Canal {name}: con acoplamiento AC una señal cuadrada de 0–5 V se centra en 0 V; ajusta el nivel de disparo cerca de 0 V.");
        }

        if (channel.DigitalFilter
            && (!double.IsFinite(channel.DigitalFilterMaxHz) || channel.DigitalFilterMaxHz < MinDigitalFilterHz || channel.DigitalFilterMaxHz > MaxDigitalFilterHz))
        {
            errors.Add($"Canal {name}: la frecuencia máxima del filtro digital debe estar entre 1 Hz y 50 MHz.");
        }

        if (string.IsNullOrWhiteSpace(channel.Role))
        {
            errors.Add($"Canal {name}: indica qué medidor está conectado (p. ej. Patrón o IBP).");
        }
    }
}
