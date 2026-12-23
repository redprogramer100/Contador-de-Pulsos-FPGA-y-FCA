using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Punto del certificado de un patrón: caudal, MF e incertidumbre opcional.</summary>
public sealed partial class StandardPointViewModel : CertificatePointViewModel
{
    /// <summary>Caudal (en las unidades con que se evalúa MFp(Q)).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlowInvalid), nameof(IsComplete))]
    private string _flowText = string.Empty;

    /// <summary>Factor del medidor del patrón en ese caudal.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeterFactorInvalid), nameof(IsComplete))]
    private string _meterFactorText = string.Empty;

    /// <summary>Incertidumbre expandida del MF (opcional).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UncertaintyInvalid), nameof(IsComplete))]
    private string _uncertaintyText = string.Empty;

    /// <summary><c>true</c> si el caudal está escrito y no es un número mayor que cero.</summary>
    public bool FlowInvalid => !string.IsNullOrWhiteSpace(FlowText) && !(EditorNumber.TryParse(FlowText, out double flow) && flow > 0);

    /// <summary><c>true</c> si el MF está escrito y no es un número mayor que cero.</summary>
    public bool MeterFactorInvalid => !string.IsNullOrWhiteSpace(MeterFactorText) && !(EditorNumber.TryParse(MeterFactorText, out double factor) && factor > 0);

    /// <summary><c>true</c> si la incertidumbre está escrita y no es un número mayor o igual que cero.</summary>
    public bool UncertaintyInvalid => !string.IsNullOrWhiteSpace(UncertaintyText) && !(EditorNumber.TryParse(UncertaintyText, out double uncertainty) && uncertainty >= 0);

    /// <inheritdoc />
    public override bool IsComplete => TryGetFlowAndFactor(out _, out _) && !UncertaintyInvalid;

    /// <summary>Crea la fila a partir del modelo.</summary>
    /// <param name="point">Punto guardado.</param>
    /// <returns>Fila.</returns>
    public static StandardPointViewModel FromModel(PuntoCertificadoPatron point)
    {
        ArgumentNullException.ThrowIfNull(point);
        return new StandardPointViewModel
        {
            FlowText = EditorNumber.Format(point.Caudal),
            MeterFactorText = EditorNumber.Format(point.FactorMedidor),
            UncertaintyText = EditorNumber.Format(point.Incertidumbre),
        };
    }

    /// <summary>Copia de la fila (comando «Duplicar punto»).</summary>
    /// <returns>Copia.</returns>
    public StandardPointViewModel Clone() => new() { FlowText = FlowText, MeterFactorText = MeterFactorText, UncertaintyText = UncertaintyText };

    /// <summary>Caudal y MF, si los dos son válidos.</summary>
    /// <param name="flow">Caudal.</param>
    /// <param name="meterFactor">MF.</param>
    /// <returns><c>true</c> si se pudieron leer.</returns>
    public bool TryGetFlowAndFactor(out double flow, out double meterFactor)
    {
        meterFactor = double.NaN;
        return EditorNumber.TryParse(FlowText, out flow) && flow > 0 && EditorNumber.TryParse(MeterFactorText, out meterFactor) && meterFactor > 0;
    }

    /// <summary>Convierte la fila al modelo.</summary>
    /// <returns>Punto.</returns>
    /// <exception cref="InvalidOperationException">Si la fila no es válida (comprobar antes con <see cref="IsComplete"/>).</exception>
    public PuntoCertificadoPatron ToModel()
    {
        if (!IsComplete || !TryGetFlowAndFactor(out double flow, out double factor))
        {
            throw new InvalidOperationException("El punto del certificado no es válido.");
        }

        return new PuntoCertificadoPatron(flow, factor, EditorNumber.TryParse(UncertaintyText, out double uncertainty) ? uncertainty : null);
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> Describe(string owner)
    {
        var problems = new List<string>();
        if (!(EditorNumber.TryParse(FlowText, out double flow) && flow > 0))
        {
            problems.Add($"{owner}: escribe el caudal (un número mayor que cero).");
        }

        if (!(EditorNumber.TryParse(MeterFactorText, out double factor) && factor > 0))
        {
            problems.Add($"{owner}: escribe el MF (un número mayor que cero, p. ej. 0,9995).");
        }

        if (UncertaintyInvalid)
        {
            problems.Add($"{owner}: la incertidumbre debe ser un número mayor o igual que cero, o quedar vacía.");
        }

        return problems;
    }
}
