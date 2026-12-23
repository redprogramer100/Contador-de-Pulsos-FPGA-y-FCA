using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>
/// Persistencia de la biblioteca de patrones e instrumentos auxiliares (<c>instrumentos.json</c> en la carpeta de datos,
/// con el formato de FlujoCal; implementado en Infrastructure). Guarda copias de respaldo con fecha (las últimas
/// <see cref="MaxBackups"/>) y una copia de cuarentena de cualquier archivo no válido antes de dejar de usarlo.
/// </summary>
public interface IInstrumentLibraryStore
{
    /// <summary>Copias de respaldo que se conservan (las más antiguas se borran al guardar).</summary>
    const int MaxBackups = 10;

    /// <summary>
    /// Lee y sanea <c>instrumentos.json</c> (<see cref="InstrumentLibraryLoadCheck"/>). Si no existe devuelve la biblioteca
    /// por defecto; si no se puede leer o no es válido, copia el archivo a la carpeta de respaldos (cuarentena, una sola
    /// vez por contenido), NO lo toca y devuelve la biblioteca por defecto con
    /// <see cref="InstrumentLibraryOrigin.DefaultsBecauseInvalid"/>. Nunca lanza por el contenido del archivo. Cada
    /// llamada devuelve una instancia nueva.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Biblioteca y de dónde salió.</returns>
    Task<InstrumentLibraryLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Guarda la biblioteca de forma atómica (temporal con nombre único + reemplazo). Antes copia el archivo actual a la
    /// carpeta de respaldos con fecha y hora (nombre único) y, si el actual no es válido, se asegura de que tenga su copia
    /// de cuarentena; si no puede hacer la copia, no escribe nada. Las copias que sobran de <see cref="MaxBackups"/> solo se
    /// apartan: se borran con <see cref="CommitAsync"/> y vuelven con <see cref="RevertAsync"/>. No valida: eso lo hace
    /// <see cref="IInstrumentLibraryService"/>.
    /// </summary>
    /// <param name="library">Biblioteca.</param>
    /// <param name="replacedBy">Usuario que guarda (se anota en la copia de respaldo del archivo anterior).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Comprobante para deshacer el guardado con <see cref="RevertAsync"/>.</returns>
    /// <exception cref="InstrumentLibraryStorageException">Si no se puede hacer la copia de respaldo o escribir el archivo.</exception>
    /// <exception cref="IOException">Otros fallos de disco.</exception>
    /// <exception cref="UnauthorizedAccessException">Si no hay permiso de escritura.</exception>
    Task<InstrumentLibraryWriteReceipt> SaveAsync(BibliotecaInstrumentos library, string replacedBy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirma un guardado ya auditado: borra definitivamente las copias más antiguas que <see cref="SaveAsync"/> apartó
    /// para conservar solo <see cref="MaxBackups"/> (QA2-014). Si no se llama, se borran al empezar el siguiente guardado.
    /// No lanza por fallos de disco (se registran).
    /// </summary>
    /// <param name="receipt">Comprobante de <see cref="SaveAsync"/>.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    Task CommitAsync(InstrumentLibraryWriteReceipt receipt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deshace un guardado: vuelve a poner el contenido anterior (o borra el archivo si no existía), quita la copia de
    /// respaldo que creó ese guardado y devuelve a su sitio las copias antiguas que apartó (QA2-014).
    /// </summary>
    /// <param name="receipt">Comprobante de <see cref="SaveAsync"/>.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="IOException">Si no se pudo deshacer.</exception>
    /// <exception cref="UnauthorizedAccessException">Si no hay permiso de escritura.</exception>
    Task RevertAsync(InstrumentLibraryWriteReceipt receipt, CancellationToken cancellationToken = default);

    /// <summary>Copias de respaldo disponibles, de la más reciente a la más antigua.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Lista (vacía si no hay).</returns>
    Task<IReadOnlyList<InstrumentLibraryBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default);

    /// <summary>Lee y sanea una copia de respaldo (sin cambiar nada en disco).</summary>
    /// <param name="backupId">Identificador de <see cref="ListBackupsAsync"/> (nombre de archivo; se comprueba).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Contenido de la copia, o los motivos por los que no es utilizable.</returns>
    /// <exception cref="FileNotFoundException">Si la copia no existe o el identificador no es válido.</exception>
    Task<InstrumentLibraryParseResult> LoadBackupAsync(string backupId, CancellationToken cancellationToken = default);
}

/// <summary>Una copia de respaldo de <c>instrumentos.json</c>.</summary>
/// <param name="Id">Identificador (nombre del archivo dentro de la carpeta de respaldos).</param>
/// <param name="CreatedAt">Cuándo se hizo la copia (justo antes de que se sustituyera ese contenido).</param>
/// <param name="ReplacedBy">Usuario cuyo guardado sustituyó ese contenido, o <c>null</c> si no se sabe.</param>
/// <param name="SizeBytes">Tamaño del archivo.</param>
public sealed record InstrumentLibraryBackupInfo(string Id, DateTimeOffset CreatedAt, string? ReplacedBy, long SizeBytes);

/// <summary>Comprobante de un guardado, para poder deshacerlo si la auditoría falla.</summary>
/// <param name="PreviousExisted"><c>true</c> si había un archivo antes de guardar.</param>
/// <param name="BackupId">Copia de respaldo del archivo anterior que creó este guardado (o <c>null</c> si no había archivo).</param>
/// <param name="HeldBackupIds">
/// Copias antiguas que este guardado apartó para respetar el máximo; se borran al confirmar y vuelven al deshacer
/// (<c>null</c> o vacía si no apartó ninguna).
/// </param>
public sealed record InstrumentLibraryWriteReceipt(bool PreviousExisted, string? BackupId, IReadOnlyList<string>? HeldBackupIds = null);

/// <summary>
/// No se pudo guardar la biblioteca por un problema de disco; <see cref="Exception.Message"/> está escrito para el usuario
/// (sin rutas completas). Los datos anteriores siguen intactos.
/// </summary>
public sealed class InstrumentLibraryStorageException : IOException
{
    /// <summary>Crea la excepción con un mensaje genérico.</summary>
    public InstrumentLibraryStorageException()
        : base("No se pudo guardar el archivo de instrumentos. Los datos anteriores siguen intactos.")
    {
    }

    /// <summary>Crea la excepción.</summary>
    /// <param name="message">Mensaje para el usuario.</param>
    public InstrumentLibraryStorageException(string message)
        : base(message)
    {
    }

    /// <summary>Crea la excepción con la causa (que va al log, no al usuario).</summary>
    /// <param name="message">Mensaje para el usuario.</param>
    /// <param name="innerException">Causa técnica.</param>
    public InstrumentLibraryStorageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// La auditoría falló al guardar la biblioteca (QA2-002). Si <see cref="Reverted"/> es <c>true</c> el archivo volvió a su
/// estado anterior y no cambió nada; si es <c>false</c> el archivo quedó guardado y los cambios pendientes de auditar se
/// reintentan en el siguiente guardado. <see cref="Exception.Message"/> está escrito para el usuario.
/// </summary>
public sealed class InstrumentLibraryAuditException : Exception
{
    /// <summary>Mensaje para el usuario cuando se deshizo el guardado.</summary>
    public const string RevertedMessage =
        "No se pudo registrar el cambio en la auditoría, así que no se guardó: la biblioteca sigue como estaba. Inténtalo de nuevo en unos segundos; si se repite, avisa al administrador.";

    /// <summary>Mensaje para el usuario cuando no se pudo deshacer el guardado.</summary>
    public const string NotRevertedMessage =
        "Los cambios se guardaron, pero no se pudieron registrar en la auditoría ni deshacer. Se volverá a intentar registrarlos en el próximo guardado; avisa al administrador.";

    /// <summary>Crea la excepción (guardado no deshecho).</summary>
    public InstrumentLibraryAuditException()
        : this(reverted: false, innerException: null)
    {
    }

    /// <summary>Crea la excepción con un mensaje propio.</summary>
    /// <param name="message">Mensaje.</param>
    public InstrumentLibraryAuditException(string message)
        : base(message)
    {
    }

    /// <summary>Crea la excepción con un mensaje propio y la causa.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="innerException">Causa.</param>
    public InstrumentLibraryAuditException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Crea la excepción.</summary>
    /// <param name="reverted"><c>true</c> si se deshizo el guardado.</param>
    /// <param name="innerException">Causa.</param>
    public InstrumentLibraryAuditException(bool reverted, Exception? innerException)
        : base(reverted ? RevertedMessage : NotRevertedMessage, innerException)
    {
        Reverted = reverted;
    }

    /// <summary><c>true</c> si el archivo volvió a su estado anterior.</summary>
    public bool Reverted { get; }
}

/// <summary>Tipo de instrumento de la biblioteca.</summary>
public enum InstrumentKind
{
    /// <summary>Medidor de flujo patrón (<c>PatronFlujo</c>).</summary>
    Standard,

    /// <summary>Instrumento auxiliar: sensor de temperatura o presión, estación ambiental (<c>InstrumentoAuxiliar</c>).</summary>
    Auxiliary,

    /// <summary>Datos generales de la biblioteca (sensores predeterminados).</summary>
    Library,
}

/// <summary>Un cambio de un campo de la biblioteca (para la auditoría y para informar al usuario).</summary>
/// <param name="Kind">Tipo de instrumento.</param>
/// <param name="Code">Código del instrumento (vacío para los datos generales).</param>
/// <param name="Field">Campo (p. ej. "Coeficientes", "Punto Q=250", "Alta", "Baja").</param>
/// <param name="Before">Valor anterior en formato invariante, o <c>null</c> si no existía.</param>
/// <param name="After">Valor nuevo en formato invariante, o <c>null</c> si se quitó.</param>
public sealed record InstrumentLibraryChange(InstrumentKind Kind, string Code, string Field, string? Before, string? After);

/// <summary>Datos del aviso de biblioteca modificada.</summary>
/// <param name="Changes">Cambios guardados.</param>
public sealed class InstrumentLibraryChangedEventArgs(IReadOnlyList<InstrumentLibraryChange> Changes) : EventArgs
{
    /// <summary>Cambios guardados.</summary>
    public IReadOnlyList<InstrumentLibraryChange> Changes { get; } = Changes;
}

/// <summary>Resultado de un guardado.</summary>
public enum InstrumentLibrarySaveStatus
{
    /// <summary>Se guardó y se auditó.</summary>
    Saved,

    /// <summary>No había diferencias con lo guardado: no se escribió nada.</summary>
    NoChanges,

    /// <summary>La biblioteca no es válida: no se guardó (ver <see cref="InstrumentLibrarySaveResult.Problems"/>).</summary>
    Rejected,
}

/// <summary>Resultado de <see cref="IInstrumentLibraryService.SaveAsync"/>.</summary>
/// <param name="Status">Qué pasó.</param>
/// <param name="Changes">Cambios guardados (vacío si no se guardó).</param>
/// <param name="Problems">Problemas de validación en lenguaje del usuario (vacío si es válida).</param>
public sealed record InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus Status, IReadOnlyList<InstrumentLibraryChange> Changes, IReadOnlyList<string> Problems);

/// <summary>Vista previa de restaurar una copia de respaldo.</summary>
/// <param name="Backup">Copia.</param>
/// <param name="Changes">Qué cambiaría respecto a la biblioteca actual (vacía si son iguales).</param>
/// <param name="Problems">Por qué no se puede restaurar (copia dañada o datos que hoy no son válidos); vacía si se puede.</param>
/// <param name="Corrections">Qué se corrigió en memoria al leer la copia.</param>
public sealed record InstrumentLibraryRestorePreview(
    InstrumentLibraryBackupInfo Backup,
    IReadOnlyList<InstrumentLibraryChange> Changes,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Corrections)
{
    /// <summary><c>true</c> si se puede restaurar (sin problemas y con algo que cambiar).</summary>
    public bool CanRestore => Problems.Count == 0 && Changes.Count > 0;
}

/// <summary>
/// Caso de uso «Configuración de patrones»: carga, valida y guarda la biblioteca de instrumentos, audita cada cambio
/// (quién, cuándo, qué instrumento y qué campos, con valor anterior y nuevo, y la firma electrónica con su motivo) y avisa
/// a quien la use (el asistente de calibración) para que recalcule. Cualquier usuario autenticado puede editarla (decisión
/// aprobada), pero cada guardado o restauración exige su firma electrónica.
/// </summary>
public interface IInstrumentLibraryService
{
    /// <summary>
    /// Se dispara después de cada guardado o restauración que cambió el archivo. Puede llegar desde un hilo de fondo:
    /// quien actualice la interfaz debe pasarlo al hilo de UI.
    /// </summary>
    event EventHandler<InstrumentLibraryChangedEventArgs>? LibraryChanged;

    /// <summary>Lee la biblioteca (o la de por defecto, con el motivo). Cada llamada devuelve una copia independiente.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Biblioteca y de dónde salió (con avisos si el archivo no era válido).</returns>
    Task<InstrumentLibraryLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Valida la biblioteca sin guardarla.</summary>
    /// <param name="library">Biblioteca.</param>
    /// <returns>Problemas en lenguaje del usuario; vacía si es válida.</returns>
    IReadOnlyList<string> Validate(BibliotecaInstrumentos library);

    /// <summary>
    /// Normaliza (códigos sin espacios sobrantes, puntos ordenados por caudal o indicación), valida, compara con lo
    /// guardado (también normalizado), guarda con copia de respaldo, audita (cambios + firma, todo o nada; si la auditoría
    /// falla se deshace el guardado) y avisa.
    /// </summary>
    /// <param name="library">Biblioteca completa a guardar (no se modifica).</param>
    /// <param name="signature">Firma electrónica reciente del usuario de la sesión.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Resultado.</returns>
    /// <exception cref="UnauthorizedAccessException">Si no hay sesión, o la firma no es del usuario de la sesión o caducó.</exception>
    /// <exception cref="IOException">Si no se puede escribir (<see cref="InstrumentLibraryStorageException"/> trae un mensaje para el usuario).</exception>
    /// <exception cref="InstrumentLibraryAuditException">Si la auditoría falló (ver <see cref="InstrumentLibraryAuditException.Reverted"/>).</exception>
    Task<InstrumentLibrarySaveResult> SaveAsync(BibliotecaInstrumentos library, ElectronicSignature signature, CancellationToken cancellationToken = default);

    /// <summary>Copias de respaldo disponibles, de la más reciente a la más antigua.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Lista.</returns>
    Task<IReadOnlyList<InstrumentLibraryBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default);

    /// <summary>Compara una copia de respaldo con la biblioteca actual y dice si se puede restaurar.</summary>
    /// <param name="backup">Copia.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Vista previa.</returns>
    /// <exception cref="FileNotFoundException">Si la copia ya no existe.</exception>
    Task<InstrumentLibraryRestorePreview> PreviewRestoreAsync(InstrumentLibraryBackupInfo backup, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restaura una copia de respaldo como un guardado normal: se valida, se hace copia del archivo actual, se audita
    /// (cambios + firma con la copia restaurada y el motivo) y se avisa al asistente.
    /// </summary>
    /// <param name="backup">Copia.</param>
    /// <param name="signature">Firma electrónica reciente del usuario de la sesión.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Resultado (<see cref="InstrumentLibrarySaveStatus.Rejected"/> si la copia no es válida).</returns>
    /// <exception cref="UnauthorizedAccessException">Como en <see cref="SaveAsync"/>.</exception>
    /// <exception cref="IOException">Como en <see cref="SaveAsync"/> (incluye <see cref="FileNotFoundException"/> si la copia ya no existe).</exception>
    /// <exception cref="InstrumentLibraryAuditException">Como en <see cref="SaveAsync"/>.</exception>
    Task<InstrumentLibrarySaveResult> RestoreAsync(InstrumentLibraryBackupInfo backup, ElectronicSignature signature, CancellationToken cancellationToken = default);
}
