using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.Instruments;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Configuración editable de una entrada del FCA3100 (A = patrón, B = IBP por defecto).</summary>
public sealed partial class ChannelSettingsViewModel : ObservableObject
{
    /// <summary>Rótulo del medidor conectado ("Patrón", "IBP").</summary>
    [ObservableProperty]
    private string _role = string.Empty;

    /// <summary>Rango de la señal (decide la atenuación 1x/10x).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AttenuationText), nameof(TriggerRangeText))]
    private SignalRange _range;

    /// <summary>Impedancia.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiftyOhm))]
    private InputImpedance _impedance;

    /// <summary>Acoplamiento.</summary>
    [ObservableProperty]
    private InputCoupling _coupling;

    /// <summary>Nivel de disparo en texto (acepta coma o punto).</summary>
    [ObservableProperty]
    private string _triggerLevelText = string.Empty;

    /// <summary>Flanco.</summary>
    [ObservableProperty]
    private TriggerSlope _slope;

    /// <summary>Filtro analógico de 100 kHz.</summary>
    [ObservableProperty]
    private bool _analogFilter;

    /// <summary>Filtro digital.</summary>
    [ObservableProperty]
    private bool _digitalFilter;

    /// <summary>Frecuencia máxima esperada para el filtro digital [Hz] en texto.</summary>
    [ObservableProperty]
    private string _digitalFilterMaxHzText = string.Empty;

    /// <summary>Crea el ViewModel con una configuración.</summary>
    /// <param name="input">Entrada (A/B).</param>
    /// <param name="settings">Valores iniciales.</param>
    public ChannelSettingsViewModel(CounterInput input, ChannelInputSettings settings)
    {
        Input = input;
        Load(settings);
    }

    /// <summary>Entrada del contador.</summary>
    public CounterInput Input { get; }

    /// <summary>Título de la tarjeta ("Canal A").</summary>
    public string Title => "Canal " + Input;

    /// <summary>Atenuación resultante.</summary>
    public string AttenuationText => Range == SignalRange.ZeroToTwelveVolts ? "Atenuación 10x (automática)" : "Atenuación 1x";

    /// <summary>Rango permitido del nivel de disparo.</summary>
    public string TriggerRangeText => Range == SignalRange.ZeroToTwelveVolts ? "Entre −50 V y +50 V" : "Entre −5 V y +5 V";

    /// <summary><c>true</c> si se eligió 50 Ω (se muestra una advertencia).</summary>
    public bool IsFiftyOhm => Impedance == InputImpedance.FiftyOhm;

    /// <summary>Carga valores.</summary>
    /// <param name="settings">Configuración.</param>
    public void Load(ChannelInputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Role = settings.Role;
        Range = settings.Range;
        Impedance = settings.Impedance;
        Coupling = settings.Coupling;
        TriggerLevelText = settings.TriggerLevelVolts.ToString("0.###", CultureInfo.CurrentCulture);
        Slope = settings.Slope;
        AnalogFilter = settings.AnalogFilter;
        DigitalFilter = settings.DigitalFilter;
        DigitalFilterMaxHzText = settings.DigitalFilterMaxHz.ToString("0.###", CultureInfo.CurrentCulture);
    }

    /// <summary>Convierte a configuración. Los textos no numéricos se devuelven como <see cref="double.NaN"/> (los rechaza la validación).</summary>
    /// <returns>Configuración.</returns>
    public ChannelInputSettings ToSettings() => new(
        Role.Trim(), Range, Impedance, Coupling, ParseNumber(TriggerLevelText), Slope, AnalogFilter, DigitalFilter, ParseNumber(DigitalFilterMaxHzText));

    /// <summary>Interpreta un número con coma o punto decimal (sin separador de miles).</summary>
    /// <param name="text">Texto.</param>
    /// <returns>Número o <see cref="double.NaN"/>.</returns>
    internal static double ParseNumber(string? text) =>
        double.TryParse((text ?? string.Empty).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : double.NaN;
}
