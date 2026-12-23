using ElectronicaLab.Domain.Measurement;

namespace ElectronicaLab.Application.Measurement;

/// <summary>Factores K vigentes y quién los aplicó por última vez.</summary>
/// <param name="Factors">Factores K.</param>
/// <param name="ChangedUtc">Momento del cambio (UTC).</param>
/// <param name="ChangedBy">Usuario que los aplicó.</param>
public sealed record CalibrationRecord(CalibrationFactors Factors, DateTimeOffset ChangedUtc, string ChangedBy);

/// <summary>Persistencia de los factores K (archivo protegido con HMAC en Infrastructure; QA-007).</summary>
public interface ICalibrationStore
{
    /// <summary>Factores guardados, o <c>null</c> si nunca se cambiaron o el archivo no es válido.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<CalibrationRecord?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Guarda los factores.</summary>
    /// <param name="record">Registro.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SaveAsync(CalibrationRecord record, CancellationToken cancellationToken = default);
}

/// <summary>
/// Cambio de factores K. Decisión del usuario (QA-005): cualquier usuario autenticado puede cambiarlos, y cada cambio se
/// audita (<c>CalibrationFactorsChanged</c>, con usuario y valores anterior y nuevo) y se persiste para sobrevivir al reinicio.
/// </summary>
public interface ICalibrationService
{
    /// <summary>Último cambio guardado, o <c>null</c> si se usan los valores de fábrica.</summary>
    CalibrationRecord? LastChange { get; }

    /// <summary>Factores en uso: los últimos guardados o, si nunca se cambiaron, los de fábrica (<c>Measurement</c> en appsettings).</summary>
    CalibrationFactors Current { get; }

    /// <summary>Carga los factores guardados (o los de fábrica). Lo hace un paso de la carga.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Aplica, audita y persiste nuevos factores.</summary>
    /// <param name="factors">Factores (&gt; 0, finitos).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Registro guardado.</returns>
    /// <exception cref="UnauthorizedAccessException">Si no hay sesión.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si algún K no es válido.</exception>
    Task<CalibrationRecord> ApplyAsync(CalibrationFactors factors, CancellationToken cancellationToken = default);
}
