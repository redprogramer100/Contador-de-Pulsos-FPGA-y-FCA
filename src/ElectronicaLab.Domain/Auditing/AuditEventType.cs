namespace ElectronicaLab.Domain.Auditing;

/// <summary>Tipos de evento de seguridad que se auditan. Se guardan como texto.</summary>
public enum AuditEventType
{
    /// <summary>Primer administrador creado desde el asistente de primer arranque.</summary>
    InitialAdministratorCreated,

    /// <summary>Inicio de sesión correcto.</summary>
    LoginSucceeded,

    /// <summary>Inicio de sesión fallido (se guarda el nombre escrito solo si corresponde a un usuario existente).</summary>
    LoginFailed,

    /// <summary>Cuenta bloqueada temporalmente por intentos fallidos.</summary>
    AccountLocked,

    /// <summary>Cierre de sesión manual.</summary>
    Logout,

    /// <summary>Cierre de sesión por inactividad.</summary>
    SessionTimedOut,

    /// <summary>Se solicitó un código de restablecimiento por correo (exista o no la cuenta).</summary>
    PasswordResetRequested,

    /// <summary>Restablecimiento completado (por correo o código de recuperación).</summary>
    PasswordResetCompleted,

    /// <summary>Código de restablecimiento o de recuperación inválido.</summary>
    PasswordResetFailed,

    /// <summary>El usuario cambió su contraseña.</summary>
    PasswordChanged,

    /// <summary>Un administrador forzó el restablecimiento de otra cuenta.</summary>
    PasswordResetForcedByAdmin,

    /// <summary>Se regeneraron los códigos de recuperación.</summary>
    RecoveryCodesRegenerated,

    /// <summary>Usuario creado por un administrador.</summary>
    UserCreated,

    /// <summary>Usuario activado o desactivado.</summary>
    UserActivationChanged,

    /// <summary>Configuración SMTP modificada.</summary>
    SmtpSettingsChanged,

    /// <summary>La verificación de integridad (BD o cadena de auditoría) falló.</summary>
    IntegrityCheckFailed,

    /// <summary>Cambio de los factores K de calibración (detalle: valores anterior y nuevo).</summary>
    CalibrationFactorsChanged,

    /// <summary>Contraseña actual incorrecta al reautenticarse dentro de una sesión (cambio de contraseña, regenerar códigos).</summary>
    ReauthenticationFailed,

    /// <summary>Conexión con un instrumento de medición (detalle: modelo, serie y recurso VISA).</summary>
    InstrumentConnected,

    /// <summary>Desconexión de un instrumento de medición (detalle: modelo, serie y recurso VISA).</summary>
    InstrumentDisconnected,

    /// <summary>
    /// Cambio en la biblioteca de patrones e instrumentos auxiliares (una entrada por campo; detalle: instrumento, campo,
    /// valor anterior y nuevo).
    /// </summary>
    InstrumentLibraryChanged,

    /// <summary>
    /// Firma electrónica de una operación (guardar o restaurar la biblioteca de instrumentos): el usuario repitió su
    /// contraseña. Detalle: operación, número de cambios y motivo indicado por el usuario (nunca la contraseña).
    /// </summary>
    ElectronicSignatureApplied,

    /// <summary>Se creó un punto de caudal en el asistente de calibración (detalle: número del punto y total de puntos).</summary>
    CalibrationPointAdded,

    /// <summary>Se eliminó un punto de caudal con sus filas (detalle: número del punto, filas medidas descartadas y puntos restantes).</summary>
    CalibrationPointRemoved,

    /// <summary>
    /// Cambio en la configuración de un instrumento de medición que afecta a los resultados (ADR 0012; detalle: contador y
    /// valores anterior y nuevo, p. ej. «contador=FPGA; ppm=0->16; puerto=COM4->COM5»).
    /// </summary>
    InstrumentSettingsChanged,
}
