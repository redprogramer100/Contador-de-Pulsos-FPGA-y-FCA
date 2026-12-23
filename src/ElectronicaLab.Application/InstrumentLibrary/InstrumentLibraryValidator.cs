using System.Globalization;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>
/// Reglas de la biblioteca de instrumentos. Cada problema se describe en lenguaje del usuario, con el instrumento y el
/// campo, para que se pueda corregir sin buscar.
/// </summary>
public static class InstrumentLibraryValidator
{
    /// <summary>Número de coeficientes de MFp(Q) (b0..b3, polinomio cúbico).</summary>
    public const int CoefficientCount = PolynomialLeastSquares.CubicDegree + 1;

    /// <summary>Años de vigencia mínimos.</summary>
    public const int MinValidityYears = 1;

    /// <summary>Años de vigencia máximos.</summary>
    public const int MaxValidityYears = 10;

    /// <summary>Longitud máxima de un código.</summary>
    public const int MaxCodeLength = 40;

    /// <summary>Año más antiguo admitido para una fecha de calibración.</summary>
    public const int MinCalibrationYear = 1990;

    /// <summary>Valida toda la biblioteca.</summary>
    /// <param name="library">Biblioteca.</param>
    /// <param name="today">Fecha de hoy (las fechas de calibración no pueden ser futuras).</param>
    /// <returns>Problemas; vacía si es válida.</returns>
    public static IReadOnlyList<string> Validate(BibliotecaInstrumentos library, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(library);
        var problems = new List<string>();
        if (library.Patrones is null || library.Auxiliares is null)
        {
            problems.Add("La biblioteca está incompleta: faltan las listas de patrones o de instrumentos auxiliares.");
            return problems;
        }

        if (library.Patrones.Count == 0)
        {
            problems.Add("La biblioteca necesita al menos un patrón.");
        }

        AddDuplicateCodes(problems, library.Patrones.Select(standard => standard.Codigo), "patrón");
        AddDuplicateCodes(problems, library.Auxiliares.Select(auxiliary => auxiliary.Codigo), "instrumento auxiliar");
        foreach (PatronFlujo standard in library.Patrones)
        {
            AddStandardProblems(problems, standard, today);
        }

        foreach (InstrumentoAuxiliar auxiliary in library.Auxiliares)
        {
            AddAuxiliaryProblems(problems, auxiliary, today);
        }

        ValidateDefaultSensors(problems, library);
        return problems;
    }

    /// <summary>Valida un patrón (sin mirar el resto de la biblioteca).</summary>
    /// <param name="standard">Patrón.</param>
    /// <param name="today">Fecha de hoy.</param>
    /// <returns>Problemas; vacía si es válido.</returns>
    public static IReadOnlyList<string> ValidateStandard(PatronFlujo standard, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(standard);
        var problems = new List<string>();
        AddStandardProblems(problems, standard, today);
        return problems;
    }

    /// <summary>Valida un instrumento auxiliar (sin mirar el resto de la biblioteca).</summary>
    /// <param name="auxiliary">Instrumento.</param>
    /// <param name="today">Fecha de hoy.</param>
    /// <returns>Problemas; vacía si es válido.</returns>
    public static IReadOnlyList<string> ValidateAuxiliary(InstrumentoAuxiliar auxiliary, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(auxiliary);
        var problems = new List<string>();
        AddAuxiliaryProblems(problems, auxiliary, today);
        return problems;
    }

    private static void AddStandardProblems(List<string> problems, PatronFlujo standard, DateTime today)
    {
        string name = $"Patrón «{Display(standard.Codigo)}»";
        ValidateCommon(problems, name, standard.Codigo, standard.FechaCalibracion, standard.VigenciaAnios, standard.Resolucion, today);

        if (standard.Coeficientes is null || standard.Coeficientes.Length != CoefficientCount)
        {
            problems.Add($"{name}: el polinomio MFp(Q) necesita exactamente {CoefficientCount} coeficientes (b0, b1, b2 y b3).");
        }
        else if (standard.Coeficientes.Any(value => !double.IsFinite(value)))
        {
            problems.Add($"{name}: los coeficientes b0..b3 deben ser números finitos.");
        }

        AddIfNegativeOrNotFinite(problems, standard.IncertidumbreMF, $"{name}: la incertidumbre del MF debe ser un número mayor o igual que cero.");
        AddIfNegativeOrNotFinite(problems, standard.IncertidumbreDensidad, $"{name}: la incertidumbre de la densidad debe ser un número mayor o igual que cero.");
        if (!Enum.IsDefined(standard.CaudalEvaluacion))
        {
            problems.Add($"{name}: elige con qué caudal se evalúa MFp(Q) (el del patrón o el del IBP).");
        }

        List<PuntoCertificadoPatron> points = standard.PuntosCertificado ?? [];
        for (int index = 0; index < points.Count; index++)
        {
            PuntoCertificadoPatron point = points[index];
            string pointName = string.Create(CultureInfo.CurrentCulture, $"{name}, punto {index + 1}");
            if (point is null || !double.IsFinite(point.Caudal) || point.Caudal <= 0)
            {
                problems.Add($"{pointName}: el caudal debe ser un número mayor que cero.");
                continue;
            }

            if (!double.IsFinite(point.FactorMedidor) || point.FactorMedidor <= 0)
            {
                problems.Add($"{pointName}: el MF debe ser un número mayor que cero.");
            }

            if (point.Incertidumbre is { } uncertainty && (!double.IsFinite(uncertainty) || uncertainty < 0))
            {
                problems.Add($"{pointName}: la incertidumbre debe ser un número mayor o igual que cero (o quedar vacía).");
            }
        }

        AddRepeatedAbscissa(problems, name, points.Where(point => point is not null).Select(point => point.Caudal), "el mismo caudal");
    }

    private static void AddAuxiliaryProblems(List<string> problems, InstrumentoAuxiliar auxiliary, DateTime today)
    {
        string name = $"Instrumento «{Display(auxiliary.Codigo)}»";
        ValidateCommon(problems, name, auxiliary.Codigo, auxiliary.FechaCalibracion, auxiliary.VigenciaAnios, auxiliary.Resolucion, today);

        List<PuntoCertificado> points = auxiliary.Puntos ?? [];
        for (int index = 0; index < points.Count; index++)
        {
            PuntoCertificado point = points[index];
            string pointName = string.Create(CultureInfo.CurrentCulture, $"{name}, punto {index + 1}");
            if (point is null || !double.IsFinite(point.Indicacion) || !double.IsFinite(point.Correccion))
            {
                problems.Add($"{pointName}: la indicación y la corrección deben ser números.");
                continue;
            }

            AddIfNegativeOrNotFinite(problems, point.Incertidumbre, $"{pointName}: la incertidumbre debe ser un número mayor o igual que cero.");
        }

        AddRepeatedAbscissa(problems, name, points.Where(point => point is not null).Select(point => point.Indicacion), "la misma indicación");
    }

    private static void ValidateCommon(List<string> problems, string name, string? code, DateTime calibrationDate, int validityYears, double resolution, DateTime today)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            problems.Add($"{name}: falta el código.");
        }
        else if (code.Trim().Length > MaxCodeLength)
        {
            problems.Add($"{name}: el código admite como máximo {MaxCodeLength} caracteres.");
        }

        if (calibrationDate.Year < MinCalibrationYear)
        {
            problems.Add($"{name}: falta la fecha de calibración (o es anterior a {MinCalibrationYear}).");
        }
        else if (calibrationDate.Date > today.Date)
        {
            problems.Add($"{name}: la fecha de calibración no puede ser posterior a hoy.");
        }

        if (validityYears is < MinValidityYears or > MaxValidityYears)
        {
            problems.Add($"{name}: la vigencia debe estar entre {MinValidityYears} y {MaxValidityYears} años.");
        }

        AddIfNegativeOrNotFinite(problems, resolution, $"{name}: la resolución debe ser un número mayor o igual que cero.");
    }

    private static void AddDuplicateCodes(List<string> problems, IEnumerable<string?> codes, string what)
    {
        IEnumerable<string> repeated = codes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .GroupBy(code => code!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key);
        foreach (string code in repeated)
        {
            problems.Add($"El código «{code}» está repetido: cada {what} debe tener un código distinto.");
        }
    }

    private static void AddRepeatedAbscissa(List<string> problems, string name, IEnumerable<double> values, string sameValuePhrase)
    {
        // Repetidas = iguales o separadas menos de 1 ppm del mayor valor (AbscissaTolerance, QA2-010).
        List<double> repeated = AbscissaTolerance.Group(values).Where(group => group.Count > 1).Select(group => group[0]).ToList();
        foreach (double value in repeated)
        {
            problems.Add(string.Create(CultureInfo.CurrentCulture, $"{name}: hay varios puntos con {sameValuePhrase} ({value}); deja uno solo o corrige el valor."));
        }
    }

    private static void ValidateDefaultSensors(List<string> problems, BibliotecaInstrumentos library)
    {
        (string? Code, string Role)[] defaults =
        [
            (library.CodigoTempPatron, "temperatura del patrón"),
            (library.CodigoTempIbp, "temperatura del IBP"),
            (library.CodigoPresionPatron, "presión del patrón"),
            (library.CodigoPresionIbp, "presión del IBP"),
            (library.CodigoEstacionTemperatura, "temperatura ambiente"),
            (library.CodigoEstacionHumedad, "humedad ambiente"),
            (library.CodigoEstacionPresion, "presión atmosférica"),
        ];
        foreach ((string? code, string role) in defaults)
        {
            if (!library.Auxiliares.Any(auxiliary => string.Equals(auxiliary.Codigo?.Trim(), code?.Trim(), StringComparison.Ordinal)))
            {
                problems.Add($"El instrumento «{Display(code)}» ({role}) lo usa el cálculo y no está en la biblioteca: no lo borres ni le cambies el código.");
            }
        }
    }

    private static void AddIfNegativeOrNotFinite(List<string> problems, double value, string message)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            problems.Add(message);
        }
    }

    private static string Display(string? code) => string.IsNullOrWhiteSpace(code) ? "sin código" : code.Trim();
}
