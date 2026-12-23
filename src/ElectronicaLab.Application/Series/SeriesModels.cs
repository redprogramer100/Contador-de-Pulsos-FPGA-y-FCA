using System.Text.Json.Serialization;

namespace ElectronicaLab.Application.Series;

/// <summary>Método de calibración: qué tipo de patrón se compara con el IBP (celda <c>'Protocol RP'!G16</c> de la planilla).</summary>
public enum CalibrationMethod
{
    /// <summary>Patrón másico (Coriolis, KF en pulsos/kg) contra IBP volumétrico. Usa la densidad del patrón.</summary>
    MassVolume,

    /// <summary>Patrón volumétrico (KF en pulsos/L) contra IBP volumétrico.</summary>
    VolumeVolume,
}

/// <summary>Estado de una fila de la tabla de mediciones.</summary>
public enum SeriesRowStatus
{
    /// <summary>Todavía no se midió.</summary>
    Pending,

    /// <summary>Compuerta abierta: se está contando.</summary>
    Running,

    /// <summary>Medida y calculada.</summary>
    Completed,

    /// <summary>Falló la comunicación o no hubo pulsos: no se usa en los cálculos y se vuelve a medir al continuar.</summary>
    Invalid,
}

/// <summary>Configuración de una serie de mediciones (un punto de caudal).</summary>
/// <param name="Method">Método.</param>
/// <param name="ReferenceKFactor">KF del patrón [pulsos/kg en masa–volumen; pulsos/L en volumen–volumen].</param>
/// <param name="UnderTestKFactor">KF del IBP [pulsos/L].</param>
/// <param name="GateSeconds">Tiempo de medición T de cada fila [s].</param>
/// <param name="RowCount">Número de medidas N.</param>
public sealed record SeriesSettings(CalibrationMethod Method, double ReferenceKFactor, double UnderTestKFactor, double GateSeconds, int RowCount);

/// <summary>Lectura en vivo durante la compuerta (solo informativa).</summary>
/// <param name="ReferencePulses">Pulsos del patrón (canal A) hasta ahora.</param>
/// <param name="UnderTestPulses">Pulsos del IBP (canal B) hasta ahora.</param>
/// <param name="Elapsed">Tiempo transcurrido.</param>
/// <param name="Remaining">Tiempo restante.</param>
public sealed record RowProgress(long ReferencePulses, long UnderTestPulses, TimeSpan Elapsed, TimeSpan Remaining);

/// <summary>Datos crudos de una fila tal como los entrega el contador.</summary>
/// <param name="ReferencePulses">Pulsos finales del patrón (canal A).</param>
/// <param name="UnderTestPulses">Pulsos finales del IBP (canal B).</param>
/// <param name="GateDuration">Tiempo real de compuerta.</param>
/// <param name="ReferenceFrequencyHz">Frecuencia del patrón medida por el contador al terminar el conteo [Hz], o <c>null</c> sin señal.</param>
/// <param name="UnderTestFrequencyHz">Frecuencia del IBP medida por el contador al terminar el conteo [Hz], o <c>null</c> sin señal.</param>
public sealed record RowAcquisition(long ReferencePulses, long UnderTestPulses, TimeSpan GateDuration, double? ReferenceFrequencyHz, double? UnderTestFrequencyHz);

/// <summary>Valores calculados de una fila con las fórmulas de la planilla (sin correcciones CTL/CPL).</summary>
/// <param name="ReferenceQuantity">Cantidad bruta del patrón = Np/KFp [kg en masa–volumen; L en volumen–volumen].</param>
/// <param name="UnderTestVolumeLiters">Volumen bruto del IBP = Nm/KFm [L].</param>
/// <param name="ReferenceFlowPerMinute">Caudal del patrón = (Np/KFp)/t·60 [kg/min o L/min].</param>
/// <param name="UnderTestFlowLitersPerMinute">Caudal del IBP = (Nm/KFm)/t·60 [L/min] (celda <c>Q53</c>).</param>
/// <param name="ReferenceFrequencyByCountHz">Frecuencia media del patrón por conteo = Np/t [Hz].</param>
/// <param name="UnderTestFrequencyByCountHz">Frecuencia media del IBP por conteo = Nm/t [Hz].</param>
public sealed record RowComputation(
    double ReferenceQuantity,
    double UnderTestVolumeLiters,
    double ReferenceFlowPerMinute,
    double UnderTestFlowLitersPerMinute,
    double ReferenceFrequencyByCountHz,
    double UnderTestFrequencyByCountHz);

/// <summary>Una fila de la tabla: datos medidos, calculados y los que el usuario escribe a mano.</summary>
/// <param name="Number">Número de fila (1..N).</param>
/// <param name="Status">Estado.</param>
/// <param name="ReferencePulses">Pulsos del patrón.</param>
/// <param name="UnderTestPulses">Pulsos del IBP.</param>
/// <param name="GateSeconds">Tiempo real de compuerta [s].</param>
/// <param name="ReferenceFrequencyHz">Frecuencia del patrón medida por el FCA3100 [Hz].</param>
/// <param name="UnderTestFrequencyHz">Frecuencia del IBP medida por el FCA3100 [Hz].</param>
/// <param name="Computed">Valores calculados (o <c>null</c> si la fila no está completa).</param>
/// <param name="ReferenceTemperatureCelsius">Temperatura del agua en el patrón [°C] (manual).</param>
/// <param name="UnderTestTemperatureCelsius">Temperatura del agua en el IBP [°C] (manual).</param>
/// <param name="ReferencePressureKilopascal">Presión de línea en el patrón [kPa] (manual).</param>
/// <param name="UnderTestPressureKilopascal">Presión de línea en el IBP [kPa] (manual).</param>
/// <param name="Note">Aviso de la fila (p. ej. motivo por el que quedó inválida).</param>
public sealed record SeriesRow(
    int Number,
    SeriesRowStatus Status,
    long ReferencePulses,
    long UnderTestPulses,
    double GateSeconds,
    double? ReferenceFrequencyHz,
    double? UnderTestFrequencyHz,
    RowComputation? Computed,
    double? ReferenceTemperatureCelsius,
    double? UnderTestTemperatureCelsius,
    double? ReferencePressureKilopascal,
    double? UnderTestPressureKilopascal,
    string? Note)
{
    /// <summary><c>true</c> si la fila está medida y calculada.</summary>
    [JsonIgnore]
    public bool IsCompleted => Status == SeriesRowStatus.Completed && Computed is not null;
}

/// <summary>
/// Serie de un punto de caudal: configuración común y filas del punto. Es lo que se pasa al motor de cálculo; la calibración
/// completa (varios puntos) es <see cref="CalibrationDocument"/>.
/// </summary>
/// <param name="Settings">Configuración con la que se midió.</param>
/// <param name="Rows">Filas en orden.</param>
/// <param name="IsFinished"><c>true</c> si se completaron las N filas o el usuario pulsó Terminar.</param>
/// <param name="ReferenceDensity">
/// Densidad que indica el patrón [kg/m³] (manual; obligatoria solo en masa–volumen). La planilla usa un único valor por
/// punto de caudal (celda <c>'Protocol RP'!G21</c>), por eso es un dato de la serie y no de cada fila.
/// </param>
public sealed record SeriesDocument(SeriesSettings Settings, IReadOnlyList<SeriesRow> Rows, bool IsFinished, double? ReferenceDensity = null)
{
    /// <summary><c>true</c> si el método necesita la densidad del patrón (masa–volumen).</summary>
    [JsonIgnore]
    public bool RequiresReferenceDensity => Settings.Method == CalibrationMethod.MassVolume;

    /// <summary>Filas completas (las únicas que entran en los cálculos).</summary>
    [JsonIgnore]
    public IEnumerable<SeriesRow> CompletedRows => Rows.Where(row => row.IsCompleted);
}

/// <summary>Unidades de la tabla: las de la planilla DMIC-LFL-PE-01/F01 y del modelo <c>Repeticion</c> de FlujoCal.</summary>
public static class SeriesUnits
{
    /// <summary>Temperatura del agua.</summary>
    public const string Temperature = "°C";

    /// <summary>Presión de línea (la planilla la captura en kPa y la convierte a Pa).</summary>
    public const string Pressure = "kPa";

    /// <summary>Densidad del patrón.</summary>
    public const string Density = "kg/m³";

    /// <summary>Frecuencia.</summary>
    public const string Frequency = "Hz";

    /// <summary>Unidad de la cantidad bruta del patrón: masa en masa–volumen, volumen en volumen–volumen.</summary>
    /// <param name="method">Método.</param>
    /// <returns>"kg" o "L".</returns>
    public static string ReferenceQuantity(CalibrationMethod method) => method == CalibrationMethod.MassVolume ? "kg" : "L";

    /// <summary>Unidad del KF del patrón.</summary>
    /// <param name="method">Método.</param>
    /// <returns>"pulsos/kg" o "pulsos/L".</returns>
    public static string ReferenceKFactor(CalibrationMethod method) => "pulsos/" + ReferenceQuantity(method);

    /// <summary>Unidad del caudal del patrón.</summary>
    /// <param name="method">Método.</param>
    /// <returns>"kg/min" o "L/min".</returns>
    public static string ReferenceFlow(CalibrationMethod method) => ReferenceQuantity(method) + "/min";

    /// <summary>Rótulo de la cantidad bruta del patrón ("Masa patrón" o "Volumen patrón").</summary>
    /// <param name="method">Método.</param>
    /// <returns>Rótulo sin unidad.</returns>
    public static string ReferenceQuantityLabel(CalibrationMethod method) => method == CalibrationMethod.MassVolume ? "Masa patrón" : "Volumen patrón";
}
