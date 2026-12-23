namespace ElectronicaLab.Application.Security;

/// <summary>Resultado de verificar una contraseña contra su hash.</summary>
public enum PasswordVerificationResult
{
    /// <summary>La contraseña no coincide (o el hash tiene formato desconocido).</summary>
    Failed,

    /// <summary>Coincide y el hash usa los parámetros actuales.</summary>
    Success,

    /// <summary>Coincide, pero el hash usa parámetros antiguos (menos iteraciones / versión anterior): hay que volver a calcularlo y guardarlo.</summary>
    SuccessRehashNeeded,
}

/// <summary>
/// Hash de contraseñas con PBKDF2-HMAC-SHA256 (<c>Rfc2898DeriveBytes.Pbkdf2</c>), sal aleatoria de 16 bytes,
/// salida de 32 bytes y formato versionado <c>PBKDF2-SHA256$v1$&lt;iter&gt;$&lt;sal&gt;$&lt;hash&gt;</c>.
/// La comparación DEBE ser en tiempo constante (<c>CryptographicOperations.FixedTimeEquals</c>). Ver ADR 0002.
/// </summary>
public interface IPasswordHasher
{
    /// <summary>Calcula el hash versionado de <paramref name="password"/> con los parámetros actuales de <see cref="Options.SecurityOptions"/>.</summary>
    /// <param name="password">Contraseña en claro. No se registra en logs.</param>
    /// <returns>Cadena autodescriptiva lista para guardar en <c>User.PasswordHash</c>.</returns>
    string Hash(string password);

    /// <summary>Verifica una contraseña en tiempo constante.</summary>
    /// <param name="passwordHash">Hash guardado.</param>
    /// <param name="password">Contraseña escrita por el usuario.</param>
    PasswordVerificationResult Verify(string passwordHash, string password);

    /// <summary>
    /// Ejecuta una verificación ficticia con el mismo coste que una real. Se usa cuando el usuario no existe,
    /// para que el tiempo de respuesta no revele qué usuarios existen.
    /// </summary>
    /// <param name="password">Contraseña escrita.</param>
    void VerifyDummy(string password);
}

/// <summary>Resultado de validar una contraseña contra la política.</summary>
/// <param name="IsValid"><c>true</c> si cumple todas las reglas.</param>
/// <param name="Errors">Mensajes en español, claros y accionables, listos para mostrar al usuario.</param>
public sealed record PasswordPolicyResult(bool IsValid, IReadOnlyList<string> Errors)
{
    /// <summary>Resultado válido sin errores.</summary>
    public static PasswordPolicyResult Valid { get; } = new(true, Array.Empty<string>());
}

/// <summary>
/// Política de contraseñas (NIST SP 800-63B): longitud mínima (≥ 10), máxima 128, no estar en la lista de
/// contraseñas comunes (recurso embebido), no contener el usuario ni el correo. Sin reglas de "mayúscula + símbolo" obligatorias.
/// </summary>
public interface IPasswordPolicy
{
    /// <summary>Valida una contraseña candidata.</summary>
    /// <param name="password">Contraseña candidata.</param>
    /// <param name="userName">Usuario (para impedir que la contraseña lo contenga), si se conoce.</param>
    /// <param name="email">Correo (ídem), si se conoce.</param>
    PasswordPolicyResult Validate(string password, string? userName, string? email);
}

/// <summary>Generador de secretos con <c>RandomNumberGenerator</c> (nunca <c>System.Random</c>).</summary>
public interface ISecretCodeGenerator
{
    /// <summary>Genera un código numérico uniforme (sin sesgo de módulo) de <paramref name="digits"/> dígitos, con ceros a la izquierda.</summary>
    /// <param name="digits">Número de dígitos (6–8).</param>
    string GenerateNumericCode(int digits);

    /// <summary>Genera códigos de recuperación con formato <c>XXXX-XXXX-XXXX-XXXX</c> (Base32 Crockford, 80 bits).</summary>
    /// <param name="count">Cantidad de códigos.</param>
    IReadOnlyList<string> GenerateRecoveryCodes(int count);

    /// <summary>Genera una contraseña temporal fuerte (para restablecimientos forzados por el admin).</summary>
    string GenerateTemporaryPassword();
}

/// <summary>
/// Hash con clave (HMAC-SHA256) para códigos de restablecimiento y de recuperación. La clave ("pepper") es aleatoria
/// por instalación y se guarda cifrada con DPAPI en <see cref="ISecretStore"/>; así un robo solo del archivo .db
/// no permite probar los 10^8 códigos sin conexión.
/// </summary>
public interface ICodeHasher
{
    /// <summary>Normaliza (sin espacios ni guiones, mayúsculas) y calcula el HMAC en Base64.</summary>
    /// <param name="code">Código en claro.</param>
    string Hash(string code);

    /// <summary>Compara en tiempo constante.</summary>
    /// <param name="code">Código escrito por el usuario.</param>
    /// <param name="codeHash">HMAC guardado.</param>
    bool Verify(string code, string codeHash);
}

/// <summary>Nombres conocidos de secretos guardados en <see cref="ISecretStore"/>.</summary>
public static class SecretNames
{
    /// <summary>Contraseña de aplicación SMTP.</summary>
    public const string SmtpPassword = "smtp-password";

    /// <summary>Clave HMAC para códigos (pepper). Se genera en el primer arranque.</summary>
    public const string CodeHmacKey = "code-hmac-key";

    /// <summary>Clave HMAC para la cadena de auditoría. Se genera en el primer arranque.</summary>
    public const string AuditHmacKey = "audit-hmac-key";

    /// <summary>
    /// Clave HMAC de integridad de registros (columnas de seguridad de Users, smtp.json, calibration.json y nombres de
    /// inicio de sesión inexistentes). Añadida en la corrección de QA de la iteración 1 (ADR 0007).
    /// </summary>
    public const string IntegrityHmacKey = "integrity-hmac-key";

    /// <summary>Ancla firmada de la cadena de auditoría (último Id y hash), fuera de la BD (QA-003).</summary>
    public const string AuditAnchor = "audit-anchor";
}

/// <summary>
/// Almacén de secretos locales cifrados con DPAPI (<c>ProtectedData</c>, alcance CurrentUser, con entropía adicional)
/// en archivos bajo la carpeta de datos de la app. Nunca en appsettings ni en el repositorio.
/// </summary>
public interface ISecretStore
{
    /// <summary>Guarda (o reemplaza) un secreto.</summary>
    /// <param name="name">Nombre, ver <see cref="SecretNames"/>.</param>
    /// <param name="secret">Valor en claro.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SetAsync(string name, string secret, CancellationToken cancellationToken = default);

    /// <summary>Obtiene un secreto o <c>null</c> si no existe o no se puede descifrar (otro usuario de Windows).</summary>
    /// <param name="name">Nombre.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<string?> GetAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Obtiene la clave binaria indicada; si no existe, genera 32 bytes aleatorios, la guarda y la devuelve.</summary>
    /// <param name="name">Nombre de la clave.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<byte[]> GetOrCreateKeyAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Elimina un secreto si existe.</summary>
    /// <param name="name">Nombre.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task DeleteAsync(string name, CancellationToken cancellationToken = default);
}
