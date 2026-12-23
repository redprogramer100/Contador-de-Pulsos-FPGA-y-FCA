using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class HmacAuditLogTests : IAsyncLifetime
{
    private IdentityTestContext _context = null!;

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        for (int index = 0; index < 5; index++)
        {
            await _context.AuditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed, Detail: $"intento={index}"));
            _context.Clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    [Fact]
    public async Task VerifyChain_Untouched_IsIntact()
    {
        // Act
        AuditChainVerification result = await _context.AuditLog.VerifyChainAsync();

        // Assert
        Assert.True(result.IsIntact);
        Assert.Equal(5, result.EntriesChecked);
    }

    [Fact]
    public async Task VerifyChain_EditedEntry_DetectsTampering()
    {
        // Arrange
        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            AuditEntry entry = await db.AuditEntries.SingleAsync(candidate => candidate.Id == 3);
            entry.Detail = "intento=modificado";
            await db.SaveChangesAsync();
        }

        // Act
        AuditChainVerification result = await _context.AuditLog.VerifyChainAsync();

        // Assert
        Assert.False(result.IsIntact);
        Assert.Equal(3, result.FirstBrokenEntryId);
    }

    [Fact]
    public async Task VerifyChain_DeletedMiddleEntry_DetectsTampering()
    {
        // Arrange
        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            db.AuditEntries.Remove(await db.AuditEntries.SingleAsync(candidate => candidate.Id == 2));
            await db.SaveChangesAsync();
        }

        // Act
        AuditChainVerification result = await _context.AuditLog.VerifyChainAsync();

        // Assert
        Assert.False(result.IsIntact);
        Assert.Equal(3, result.FirstBrokenEntryId);
    }

    [Fact]
    public async Task Query_WithoutAdministratorSession_IsDenied()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _context.AuditLog.QueryAsync(new AuditQuery()));
    }

    [Fact]
    public async Task Query_AsAdministrator_ReturnsNewestFirst()
    {
        // Arrange
        _context.Session.BeginSession(new UserSession(Guid.NewGuid(), "admin", "admin@lab.com", UserRole.Administrator, _context.Clock.GetUtcNow()));

        // Act
        IReadOnlyList<AuditRecord> records = await _context.AuditLog.QueryAsync(new AuditQuery(Take: 2));

        // Assert
        Assert.Equal(2, records.Count);
        Assert.Equal("intento=4", records[0].Detail);
    }
}
