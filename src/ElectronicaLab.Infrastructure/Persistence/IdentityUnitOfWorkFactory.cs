using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Persistence;

/// <summary>Crea unidades de trabajo a partir de <see cref="IDbContextFactory{TContext}"/> (en WPF no hay scope por petición).</summary>
public sealed class IdentityUnitOfWorkFactory : IIdentityUnitOfWorkFactory
{
    private readonly IDbContextFactory<ElectronicaLabDbContext> _contextFactory;
    private readonly IntegrityKeyProvider _integrity;
    private readonly ILogger<IdentityUnitOfWorkFactory> _logger;

    /// <summary>Crea la fábrica.</summary>
    /// <param name="contextFactory">Fábrica de contextos EF Core.</param>
    /// <param name="integrity">MAC de integridad de usuarios y nombres de inicio de sesión.</param>
    /// <param name="logger">Log técnico.</param>
    public IdentityUnitOfWorkFactory(IDbContextFactory<ElectronicaLabDbContext> contextFactory, IntegrityKeyProvider integrity, ILogger<IdentityUnitOfWorkFactory> logger)
    {
        _contextFactory = contextFactory;
        _integrity = integrity;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IIdentityUnitOfWork> CreateAsync(CancellationToken cancellationToken = default)
    {
        ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return new IdentityUnitOfWork(context, _integrity, _logger);
    }
}
