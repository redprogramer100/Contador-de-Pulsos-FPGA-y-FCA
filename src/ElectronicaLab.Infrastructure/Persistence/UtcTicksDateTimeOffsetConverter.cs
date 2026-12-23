using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ElectronicaLab.Infrastructure.Persistence;

/// <summary>
/// Guarda <see cref="DateTimeOffset"/> como ticks UTC (entero exacto y ordenable). SQLite no sabe comparar ni ordenar
/// fechas con zona guardadas como texto; todas las fechas de la app son UTC, así que no se pierde información.
/// </summary>
public sealed class UtcTicksDateTimeOffsetConverter : ValueConverter<DateTimeOffset, long>
{
    /// <summary>Crea el conversor.</summary>
    public UtcTicksDateTimeOffsetConverter()
        : base(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
    {
    }
}
