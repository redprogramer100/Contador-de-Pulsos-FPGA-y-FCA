using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class IdentityRepositoryTests : IAsyncLifetime
{
    private IdentityTestContext _context = null!;
    private Guid _userId;

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        await _context.AddUserAsync();
        _userId = (await _context.GetUserAsync()).Id;
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private async Task AddCodeAsync(DateTimeOffset created, DateTimeOffset expires, DateTimeOffset? consumed = null)
    {
        await using var unitOfWork = await _context.UnitOfWorkFactory.CreateAsync();
        unitOfWork.ResetCodes.Add(new PasswordResetCode
        {
            Id = Guid.NewGuid(),
            UserId = _userId,
            CodeHash = "hash",
            CreatedUtc = created,
            ExpiresUtc = expires,
            ConsumedUtc = consumed,
        });
        await unitOfWork.SaveChangesAsync();
    }

    [Fact]
    public async Task FindActive_IgnoresExpiredAndConsumed_AndReturnsMostRecent()
    {
        // Arrange
        DateTimeOffset now = _context.Clock.GetUtcNow();
        await AddCodeAsync(now.AddMinutes(-30), now.AddMinutes(-15));
        await AddCodeAsync(now.AddMinutes(-5), now.AddMinutes(10), consumed: now.AddMinutes(-1));
        await AddCodeAsync(now.AddMinutes(-3), now.AddMinutes(12));
        await AddCodeAsync(now.AddMinutes(-2), now.AddMinutes(13));

        // Act
        await using var unitOfWork = await _context.UnitOfWorkFactory.CreateAsync();
        PasswordResetCode? active = await unitOfWork.ResetCodes.FindActiveAsync(_userId, now);

        // Assert
        Assert.NotNull(active);
        Assert.Equal(now.AddMinutes(-2), active.CreatedUtc);
    }

    [Fact]
    public async Task CountIssuedSince_CountsOnlyInsideWindow()
    {
        // Arrange
        DateTimeOffset now = _context.Clock.GetUtcNow();
        await AddCodeAsync(now.AddMinutes(-90), now.AddMinutes(-75));
        await AddCodeAsync(now.AddMinutes(-10), now.AddMinutes(5));
        await AddCodeAsync(now.AddMinutes(-1), now.AddMinutes(14));

        // Act
        await using var unitOfWork = await _context.UnitOfWorkFactory.CreateAsync();
        int count = await unitOfWork.ResetCodes.CountIssuedSinceAsync(_userId, now.AddHours(-1));

        // Assert
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task InvalidateAll_ConsumesEveryActiveCode()
    {
        // Arrange
        DateTimeOffset now = _context.Clock.GetUtcNow();
        await AddCodeAsync(now, now.AddMinutes(15));
        await AddCodeAsync(now.AddSeconds(-70), now.AddMinutes(14));

        // Act
        await using (var unitOfWork = await _context.UnitOfWorkFactory.CreateAsync())
        {
            await unitOfWork.ResetCodes.InvalidateAllAsync(_userId, now);
            await unitOfWork.SaveChangesAsync();
        }

        // Assert
        await using var check = await _context.UnitOfWorkFactory.CreateAsync();
        Assert.Null(await check.ResetCodes.FindActiveAsync(_userId, now));
    }

    [Fact]
    public async Task Users_UniqueNormalizedUserName_IsEnforcedByDatabase()
    {
        // Act
        Exception? error = await Record.ExceptionAsync(() => _context.AddUserAsync("ANA", "otra@lab.com"));

        // Assert
        Assert.NotNull(error);
    }

    [Fact]
    public async Task AnyActiveAdministrator_OnlyCountsActiveAdmins()
    {
        // Arrange
        await _context.AddUserAsync("viejo", "viejo@lab.com", role: UserRole.Administrator, isActive: false);
        await using var before = await _context.UnitOfWorkFactory.CreateAsync();
        bool withoutActive = await before.Users.AnyActiveAdministratorAsync();
        await _context.AddUserAsync("jefe", "jefe@lab.com", role: UserRole.Administrator);

        // Act
        await using var after = await _context.UnitOfWorkFactory.CreateAsync();
        bool withActive = await after.Users.AnyActiveAdministratorAsync();

        // Assert
        Assert.False(withoutActive);
        Assert.True(withActive);
    }

    [Fact]
    public async Task RecoveryCodes_DeleteAllAndAddInSameUnit_ReplacesThemAtomically()
    {
        // Act
        await using (var unitOfWork = await _context.UnitOfWorkFactory.CreateAsync())
        {
            await unitOfWork.RecoveryCodes.DeleteAllAsync(_userId);
            _context.RecoveryIssuer.Issue(unitOfWork, _userId);
            await unitOfWork.SaveChangesAsync();
        }

        // Assert
        await using var check = await _context.UnitOfWorkFactory.CreateAsync();
        Assert.Equal(_context.ResetOptions.RecoveryCodeCount, (await check.RecoveryCodes.ListUnusedAsync(_userId)).Count);
    }
}
