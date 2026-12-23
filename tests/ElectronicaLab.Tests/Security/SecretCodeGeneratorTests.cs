using System.Text.RegularExpressions;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.Security;

public sealed class SecretCodeGeneratorTests
{
    private readonly SecretCodeGenerator _generator = new();

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void GenerateNumericCode_ReturnsExactDigitCount(int digits)
    {
        // Act
        string code = _generator.GenerateNumericCode(digits);

        // Assert
        Assert.Matches($"^[0-9]{{{digits}}}$", code);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(9)]
    public void GenerateNumericCode_OutOfRange_Throws(int digits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _generator.GenerateNumericCode(digits));
    }

    [Fact]
    public void GenerateRecoveryCodes_ReturnsUniqueCrockfordGroups()
    {
        // Act
        IReadOnlyList<string> codes = _generator.GenerateRecoveryCodes(8);

        // Assert
        Assert.Equal(8, codes.Count);
        Assert.Equal(8, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, code => Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", code));
    }

    [Fact]
    public void GenerateTemporaryPassword_IsLongAndRandom()
    {
        // Act
        string first = _generator.GenerateTemporaryPassword();
        string second = _generator.GenerateTemporaryPassword();

        // Assert
        Assert.True(first.Length >= 16);
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("ab1c 0def gh1j kmnp")]
    [InlineData("AB1C0DEFGH1JKMNP")]
    [InlineData("ABIC-ODEF-GHLJ-KMNP")]
    public void CodeHasher_NormalizesDashesCaseAndAmbiguousLetters(string typed)
    {
        // Arrange
        var hasher = new HmacCodeHasher(new InMemorySecretStore());
        string hash = hasher.Hash("AB1C-0DEF-GH1J-KMNP");

        // Act
        bool matches = hasher.Verify(typed, hash);

        // Assert
        Assert.True(matches);
    }

    [Fact]
    public void CodeHasher_DifferentCode_DoesNotVerify()
    {
        // Arrange
        var hasher = new HmacCodeHasher(new InMemorySecretStore());
        string hash = hasher.Hash("12345678");

        // Act / Assert
        Assert.False(hasher.Verify("12345679", hash));
        Assert.False(hasher.Verify("12345678", "no-base64"));
    }

    [Fact]
    public void CodeHasher_DifferentInstallationKey_DoesNotVerify()
    {
        // Arrange: el HMAC depende de la clave de cada instalación (copiar la BD a otro PC invalida los códigos).
        string hash = new HmacCodeHasher(new InMemorySecretStore()).Hash("12345678");

        // Act
        bool matches = new HmacCodeHasher(new InMemorySecretStore()).Verify("12345678", hash);

        // Assert
        Assert.False(matches);
    }

    [Fact]
    public void CrockfordEncode_TenBytes_ProducesSixteenSymbols()
    {
        Assert.Equal(16, CrockfordBase32.Encode(new byte[10]).Length);
        Assert.Matches(new Regex("^0{16}$"), CrockfordBase32.Encode(new byte[10]));
    }
}
