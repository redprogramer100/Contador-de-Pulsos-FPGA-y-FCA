using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Calculo;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Application.Series;

/// <summary>Lectura manual de las condiciones ambientales del laboratorio.</summary>
/// <param name="TemperatureCelsius">Temperatura ambiente indicada [°C].</param>
/// <param name="HumidityPercent">Humedad relativa indicada [%HR].</param>
/// <param name="PressureHectopascal">Presión atmosférica indicada [hPa].</param>
public sealed record AmbientReading(double TemperatureCelsius, double HumidityPercent, double PressureHectopascal);

/// <summary>Datos que el motor necesita además de la tabla de mediciones.</summary>
/// <param name="StandardCode">Código del patrón en la biblioteca (para MFp(Q) y su incertidumbre).</param>
/// <param name="ReferenceTemperatureCelsius">Temperatura de referencia del ensayo [°C].</param>
/// <param name="ReferenceTemperatureSensorCode">Sensor de temperatura del patrón.</param>
/// <param name="UnderTestTemperatureSensorCode">Sensor de temperatura del IBP.</param>
/// <param name="ReferencePressureSensorCode">Sensor de presión del patrón.</param>
/// <param name="UnderTestPressureSensorCode">Sensor de presión del IBP.</param>
/// <param name="AmbientInitial">Condiciones ambientales al inicio, o <c>null</c> si no se indicaron.</param>
/// <param name="AmbientFinal">Condiciones ambientales al final, o <c>null</c> si no se indicaron.</param>
/// <param name="CoverageFactor">Factor de cobertura k (la planilla usa 2).</param>
/// <param name="ApplyUncertaintyFloor"><c>true</c> para aplicar el piso de CMC de la planilla (0,07 % / 0,08 %).</param>
/// <param name="CalibrationDate">Fecha de la calibración (vigencia de los certificados).</param>
public sealed record CalibrationInputs(
    string StandardCode,
    double ReferenceTemperatureCelsius,
    string ReferenceTemperatureSensorCode,
    string UnderTestTemperatureSensorCode,
    string ReferencePressureSensorCode,
    string UnderTestPressureSensorCode,
    AmbientReading? AmbientInitial,
    AmbientReading? AmbientFinal,
    double CoverageFactor,
    bool ApplyUncertaintyFloor,
    DateTime CalibrationDate)
{
    /// <summary>Temperatura de referencia por defecto [°C].</summary>
    public const double DefaultReferenceTemperatureCelsius = 20;

    /// <summary>Factor de cobertura por defecto (k = 2, 95,45 %).</summary>
    public const double DefaultCoverageFactor = 2;

    /// <summary>Datos por defecto a partir de la biblioteca: primer patrón compatible con el método y sensores predeterminados.</summary>
    /// <param name="library">Biblioteca de instrumentos.</param>
    /// <param name="method">Método de la serie.</param>
    /// <param name="calibrationDate">Fecha de la calibración.</param>
    /// <returns>Datos iniciales.</returns>
    public static CalibrationInputs DefaultsFor(BibliotecaInstrumentos library, CalibrationMethod method, DateTime calibrationDate)
    {
        ArgumentNullException.ThrowIfNull(library);
        bool wantsMass = method == CalibrationMethod.MassVolume;
        PatronFlujo? standard = library.Patrones.FirstOrDefault(candidate => candidate.EsMasico == wantsMass) ?? library.Patrones.FirstOrDefault();
        return new CalibrationInputs(
            standard?.Codigo ?? string.Empty,
            DefaultReferenceTemperatureCelsius,
            library.CodigoTempPatron,
            library.CodigoTempIbp,
            library.CodigoPresionPatron,
            library.CodigoPresionIbp,
            null,
            null,
            DefaultCoverageFactor,
            true,
            calibrationDate);
    }
}

/// <summary>Resultado de una fila con las correcciones del modelo.</summary>
/// <param name="Number">Número de fila.</param>
/// <param name="ReferenceFlow">Caudal del patrón [kg/min o L/min] (MFp(Q) puede evaluarse con este o con el del IBP: <see cref="CalibrationCalculator.MeterFactorFlow"/>).</param>
/// <param name="CtlReference">CTL del patrón.</param>
/// <param name="CtlUnderTest">CTL del IBP.</param>
/// <param name="CplReference">CPL del patrón.</param>
/// <param name="CplUnderTest">CPL del IBP.</param>
/// <param name="CorrectedReferenceVolume">Volumen corregido del patrón [L].</param>
/// <param name="CorrectedUnderTestVolume">Volumen corregido del IBP [L].</param>
/// <param name="MeterFactor">MF de la fila.</param>
/// <param name="CorrectedKFactor">KF corregido del IBP = KFm/MF [pulsos/L].</param>
/// <param name="ErrorPercent">Error = (1 − MF)·100 [%].</param>
public sealed record CalibrationRowResult(
    int Number,
    double ReferenceFlow,
    double CtlReference,
    double CtlUnderTest,
    double CplReference,
    double CplUnderTest,
    double CorrectedReferenceVolume,
    double CorrectedUnderTestVolume,
    double MeterFactor,
    double CorrectedKFactor,
    double ErrorPercent);

/// <summary>Media y desviación estándar muestral de los resultados por fila.</summary>
/// <param name="MeanMeterFactor">Media de MF.</param>
/// <param name="StdMeterFactor">Desviación estándar de MF (n−1).</param>
/// <param name="MeanErrorPercent">Media del error [%].</param>
/// <param name="StdErrorPercent">Desviación estándar del error [%].</param>
/// <param name="MeanCorrectedKFactor">Media del KF corregido.</param>
/// <param name="StdCorrectedKFactor">Desviación estándar del KF corregido.</param>
public sealed record SeriesStatistics(
    double MeanMeterFactor,
    double StdMeterFactor,
    double MeanErrorPercent,
    double StdErrorPercent,
    double MeanCorrectedKFactor,
    double StdCorrectedKFactor);

/// <summary>Resultado completo del cálculo de una serie (un punto de caudal).</summary>
/// <param name="Service">Resultado del motor (ambiente corregido, densidad de referencia, avisos generales).</param>
/// <param name="Point">Resultado del punto: MF, KF corregido, error, presupuesto de incertidumbre.</param>
/// <param name="Rows">Resultados por fila.</param>
/// <param name="Statistics">Media y desviación de las filas.</param>
/// <param name="Warnings">Todos los avisos (del motor y de la preparación de datos), sin repetir.</param>
/// <param name="StandardDensityUsed">Densidad del patrón usada [kg/m³] (dato único de la serie), o <c>null</c> en volumen–volumen.</param>
public sealed record CalibrationOutcome(
    ResultadoServicio Service,
    ResultadoPunto Point,
    IReadOnlyList<CalibrationRowResult> Rows,
    SeriesStatistics Statistics,
    IReadOnlyList<string> Warnings,
    double? StandardDensityUsed)
{
    private const double Percent = 100;

    /// <summary><c>true</c> si el motor pudo calcular el punto.</summary>
    public bool IsValid => Point.EsValido;

    /// <summary>MF del punto (calculado con los promedios, como la planilla).</summary>
    public double MeterFactor => Point.FactorMedidor;

    /// <summary>Error del punto = (1 − MF)·100 [%].</summary>
    public double ErrorPercent => Point.ErrorPorcentual;

    /// <summary>KF corregido del IBP = KFm/MF [pulsos/L].</summary>
    public double CorrectedKFactor => Point.FactorK;

    /// <summary>Incertidumbre expandida relativa informada [%] (con el piso, si se aplicó).</summary>
    public double ReportedUncertaintyPercent => Point.IncertidumbrePorcentual;

    /// <summary>Incertidumbre expandida de MF en unidades de MF (a partir de la relativa informada).</summary>
    public double MeterFactorUncertainty => Math.Abs(MeterFactor) * ReportedUncertaintyPercent / Percent;

    /// <summary>Incertidumbre expandida del error en puntos porcentuales: E = (1 − MF)·100 ⇒ U(E) = 100·U(MF).</summary>
    public double ErrorUncertaintyPercentPoints => MeterFactorUncertainty * Percent;

    /// <summary>Incertidumbre expandida del KF corregido [pulsos/L] (misma relativa que MF).</summary>
    public double CorrectedKFactorUncertainty => Math.Abs(CorrectedKFactor) * ReportedUncertaintyPercent / Percent;
}

/// <summary>Calcula MF, error e incertidumbre de una serie con el motor copiado de FlujoCal (ADR 0009).</summary>
public interface ICalibrationCalculator
{
    /// <summary>Ejecuta el motor con las filas completas de la serie.</summary>
    /// <param name="series">Serie medida (con temperaturas, presiones y, si aplica, la densidad del patrón).</param>
    /// <param name="inputs">Patrón, sensores, ambiente y opciones.</param>
    /// <param name="library">Biblioteca de instrumentos.</param>
    /// <returns>Resultado.</returns>
    /// <exception cref="InvalidOperationException">Si la serie no tiene filas completas con sus datos manuales, o el patrón no existe.</exception>
    CalibrationOutcome Calculate(SeriesDocument series, CalibrationInputs inputs, BibliotecaInstrumentos library);
}

/// <summary>
/// Adaptador entre la tabla de mediciones y el motor: arma un <see cref="Servicio"/> de un solo punto de caudal
/// (cada fila es una <see cref="Repeticion"/>) y la <see cref="Instrumentacion"/> elegida, y llama a <see cref="MotorCalculo"/>.
/// </summary>
public sealed class CalibrationCalculator : ICalibrationCalculator
{
    /// <summary>Etiqueta del único punto de caudal de la serie.</summary>
    public const string PointLabel = "Qn1";

    /// <inheritdoc />
    public CalibrationOutcome Calculate(SeriesDocument series, CalibrationInputs inputs, BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(library);

        IReadOnlyList<string> missing = SeriesCompletionValidator.Validate(series with { Rows = series.CompletedRows.ToList() });
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", missing));
        }

        PatronFlujo standard = library.BuscarPatron(inputs.StandardCode)
            ?? throw new InvalidOperationException("Elige el patrón de la biblioteca de instrumentos.");
        List<SeriesRow> rows = series.CompletedRows.ToList();
        EnsureUsablePolynomial(standard, rows);
        bool massVolume = series.Settings.Method == CalibrationMethod.MassVolume;
        var warnings = new List<string>();

        // La planilla usa una sola densidad del patrón por punto (celda 'Protocol RP'!G21): es un dato de la serie.
        double? density = massVolume ? series.ReferenceDensity : null;
        Servicio service = BuildService(series.Settings, inputs, standard, rows, density);
        Instrumentacion instruments = BuildInstruments(inputs, library, standard);
        AddPreparationWarnings(warnings, series.Settings, inputs, standard, rows);

        var options = new OpcionesCalculo { FactorCobertura = inputs.CoverageFactor, AplicarPiso = inputs.ApplyUncertaintyFloor };
        ResultadoServicio result = new MotorCalculo(options).Calcular(service, instruments);
        ResultadoPunto point = result.Puntos[0];
        warnings.AddRange(result.Avisos);
        warnings.AddRange(point.Avisos);

        List<CalibrationRowResult> rowResults = point.Repeticiones
            .Select((repetition, index) => new CalibrationRowResult(
                rows[index].Number,
                rows[index].Computed!.ReferenceFlowPerMinute,
                repetition.CtlPatron,
                repetition.CtlIbp,
                repetition.CplPatron,
                repetition.CplIbp,
                repetition.VolumenPatron,
                repetition.VolumenIbp,
                repetition.FactorMedidor,
                series.Settings.UnderTestKFactor / repetition.FactorMedidor,
                repetition.ErrorPorcentual))
            .ToList();

        return new CalibrationOutcome(result, point, rowResults, Summarize(rowResults), warnings.Distinct(StringComparer.Ordinal).ToList(), density);
    }

    /// <summary>
    /// Abscisa con la que el motor evalúa MFp(Q) en una fila, según el dato <see cref="PatronFlujo.CaudalEvaluacion"/> del
    /// patrón: el caudal del patrón (en las unidades de su KF, kg/min o L/min) o el del IBP (L/min).
    /// </summary>
    /// <param name="standard">Patrón.</param>
    /// <param name="computed">Valores calculados de la fila.</param>
    /// <returns>Caudal [kg/min o L/min].</returns>
    public static double MeterFactorFlow(PatronFlujo standard, RowComputation computed)
    {
        ArgumentNullException.ThrowIfNull(standard);
        ArgumentNullException.ThrowIfNull(computed);
        return standard.CaudalEvaluacion == CaudalEvaluacionMF.CaudalIbp
            ? computed.UnderTestFlowLitersPerMinute
            : computed.ReferenceFlowPerMinute;
    }

    /// <summary>
    /// Un patrón sin polinomio MFp(Q) válido (coeficientes ausentes, otro número de coeficientes o no finitos, p. ej. de un
    /// archivo manipulado) o cuyo MFp no es un número positivo finito en los caudales medidos no se usa: se explica al
    /// usuario en lugar de calcular en silencio o lanzar una excepción no controlada (QA2-003, QA2-004).
    /// </summary>
    private static void EnsureUsablePolynomial(PatronFlujo standard, List<SeriesRow> rows)
    {
        if (!InstrumentLibraryLoadCheck.HasUsablePolynomial(standard))
        {
            throw new InvalidOperationException(
                $"El patrón «{standard.Codigo}» no tiene un polinomio MFp(Q) válido (b0, b1, b2 y b3). Corrígelo en «Configuración de patrones» o elige otro patrón.");
        }

        foreach (SeriesRow row in rows)
        {
            double factor = standard.FactorMedidor(MeterFactorFlow(standard, row.Computed!));
            if (!double.IsFinite(factor) || factor <= 0)
            {
                throw new InvalidOperationException(
                    $"El polinomio MFp(Q) del patrón «{standard.Codigo}» no da un valor válido con los caudales medidos. Revisa sus coeficientes en «Configuración de patrones».");
            }
        }
    }

    private static Servicio BuildService(SeriesSettings settings, CalibrationInputs inputs, PatronFlujo standard, List<SeriesRow> rows, double? density)
    {
        var point = new PuntoCaudal
        {
            Etiqueta = PointLabel,
            AmbienteInicial = ToCondition(inputs.AmbientInitial),
            AmbienteFinal = ToCondition(inputs.AmbientFinal),
        };
        foreach (SeriesRow row in rows)
        {
            point.Repeticiones.Add(new Repeticion
            {
                // Abscisa de MFp(Q): el motor la promedia y evalúa el polinomio del patrón con ese caudal.
                CaudalNominal = MeterFactorFlow(standard, row.Computed!),
                PulsosPatron = row.ReferencePulses,
                PulsosIbp = row.UnderTestPulses,
                TemperaturaPatron = row.ReferenceTemperatureCelsius!.Value,
                TemperaturaIbp = row.UnderTestTemperatureCelsius!.Value,
                PresionPatronKpa = row.ReferencePressureKilopascal!.Value,
                PresionIbpKpa = row.UnderTestPressureKilopascal!.Value,
                TiempoSegundos = row.GateSeconds,
            });
        }

        var service = new Servicio
        {
            Configuracion = settings.Method == CalibrationMethod.MassVolume ? ConfiguracionEnsayo.MasaVolumen : ConfiguracionEnsayo.VolumenVolumen,
            Magnitud = MagnitudIbp.VolumenKFv,
            CodigoPatron = inputs.StandardCode,
            FactorKPatron = settings.ReferenceKFactor,
            FactorKIbp = settings.UnderTestKFactor,
            TemperaturaReferencia = inputs.ReferenceTemperatureCelsius,
        };
        service.Datos.FechaCalibracion = inputs.CalibrationDate;
        if (density is { } value)
        {
            service.DensidadPatron = value;
        }

        service.Puntos.Add(point);
        return service;
    }

    private static Instrumentacion BuildInstruments(CalibrationInputs inputs, BibliotecaInstrumentos library, PatronFlujo standard) => new()
    {
        Patron = standard,
        TempPatron = library.Auxiliar(inputs.ReferenceTemperatureSensorCode),
        TempIbp = library.Auxiliar(inputs.UnderTestTemperatureSensorCode),
        PresionPatron = library.Auxiliar(inputs.ReferencePressureSensorCode),
        PresionIbp = library.Auxiliar(inputs.UnderTestPressureSensorCode),
        EstacionTemperatura = library.Auxiliar(library.CodigoEstacionTemperatura),
        EstacionHumedad = library.Auxiliar(library.CodigoEstacionHumedad),
        EstacionPresion = library.Auxiliar(library.CodigoEstacionPresion),
    };

    private static void AddPreparationWarnings(List<string> warnings, SeriesSettings settings, CalibrationInputs inputs, PatronFlujo standard, List<SeriesRow> rows)
    {
        bool massVolume = settings.Method == CalibrationMethod.MassVolume;
        if (standard.EsMasico != massVolume)
        {
            warnings.Add(massVolume
                ? $"El patrón «{standard.Codigo}» es volumétrico, pero el método elegido es masa–volumen. Revisa el patrón o el método."
                : $"El patrón «{standard.Codigo}» es másico, pero el método elegido es volumen–volumen. Revisa el patrón o el método.");
        }

        if (inputs.AmbientInitial is null && inputs.AmbientFinal is null)
        {
            warnings.Add("No se indicaron las condiciones ambientales: se usó la presión atmosférica normal (1013,25 hPa) para la densidad del agua.");
        }

        if (rows.Count < 2)
        {
            warnings.Add("Con una sola fila no hay repetibilidad: la incertidumbre de tipo A es cero.");
        }

        if (rows.Count < SeriesSettingsValidator.ProcedureMinRowCount)
        {
            warnings.Add($"La serie tiene {rows.Count} fila(s): el procedimiento DMIC-LFL-PE-04 pide al menos {SeriesSettingsValidator.ProcedureMinRowCount} repeticiones.");
        }

        if (rows.Any(row => row.GateSeconds < SeriesSettingsValidator.ProcedureMinGateSeconds))
        {
            warnings.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"El tiempo de medición es menor que los {SeriesSettingsValidator.ProcedureMinGateSeconds:0} s que pide el procedimiento DMIC-LFL-PE-04."));
        }
    }

    private static CondicionAmbiental ToCondition(AmbientReading? reading) => reading is null
        ? new CondicionAmbiental()
        : new CondicionAmbiental { Temperatura = reading.TemperatureCelsius, Humedad = reading.HumidityPercent, Presion = reading.PressureHectopascal };

    private static SeriesStatistics Summarize(List<CalibrationRowResult> rows)
    {
        if (rows.Count == 0)
        {
            return new SeriesStatistics(double.NaN, 0, double.NaN, 0, double.NaN, 0);
        }

        List<double> factors = rows.Select(row => row.MeterFactor).ToList();
        List<double> errors = rows.Select(row => row.ErrorPercent).ToList();
        List<double> kFactors = rows.Select(row => row.CorrectedKFactor).ToList();
        return new SeriesStatistics(
            factors.Average(),
            MotorCalculo.DesviacionTipica(factors),
            errors.Average(),
            MotorCalculo.DesviacionTipica(errors),
            kFactors.Average(),
            MotorCalculo.DesviacionTipica(kFactors));
    }
}
