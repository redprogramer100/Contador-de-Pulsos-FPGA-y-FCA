using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ElectronicaLab.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de <see cref="PasswordResetCode"/> (solo HMAC del código).</summary>
public sealed class PasswordResetCodeConfiguration : IEntityTypeConfiguration<PasswordResetCode>
{
    /// <summary>Longitud máxima del HMAC en Base64 (32 bytes = 44 caracteres; se deja margen).</summary>
    public const int CodeHashMaxLength = 128;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PasswordResetCode> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("PasswordResetCodes");
        builder.HasKey(code => code.Id);
        builder.Property(code => code.CodeHash).IsRequired().HasMaxLength(CodeHashMaxLength);

        // Token de concurrencia: dos intentos simultáneos no pueden superar el máximo ni reutilizar un código (QA-017).
        builder.Property(code => code.FailedAttempts).IsConcurrencyToken();
        builder.Property(code => code.ConsumedUtc).IsConcurrencyToken();
        builder.HasOne<User>().WithMany().HasForeignKey(code => code.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(code => new { code.UserId, code.CreatedUtc });
    }
}
