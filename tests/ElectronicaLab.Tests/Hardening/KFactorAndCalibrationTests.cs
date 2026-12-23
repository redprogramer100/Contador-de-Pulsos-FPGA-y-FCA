using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Domain.Measurement;
using ElectronicaLab.Infrastructure.Measurement;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Hardening;

/// <summary>Correcciones QA-002, QA-005 y QA-007: análisis de K y calibración auditada y persistida.</summary>
public sealed class KFactorAndCalibrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("100,5", 100.5)]
    [InlineData("100.5", 100.5)]
    [InlineData(" 98,25 ", 98.25)]
    [InlineData("1000", 1000)]
    [InlineData("0,001", 0.001)]
    public void KFactorParse_CommaOrPointDecimal_IsAccepted(string typed, double expected)
    {
        // Act
        KFactorValue value = KFactorValue.Parse(typed);

        // Assert
        Assert.True(value.IsValid, value.Error);
        Assert.Equal(expected, value.Value, 9);
    }

    [Theory]
    [InlineData("1.000,5", KFactorValue.GroupingMessage)]
    [InlineData("1,000.5", KFactorValue.GroupingMessage)]
    [InlineData("1.000.000", KFactorValue.GroupingMessage)]
    [InlineData("1e3", KFactorValue.InvalidCharactersMessage)]
    [InlineData("-5", KFactorValue.InvalidCharactersMessage)]
    [InlineData("10 0", KFactorValue.InvalidCharactersMessage)]
    [InlineData("", KFactorValue.EmptyMessage)]
    [InlineData("0", KFactorValue.NonPositiveMessage)]
    [InlineData(",", KFactorValue.InvalidCharactersMessage)]
    public void KFactorParse_ThousandsSeparatorsOrInvalidText_IsRejectedKeepingText(string typed, string expectedError)
    {
        // Act
        KFactorValue value = KFactorValue.Parse(typed);

        // Assert
        Assert.False(value.IsValid);
        Assert.Equal(expectedError, value.Error);
    }

    [Fact]
    public void KFactorToString_InvalidText_ShowsWhatTheUserTyped()
    {
        Assert.Equal("1.000,5", KFactorValue.Parse("1.000,5").ToString(CultureInfo.GetCultureInfo("es-BO")));
        Assert.Equal("100,5", new KFactorValue(100.5).ToString(CultureInfo.GetCultureInfo("es-BO")));
    }

    private CalibrationFileStore CreateStore(InMemorySecretStore secrets) =>
        new(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), secrets, NullLogger<CalibrationFileStore>.Instance);

    [Fact]
    public async Task CalibrationStore_SaveThenGet_RoundTripsFactorsAndAuthor()
    {
        // Arrange
        CalibrationFileStore store = CreateStore(new InMemorySecretStore());
        var record = new CalibrationRecord(new CalibrationFactors(98.75, 101.25), DateTimeOffset.UnixEpoch, "ana");

        // Act
        await store.SaveAsync(record);
        CalibrationRecord? loaded = await store.GetAsync();

        // Assert
        Assert.Equal(record, loaded);
        Assert.Equal(ProtectedFileState.Valid, await store.GetIntegrityStateAsync());
    }

    [Fact]
    public async Task CalibrationStore_EditedOutsideTheApp_IsRejected()
    {
        // Arrange
        CalibrationFileStore store = CreateStore(new InMemorySecretStore());
        await store.SaveAsync(new CalibrationRecord(new CalibrationFactors(98.75, 101.25), DateTimeOffset.UnixEpoch, "ana"));
        string path = Path.Combine(_directory, "calibration.json");
        await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("98.75", "90.75", StringComparison.Ordinal));

        // Act
        CalibrationRecord? loaded = await store.GetAsync();

        // Assert
        Assert.Null(loaded);
        Assert.Equal(ProtectedFileState.Tampered, await store.GetIntegrityStateAsync());
    }

    private static CalibrationService CreateService(ICalibrationStore store, IAuditLog audit, ISessionService? session = null)
    {
        if (session is null)
        {
            session = Substitute.For<ISessionService>();
            session.Current.Returns(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch));
        }

        return new CalibrationService(store, session, audit, TimeProvider.System, Options.Create(new MeasurementOptions()), NullLogger<CalibrationService>.Instance);
    }

    [Fact]
    public async Task CalibrationService_Load_AppliesSavedFactorsAfterRestart()
    {
        // Arrange
        ICalibrationStore store = Substitute.For<ICalibrationStore>();
        store.GetAsync(Arg.Any<CancellationToken>()).Returns(new CalibrationRecord(new CalibrationFactors(98.7, 99.1), DateTimeOffset.UnixEpoch, "ana"));
        CalibrationService service = CreateService(store, Substitute.For<IAuditLog>());

        // Act
        await service.LoadAsync();

        // Assert
        Assert.Equal(new CalibrationFactors(98.7, 99.1), service.Current);
        Assert.Equal("ana", service.LastChange?.ChangedBy);
    }

    [Fact]
    public async Task CalibrationService_NothingSaved_UsesFactoryFactors()
    {
        // Arrange
        CalibrationService service = CreateService(Substitute.For<ICalibrationStore>(), Substitute.For<IAuditLog>());

        // Act
        await service.LoadAsync();

        // Assert
        Assert.Null(service.LastChange);
        Assert.Equal(new CalibrationFactors(100, 100), service.Current);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, -1)]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.PositiveInfinity)]
    public async Task CalibrationService_ApplyInvalidFactor_ThrowsWithoutSavingOrAuditing(double reference, double underTest)
    {
        // Arrange
        ICalibrationStore store = Substitute.For<ICalibrationStore>();
        IAuditLog audit = Substitute.For<IAuditLog>();
        CalibrationService service = CreateService(store, audit);

        // Act / Assert
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ApplyAsync(new CalibrationFactors(reference, underTest)));
        await store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
        await audit.DidNotReceiveWithAnyArgs().WriteAsync(default!, default);
    }

    [Fact]
    public async Task CalibrationService_ApplyWithoutSession_IsDenied()
    {
        // Arrange
        ISessionService noSession = Substitute.For<ISessionService>();
        CalibrationService service = CreateService(Substitute.For<ICalibrationStore>(), Substitute.For<IAuditLog>(), noSession);

        // Act / Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ApplyAsync(new CalibrationFactors(90, 90)));
    }

    [Fact]
    public async Task CalibrationService_Apply_AuditsPreviousAndNewValues()
    {
        // Arrange
        IAuditLog audit = Substitute.For<IAuditLog>();
        CalibrationService service = CreateService(Substitute.For<ICalibrationStore>(), audit);

        // Act
        await service.ApplyAsync(new CalibrationFactors(100.5, 99));

        // Assert
        await audit.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.EventType == AuditEventType.CalibrationFactorsChanged && entry.Detail == "k-patron=100->100.5; k-ibp=100->99"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CalibrationService_Apply_UpdatesCurrentFactors()
    {
        // Arrange
        CalibrationService service = CreateService(Substitute.For<ICalibrationStore>(), Substitute.For<IAuditLog>());

        // Act
        await service.ApplyAsync(new CalibrationFactors(120, 95));

        // Assert
        Assert.Equal(new CalibrationFactors(120, 95), service.Current);
    }
}
