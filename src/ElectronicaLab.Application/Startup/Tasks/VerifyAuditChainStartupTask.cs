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

/// <summary>Paso no crítico: verifica la cadena HMAC de auditoría; si está rota lo audita y avisa (no bloquea la medición).</summary>
public sealed class VerifyAuditChainStartupTask : IStartupTask
{
    private readonly IAuditLog _auditLog;

    /// <summary>Crea el paso.</summary>
    /// <param name="auditLog">Auditoría.</param>
    public VerifyAuditChainStartupTask(IAuditLog auditLog)
    {
        _auditLog = auditLog;
    }

    /// <inheritdoc />
    public int Order => StartupTaskOrder.AuditChain;

    /// <inheritdoc />
    public double Weight => 2;

    /// <inheritdoc />
    public string Description => "Verificando el registro de auditoría…";

    /// <inheritdoc />
    public bool IsCritical => false;

    /// <inheritdoc />
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        AuditChainVerification result = await _auditLog.VerifyChainAsync(cancellationToken).ConfigureAwait(false);
        if (!result.IsIntact)
        {
            await _auditLog.WriteAsync(
                new AuditEvent(AuditEventType.IntegrityCheckFailed, Detail: $"objeto=auditoria; primera-entrada-rota={result.FirstBrokenEntryId}"),
                cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"La cadena de auditoría está rota desde la entrada {result.FirstBrokenEntryId}.");
        }
    }
}
