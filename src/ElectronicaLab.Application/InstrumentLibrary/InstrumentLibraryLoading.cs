using System.Globalization;
using System.Text.Json;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>De dónde salió la biblioteca cargada.</summary>
public enum InstrumentLibraryOrigin
{
    /// <summary>Del archivo <c>instrumentos.json</c> (quizá con correcciones al cargar: ver <see cref="InstrumentLibraryLoadResult.Problems"/>).</summary>
    File,

    /// <summary>No existe el archivo: biblioteca de fábrica (situación normal en el primer uso).</summary>
    DefaultsBecauseMissing,

    /// <summary>
    /// El archivo existe pero no se pudo leer o no es válido: se usa la biblioteca de fábrica y el original se conserva
    /// (copia de cuarentena). Hay que avisar al usuario de forma visible.
    /// </summary>
    DefaultsBecauseInvalid,
}

/// <summary>Resultado de cargar la biblioteca.</summary>
/// <param name="Library">Biblioteca a usar (copia independiente).</param>
/// <param name="Origin">De dónde salió.</param>
/// <param name="Problems">
/// Por qué el archivo no es válido (<see cref="InstrumentLibraryOrigin.DefaultsBecauseInvalid"/>) o qué se corrigió al
/// cargarlo (<see cref="InstrumentLibraryOrigin.File"/>), en lenguaje del usuario.
/// </param>
/// <param name="QuarantineFileName">Nombre de la copia del archivo no válido en la carpeta de respaldos, si se pudo hacer.</param>
public sealed record InstrumentLibraryLoadResult(
    BibliotecaInstrumentos Library,
    InstrumentLibraryOrigin Origin,
    IReadOnlyList<string> Problems,
    string? QuarantineFileName = null)
{
    /// <summary>Máximo de problemas que se citan en <see cref="WarningText"/>.</summary>
    public const int MaxProblemsInWarning = 5;

    /// <summary><c>true</c> si se usa la biblioteca de fábrica porque el archivo no era válido.</summary>
    public bool UsedDefaultsBecauseInvalid => Origin == InstrumentLibraryOrigin.DefaultsBecauseInvalid;

    /// <summary><c>true</c> si hay algo que avisar al usuario.</summary>
    public bool HasWarning => UsedDefaultsBecauseInvalid || Problems.Count > 0;

    /// <summary>Aviso corto para una cabecera o un rótulo (o <c>null</c> si no hay nada que avisar).</summary>
    public string? ShortWarningText => Origin switch
    {
        InstrumentLibraryOrigin.DefaultsBecauseInvalid => "instrumentos.json no es válido: se usa la biblioteca de fábrica.",
        _ when Problems.Count > 0 => "Se corrigieron datos dañados de instrumentos.json al leerlo: revísalos.",
        _ => null,
    };

    /// <summary>Aviso completo para el usuario (o <c>null</c> si no hay nada que avisar).</summary>
    public string? WarningText
    {
        get
        {
            if (!HasWarning)
            {
                return null;
            }

            string details = string.Join("\n", Problems.Take(MaxProblemsInWarning).Select(problem => "• " + problem));
            if (Problems.Count > MaxProblemsInWarning)
            {
                details += string.Create(CultureInfo.CurrentCulture, $"\n• … y {Problems.Count - MaxProblemsInWarning} más.");
            }

            if (UsedDefaultsBecauseInvalid)
            {
                string copy = QuarantineFileName is null
                    ? "No se pudo hacer una copia del archivo, así que no se sobrescribirá hasta que se pueda leer y copiar."
                    : $"El archivo original no se ha borrado: se guardó una copia como «{QuarantineFileName}» en la carpeta «{InstrumentLibraryLoadCheck.BackupFolderName}» de los datos de la aplicación.";
                return "El archivo de instrumentos (instrumentos.json) no es válido y se está usando la biblioteca de fábrica, "
                    + "con coeficientes y certificados que pueden no ser los de tus patrones. "
                    + copy
                    + " Revisa los patrones antes de calibrar o restaura una copia anterior en «Configuración de patrones»."
                    + (details.Length > 0 ? "\n\n" + details : string.Empty);
            }

            return "Al leer instrumentos.json se encontraron datos dañados y se corrigieron solo en memoria (el archivo no se tocó). "
                + "Revisa estos instrumentos en «Configuración de patrones» y guarda:\n\n"
                + details;
        }
    }

    /// <summary>Biblioteca de fábrica porque no hay archivo.</summary>
    /// <returns>Resultado.</returns>
    public static InstrumentLibraryLoadResult Missing() => new(BibliotecaInstrumentos.PorDefecto(), InstrumentLibraryOrigin.DefaultsBecauseMissing, []);
}

/// <summary>Resultado de leer el texto de una biblioteca (archivo actual o copia de respaldo).</summary>
/// <param name="Library">Biblioteca saneada, o <c>null</c> si el texto no es una biblioteca utilizable.</param>
/// <param name="FatalProblems">Por qué no es utilizable (vacía si <paramref name="Library"/> no es <c>null</c>).</param>
/// <param name="Corrections">Qué se corrigió en memoria (entradas vacías, vigencias imposibles…).</param>
public sealed record InstrumentLibraryParseResult(BibliotecaInstrumentos? Library, IReadOnlyList<string> FatalProblems, IReadOnlyList<string> Corrections)
{
    /// <summary><c>true</c> si el texto es una biblioteca utilizable.</summary>
    public bool IsUsable => Library is not null;
}

/// <summary>
/// Validación y saneado de la biblioteca AL CARGAR (QA2-003, QA2-004). Distingue dos niveles:
/// <list type="bullet">
/// <item><b>No utilizable</b> (se trata como un archivo no válido: cuarentena y biblioteca de fábrica): JSON roto, valor
/// desconocido de <c>CaudalEvaluacion</c>, listas de patrones o auxiliares ausentes, ningún patrón, cualquier número no
/// finito (p. ej. <c>1e400</c>, que System.Text.Json lee como infinito) o tamaños fuera de los límites.</item>
/// <item><b>Corregible en memoria</b> (se carga y se avisa): entradas <c>null</c> en las listas, puntos <c>null</c>, textos
/// <c>null</c>, coeficientes ausentes (el patrón queda sin polinomio y el cálculo lo rechaza), vigencias fuera de
/// 0–<see cref="MaxValidityYearsOnLoad"/> años (pasan a 0: el certificado se trata como vencido) y fechas tan altas que no
/// admiten la vigencia.</item>
/// </list>
/// El archivo nunca se modifica aquí: las correcciones viven en memoria hasta que el usuario guarda.
/// </summary>
public static class InstrumentLibraryLoadCheck
{
    /// <summary>Subcarpeta de la carpeta de datos con las copias de respaldo y de cuarentena.</summary>
    public const string BackupFolderName = "respaldos";

    /// <summary>Tamaño máximo del archivo (una biblioteca real ocupa unos 20 KB).</summary>
    public const long MaxFileBytes = 4L * 1024 * 1024;

    /// <summary>Máximo de patrones o de instrumentos auxiliares.</summary>
    public const int MaxInstruments = 200;

    /// <summary>Máximo de puntos de certificado por instrumento (un certificado real trae menos de 30).</summary>
    public const int MaxPointsPerInstrument = 500;

    /// <summary>Vigencia máxima admitida al cargar; por encima se considera un dato dañado.</summary>
    public const int MaxValidityYearsOnLoad = 50;

    /// <summary>Lee y sanea el texto JSON de una biblioteca.</summary>
    /// <param name="text">Contenido del archivo.</param>
    /// <returns>Biblioteca saneada o los motivos por los que no es utilizable.</returns>
    public static InstrumentLibraryParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        BibliotecaInstrumentos library;
        try
        {
            library = BibliotecaInstrumentos.DesdeTexto(text);
        }
        catch (JsonException ex)
        {
            string where = ex.LineNumber is { } line ? string.Create(CultureInfo.CurrentCulture, $" (cerca de la línea {line + 1})") : string.Empty;
            return Unusable($"El archivo no tiene el formato de la biblioteca de instrumentos{where}: puede estar incompleto, editado a mano o contener un valor desconocido.");
        }

        // Instancia recién leída y propia: se sanea sobre ella misma (no se puede clonar por JSON mientras pueda tener
        // números infinitos, que el serializador no admite al escribir).
        return SanitizeInPlace(library);
    }

    /// <summary>
    /// <c>true</c> si el patrón tiene un polinomio MFp(Q) utilizable por el motor (exactamente
    /// <see cref="InstrumentLibraryValidator.CoefficientCount"/> coeficientes finitos).
    /// </summary>
    /// <param name="standard">Patrón.</param>
    /// <returns><c>true</c> si se puede calcular con él.</returns>
    public static bool HasUsablePolynomial(PatronFlujo standard)
    {
        ArgumentNullException.ThrowIfNull(standard);
        return standard.Coeficientes is { Length: InstrumentLibraryValidator.CoefficientCount } coefficients && coefficients.All(double.IsFinite);
    }

    private static InstrumentLibraryParseResult SanitizeInPlace(BibliotecaInstrumentos library)
    {
        if (library.Patrones is null || library.Auxiliares is null)
        {
            return Unusable("Faltan las listas de patrones o de instrumentos auxiliares.");
        }

        if (library.Patrones.Count > MaxInstruments || library.Auxiliares.Count > MaxInstruments)
        {
            return Unusable(string.Create(CultureInfo.CurrentCulture, $"Hay demasiados instrumentos (más de {MaxInstruments} en una lista)."));
        }

        var fatal = new List<string>();
        var corrections = new List<string>();
        BibliotecaInstrumentos copy = library;
        int nullStandards = copy.Patrones.RemoveAll(standard => standard is null);
        int nullAuxiliaries = copy.Auxiliares.RemoveAll(auxiliary => auxiliary is null);
        if (nullStandards + nullAuxiliaries > 0)
        {
            corrections.Add(string.Create(CultureInfo.CurrentCulture, $"Se ignoraron {nullStandards + nullAuxiliaries} entrada(s) vacía(s) de la lista de instrumentos."));
        }

        if (copy.Patrones.Count == 0)
        {
            return Unusable("La biblioteca no tiene ningún patrón.");
        }

        SanitizeDefaultCodes(copy);
        foreach (PatronFlujo standard in copy.Patrones)
        {
            SanitizeStandard(standard, fatal, corrections);
        }

        foreach (InstrumentoAuxiliar auxiliary in copy.Auxiliares)
        {
            SanitizeAuxiliary(auxiliary, fatal, corrections);
        }

        return fatal.Count > 0 ? new InstrumentLibraryParseResult(null, fatal, corrections) : new InstrumentLibraryParseResult(copy, [], corrections);
    }

    private static InstrumentLibraryParseResult Unusable(string problem) => new(null, [problem], []);

    private static void SanitizeDefaultCodes(BibliotecaInstrumentos library)
    {
        library.CodigoTempPatron ??= string.Empty;
        library.CodigoTempIbp ??= string.Empty;
        library.CodigoPresionPatron ??= string.Empty;
        library.CodigoPresionIbp ??= string.Empty;
        library.CodigoEstacionTemperatura ??= string.Empty;
        library.CodigoEstacionHumedad ??= string.Empty;
        library.CodigoEstacionPresion ??= string.Empty;
    }

    private static void SanitizeStandard(PatronFlujo standard, List<string> fatal, List<string> corrections)
    {
        standard.Codigo ??= string.Empty;
        standard.Descripcion ??= string.Empty;
        standard.Marca ??= string.Empty;
        standard.Modelo ??= string.Empty;
        standard.NumeroSerie ??= string.Empty;
        standard.Certificado ??= string.Empty;
        standard.Origen ??= string.Empty;
        standard.Unidad ??= string.Empty;
        string name = $"Patrón «{Display(standard.Codigo)}»";

        // Un valor numérico fuera del enum (p. ej. 7) también deja el archivo sin sentido, como un texto desconocido (ADR 0010).
        if (!Enum.IsDefined(standard.CaudalEvaluacion))
        {
            fatal.Add($"{name}: el caudal con que se evalúa MFp(Q) tiene un valor desconocido.");
        }

        if (standard.Coeficientes is null)
        {
            standard.Coeficientes = [];
            corrections.Add($"{name}: faltan los coeficientes b0..b3; no se podrá calcular con este patrón hasta que los escribas.");
        }
        else if (standard.Coeficientes.Length != InstrumentLibraryValidator.CoefficientCount)
        {
            corrections.Add($"{name}: el polinomio MFp(Q) no tiene {InstrumentLibraryValidator.CoefficientCount} coeficientes; no se podrá calcular con este patrón hasta que lo corrijas.");
        }

        if (!standard.Coeficientes.All(double.IsFinite) || !double.IsFinite(standard.IncertidumbreMF)
            || !double.IsFinite(standard.IncertidumbreDensidad) || !double.IsFinite(standard.Resolucion))
        {
            fatal.Add($"{name}: tiene números no válidos (infinitos o no numéricos) en los coeficientes o las incertidumbres.");
        }

        SanitizeValidity(name, standard.FechaCalibracion, standard.VigenciaAnios, corrections, out DateTime date, out int years);
        standard.FechaCalibracion = date;
        standard.VigenciaAnios = years;

        standard.PuntosCertificado ??= [];
        int removed = standard.PuntosCertificado.RemoveAll(point => point is null);
        AddRemovedPoints(name, removed, corrections);
        if (standard.PuntosCertificado.Count > MaxPointsPerInstrument)
        {
            fatal.Add(string.Create(CultureInfo.CurrentCulture, $"{name}: tiene {standard.PuntosCertificado.Count} puntos de certificado (máximo {MaxPointsPerInstrument})."));
        }
        else if (standard.PuntosCertificado.Any(point => !double.IsFinite(point.Caudal) || !double.IsFinite(point.FactorMedidor) || point.Incertidumbre is { } u && !double.IsFinite(u)))
        {
            fatal.Add($"{name}: algún punto del certificado tiene números no válidos (infinitos o no numéricos).");
        }
    }

    private static void SanitizeAuxiliary(InstrumentoAuxiliar auxiliary, List<string> fatal, List<string> corrections)
    {
        auxiliary.Codigo ??= string.Empty;
        auxiliary.Descripcion ??= string.Empty;
        auxiliary.Marca ??= string.Empty;
        auxiliary.Modelo ??= string.Empty;
        auxiliary.NumeroSerie ??= string.Empty;
        auxiliary.Certificado ??= string.Empty;
        auxiliary.Origen ??= string.Empty;
        auxiliary.Unidad ??= string.Empty;
        string name = $"Instrumento «{Display(auxiliary.Codigo)}»";
        if (!double.IsFinite(auxiliary.Resolucion))
        {
            fatal.Add($"{name}: la resolución no es un número válido.");
        }

        SanitizeValidity(name, auxiliary.FechaCalibracion, auxiliary.VigenciaAnios, corrections, out DateTime date, out int years);
        auxiliary.FechaCalibracion = date;
        auxiliary.VigenciaAnios = years;

        auxiliary.Puntos ??= [];
        int removed = auxiliary.Puntos.RemoveAll(point => point is null);
        AddRemovedPoints(name, removed, corrections);
        if (auxiliary.Puntos.Count > MaxPointsPerInstrument)
        {
            fatal.Add(string.Create(CultureInfo.CurrentCulture, $"{name}: tiene {auxiliary.Puntos.Count} puntos de certificado (máximo {MaxPointsPerInstrument})."));
        }
        else if (auxiliary.Puntos.Any(point => !double.IsFinite(point.Indicacion) || !double.IsFinite(point.Correccion) || !double.IsFinite(point.Incertidumbre)))
        {
            fatal.Add($"{name}: algún punto del certificado tiene números no válidos (infinitos o no numéricos).");
        }
    }

    /// <summary>
    /// Vigencia imposible (negativa o de más de <see cref="MaxValidityYearsOnLoad"/> años) → 0 años, es decir, vencido: es lo
    /// prudente con un dato dañado. Una fecha sin margen para sumar la vigencia (año 9999) se borra.
    /// </summary>
    private static void SanitizeValidity(string name, DateTime calibrationDate, int validityYears, List<string> corrections, out DateTime date, out int years)
    {
        date = calibrationDate;
        years = validityYears;
        if (years is < 0 or > MaxValidityYearsOnLoad)
        {
            corrections.Add(string.Create(CultureInfo.CurrentCulture, $"{name}: la vigencia ({years} años) no es posible; se trata como vencido hasta que la corrijas."));
            years = 0;
        }

        if (date.Year > DateTime.MaxValue.Year - MaxValidityYearsOnLoad)
        {
            corrections.Add($"{name}: la fecha de calibración no es posible; escríbela de nuevo.");
            date = default;
        }
    }

    private static void AddRemovedPoints(string name, int removed, List<string> corrections)
    {
        if (removed > 0)
        {
            corrections.Add(string.Create(CultureInfo.CurrentCulture, $"{name}: se ignoraron {removed} punto(s) vacío(s) del certificado."));
        }
    }

    private static string Display(string? code) => string.IsNullOrWhiteSpace(code) ? "sin código" : code.Trim();
}
