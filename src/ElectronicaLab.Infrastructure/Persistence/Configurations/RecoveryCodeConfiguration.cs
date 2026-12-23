using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ElectronicaLab.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de <see cref="RecoveryCode"/> (solo HMAC del código).</summary>
public sealed class RecoveryCodeConfiguration : IEntityTypeConfiguration<RecoveryCode>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<RecoveryCode> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("RecoveryCodes");
        builder.HasKey(code => code.Id);
        builder.Property(code => code.CodeHash).IsRequired().HasMaxLength(PasswordResetCodeConfiguration.CodeHashMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(code => code.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(code => code.UserId);
    }
}
