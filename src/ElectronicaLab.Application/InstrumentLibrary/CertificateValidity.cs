using System.Globalization;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>Estado de vigencia del certificado de calibración de un instrumento.</summary>
public enum CertificateValidityStatus
{
    /// <summary>Vigente, y le quedan al menos <see cref="CertificateValidity.ExpiresSoonDays"/> días.</summary>
    Valid,

    /// <summary>Vigente, pero vence en menos de <see cref="CertificateValidity.ExpiresSoonDays"/> días.</summary>
    ExpiresSoon,

    /// <summary>Vencido (la próxima calibración ya pasó o es hoy).</summary>
    Expired,
}

/// <summary>Vigencia evaluada de un certificado.</summary>
/// <param name="Status">Estado.</param>
/// <param name="NextCalibration">Fecha de la próxima calibración (fecha de calibración + vigencia).</param>
/// <param name="DaysLeft">Días que faltan hasta <paramref name="NextCalibration"/> (negativo si ya pasó).</param>
public sealed record CertificateValidityInfo(CertificateValidityStatus Status, DateTime NextCalibration, int DaysLeft)
{
    /// <summary>Texto para el usuario: "Vigente hasta 04/07/2026", "Vence en 12 días (…)" o "Vencido desde …".</summary>
    public string Text => Status switch
    {
        CertificateValidityStatus.Expired => string.Create(CultureInfo.CurrentCulture, $"Vencido desde {NextCalibration:dd/MM/yyyy}"),
        CertificateValidityStatus.ExpiresSoon => DaysLeft == 1
            ? string.Create(CultureInfo.CurrentCulture, $"Vence mañana ({NextCalibration:dd/MM/yyyy})")
            : string.Create(CultureInfo.CurrentCulture, $"Vence en {DaysLeft} días ({NextCalibration:dd/MM/yyyy})"),
        _ => string.Create(CultureInfo.CurrentCulture, $"Vigente hasta {NextCalibration:dd/MM/yyyy}"),
    };
}

/// <summary>
/// Calcula la vigencia de un certificado con la misma regla que el motor (<c>EstaVigente</c>: vigente si la próxima
/// calibración es posterior a la fecha) y avisa con <see cref="ExpiresSoonDays"/> días de antelación.
/// </summary>
public static class CertificateValidity
{
    /// <summary>Días de antelación del aviso «vence pronto».</summary>
    public const int ExpiresSoonDays = 30;

    /// <summary>Evalúa la vigencia.</summary>
    /// <param name="calibrationDate">Fecha de calibración del certificado.</param>
    /// <param name="validityYears">Años de vigencia.</param>
    /// <param name="today">Fecha de hoy (hora local; se ignora la hora).</param>
    /// <returns>Estado, próxima calibración y días restantes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si los años de vigencia son negativos.</exception>
    public static CertificateValidityInfo Evaluate(DateTime calibrationDate, int validityYears, DateTime today)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(validityYears);

        // Un dato dañado (vigencia enorme o fecha en el año 9999) no debe lanzar al sumar años (QA2-003): se topa en la fecha máxima.
        DateTime next = validityYears > DateTime.MaxValue.Year - calibrationDate.Year
            ? DateTime.MaxValue.Date
            : calibrationDate.Date.AddYears(validityYears);
        int daysLeft = (int)Math.Clamp((next - today.Date).TotalDays, int.MinValue, int.MaxValue);
        CertificateValidityStatus status = daysLeft <= 0
            ? CertificateValidityStatus.Expired
            : daysLeft < ExpiresSoonDays ? CertificateValidityStatus.ExpiresSoon : CertificateValidityStatus.Valid;
        return new CertificateValidityInfo(status, next, daysLeft);
    }
}
