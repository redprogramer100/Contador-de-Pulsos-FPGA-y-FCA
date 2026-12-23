using ElectronicaLab.Domain.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ElectronicaLab.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de <see cref="AuditEntry"/>: secuencia autoincremental que define el orden de la cadena HMAC.</summary>
public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    /// <summary>Longitud máxima del detalle.</summary>
    public const int DetailMaxLength = 256;

    /// <summary>Longitud máxima del nombre de usuario.</summary>
    public const int UserNameMaxLength = 64;

    /// <summary>Longitud máxima del nombre del equipo.</summary>
    public const int MachineNameMaxLength = 64;

    /// <summary>Longitud máxima de los hashes Base64.</summary>
    public const int HashMaxLength = 128;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AuditEntries");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).ValueGeneratedOnAdd();
        builder.Property(entry => entry.UserName).HasMaxLength(UserNameMaxLength);
        builder.Property(entry => entry.Detail).HasMaxLength(DetailMaxLength);
        builder.Property(entry => entry.MachineName).IsRequired().HasMaxLength(MachineNameMaxLength);
        builder.Property(entry => entry.PreviousHash).IsRequired().HasMaxLength(HashMaxLength);
        builder.Property(entry => entry.Hash).IsRequired().HasMaxLength(HashMaxLength);
        builder.HasIndex(entry => entry.TimestampUtc);
    }
}
