using ElectronicaLab.Domain.Auditing;

namespace ElectronicaLab.Application.Auditing;

/// <summary>Evento a auditar. NUNCA incluir contraseñas, códigos, hashes ni el cuerpo de correos en <paramref name="Detail"/>.</summary>
/// <param name="EventType">Tipo.</param>
/// <param name="UserId">Usuario afectado (si existe).</param>
/// <param name="UserName">Nombre del usuario afectado (solo si existe).</param>
/// <param name="ActorUserId">Quién ejecutó la acción, si es distinto.</param>
/// <param name="Detail">Detalle corto no sensible.</param>
public sealed record AuditEvent(AuditEventType EventType, Guid? UserId = null, string? UserName = null, Guid? ActorUserId = null, string? Detail = null);

/// <summary>Filtro de consulta de auditoría.</summary>
/// <param name="FromUtc">Desde (incl.).</param>
/// <param name="ToUtc">Hasta (excl.).</param>
/// <param name="EventType">Tipo, o todos.</param>
/// <param name="Skip">Paginación: saltar.</param>
/// <param name="Take">Paginación: tomar (máx. 500).</param>
public sealed record AuditQuery(DateTimeOffset? FromUtc = null, DateTimeOffset? ToUtc = null, AuditEventType? EventType = null, int Skip = 0, int Take = 100);

/// <summary>Fila de auditoría para mostrar.</summary>
/// <param name="Id">Secuencia.</param>
/// <param name="TimestampUtc">Momento.</param>
/// <param name="EventType">Tipo.</param>
/// <param name="UserName">Usuario afectado.</param>
/// <param name="Detail">Detalle.</param>
/// <param name="MachineName">Equipo.</param>
public sealed record AuditRecord(long Id, DateTimeOffset TimestampUtc, AuditEventType EventType, string? UserName, string? Detail, string MachineName);

/// <summary>Resultado de verificar la cadena HMAC de auditoría.</summary>
/// <param name="IsIntact"><c>true</c> si ninguna entrada fue alterada ni borrada.</param>
/// <param name="FirstBrokenEntryId">Primera entrada inconsistente, si la hay.</param>
/// <param name="EntriesChecked">Entradas verificadas.</param>
public sealed record AuditChainVerification(bool IsIntact, long? FirstBrokenEntryId, long EntriesChecked);

/// <summary>
/// Registro de auditoría (solo inserción, encadenado con HMAC; usa su propio <c>DbContext</c> para que un fallo
/// del caso de uso no impida auditar). Un fallo al auditar se registra en Serilog y NO interrumpe el flujo del usuario.
/// </summary>
public interface IAuditLog
{
    /// <summary>Escribe un evento (añade fecha UTC, equipo, hash anterior y HMAC).</summary>
    /// <param name="auditEvent">Evento.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default);

    /// <summary>
    /// Escribe varios eventos de una vez, en una sola transacción (o se escriben todos o ninguno), y lanza
    /// <see cref="AuditWriteException"/> si no se pudo. A diferencia de <see cref="WriteAsync"/>, el fallo SÍ llega al
    /// llamador: se usa cuando una operación no debe quedar sin auditar (p. ej. guardar la biblioteca de instrumentos, que
    /// deshace el guardado si la auditoría falla).
    /// </summary>
    /// <param name="auditEvents">Eventos, en orden.</param>
    /// <param name="cancellationToken">Cancelación (solo antes de empezar a escribir).</param>
    /// <exception cref="AuditWriteException">Si no se pudo escribir ningún evento.</exception>
    Task WriteRequiredAsync(IReadOnlyList<AuditEvent> auditEvents, CancellationToken cancellationToken = default);

    /// <summary>Consulta paginada (solo administradores).</summary>
    /// <param name="query">Filtro.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<IReadOnlyList<AuditRecord>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default);

    /// <summary>Recorre la cadena y verifica cada HMAC. Se ejecuta en la pantalla de carga.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<AuditChainVerification> VerifyChainAsync(CancellationToken cancellationToken = default);
}

/// <summary>No se pudo escribir en la auditoría una operación que debía quedar auditada (ver <see cref="IAuditLog.WriteRequiredAsync"/>).</summary>
public sealed class AuditWriteException : Exception
{
    /// <summary>Crea la excepción con un mensaje genérico.</summary>
    public AuditWriteException()
        : base("No se pudo escribir en el registro de auditoría.")
    {
    }

    /// <summary>Crea la excepción.</summary>
    /// <param name="message">Mensaje técnico (sin datos sensibles).</param>
    public AuditWriteException(string message)
        : base(message)
    {
    }

    /// <summary>Crea la excepción con la causa.</summary>
    /// <param name="message">Mensaje técnico (sin datos sensibles).</param>
    /// <param name="innerException">Causa.</param>
    public AuditWriteException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
