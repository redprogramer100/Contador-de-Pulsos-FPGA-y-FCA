using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Domain.Measurement;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Startup.Tasks;

/// <summary>Paso crítico: <c>PRAGMA integrity_check</c> de la base de datos (ADR 0006).</summary>
public sealed class VerifyDatabaseIntegrityStartupTask : IStartupTask
{
    private readonly IDatabaseInitializer _databaseInitializer;
    private readonly IAuditLog _auditLog;

    /// <summary>Crea el paso.</summary>
    /// <param name="databaseInitializer">Inicializador de BD.</param>
    /// <param name="auditLog">Auditoría.</param>
    public VerifyDatabaseIntegrityStartupTask(IDatabaseInitializer databaseInitializer, IAuditLog auditLog)
    {
        _databaseInitializer = databaseInitializer;
        _auditLog = auditLog;
    }

    /// <inheritdoc />
    public int Order => StartupTaskOrder.DatabaseIntegrity;

    /// <inheritdoc />
    public double Weight => 3;

    /// <inheritdoc />
    public string Description => "Verificando la integridad de los datos…";

    /// <inheritdoc />
    public bool IsCritical => true;

    /// <inheritdoc />
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!await _databaseInitializer.CheckIntegrityAsync(cancellationToken).ConfigureAwait(false))
        {
            await _auditLog.WriteAsync(new AuditEvent(AuditEventType.IntegrityCheckFailed, Detail: "objeto=base-de-datos"), cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("PRAGMA integrity_check informó daños en la base de datos.");
        }
    }
}
