namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Veredicto de la validación del contador FPGA frente al FCA3100 (QA4-005). La vista dispara colores e iconos sobre este
/// valor y no sobre el texto: así un «No cumple» nunca puede pintarse como «Cumple» por un cambio de redacción.
/// </summary>
public enum CounterValidationVerdict
{
    /// <summary>No hay validación: se midió con un solo contador.</summary>
    NotApplicable,

    /// <summary>Se midió con «Ambos», pero ninguna fila se midió a la vez con los dos contadores.</summary>
    NoSimultaneousRows,

    /// <summary>Cumple: la media de la diferencia de frecuencia está dentro de la tolerancia en el patrón y en el IBP.</summary>
    Passes,

    /// <summary>No cumple: la media de la diferencia de frecuencia supera la tolerancia en el patrón o en el IBP.</summary>
    Fails,
}
