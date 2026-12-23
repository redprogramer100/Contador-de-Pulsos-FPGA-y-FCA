using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Domain.Measurement;
using ElectronicaLab.Infrastructure.Email;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using ElectronicaLab.Tests.Wizard;

namespace ElectronicaLab.Tests.Qa;

/// <summary>QA iteración 1: un Operador no debe llegar a funciones de administrador (comprobado en los servicios).</summary>
[Trait("Category", "QA")]
public sealed class AuthorizationTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-qa", Guid.NewGuid().ToString("N"));
    private IdentityTestContext _context = null!;
    private UserAdministrationService _administration = null!;

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        _administration = new UserAdministrationService(
            _context.UnitOfWorkFactory, _context.Hasher, _context.Generator, _context.Session, _context.AuditLog,
            _context.Validator, _context.RecoveryIssuer, _context.Clock, NullLogger<UserAdministrationService>.Instance);
        _context.Generator.GenerateTemporaryPassword().Returns("TEMP-TEMP-TEMP-0001");
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private SmtpSettingsStore CreateSmtpStore() => new(
        new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })),
        _context.SecretStore, _context.Session, _context.AuditLog, NullLogger<SmtpSettingsStore>.Instance);

    public static TheoryData<string> AdminOperations => new() { "list", "create", "deactivate", "force-reset" };

    private Task RunAdminOperationAsync(string operation, Guid target) => operation switch
    {
        "list" => _administration.ListUsersAsync(),
        "create" => _administration.CreateUserAsync(new CreateAccountRequest("nuevo", "nuevo@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword), UserRole.Administrator),
        "deactivate" => _administration.SetActiveAsync(target, false),
        _ => _administration.ForcePasswordResetAsync(target),
    };

    [Theory]
    [MemberData(nameof(AdminOperations))]
    public async Task AdminOperation_AsOperator_IsDenied(string operation)
    {
        // Arrange
        await _context.AddUserAsync();
        User ana = await _context.GetUserAsync();
        _context.Session.BeginSession(QaSessions.Operator());

        // Act / Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAdminOperationAsync(operation, ana.Id));
    }

    [Theory]
    [MemberData(nameof(AdminOperations))]
    public async Task AdminOperation_WithoutSession_IsDenied(string operation)
    {
        // Arrange
        await _context.AddUserAsync();
        User ana = await _context.GetUserAsync();

        // Act / Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAdminOperationAsync(operation, ana.Id));
    }

    [Fact]
    public async Task OperatorSession_CreatedUserCount_StaysTheSame()
    {
        // Arrange
        _context.Session.BeginSession(QaSessions.Operator());

        // Act
        await Record.ExceptionAsync(() => RunAdminOperationAsync("create", Guid.Empty));

        // Assert: la denegación ocurre antes de tocar la base de datos
        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        Assert.Equal(0, await db.Users.CountAsync());
    }

    [Fact]
    public async Task SetActive_LastActiveAdministrator_CannotBeDeactivated()
    {
        // Arrange: "jefe" es el único administrador activo en la BD; opera una sesión de administrador de prueba
        await _context.AddUserAsync("jefe", "jefe@lab.com", role: UserRole.Administrator);
        User jefe = await _context.GetUserAsync("jefe");
        _context.Session.BeginSession(QaSessions.Administrator());

        // Act
        PasswordOperationResult result = await _administration.SetActiveAsync(jefe.Id, false);

        // Assert
        Assert.False(result.Succeeded);
        Assert.True((await _context.GetUserAsync("jefe")).IsActive);
    }

    [Fact]
    public async Task SetActive_OwnAccount_CannotBeDeactivated()
    {
        // Arrange
        await _context.AddUserAsync("jefe", "jefe@lab.com", role: UserRole.Administrator);
        User jefe = await _context.GetUserAsync("jefe");
        _context.Session.BeginSession(QaSessions.Administrator(jefe.Id));

        // Act
        PasswordOperationResult result = await _administration.SetActiveAsync(jefe.Id, false);

        // Assert
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ForcePasswordReset_AsAdministrator_OldPasswordStopsWorkingAndTemporaryRequiresChange()
    {
        // Arrange
        await _context.AddUserAsync();
        User ana = await _context.GetUserAsync();
        _context.Session.BeginSession(QaSessions.Administrator());

        // Act
        string temporary = await _administration.ForcePasswordResetAsync(ana.Id);
        _context.Session.EndSession(SessionEndReason.UserLogout);
        LoginResult oldPassword = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
        LoginResult temporaryPassword = await _context.Authentication.LoginAsync(new LoginRequest("ana", temporary));

        // Assert
        Assert.Equal(LoginStatus.InvalidCredentials, oldPassword.Status);
        Assert.Equal(LoginStatus.PasswordChangeRequired, temporaryPassword.Status);
    }

    [Fact]
    public async Task SmtpSave_AsOperator_IsDeniedAndWritesNothing()
    {
        // Arrange
        _context.Session.BeginSession(QaSessions.Operator());
        SmtpSettingsStore store = CreateSmtpStore();

        // Act
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            store.SaveAsync(new SmtpSettings("smtp.atacante.example", 587, false, "x", "x@atacante.example", "X"), "robada"));

        // Assert
        Assert.False(File.Exists(Path.Combine(_directory, "smtp.json")));
        Assert.Null(await _context.SecretStore.GetAsync(Application.Security.SecretNames.SmtpPassword));
    }

    [Fact]
    public async Task SmtpSave_WithoutSession_IsDenied()
    {
        // Arrange
        SmtpSettingsStore store = CreateSmtpStore();

        // Act / Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            store.SaveAsync(new SmtpSettings("smtp.gmail.com", 587, false, "x", "x@lab.com", "X"), null));
    }

    /// <summary>
    /// BUG-03 / QA-005 reescrita según la decisión del usuario: cualquier usuario (también un Operador) puede cambiar los
    /// factores K, pero cada cambio se audita con usuario, valor anterior y nuevo, y se persiste.
    /// </summary>
    [Fact]
    public async Task ApplyKFactors_AsOperator_IsAllowedAuditedAndPersisted()
    {
        // Arrange: un Operador escribe los KF en el asistente; se guardan y auditan al pulsar «Iniciar».
        ISessionService session = Substitute.For<ISessionService>();
        session.Current.Returns(QaSessions.Operator());
        ICalibrationStore store = Substitute.For<ICalibrationStore>();
        IAuditLog audit = Substitute.For<IAuditLog>();
        var calibration = new CalibrationService(
            store, session, audit, TimeProvider.System, Options.Create(new MeasurementOptions()), NullLogger<CalibrationService>.Instance);
        using var context = new WizardTestContext(calibration: calibration, session: session);
        context.FillValidSettings(rows: 1);
        context.Page.ReferenceKFactorText = "50";

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(new CalibrationFactors(50, 100), calibration.Current);
        await store.Received(1).SaveAsync(Arg.Is<CalibrationRecord>(record => record.ChangedBy == "operador"), Arg.Any<CancellationToken>());
        await audit.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.EventType == AuditEventType.CalibrationFactorsChanged
                && entry.UserName == "operador"
                && entry.Detail!.Contains("k-patron=100->50", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }
}
