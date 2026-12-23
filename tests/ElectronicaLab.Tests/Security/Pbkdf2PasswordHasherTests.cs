using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Security;

public sealed class Pbkdf2PasswordHasherTests
{
    private const string Password = "una frase de prueba segura";
    private static readonly Pbkdf2PasswordHasher Hasher = CreateHasher(600_000);

    private static Pbkdf2PasswordHasher CreateHasher(int iterations) =>
        new(Options.Create(new SecurityOptions { Pbkdf2Iterations = iterations }));

    [Fact]
    public void Verify_CorrectPassword_ReturnsSuccess()
    {
        // Arrange
        string hash = Hasher.Hash(Password);

        // Act
        PasswordVerificationResult result = Hasher.Verify(hash, Password);

        // Assert
        Assert.Equal(PasswordVerificationResult.Success, result);
    }

    [Theory]
    [InlineData("una frase de prueba segurA")]
    [InlineData("")]
    [InlineData("otra cosa completamente distinta")]
    public void Verify_WrongPassword_ReturnsFailed(string attempt)
    {
        // Arrange
        string hash = Hasher.Hash(Password);

        // Act
        PasswordVerificationResult result = Hasher.Verify(hash, attempt);

        // Assert
        Assert.Equal(PasswordVerificationResult.Failed, result);
    }

    [Fact]
    public void Hash_ProducesVersionedFormatWithSaltAndHashSizes()
    {
        // Act
        string[] parts = Hasher.Hash(Password).Split('$');

        // Assert
        Assert.Equal(5, parts.Length);
        Assert.Equal("PBKDF2-SHA256", parts[0]);
        Assert.Equal("v1", parts[1]);
        Assert.Equal("600000", parts[2]);
        Assert.Equal(Pbkdf2PasswordHasher.SaltSize, Convert.FromBase64String(parts[3]).Length);
        Assert.Equal(Pbkdf2PasswordHasher.HashSize, Convert.FromBase64String(parts[4]).Length);
    }

    [Fact]
    public void Hash_SamePasswordTwice_UsesDifferentSalts()
    {
        // Act
        string first = Hasher.Hash(Password);
        string second = Hasher.Hash(Password);

        // Assert
        Assert.NotEqual(first, second);
        Assert.NotEqual(first.Split('$')[3], second.Split('$')[3]);
    }

    [Fact]
    public void Verify_HashWithFewerIterationsThanCurrent_ReturnsRehashNeeded()
    {
        // Arrange: hash creado con los parámetros mínimos; el hasher actual usa más iteraciones.
        string oldHash = Hasher.Hash(Password);
        Pbkdf2PasswordHasher stronger = CreateHasher(700_000);

        // Act
        PasswordVerificationResult result = stronger.Verify(oldHash, Password);

        // Assert
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("texto-plano")]
    [InlineData("PBKDF2-SHA256$v1$abc$AAAA$AAAA")]
    [InlineData("PBKDF2-SHA256$v9$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2-SHA256$v1$999999999$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2-SHA256$v1$600000$no-es-base64$no-es-base64")]
    public void Verify_MalformedHash_ReturnsFailedWithoutThrowing(string malformed)
    {
        // Act
        PasswordVerificationResult result = Hasher.Verify(malformed, Password);

        // Assert
        Assert.Equal(PasswordVerificationResult.Failed, result);
    }

    [Fact]
    public void VerifyDummy_AnyInput_DoesNotThrow()
    {
        // Act
        Exception? error = Record.Exception(() => Hasher.VerifyDummy("cualquier cosa"));

        // Assert
        Assert.Null(error);
    }
}
