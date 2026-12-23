namespace ElectronicaLab.Domain.Identity;

/// <summary>
/// Roles de la aplicación. Se guardan como texto en la BD (no como número) para que añadir
/// roles en el futuro no cambie el significado de los datos existentes.
/// </summary>
public enum UserRole
{
    /// <summary>Opera el panel de medición. No gestiona usuarios ni configuración de seguridad/SMTP.</summary>
    Operator = 0,

    /// <summary>Todo lo del operador, más gestión de usuarios, forzar restablecimientos, SMTP y auditoría.</summary>
    Administrator = 1,
}
