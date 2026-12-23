using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Signatures;

/// <summary>
/// Firma electrónica sobre SQLite con repositorios, bloqueo progresivo y auditoría reales: firma correcta, contraseña
/// incorrecta, bloqueo, sesión cerrada y motivo.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ElectronicSignatureServiceTests : IAsyncLifetime
{
    private const string Meaning = "Guardar la biblioteca de instrumentos";

    private IdentityTestContext _context = null!;
    private ElectronicSignatureService _sut = null!;

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        _sut = new ElectronicSignatureService(
            _context.UnitOfWorkFactory,
            _context.Hasher,
            _context.Session,
            _context.AuditLog,
            _context.Clock,
            Options.Create(_context.SecurityOptions),
            new ElectronicSignatureLedger(_context.Clock),
            NullLogger<ElectronicSignatureService>.Instance);
        await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    [Fact]
    public async Task Sign_CorrectPassword_ReturnsTheSessionUsersSignatureWithTheReason()
    {
        // Act
        ElectronicSignatureResult result = await _sut.SignAsync(IdentityTestContext.StrongPassword, Meaning, "  renovación del\r\ncertificado N.º 123  ");

        // Assert
        Assert.True(result.Succeeded);
        ElectronicSignature signature = result.Signature!;
        Assert.Equal(_context.Session.Current!.UserId, signature.UserId);
        Assert.Equal("ana", signature.UserName);
        Assert.Equal(_context.Clock.GetUtcNow(), signature.SignedUtc);
        Assert.Equal(Meaning, signature.Meaning);
        Assert.Equal("renovación del certificado N.º 123", signature.Reason);
    }

    [Fact]
    public async Task Sign_WrongPassword_IsRejectedCountsForLockoutAndIsAuditedWithoutThePassword()
    {
        // Act
        ElectronicSignatureResult result = await _sut.SignAsync("no-es-la-contraseña", Meaning, null);

        // Assert
        Assert.Equal(ElectronicSignatureStatus.WrongPassword, result.Status);
        Assert.Null(result.Signature);
        Assert.Equal(ElectronicSignatureService.WrongPasswordMessage, result.ErrorMessage);
        User user = await _context.GetUserAsync();
        Assert.Equal(1, user.FailedLoginCount);
        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        AuditEntry failure = await db.AuditEntries.SingleAsync(entry => entry.EventType == AuditEventType.ReauthenticationFailed);
        Assert.Equal("operacion=firma-electronica", failure.Detail);
        Assert.DoesNotContain(await db.AuditEntries.ToListAsync(), entry => (entry.Detail ?? string.Empty).Contains("no-es-la-contraseña", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sign_RepeatedWrongPasswords_LocksTheAccountAndEndsTheSession()
    {
        // Arrange
        ElectronicSignatureResult last = null!;

        // Act: tantos fallos como permite el bloqueo progresivo.
        for (int attempt = 0; attempt < _context.SecurityOptions.MaxFailedLoginAttempts; attempt++)
        {
            last = await _sut.SignAsync("adivinanza-" + attempt, Meaning, null);
        }

        // Assert
        Assert.Equal(ElectronicSignatureStatus.LockedOut, last.Status);
        Assert.Equal(ElectronicSignatureService.LockedOutMessage, last.ErrorMessage);
        Assert.Null(_context.Session.Current);
        User user = await _context.GetUserAsync();
        Assert.NotNull(user.LockoutEndUtc);
    }

    [Fact]
    public async Task Sign_WhileLocked_DoesNotAcceptEvenTheRightPassword()
    {
        // Arrange: bloqueada por intentos de inicio de sesión desde otra sesión, pero la sesión actual sigue abierta.
        await using (var unitOfWork = await _context.UnitOfWorkFactory.CreateAsync())
        {
            User user = (await unitOfWork.Users.FindByIdAsync(_context.Session.Current!.UserId))!;
            user.LockoutEndUtc = _context.Clock.GetUtcNow().AddMinutes(5);
            await unitOfWork.SaveChangesAsync();
        }

        int verificationsBefore = _context.Hasher.VerifyCalls;

        // Act
        ElectronicSignatureResult result = await _sut.SignAsync(IdentityTestContext.StrongPassword, Meaning, null);

        // Assert
        Assert.Equal(ElectronicSignatureStatus.LockedOut, result.Status);
        Assert.Equal(verificationsBefore, _context.Hasher.VerifyCalls);
        Assert.Null(_context.Session.Current);
    }

    [Fact]
    public async Task Sign_WithoutSession_IsRejected()
    {
        _context.Session.EndSession(SessionEndReason.UserLogout);

        ElectronicSignatureResult result = await _sut.SignAsync(IdentityTestContext.StrongPassword, Meaning, null);

        Assert.Equal(ElectronicSignatureStatus.SessionEnded, result.Status);
    }

    [Fact]
    public async Task Sign_EmptyPassword_IsRejectedWithoutCountingAFailure()
    {
        ElectronicSignatureResult result = await _sut.SignAsync(string.Empty, Meaning, null);

        Assert.Equal(ElectronicSignatureStatus.WrongPassword, result.Status);
        Assert.Equal(0, (await _context.GetUserAsync()).FailedLoginCount);
    }

    [Fact]
    public async Task Sign_ReasonTooLong_IsRejectedBeforeCheckingThePassword()
    {
        ElectronicSignatureResult result = await _sut.SignAsync(IdentityTestContext.StrongPassword, Meaning, new string('x', ElectronicSignatureRules.MaxReasonLength + 1));

        Assert.Equal(ElectronicSignatureStatus.InvalidReason, result.Status);
        Assert.Equal(0, (await _context.GetUserAsync()).FailedLoginCount);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData(" a \n b\t c ", "a b c")]
    public void NormalizeReason_TrimsAndJoinsLines(string? reason, string? expected)
    {
        Assert.Equal(expected, ElectronicSignatureRules.NormalizeReason(reason));
    }
}
