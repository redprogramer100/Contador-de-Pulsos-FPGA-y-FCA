using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Security;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Security;

public sealed class PasswordPolicyTests
{
    private readonly PasswordPolicy _policy = new(Options.Create(new SecurityOptions()));

    [Theory]
    [InlineData("caballo correcto bateria grapa")]
    [InlineData("Medidor-Patron-2026!")]
    [InlineData("ñandú y cóndor vuelan")]
    public void Validate_LongUncommonPassphrase_IsValid(string password)
    {
        // Act
        PasswordPolicyResult result = _policy.Validate(password, "ana", "ana@lab.com");

        // Assert
        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
    }

    [Theory]
    [InlineData("")]
    [InlineData("corta")]
    [InlineData("123456789")]
    public void Validate_ShorterThanMinimum_IsRejected(string password)
    {
        // Act
        PasswordPolicyResult result = _policy.Validate(password, null, null);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("al menos 10", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_LongerThanMaximum_IsRejected()
    {
        // Act
        PasswordPolicyResult result = _policy.Validate(new string('x', PasswordPolicy.MaxPasswordLength + 1), null, null);

        // Assert
        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("password123")]
    [InlineData("CONTRASEÑA123")]
    [InlineData("qwertyuiop")]
    public void Validate_CommonPassword_IsRejectedIgnoringCase(string password)
    {
        // Act
        PasswordPolicyResult result = _policy.Validate(password, null, null);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("común", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("soyjperez y me gusta medir", "jperez", "otro@lab.com")]
    [InlineData("mi correo es laboratorio.ana", "admin1", "laboratorio.ana@lab.com")]
    public void Validate_ContainsUserNameOrEmail_IsRejected(string password, string userName, string email)
    {
        // Act
        PasswordPolicyResult result = _policy.Validate(password, userName, email);

        // Assert
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("usuario", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_OnlySpaces_IsRejected()
    {
        // Act
        PasswordPolicyResult result = _policy.Validate(new string(' ', 12), null, null);

        // Assert
        Assert.False(result.IsValid);
    }
}
