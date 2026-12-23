using System.Globalization;
using System.Text.RegularExpressions;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>
/// Compara dos versiones de la biblioteca y lista los campos que cambiaron, con su valor anterior y nuevo en formato
/// invariante (punto decimal, fechas ISO), para la auditoría. Los instrumentos se emparejan por código: cambiar el código
/// aparece como una baja y un alta.
/// </summary>
public static partial class InstrumentLibraryChanges
{
    /// <summary>Campo usado para un instrumento nuevo.</summary>
    public const string AddedField = "Alta";

    /// <summary>Campo usado para un instrumento quitado.</summary>
    public const string RemovedField = "Baja";

    /// <summary>Lista los cambios de <paramref name="before"/> a <paramref name="after"/>.</summary>
    /// <param name="before">Biblioteca guardada.</param>
    /// <param name="after">Biblioteca nueva.</param>
    /// <returns>Cambios en orden: datos generales, patrones y auxiliares.</returns>
    public static IReadOnlyList<InstrumentLibraryChange> Compare(BibliotecaInstrumentos before, BibliotecaInstrumentos after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var changes = new List<InstrumentLibraryChange>();
        CompareFields(changes, InstrumentKind.Library, string.Empty, LibraryFields(before), LibraryFields(after));
        CompareInstruments(changes, InstrumentKind.Standard, before.Patrones, after.Patrones, standard => standard.Codigo, StandardFields, StandardSummary);
        CompareInstruments(changes, InstrumentKind.Auxiliary, before.Auxiliares, after.Auxiliares, auxiliary => auxiliary.Codigo, AuxiliaryFields, AuxiliarySummary);
        return changes;
    }

    /// <summary>Texto corto de un cambio para el registro de auditoría (sin datos sensibles).</summary>
    /// <param name="change">Cambio.</param>
    /// <returns>Por ejemplo <c>patron FL PR 02: Coeficientes [0.99, …] -&gt; [0.98, …]</c>.</returns>
    public static string Describe(InstrumentLibraryChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        string kind = change.Kind switch
        {
            InstrumentKind.Standard => "patron",
            InstrumentKind.Auxiliary => "auxiliar",
            _ => "biblioteca",
        };
        string subject = change.Code.Length == 0 ? kind : $"{kind} {change.Code}";
        return $"{subject}: {change.Field} {change.Before ?? "-"} -> {change.After ?? "-"}";
    }

    /// <summary>
    /// Texto de un cambio para mostrarlo al usuario (resumen de la firma, vista previa de una restauración), con los números
    /// en la cultura actual (coma decimal en español; QA2-017). La auditoría sigue usando <see cref="Describe"/>, invariante.
    /// </summary>
    /// <param name="change">Cambio.</param>
    /// <returns>Por ejemplo <c>Patrón «FL PR 02» · U MF: 0,0007 → 0,0006955</c>.</returns>
    public static string DescribeForUser(InstrumentLibraryChange change) => DescribeForUser(change, CultureInfo.CurrentCulture);

    /// <summary>Como <see cref="DescribeForUser(InstrumentLibraryChange)"/>, con una cultura concreta.</summary>
    /// <param name="change">Cambio.</param>
    /// <param name="culture">Cultura de los números.</param>
    /// <returns>Texto para el usuario.</returns>
    public static string DescribeForUser(InstrumentLibraryChange change, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(culture);
        string subject = change.Kind switch
        {
            InstrumentKind.Standard => $"Patrón «{change.Code}»",
            InstrumentKind.Auxiliary => $"Instrumento «{change.Code}»",
            _ => "Biblioteca",
        };

        // Solo los campos numéricos se reescriben: un texto libre («Medidor v1.2») se muestra tal cual.
        bool numeric = IsNumericField(change.Field);
        string field = numeric ? Localize(change.Field, culture) : change.Field;
        string? before = numeric && change.Before is not null ? Localize(change.Before, culture) : change.Before;
        string? after = numeric && change.After is not null ? Localize(change.After, culture) : change.After;
        return change.Field switch
        {
            AddedField => $"{subject}: se añade ({change.After})",
            RemovedField => $"{subject}: se quita ({change.Before})",
            _ => $"{subject} · {field}: {before ?? "(no estaba)"} → {after ?? "(se quita)"}",
        };
    }

    private static bool IsNumericField(string field) =>
        field.StartsWith("Punto ", StringComparison.Ordinal) || NumericFields.Contains(field);

    private static readonly HashSet<string> NumericFields = new(StringComparer.Ordinal)
    {
        "Vigencia anios", "Resolucion", "Coeficientes", "U MF", "U densidad",
    };

    /// <summary>Reescribe cada número invariante («0.0007», «1E-05») con la cultura indicada.</summary>
    private static string Localize(string text, CultureInfo culture) =>
        InvariantNumber().Replace(text, match =>
            double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value.ToString("R", culture)
                : match.Value);

    [GeneratedRegex(@"-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InvariantNumber();

    private static void CompareInstruments<T>(
        List<InstrumentLibraryChange> changes,
        InstrumentKind kind,
        IEnumerable<T> before,
        IEnumerable<T> after,
        Func<T, string> code,
        Func<T, IReadOnlyList<(string Field, string Value)>> fields,
        Func<T, string> summary)
    {
        Dictionary<string, T> previous = ByCode(before, code);
        Dictionary<string, T> current = ByCode(after, code);
        foreach ((string key, T instrument) in current)
        {
            if (previous.TryGetValue(key, out T? old))
            {
                CompareFields(changes, kind, key, fields(old), fields(instrument));
            }
            else
            {
                changes.Add(new InstrumentLibraryChange(kind, key, AddedField, null, summary(instrument)));
            }
        }

        foreach ((string key, T instrument) in previous.Where(pair => !current.ContainsKey(pair.Key)))
        {
            changes.Add(new InstrumentLibraryChange(kind, key, RemovedField, summary(instrument), null));
        }
    }

    // Si hubiera códigos repetidos (la validación lo impide al guardar) gana el primero, para no lanzar al comparar.
    private static Dictionary<string, T> ByCode<T>(IEnumerable<T> instruments, Func<T, string> code)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (T instrument in instruments.Where(instrument => instrument is not null))
        {
            result.TryAdd((code(instrument) ?? string.Empty).Trim(), instrument);
        }

        return result;
    }

    private static void CompareFields(
        List<InstrumentLibraryChange> changes,
        InstrumentKind kind,
        string code,
        IReadOnlyList<(string Field, string Value)> before,
        IReadOnlyList<(string Field, string Value)> after)
    {
        Dictionary<string, string> previous = before.ToDictionary(pair => pair.Field, pair => pair.Value, StringComparer.Ordinal);
        foreach ((string field, string value) in after)
        {
            previous.TryGetValue(field, out string? old);
            if (!string.Equals(old, value, StringComparison.Ordinal))
            {
                changes.Add(new InstrumentLibraryChange(kind, code, field, old, value));
            }

            previous.Remove(field);
        }

        // Campos que ya no existen (p. ej. un punto de certificado quitado).
        foreach ((string field, string value) in before.Where(pair => previous.ContainsKey(pair.Field)))
        {
            changes.Add(new InstrumentLibraryChange(kind, code, field, value, null));
        }
    }

    private static IReadOnlyList<(string Field, string Value)> LibraryFields(BibliotecaInstrumentos library) =>
    [
        ("Sensor temperatura patron", library.CodigoTempPatron),
        ("Sensor temperatura IBP", library.CodigoTempIbp),
        ("Sensor presion patron", library.CodigoPresionPatron),
        ("Sensor presion IBP", library.CodigoPresionIbp),
        ("Estacion temperatura", library.CodigoEstacionTemperatura),
        ("Estacion humedad", library.CodigoEstacionHumedad),
        ("Estacion presion", library.CodigoEstacionPresion),
    ];

    private static IReadOnlyList<(string Field, string Value)> StandardFields(PatronFlujo standard)
    {
        var fields = new List<(string Field, string Value)>
        {
            ("Descripcion", standard.Descripcion),
            ("Marca", standard.Marca),
            ("Modelo", standard.Modelo),
            ("Serie", standard.NumeroSerie),
            ("Certificado", standard.Certificado),
            ("Origen", standard.Origen),
            ("Fecha calibracion", Date(standard.FechaCalibracion)),
            ("Vigencia anios", Number(standard.VigenciaAnios)),
            ("Resolucion", Number(standard.Resolucion)),
            ("Unidad", standard.Unidad),
            ("Masico", standard.EsMasico ? "si" : "no"),
            ("Caudal MFp", standard.CaudalEvaluacion.ToString()),
            ("Coeficientes", "[" + string.Join("; ", (standard.Coeficientes ?? []).Select(Number)) + "]"),
            ("U MF", Number(standard.IncertidumbreMF)),
            ("U densidad", Number(standard.IncertidumbreDensidad)),
        };
        AddPointFields(
            fields,
            (standard.PuntosCertificado ?? []).Where(point => point is not null),
            point => point.Caudal,
            "Q",
            point => $"MF={Number(point.FactorMedidor)}; U={(point.Incertidumbre is { } u ? Number(u) : "-")}");
        return fields;
    }

    private static IReadOnlyList<(string Field, string Value)> AuxiliaryFields(InstrumentoAuxiliar auxiliary)
    {
        var fields = new List<(string Field, string Value)>
        {
            ("Descripcion", auxiliary.Descripcion),
            ("Marca", auxiliary.Marca),
            ("Modelo", auxiliary.Modelo),
            ("Serie", auxiliary.NumeroSerie),
            ("Certificado", auxiliary.Certificado),
            ("Origen", auxiliary.Origen),
            ("Fecha calibracion", Date(auxiliary.FechaCalibracion)),
            ("Vigencia anios", Number(auxiliary.VigenciaAnios)),
            ("Resolucion", Number(auxiliary.Resolucion)),
            ("Unidad", auxiliary.Unidad),
        };
        AddPointFields(
            fields,
            (auxiliary.Puntos ?? []).Where(point => point is not null),
            point => point.Indicacion,
            "x",
            point => $"c={Number(point.Correccion)}; U={Number(point.Incertidumbre)}");
        return fields;
    }

    /// <summary>
    /// Añade un campo por punto con la abscisa (caudal o indicación) en el nombre del campo: así los puntos se emparejan por
    /// su abscisa y no por su posición (QA2-005). Un caudal nuevo es un alta (antes «-»), uno que desaparece es una baja
    /// (después «-») y uno con el mismo caudal y otro MF o U es una modificación. Si un archivo trae la misma abscisa
    /// repetida (la validación lo impide al guardar), las repeticiones se numeran para no perder ninguna.
    /// </summary>
    private static void AddPointFields<TPoint>(
        List<(string Field, string Value)> fields,
        IEnumerable<TPoint> points,
        Func<TPoint, double> abscissa,
        string abscissaName,
        Func<TPoint, string> value)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (TPoint point in points.OrderBy(abscissa))
        {
            string key = $"Punto {abscissaName}={Number(abscissa(point))}";
            int count = seen.TryGetValue(key, out int previous) ? previous + 1 : 1;
            seen[key] = count;
            fields.Add((count == 1 ? key : string.Create(CultureInfo.InvariantCulture, $"{key} #{count}"), value(point)));
        }
    }

    private static string StandardSummary(PatronFlujo standard) =>
        string.Create(CultureInfo.InvariantCulture, $"{standard.Descripcion}; cert. {standard.Certificado}; {Date(standard.FechaCalibracion)}; {(standard.PuntosCertificado ?? []).Count} puntos");

    private static string AuxiliarySummary(InstrumentoAuxiliar auxiliary) =>
        string.Create(CultureInfo.InvariantCulture, $"{auxiliary.Descripcion}; cert. {auxiliary.Certificado}; {Date(auxiliary.FechaCalibracion)}; {(auxiliary.Puntos ?? []).Count} puntos");

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Date(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
