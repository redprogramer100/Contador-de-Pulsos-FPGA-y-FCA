using System.Text.Json.Serialization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;

namespace ElectronicaLab.Application.Series;

// Contratos del ADR 0012 (dos contadores). Modelo del borrador versión 3 y orquestación de una fila con uno o dos
// contadores. Solo tipos e interfaces; el detalle (proyección, migración, cálculo por contador) está en
// docs/plan/dos-contadores.md. Los tipos existentes (SeriesRow, SeriesDocument, CalibrationCalculator) no cambian: cada
// contador se proyecta a una SeriesDocument y se calcula con el mismo motor.

/// <summary>
/// Lectura de un contador en una fila: lo que el equipo midió. Los datos escritos a mano (temperatura y presión del agua)
/// no van aquí sino en <see cref="PointRow"/>, una sola vez por fila, porque son las mismas para los dos contadores.
/// </summary>
/// <param name="Counter">Contador.</param>
/// <param name="Status">Estado de la lectura (pendiente, midiendo, completa o inválida).</param>
/// <param name="ReferencePulses">Pulsos del patrón (FCA3100 canal A; FPGA C1).</param>
/// <param name="UnderTestPulses">Pulsos del IBP (FCA3100 canal B; FPGA C2).</param>
/// <param name="GateSeconds">Tiempo de compuerta usado en los cálculos [s] (en el FPGA, ya corregido con el factor ppm).</param>
/// <param name="RawGateSeconds">Tiempo de compuerta tal como lo dio el equipo o el PC [s].</param>
/// <param name="TimeBaseCorrectionPpm">Factor ppm aplicado a esta lectura (0 en el FCA3100); se guarda para la trazabilidad.</param>
/// <param name="ReferenceFrequencyHz">Frecuencia del patrón medida por el contador [Hz], o <c>null</c>.</param>
/// <param name="UnderTestFrequencyHz">Frecuencia del IBP medida por el contador [Hz], o <c>null</c>.</param>
/// <param name="Computed">Valores calculados con las fórmulas de la planilla, o <c>null</c> si no está completa.</param>
/// <param name="StartedAt">Hora del PC en que se abrió la compuerta, o <c>null</c>.</param>
/// <param name="Note">Aviso (motivo de invalidez, alarmas del FPGA), o <c>null</c>.</param>
public sealed record CounterReading(
    CounterKind Counter,
    SeriesRowStatus Status,
    long ReferencePulses,
    long UnderTestPulses,
    double GateSeconds,
    double RawGateSeconds,
    double TimeBaseCorrectionPpm,
    double? ReferenceFrequencyHz,
    double? UnderTestFrequencyHz,
    RowComputation? Computed,
    DateTimeOffset? StartedAt,
    string? Note)
{
    /// <summary><c>true</c> si la lectura está medida y calculada (la única que entra en los cálculos de su contador).</summary>
    [JsonIgnore]
    public bool IsCompleted => Status == SeriesRowStatus.Completed && Computed is not null;

    /// <summary>Lectura todavía sin medir.</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Lectura pendiente.</returns>
    public static CounterReading Pending(CounterKind counter) => new(counter, SeriesRowStatus.Pending, 0, 0, 0, 0, 0, null, null, null, null, null);

    /// <summary>
    /// Lectura a partir de una fila del formato 2 (o de una serie de un solo contador): el tiempo crudo es el mismo que el
    /// usado y el factor ppm es 0 (el FCA3100 no se corrige).
    /// </summary>
    /// <param name="row">Fila.</param>
    /// <param name="counter">Contador que la midió.</param>
    /// <returns>Lectura.</returns>
    public static CounterReading FromSeriesRow(SeriesRow row, CounterKind counter)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new CounterReading(
            counter, row.Status, row.ReferencePulses, row.UnderTestPulses, row.GateSeconds, row.GateSeconds, 0,
            row.ReferenceFrequencyHz, row.UnderTestFrequencyHz, row.Computed, null, row.Note);
    }
}

/// <summary>
/// Fila de un punto de caudal en el borrador versión 3: una lectura por contador elegido y los datos del agua escritos a
/// mano una sola vez. Se proyecta a <see cref="SeriesRow"/> por contador para el motor y la exportación.
/// </summary>
/// <param name="Number">Número de fila (1..N).</param>
/// <param name="Readings">Una lectura por cada contador de la selección (en el orden FCA3100, FPGA).</param>
/// <param name="ReferenceTemperatureCelsius">Temperatura del agua en el patrón [°C] (manual).</param>
/// <param name="UnderTestTemperatureCelsius">Temperatura del agua en el IBP [°C] (manual).</param>
/// <param name="ReferencePressureKilopascal">Presión de línea en el patrón [kPa] (manual).</param>
/// <param name="UnderTestPressureKilopascal">Presión de línea en el IBP [kPa] (manual).</param>
/// <param name="StartSkewMilliseconds">
/// Diferencia de arranque = apertura del FPGA − apertura del FCA3100 [ms] (reloj del PC), solo si las dos lecturas completas
/// se tomaron en el mismo ciclo; <c>null</c> con un solo contador o si una lectura se repitió sola («fila no simultánea»).
/// </param>
public sealed record PointRow(
    int Number,
    IReadOnlyList<CounterReading> Readings,
    double? ReferenceTemperatureCelsius,
    double? UnderTestTemperatureCelsius,
    double? ReferencePressureKilopascal,
    double? UnderTestPressureKilopascal,
    double? StartSkewMilliseconds)
{
    /// <summary><c>true</c> si todas las lecturas de la fila están completas.</summary>
    [JsonIgnore]
    public bool IsCompleted => Readings.Count > 0 && Readings.All(reading => reading.IsCompleted);

    /// <summary><c>true</c> si al menos una lectura está completa (la fila ya tiene datos que usar).</summary>
    [JsonIgnore]
    public bool HasCompletedReading => Readings.Any(reading => reading.IsCompleted);

    /// <summary>
    /// <c>true</c> si las lecturas completas se tomaron en el mismo ciclo (hay diferencia de arranque); solo esas filas
    /// entran en la tabla de diferencias entre contadores.
    /// </summary>
    [JsonIgnore]
    public bool IsSimultaneous => StartSkewMilliseconds is not null;

    /// <summary>
    /// Igualdad por valor, también de las lecturas (un registro compara las listas por referencia; aquí se comparan
    /// elemento a elemento, para que una fila guardada y la misma fila recuperada del borrador sean iguales).
    /// </summary>
    /// <param name="other">Otra fila.</param>
    /// <returns><c>true</c> si son iguales.</returns>
    public bool Equals(PointRow? other) =>
        other is not null
        && Number == other.Number
        && Readings.SequenceEqual(other.Readings)
        && Nullable.Equals(ReferenceTemperatureCelsius, other.ReferenceTemperatureCelsius)
        && Nullable.Equals(UnderTestTemperatureCelsius, other.UnderTestTemperatureCelsius)
        && Nullable.Equals(ReferencePressureKilopascal, other.ReferencePressureKilopascal)
        && Nullable.Equals(UnderTestPressureKilopascal, other.UnderTestPressureKilopascal)
        && Nullable.Equals(StartSkewMilliseconds, other.StartSkewMilliseconds);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Number, Readings.Count, ReferenceTemperatureCelsius, UnderTestTemperatureCelsius, ReferencePressureKilopascal, UnderTestPressureKilopascal, StartSkewMilliseconds);

    /// <summary>Lectura de un contador, o <c>null</c> si la fila no la tiene.</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Lectura o <c>null</c>.</returns>
    public CounterReading? ReadingFor(CounterKind counter) => Readings.FirstOrDefault(reading => reading.Counter == counter);

    /// <summary>
    /// Proyección de la fila para un contador (lo que consumen el motor, los validadores por serie y la exportación): su
    /// lectura y los datos del agua de la fila. Sin lectura de ese contador, fila pendiente sin pulsos.
    /// </summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Fila de una serie.</returns>
    public SeriesRow ToSeriesRow(CounterKind counter)
    {
        CounterReading reading = ReadingFor(counter) ?? CounterReading.Pending(counter);
        return new SeriesRow(
            Number, reading.Status, reading.ReferencePulses, reading.UnderTestPulses, reading.GateSeconds, reading.ReferenceFrequencyHz,
            reading.UnderTestFrequencyHz, reading.Computed, ReferenceTemperatureCelsius, UnderTestTemperatureCelsius,
            ReferencePressureKilopascal, UnderTestPressureKilopascal, reading.Note);
    }

    /// <summary>Fila de un solo contador a partir de una fila de serie (migración del formato 2 y pruebas).</summary>
    /// <param name="row">Fila de serie.</param>
    /// <param name="counter">Contador que la midió.</param>
    /// <returns>Fila con una lectura y los datos del agua de la fila.</returns>
    public static PointRow FromSeriesRow(SeriesRow row, CounterKind counter = CounterKind.Fca3100)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new PointRow(
            row.Number, [CounterReading.FromSeriesRow(row, counter)], row.ReferenceTemperatureCelsius, row.UnderTestTemperatureCelsius,
            row.ReferencePressureKilopascal, row.UnderTestPressureKilopascal, null);
    }
}

/// <summary>Lectura en vivo de un contador durante la compuerta (solo informativa).</summary>
/// <param name="Counter">Contador.</param>
/// <param name="Progress">Pulsos y tiempos.</param>
public sealed record CounterRowProgress(CounterKind Counter, RowProgress Progress);

/// <summary>Resultado de un contador en un ciclo de fila: datos crudos o el motivo del fallo (el otro contador no se ve afectado).</summary>
/// <param name="Counter">Contador.</param>
/// <param name="Acquisition">Datos crudos (con el tiempo ya corregido en el FPGA), o <c>null</c> si falló.</param>
/// <param name="Gate">Resultado completo de la compuerta (tiempo crudo, ppm, avisos), o <c>null</c> si falló.</param>
/// <param name="Start">Instante de apertura, o <c>null</c> si no llegó a abrirse.</param>
/// <param name="FailureMessage">Mensaje para el usuario si falló, o <c>null</c>.</param>
/// <param name="FailureKind">Tipo de falla, o <c>null</c>.</param>
public sealed record CounterRowOutcome(
    CounterKind Counter,
    RowAcquisition? Acquisition,
    CounterGateResult? Gate,
    CounterGateStart? Start,
    string? FailureMessage,
    InstrumentErrorKind? FailureKind)
{
    /// <summary><c>true</c> si el contador entregó la fila.</summary>
    public bool Succeeded => Acquisition is not null && FailureMessage is null;
}

/// <summary>Resultado de un ciclo de fila con uno o varios contadores.</summary>
/// <param name="Outcomes">Un resultado por contador pedido, en el mismo orden.</param>
/// <param name="StartSkewMilliseconds">
/// Apertura del FPGA − apertura del FCA3100 [ms] si se abrieron los dos; <c>null</c> en otro caso.
/// </param>
public sealed record MultiCounterRowAcquisition(IReadOnlyList<CounterRowOutcome> Outcomes, double? StartSkewMilliseconds);

/// <summary>
/// Mide una fila con uno o varios contadores a la vez (lo usa el asistente para cada fila). Secuencia:
/// preparar todos en paralelo → abrir todas las compuertas en paralelo (un comando por equipo, diferencia de pocos ms) →
/// lecturas en vivo cada 0,5 s → terminar cada compuerta (FCA3100 a los T s del reloj del PC desde su apertura; FPGA al
/// recibir <c>!FIN</c>) → frecuencias. Un fallo de un contador se devuelve en su <see cref="CounterRowOutcome"/> y no
/// interrumpe al otro. Solo la cancelación («Parar») aborta todo.
/// </summary>
public interface IMultiCounterRowAcquirer
{
    /// <summary>Mide una fila.</summary>
    /// <param name="counters">Contadores que deben medir esta fila (uno o dos, sin repetir).</param>
    /// <param name="gate">Tiempo de medición T.</param>
    /// <param name="onProgress">Lecturas en vivo (desde un hilo de fondo), o <c>null</c>.</param>
    /// <param name="cancellationToken">Cancelación: se abortan todas las compuertas y se lanza <see cref="OperationCanceledException"/>.</param>
    /// <returns>Resultado por contador y diferencia de arranque.</returns>
    /// <exception cref="ArgumentException">Si la lista está vacía, repite contadores o pide uno no registrado.</exception>
    /// <exception cref="OperationCanceledException">Si se canceló (ninguna lectura de este ciclo vale).</exception>
    Task<MultiCounterRowAcquisition> AcquireAsync(
        IReadOnlyList<CounterKind> counters,
        TimeSpan gate,
        Action<CounterRowProgress>? onProgress,
        CancellationToken cancellationToken);
}

/// <summary>Resultados de todos los puntos para un contador (el motor se ejecuta igual que hoy, una vez por punto).</summary>
/// <param name="Counter">Contador.</param>
/// <param name="Points">Un resultado por punto, en orden (mismos tipos que con un solo contador).</param>
public sealed record CounterCalculation(CounterKind Counter, IReadOnlyList<PointCalculation> Points);

/// <summary>Diferencia entre contadores en una fila (solo filas simultáneas con las dos lecturas completas).</summary>
/// <param name="PointNumber">Punto.</param>
/// <param name="RowNumber">Fila.</param>
/// <param name="ReferencePulsesFca">Pulsos del patrón en el FCA3100.</param>
/// <param name="ReferencePulsesFpga">Pulsos del patrón en el FPGA.</param>
/// <param name="UnderTestPulsesFca">Pulsos del IBP en el FCA3100.</param>
/// <param name="UnderTestPulsesFpga">Pulsos del IBP en el FPGA.</param>
/// <param name="ReferencePulsesDifferencePercent">(N_FPGA − N_FCA)/N_FCA·100 del patrón [%].</param>
/// <param name="UnderTestPulsesDifferencePercent">(N_FPGA − N_FCA)/N_FCA·100 del IBP [%].</param>
/// <param name="GateSecondsFca">Tiempo de compuerta del FCA3100 [s].</param>
/// <param name="GateSecondsFpga">Tiempo de compuerta del FPGA (corregido) [s].</param>
/// <param name="StartSkewMilliseconds">Diferencia de arranque [ms].</param>
/// <param name="ReferenceFrequencyPpm">(f_FPGA − f_FCA)/f_FCA·10⁶ del patrón [ppm], o <c>null</c> sin las dos frecuencias.</param>
/// <param name="UnderTestFrequencyPpm">Lo mismo para el IBP [ppm], o <c>null</c>.</param>
public sealed record CounterRowDifference(
    int PointNumber,
    int RowNumber,
    long ReferencePulsesFca,
    long ReferencePulsesFpga,
    long UnderTestPulsesFca,
    long UnderTestPulsesFpga,
    double? ReferencePulsesDifferencePercent,
    double? UnderTestPulsesDifferencePercent,
    double GateSecondsFca,
    double GateSecondsFpga,
    double? StartSkewMilliseconds,
    double? ReferenceFrequencyPpm = null,
    double? UnderTestFrequencyPpm = null)
{
    /// <summary>Diferencia de pulsos del patrón (FPGA − FCA3100).</summary>
    public long ReferencePulsesDifference => ReferencePulsesFpga - ReferencePulsesFca;

    /// <summary>Diferencia de pulsos del IBP (FPGA − FCA3100).</summary>
    public long UnderTestPulsesDifference => UnderTestPulsesFpga - UnderTestPulsesFca;
}

/// <summary>Diferencia de resultados entre contadores en un punto.</summary>
/// <param name="PointNumber">Punto.</param>
/// <param name="MeterFactorFca">MF con el FCA3100, o <c>null</c> si no se pudo calcular.</param>
/// <param name="MeterFactorFpga">MF con el FPGA, o <c>null</c>.</param>
/// <param name="ErrorPercentFca">E [%] con el FCA3100, o <c>null</c>.</param>
/// <param name="ErrorPercentFpga">E [%] con el FPGA, o <c>null</c>.</param>
/// <param name="Rows">Diferencias por fila simultánea.</param>
/// <param name="NonSimultaneousRows">Filas excluidas porque una lectura se repitió sola o falta.</param>
public sealed record CounterPointComparison(
    int PointNumber,
    double? MeterFactorFca,
    double? MeterFactorFpga,
    double? ErrorPercentFca,
    double? ErrorPercentFpga,
    IReadOnlyList<CounterRowDifference> Rows,
    int NonSimultaneousRows);

/// <summary>Estadística de una magnitud de la validación (media y desviación estándar muestral).</summary>
/// <param name="Count">Número de valores.</param>
/// <param name="Mean">Media, o <c>null</c> sin valores.</param>
/// <param name="StandardDeviation">Desviación estándar muestral, o <c>null</c> con menos de 2 valores.</param>
public sealed record ValidationStatistic(int Count, double? Mean, double? StandardDeviation);

/// <summary>
/// Validación del contador FPGA frente al FCA3100 (información secundaria, al final de la página y en su propia hoja del
/// Excel). La comparación justa es la de frecuencia: la de pulsos incluye el efecto de la diferencia de arranque y de que la
/// compuerta del FCA3100 la cierra el PC.
/// </summary>
/// <param name="ReferenceFrequencyPpm">(f_FPGA − f_FCA)/f_FCA·10⁶ del patrón, por fila [ppm].</param>
/// <param name="UnderTestFrequencyPpm">Lo mismo para el IBP [ppm].</param>
/// <param name="ReferencePulsesPercent">Diferencia de pulsos del patrón por fila [%].</param>
/// <param name="UnderTestPulsesPercent">Diferencia de pulsos del IBP por fila [%].</param>
/// <param name="StartSkewMilliseconds">Diferencia de arranque por fila [ms].</param>
/// <param name="TolerancePpm">Tolerancia configurada [ppm].</param>
/// <param name="WithinTolerance"><c>true</c> si |media de frecuencia| ≤ tolerancia en patrón e IBP; <c>null</c> sin datos.</param>
/// <param name="SuggestedCorrectionPpm">
/// Factor ppm que haría coincidir de media la frecuencia del FPGA con la del FCA3100 (orientativo: el usuario decide si lo
/// aplica en la configuración del FPGA), o <c>null</c> sin datos.
/// </param>
public sealed record CounterValidationSummary(
    ValidationStatistic ReferenceFrequencyPpm,
    ValidationStatistic UnderTestFrequencyPpm,
    ValidationStatistic ReferencePulsesPercent,
    ValidationStatistic UnderTestPulsesPercent,
    ValidationStatistic StartSkewMilliseconds,
    double TolerancePpm,
    bool? WithinTolerance,
    double? SuggestedCorrectionPpm);

/// <summary>Comparación completa entre contadores (solo con <see cref="CounterSelection.Both"/>).</summary>
/// <param name="Points">Por punto.</param>
/// <param name="Validation">Validación FPGA frente al FCA3100 (secundaria).</param>
public sealed record CounterComparisonReport(IReadOnlyList<CounterPointComparison> Points, CounterValidationSummary Validation);

/// <summary>Datos de un contador para la cabecera de la exportación.</summary>
/// <param name="Counter">Contador.</param>
/// <param name="InstrumentText">Identidad (fabricante, modelo, serie, firmware), o <c>null</c> si no está conectado.</param>
/// <param name="IsSimulated"><c>true</c> si los datos vienen del simulador.</param>
/// <param name="TimeBaseCorrectionPpm">Factor ppm (solo FPGA), o <c>null</c>.</param>
/// <param name="FpgaConfiguration">
/// Configuración aplicada ahora al FPGA (fuente, flanco, filtro, ppm), o <c>null</c>. Solo se usa en los metadatos si la
/// calibración no guardó la suya (<see cref="CalibrationDocument.FpgaConfigurations"/>, p. ej. un borrador anterior).
/// </param>
public sealed record CounterExportInfo(CounterKind Counter, string? InstrumentText, bool IsSimulated, double? TimeBaseCorrectionPpm, FpgaMeasurementTrace? FpgaConfiguration = null);

/// <summary>
/// Todo lo que necesita la exportación de resultados con uno o dos contadores (el exportador pasará a recibir este paquete:
/// ver docs/plan/dos-contadores.md §7).
/// </summary>
/// <param name="Calibration">Calibración (formato 3).</param>
/// <param name="Header">Cabecera común.</param>
/// <param name="Counters">Datos de cada contador de la selección.</param>
/// <param name="Inputs">Datos comunes del cálculo.</param>
/// <param name="Calculations">Resultados por contador.</param>
/// <param name="Comparison">Comparación (solo con los dos contadores), o <c>null</c>.</param>
public sealed record CalibrationResultsExport(
    CalibrationDocument Calibration,
    ExportHeader Header,
    IReadOnlyList<CounterExportInfo> Counters,
    CalibrationInputs Inputs,
    IReadOnlyList<CounterCalculation> Calculations,
    CounterComparisonReport? Comparison);
