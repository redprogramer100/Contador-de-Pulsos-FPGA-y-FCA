using ElectronicaLab.Application.Security;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class DpapiSecretStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private readonly DpapiSecretStore _store;

    public DpapiSecretStoreTests()
    {
        var paths = new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory }));
        _store = new DpapiSecretStore(paths, NullLogger<DpapiSecretStore>.Instance);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task SetThenGet_ReturnsSameSecret_AndFileIsNotPlainText()
    {
        // Act
        await _store.SetAsync(SecretNames.SmtpPassword, "abcd efgh ijkl mnop");
        string? value = await _store.GetAsync(SecretNames.SmtpPassword);

        // Assert
        Assert.Equal("abcd efgh ijkl mnop", value);
        byte[] raw = await File.ReadAllBytesAsync(Path.Combine(_directory, "secrets", "smtp-password.bin"));
        Assert.DoesNotContain("abcd", System.Text.Encoding.UTF8.GetString(raw), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetOrCreateKey_ReturnsSameKeyEveryTime()
    {
        // Act
        byte[] first = await _store.GetOrCreateKeyAsync(SecretNames.CodeHmacKey);
        byte[] second = await _store.GetOrCreateKeyAsync(SecretNames.CodeHmacKey);

        // Assert
        Assert.Equal(DpapiSecretStore.KeySize, first.Length);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Get_Missing_ReturnsNull()
    {
        Assert.Null(await _store.GetAsync("no-existe"));
    }

    [Theory]
    [InlineData("../fuera")]
    [InlineData("con espacio")]
    [InlineData("MAYUSCULAS")]
    public async Task InvalidName_IsRejected(string name)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SetAsync(name, "x"));
    }
}
