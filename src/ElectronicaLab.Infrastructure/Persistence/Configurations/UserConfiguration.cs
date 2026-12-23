using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ElectronicaLab.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de <see cref="User"/>: índices únicos normalizados y marca de concurrencia.</summary>
public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    /// <summary>Longitud máxima del nombre de usuario (la validación permite 32; se deja margen).</summary>
    public const int UserNameMaxLength = 64;

    /// <summary>Longitud máxima del correo (RFC 5321).</summary>
    public const int EmailMaxLength = 254;

    /// <summary>Longitud máxima del hash versionado.</summary>
    public const int PasswordHashMaxLength = 256;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<User> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("Users");
        builder.HasKey(user => user.Id);
        builder.Property(user => user.UserName).IsRequired().HasMaxLength(UserNameMaxLength);
        builder.Property(user => user.NormalizedUserName).IsRequired().HasMaxLength(UserNameMaxLength);
        builder.Property(user => user.Email).IsRequired().HasMaxLength(EmailMaxLength);
        builder.Property(user => user.NormalizedEmail).IsRequired().HasMaxLength(EmailMaxLength);
        builder.Property(user => user.PasswordHash).IsRequired().HasMaxLength(PasswordHashMaxLength);
        builder.Property(user => user.SecurityStamp).IsConcurrencyToken();

        // Contadores de bloqueo como token de concurrencia: dos fallos simultáneos no pueden pisarse (QA-017).
        builder.Property(user => user.FailedLoginCount).IsConcurrencyToken();
        builder.Property(user => user.LockoutEndUtc).IsConcurrencyToken();
        builder.Property(user => user.IntegrityMac).IsRequired().HasMaxLength(PasswordResetCodeConfiguration.CodeHashMaxLength);
        builder.HasIndex(user => user.NormalizedUserName).IsUnique();
        builder.HasIndex(user => user.NormalizedEmail).IsUnique();
    }
}
