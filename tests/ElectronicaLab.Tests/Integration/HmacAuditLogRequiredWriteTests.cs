using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Infrastructure.Auditing;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.Integration;

/// <summary>
/// <c>IAuditLog.WriteRequiredAsync</c> (QA2-002): escribe varias entradas de una vez dentro de la cadena HMAC y, a
/// diferencia de <c>WriteAsync</c>, avisa al llamador si no pudo escribir.
/// </summary>
[Trait("Category", "Integration")]
public sealed class HmacAuditLogRequiredWriteTests : IAsyncLifetime
{
    private IdentityTestContext _context = null!;

    public async Task InitializeAsync() => _context = await IdentityTestContext.CreateAsync();

    public async Task DisposeAsync() => await _context.DisposeAsync();

    [Fact]
    public async Task WriteRequired_SeveralEvents_AreChainedInOrderAndTheChainStaysIntact()
    {
        // Arrange
        await _context.AuditLog.WriteAsync(new AuditEvent(AuditEventType.LoginSucceeded, Detail: "antes"));

        // Act
        await _context.AuditLog.WriteRequiredAsync(
        [
            new AuditEvent(AuditEventType.InstrumentLibraryChanged, Detail: "patron A: U MF 1 -> 2"),
            new AuditEvent(AuditEventType.InstrumentLibraryChanged, Detail: "patron A: Marca x -> y"),
            new AuditEvent(AuditEventType.ElectronicSignatureApplied, Detail: "firma: Guardar; cambios=2; motivo=-"),
        ]);

        // Assert
        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        List<AuditEntry> entries = await db.AuditEntries.OrderBy(entry => entry.Id).ToListAsync();
        Assert.Equal(4, entries.Count);
        Assert.Equal(AuditEventType.ElectronicSignatureApplied, entries[^1].EventType);
        AuditChainVerification verification = await _context.AuditLog.VerifyChainAsync();
        Assert.True(verification.IsIntact);
        Assert.Equal(4, verification.EntriesChecked);
    }

    [Fact]
    public async Task WriteRequired_DatabaseUnavailable_ThrowsAuditWriteExceptionWhileWriteAsyncDoesNot()
    {
        // Arrange: la BD no responde (p. ej. «database is locked»).
        IDbContextFactory<ElectronicaLabDbContext> broken = Substitute.For<IDbContextFactory<ElectronicaLabDbContext>>();
        broken.CreateDbContextAsync(default).ReturnsForAnyArgs(Task.FromException<ElectronicaLabDbContext>(new InvalidOperationException("database is locked")));
        using var log = new HmacAuditLog(broken, _context.SecretStore, Substitute.For<ISessionService>(), _context.Clock, NullLogger<HmacAuditLog>.Instance);
        var auditEvent = new AuditEvent(AuditEventType.InstrumentLibraryChanged, Detail: "x");

        // Act
        Exception? optional = await Record.ExceptionAsync(() => log.WriteAsync(auditEvent));
        AuditWriteException required = await Assert.ThrowsAsync<AuditWriteException>(() => log.WriteRequiredAsync([auditEvent]));

        // Assert
        Assert.Null(optional);
        Assert.IsType<InvalidOperationException>(required.InnerException);
    }

    [Fact]
    public async Task WriteRequired_Empty_WritesNothing()
    {
        await _context.AuditLog.WriteRequiredAsync([]);

        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        Assert.Empty(await db.AuditEntries.ToListAsync());
    }
}
