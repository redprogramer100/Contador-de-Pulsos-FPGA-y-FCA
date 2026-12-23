using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Punto del certificado de un instrumento auxiliar: indicación, corrección e incertidumbre expandida.</summary>
public sealed partial class AuxiliaryPointViewModel : CertificatePointViewModel
{
    /// <summary>Lectura indicada por el instrumento (en su unidad).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndicationInvalid), nameof(IsComplete))]
    private string _indicationText = string.Empty;

    /// <summary>Corrección del certificado (se suma a la lectura).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CorrectionInvalid), nameof(IsComplete))]
    private string _correctionText = string.Empty;

    /// <summary>Incertidumbre expandida del punto.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UncertaintyInvalid), nameof(IsComplete))]
    private string _uncertaintyText = string.Empty;

    /// <summary><c>true</c> si la indicación está escrita y no es un número.</summary>
    public bool IndicationInvalid => EditorNumber.IsWrittenAndInvalid(IndicationText);

    /// <summary><c>true</c> si la corrección está escrita y no es un número.</summary>
    public bool CorrectionInvalid => EditorNumber.IsWrittenAndInvalid(CorrectionText);

    /// <summary><c>true</c> si la incertidumbre está escrita y no es un número mayor o igual que cero.</summary>
    public bool UncertaintyInvalid => !string.IsNullOrWhiteSpace(UncertaintyText) && !(EditorNumber.TryParse(UncertaintyText, out double value) && value >= 0);

    /// <inheritdoc />
    public override bool IsComplete => TryGetValues(out _, out _, out _);

    /// <summary>Crea la fila a partir del modelo.</summary>
    /// <param name="point">Punto guardado.</param>
    /// <returns>Fila.</returns>
    public static AuxiliaryPointViewModel FromModel(PuntoCertificado point)
    {
        ArgumentNullException.ThrowIfNull(point);
        return new AuxiliaryPointViewModel
        {
            IndicationText = EditorNumber.Format(point.Indicacion),
            CorrectionText = EditorNumber.Format(point.Correccion),
            UncertaintyText = EditorNumber.Format(point.Incertidumbre),
        };
    }

    /// <summary>Copia de la fila (comando «Duplicar punto»).</summary>
    /// <returns>Copia.</returns>
    public AuxiliaryPointViewModel Clone() => new() { IndicationText = IndicationText, CorrectionText = CorrectionText, UncertaintyText = UncertaintyText };

    /// <summary>Lee los tres valores si son válidos.</summary>
    /// <param name="indication">Indicación.</param>
    /// <param name="correction">Corrección.</param>
    /// <param name="uncertainty">Incertidumbre.</param>
    /// <returns><c>true</c> si los tres son válidos.</returns>
    public bool TryGetValues(out double indication, out double correction, out double uncertainty)
    {
        correction = double.NaN;
        uncertainty = double.NaN;
        return EditorNumber.TryParse(IndicationText, out indication)
            && EditorNumber.TryParse(CorrectionText, out correction)
            && EditorNumber.TryParse(UncertaintyText, out uncertainty) && uncertainty >= 0;
    }

    /// <summary>Convierte la fila al modelo.</summary>
    /// <returns>Punto.</returns>
    /// <exception cref="InvalidOperationException">Si la fila no es válida (comprobar antes con <see cref="IsComplete"/>).</exception>
    public PuntoCertificado ToModel() => TryGetValues(out double indication, out double correction, out double uncertainty)
        ? new PuntoCertificado(indication, correction, uncertainty)
        : throw new InvalidOperationException("El punto del certificado no es válido.");

    /// <inheritdoc />
    public override IReadOnlyList<string> Describe(string owner)
    {
        var problems = new List<string>();
        if (!EditorNumber.TryParse(IndicationText, out _))
        {
            problems.Add($"{owner}: escribe la indicación (un número).");
        }

        if (!EditorNumber.TryParse(CorrectionText, out _))
        {
            problems.Add($"{owner}: escribe la corrección (un número; puede ser negativa).");
        }

        if (!(EditorNumber.TryParse(UncertaintyText, out double value) && value >= 0))
        {
            problems.Add($"{owner}: escribe la incertidumbre (un número mayor o igual que cero).");
        }

        return problems;
    }
}
