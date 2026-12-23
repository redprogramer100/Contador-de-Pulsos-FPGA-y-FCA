namespace ElectronicaLab.Application.Series;

/// <summary>Datos de cabecera de una exportación.</summary>
/// <param name="ExportedAt">Fecha y hora de la exportación.</param>
/// <param name="UserName">Usuario que exporta.</param>
/// <param name="InstrumentText">Identidad del contador (fabricante, modelo, serie, firmware), o <c>null</c> si no está conectado.</param>
/// <param name="IsSimulated"><c>true</c> si los datos vienen del simulador.</param>
public sealed record ExportHeader(DateTimeOffset ExportedAt, string UserName, string? InstrumentText, bool IsSimulated);

/// <summary>Exporta la tabla de mediciones y los resultados (implementado en Infrastructure con ClosedXML).</summary>
public interface ICalibrationExporter
{
    /// <summary>Extensión del libro de Excel.</summary>
    const string ExcelExtension = ".xlsx";

    /// <summary>Extensión del archivo CSV.</summary>
    const string CsvExtension = ".csv";

    /// <summary>
    /// Exporta las mediciones de todos los puntos. El formato se decide por la extensión de <paramref name="path"/>:
    /// <c>.xlsx</c> (hoja «Resumen» y una hoja por punto con las columnas de la tabla; con «Ambos», una hoja por punto y
    /// contador y la hoja «Comparación contadores» con los pulsos) o <c>.csv</c> (UTF-8 con BOM, separador <c>;</c>,
    /// decimales de la cultura actual, columna «Punto» al principio y columna «Contador» al final de cada línea).
    /// </summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="header">Cabecera.</param>
    /// <param name="counters">Identidad y factor ppm de cada contador de la selección (puede estar vacía).</param>
    /// <param name="path">Ruta elegida por el usuario.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="NotSupportedException">Si la extensión no es <c>.xlsx</c> ni <c>.csv</c>.</exception>
    Task ExportSeriesAsync(
        CalibrationDocument calibration,
        ExportHeader header,
        IReadOnlyList<CounterExportInfo> counters,
        string path,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Exporta a Excel la hoja «Resumen» (un renglón por punto y contador: caudal, MF, E, KF corregido y U), por cada punto
    /// y contador sus mediciones, MF y error y el presupuesto de incertidumbre, la hoja «Gráficas» (gráficas nativas de
    /// Excel: error y MF frente al caudal, una serie por contador) y, con «Ambos», «Comparación contadores» y «Validación
    /// FPGA». Con un solo contador las hojas y columnas son las de siempre más «Gráficas» al final.
    /// </summary>
    /// <param name="results">Calibración, cabecera, contadores, datos del cálculo, resultados por contador y comparación.</param>
    /// <param name="path">Ruta <c>.xlsx</c>.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="NotSupportedException">Si la extensión no es <c>.xlsx</c>.</exception>
    Task ExportResultsAsync(CalibrationResultsExport results, string path, CancellationToken cancellationToken = default);
}

/// <summary>
/// Autoguardado del borrador de la calibración en la carpeta de datos, para no perderlo si se cierra la app. Lee también
/// el formato 1 (una sola serie) y lo convierte en una calibración de un punto. Nunca sustituye sin copia un borrador que
/// no puede leer: antes de escribir encima de uno dañado o de una versión más nueva lo copia a la carpeta de respaldos
/// (cuarentena) y, si la copia no se puede hacer, no escribe.
/// </summary>
public interface ISeriesDraftStore
{
    /// <summary>Copias automáticas del borrador que se conservan en la carpeta de respaldos (las más antiguas se borran).</summary>
    const int MaxBackups = 20;

    /// <summary>Lee el borrador, o <c>null</c> si no hay o no se puede leer. No modifica nada en disco.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Borrador.</returns>
    Task<CalibrationDocument?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Abre el borrador al empezar a trabajar (al abrir la app): si hay uno legible hace antes su copia automática con fecha
    /// en la carpeta de respaldos (sin repetirla si no cambió desde la última), y si hay uno que no se puede leer o es de una
    /// versión más nueva lo copia a cuarentena para que el aviso pueda decir dónde quedó. No modifica el borrador.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Borrador (si se pudo leer), qué se encontró y la copia hecha.</returns>
    Task<SeriesDraftOpenResult> OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Guarda el borrador (sustituye al anterior) con el formato actual, de forma atómica (temporal volcado a disco y
    /// reemplazo). Si el borrador que hay en disco es del formato 1 se conserva una copia intacta; si está dañado o es de
    /// una versión más nueva, se copia a cuarentena. Si esas copias no se pueden hacer, no se escribe nada.
    /// </summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="IOException">Si no se pudo hacer la copia obligatoria o escribir el archivo.</exception>
    /// <exception cref="UnauthorizedAccessException">Si no hay permiso de escritura.</exception>
    Task SaveAsync(CalibrationDocument calibration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Copia automática con fecha del borrador actual en la carpeta de respaldos (p. ej. al empezar un punto de caudal
    /// nuevo). Conserva las <see cref="MaxBackups"/> más recientes y no repite una copia idéntica a la última.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Nombre de la copia (o de la última idéntica), o <c>null</c> si no hay borrador.</returns>
    /// <exception cref="IOException">Si no se pudo hacer la copia.</exception>
    /// <exception cref="UnauthorizedAccessException">Si no hay permiso de escritura.</exception>
    Task<string?> BackUpAsync(CancellationToken cancellationToken = default);

    /// <summary>Borra el borrador (al restablecer la calibración).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task DeleteAsync(CancellationToken cancellationToken = default);
}

/// <summary>Qué se encontró al abrir el borrador (<see cref="ISeriesDraftStore.OpenAsync"/>).</summary>
public enum SeriesDraftOpenStatus
{
    /// <summary>No hay borrador.</summary>
    None,

    /// <summary>Se leyó el borrador (formato actual o migrado del formato 1).</summary>
    Loaded,

    /// <summary>Hay un borrador, pero está dañado o no es válido: no se abrió y se copió a cuarentena.</summary>
    Unreadable,

    /// <summary>El borrador es de una versión más nueva de la app: no se abrió y se copió a cuarentena.</summary>
    NewerVersion,
}

/// <summary>Resultado de abrir el borrador.</summary>
/// <param name="Status">Qué se encontró.</param>
/// <param name="Draft">Borrador leído (solo con <see cref="SeriesDraftOpenStatus.Loaded"/>).</param>
/// <param name="CopyFileName">
/// Copia hecha en la carpeta de respaldos (automática si se leyó, de cuarentena si no), o <c>null</c> si no hay borrador o
/// la copia no se pudo hacer.
/// </param>
public sealed record SeriesDraftOpenResult(SeriesDraftOpenStatus Status, CalibrationDocument? Draft, string? CopyFileName)
{
    /// <summary>Sin borrador.</summary>
    public static SeriesDraftOpenResult None { get; } = new(SeriesDraftOpenStatus.None, null, null);

    /// <summary>Resultado equivalente a <see cref="ISeriesDraftStore.LoadAsync"/> (para dobles de prueba y adaptadores).</summary>
    /// <param name="draft">Borrador leído o <c>null</c>.</param>
    /// <returns>Resultado.</returns>
    public static SeriesDraftOpenResult FromDraft(CalibrationDocument? draft) =>
        draft is null ? None : new SeriesDraftOpenResult(SeriesDraftOpenStatus.Loaded, draft, null);
}

/// <summary>Registra en la auditoría la creación y la eliminación de puntos de caudal (los KF se auditan en <c>ICalibrationService</c>).</summary>
public interface ICalibrationPointAudit
{
    /// <summary>Se creó un punto de caudal nuevo («Siguiente caudal»).</summary>
    /// <param name="pointNumber">Número del punto creado.</param>
    /// <param name="pointCount">Puntos de la calibración después de crearlo.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task PointAddedAsync(int pointNumber, int pointCount, CancellationToken cancellationToken = default);

    /// <summary>Se eliminó un punto de caudal con sus filas.</summary>
    /// <param name="pointNumber">Número que tenía el punto.</param>
    /// <param name="completedRows">Filas medidas que se descartaron.</param>
    /// <param name="pointCount">Puntos de la calibración después de eliminarlo.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task PointRemovedAsync(int pointNumber, int completedRows, int pointCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Se borraron las filas medidas de un punto al restablecerlo («Restablecer» del punto o «Restablecer todo»). Se audita
    /// como <c>CalibrationPointRemoved</c>, igual que «Eliminar punto», con la acción en el detalle (QA3-004).
    /// </summary>
    /// <param name="pointNumber">Número del punto restablecido.</param>
    /// <param name="completedRows">Filas medidas que se descartaron (si es 0 no hace falta llamar).</param>
    /// <param name="wholeCalibration"><c>true</c> si fue «Restablecer todo» (se borraron todos los puntos).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task PointResetAsync(int pointNumber, int completedRows, bool wholeCalibration, CancellationToken cancellationToken = default);
}
