using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Persistence;

/// <summary>Acceso a usuarios. Implementado con EF Core en Infrastructure.</summary>
public interface IUserRepository
{
    /// <summary>Busca por identificador.</summary>
    /// <param name="id">Id.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<User?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Busca por nombre de usuario normalizado.</summary>
    /// <param name="normalizedUserName">Nombre normalizado (Trim + ToUpperInvariant).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<User?> FindByUserNameAsync(string normalizedUserName, CancellationToken cancellationToken = default);

    /// <summary>Busca por correo normalizado.</summary>
    /// <param name="normalizedEmail">Correo normalizado.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<User?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default);

    /// <summary>Indica si existe al menos un administrador activo (decide si se muestra el asistente de primer arranque).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<bool> AnyActiveAdministratorAsync(CancellationToken cancellationToken = default);

    /// <summary>Indica si existe al menos un usuario (de cualquier rol o estado). Decide, junto con las claves, si procede el asistente.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<bool> AnyAsync(CancellationToken cancellationToken = default);

    /// <summary>Lista todos los usuarios (sin seguimiento de cambios).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Marca un usuario nuevo para insertar.</summary>
    /// <param name="user">Usuario.</param>
    void Add(User user);
}

/// <summary>Acceso a códigos de restablecimiento por correo.</summary>
public interface IPasswordResetCodeRepository
{
    /// <summary>Código vigente más reciente (no consumido y no caducado) del usuario.</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="nowUtc">Hora actual (UTC) según <see cref="TimeProvider"/>.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<PasswordResetCode?> FindActiveAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Cuenta los códigos emitidos para el usuario desde <paramref name="sinceUtc"/> (limitación de envíos).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="sinceUtc">Inicio de la ventana.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<int> CountIssuedSinceAsync(Guid userId, DateTimeOffset sinceUtc, CancellationToken cancellationToken = default);

    /// <summary>Marca como consumidos todos los códigos vigentes del usuario (al emitir uno nuevo o al cambiar la contraseña).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="nowUtc">Hora actual.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task InvalidateAllAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Marca un código nuevo para insertar.</summary>
    /// <param name="code">Código (solo hash).</param>
    void Add(PasswordResetCode code);
}

/// <summary>Acceso a códigos de recuperación sin internet.</summary>
public interface IRecoveryCodeRepository
{
    /// <summary>Códigos no usados del usuario.</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<IReadOnlyList<RecoveryCode>> ListUnusedAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Elimina todos los códigos del usuario (antes de regenerarlos).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task DeleteAllAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Marca códigos nuevos para insertar.</summary>
    /// <param name="codes">Códigos (solo hash).</param>
    void AddRange(IEnumerable<RecoveryCode> codes);
}

/// <summary>
/// Intentos fallidos con nombres de usuario inexistentes. La implementación guarda un HMAC del nombre (nunca el texto),
/// limita el número de filas y purga las antiguas.
/// </summary>
public interface ILoginThrottleRepository
{
    /// <summary>Estado guardado para el nombre normalizado (sin seguimiento), o <c>null</c>.</summary>
    /// <param name="normalizedUserName">Nombre normalizado.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<LoginThrottle?> FindAsync(string normalizedUserName, CancellationToken cancellationToken = default);

    /// <summary>Obtiene (con seguimiento) o crea la fila del nombre normalizado para registrar un fallo.</summary>
    /// <param name="normalizedUserName">Nombre normalizado.</param>
    /// <param name="nowUtc">Hora actual (purga de filas antiguas).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<LoginThrottle> GetOrCreateAsync(string normalizedUserName, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}

/// <summary>
/// Unidad de trabajo de identidad: un <c>DbContext</c> de vida corta (creado con <c>IDbContextFactory</c>) que agrupa
/// varias operaciones en una sola transacción. En WPF no hay "scope" por petición: crear una por caso de uso y desecharla.
/// </summary>
public interface IIdentityUnitOfWork : IAsyncDisposable
{
    /// <summary>Usuarios.</summary>
    IUserRepository Users { get; }

    /// <summary>Códigos de restablecimiento.</summary>
    IPasswordResetCodeRepository ResetCodes { get; }

    /// <summary>Códigos de recuperación.</summary>
    IRecoveryCodeRepository RecoveryCodes { get; }

    /// <summary>Intentos con nombres de usuario inexistentes (persistidos; QA-012).</summary>
    ILoginThrottleRepository LoginThrottles { get; }

    /// <summary>Guarda todos los cambios de forma atómica. Lanza <see cref="ConcurrencyConflictException"/> si otro proceso modificó el usuario.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Crea unidades de trabajo de identidad (singleton).</summary>
public interface IIdentityUnitOfWorkFactory
{
    /// <summary>Crea una unidad de trabajo nueva. El llamador la desecha con <c>await using</c>.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<IIdentityUnitOfWork> CreateAsync(CancellationToken cancellationToken = default);
}

/// <summary>Conflicto de concurrencia optimista (traducción de <c>DbUpdateConcurrencyException</c> para no filtrar EF Core a Application).</summary>
public sealed class ConcurrencyConflictException : Exception
{
    /// <summary>Crea la excepción.</summary>
    public ConcurrencyConflictException()
    {
    }

    /// <summary>Crea la excepción con mensaje.</summary>
    /// <param name="message">Mensaje técnico (no se muestra al usuario).</param>
    public ConcurrencyConflictException(string message)
        : base(message)
    {
    }

    /// <summary>Crea la excepción con mensaje y causa.</summary>
    /// <param name="message">Mensaje técnico.</param>
    /// <param name="innerException">Excepción original.</param>
    public ConcurrencyConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Inicialización y salud de la base de datos local.</summary>
public interface IDatabaseInitializer
{
    /// <summary>Crea la carpeta de datos, aplica migraciones pendientes y activa WAL. Se llama antes de mostrar el Login.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>Ejecuta <c>PRAGMA integrity_check</c>. Devuelve <c>true</c> si la BD está sana.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<bool> CheckIntegrityAsync(CancellationToken cancellationToken = default);
}
