using ElectronicaLab.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ElectronicaLab.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de <see cref="LoginThrottle"/> (clave = HMAC del nombre inexistente).</summary>
public sealed class LoginThrottleConfiguration : IEntityTypeConfiguration<LoginThrottle>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<LoginThrottle> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("LoginThrottles");
        builder.HasKey(row => row.KeyHash);
        builder.Property(row => row.KeyHash).HasMaxLength(PasswordResetCodeConfiguration.CodeHashMaxLength);
        builder.HasIndex(row => row.LastFailureUtc);
    }
}
