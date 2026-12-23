namespace ElectronicaLab.Domain.Measurement;

/// <summary>
/// Factores K del patrón y del IBP con los que se midió la última serie (se guardan y se auditan al iniciar una serie).
/// Deben ser números finitos mayores que cero; la validación se hace en Application (<c>CalibrationService</c>).
/// </summary>
/// <param name="ReferencePulsesPerLiter">K del patrón [pulsos/kg en masa–volumen; pulsos/L en volumen–volumen].</param>
/// <param name="UnderTestPulsesPerLiter">K del IBP [pulsos/L].</param>
public readonly record struct CalibrationFactors(double ReferencePulsesPerLiter, double UnderTestPulsesPerLiter)
{
    /// <summary><c>true</c> si los dos factores son números finitos mayores que cero.</summary>
    public bool IsValid => IsValidFactor(ReferencePulsesPerLiter) && IsValidFactor(UnderTestPulsesPerLiter);

    /// <summary>Comprueba los dos factores.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Si alguno no es un número finito mayor que cero.</exception>
    public void EnsureValid()
    {
        if (!IsValidFactor(ReferencePulsesPerLiter))
        {
            throw new ArgumentOutOfRangeException(nameof(ReferencePulsesPerLiter), ReferencePulsesPerLiter, "El factor K debe ser un número mayor que cero.");
        }

        if (!IsValidFactor(UnderTestPulsesPerLiter))
        {
            throw new ArgumentOutOfRangeException(nameof(UnderTestPulsesPerLiter), UnderTestPulsesPerLiter, "El factor K debe ser un número mayor que cero.");
        }
    }

    private static bool IsValidFactor(double value) => double.IsFinite(value) && value > 0;
}
