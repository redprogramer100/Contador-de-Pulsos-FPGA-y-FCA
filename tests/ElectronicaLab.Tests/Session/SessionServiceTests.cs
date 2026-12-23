using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Session;

public sealed class SessionServiceTests : IDisposable
{
    private readonly ManualTimeProvider _clock = new();
    private readonly SessionService _service;

    public SessionServiceTests()
    {
        _service = new SessionService(_clock, Options.Create(new SecurityOptions { SessionIdleTimeoutMinutes = 15 }), NullLogger<SessionService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private void Begin(UserRole role = UserRole.Operator) =>
        _service.BeginSession(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", role, _clock.GetUtcNow()));

    [Fact]
    public void Idle_BeyondTimeout_EndsSessionWithIdleReason()
    {
        // Arrange
        Begin();
        SessionEndReason? reason = null;
        _service.SessionEnded += (_, e) => reason = e.Reason;

        // Act: el temporizador del reloj falso revisa cada 10 s.
        _clock.Advance(TimeSpan.FromMinutes(15) + SessionService.IdleCheckInterval);

        // Assert
        Assert.Equal(SessionEndReason.IdleTimeout, reason);
        Assert.False(_service.IsAuthenticated);
    }

    [Fact]
    public void Idle_WithRecentActivity_KeepsSession()
    {
        // Arrange
        Begin();

        // Act
        _clock.Advance(TimeSpan.FromMinutes(10));
        _service.RecordActivity();
        _clock.Advance(TimeSpan.FromMinutes(10));

        // Assert
        Assert.False(_service.CheckIdle());
        Assert.True(_service.IsAuthenticated);
    }

    [Fact]
    public void IsInRole_AdministratorAlsoHasOperatorRole()
    {
        // Arrange
        Begin(UserRole.Administrator);

        // Assert
        Assert.True(_service.IsInRole(UserRole.Operator));
        Assert.True(_service.IsInRole(UserRole.Administrator));
    }

    [Fact]
    public void IsInRole_OperatorIsNotAdministrator()
    {
        // Arrange
        Begin(UserRole.Operator);

        // Assert
        Assert.False(_service.IsInRole(UserRole.Administrator));
    }

    [Fact]
    public void EndSession_WithoutSession_DoesNotRaiseEvent()
    {
        // Arrange
        bool raised = false;
        _service.SessionEnded += (_, _) => raised = true;

        // Act
        _service.EndSession(SessionEndReason.UserLogout);

        // Assert
        Assert.False(raised);
    }
}
