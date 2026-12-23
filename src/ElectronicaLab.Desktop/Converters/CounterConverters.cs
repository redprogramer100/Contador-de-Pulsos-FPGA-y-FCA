using System.Collections;
using System.Globalization;
using System.Windows.Data;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.ViewModels.Wizard;

namespace ElectronicaLab.Desktop.Converters;

// Conversores de vista de los dos contadores (ADR 0012). Solo presentación: no calculan nada; nombran, reordenan y dan
// formato a lo que ya expone el ViewModel.

/// <summary>Nombre del contador para el usuario («FCA3100» / «Contador FPGA») en lugar del nombre del enum.</summary>
public sealed class CounterKindNameConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CounterKind counter ? CalibrationDocument.CounterName(counter) : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Rótulo corto de la opción del selector de contador del paso 1 («FCA3100», «FPGA», «Ambos»), para que las tres quepan en
/// el control segmentado. El rótulo largo del ViewModel (<c>CounterOption.Label</c>) va en el tooltip y en el nombre accesible.
/// </summary>
public sealed class CounterSelectionShortLabelConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        CounterSelection.Fca3100 => "FCA3100",
        CounterSelection.Fpga => "FPGA",
        CounterSelection.Both => "Ambos",
        _ => string.Empty,
    };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// «valor ± incertidumbre» con dos formatos (parámetro «formatoValor|formatoU», p. ej. <c>0.00000|0.00000</c>); un guion si
/// falta el valor. Entradas: valor e incertidumbre (<c>double?</c>).
/// </summary>
public sealed class ValueWithUncertaintyConverter : IMultiValueConverter
{
    /// <inheritdoc />
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        string[] formats = (parameter as string ?? "G6|G3").Split('|');
        string valueFormat = formats[0];
        string uncertaintyFormat = formats.Length > 1 ? formats[1] : formats[0];
        if (values is not [double value, ..] || !double.IsFinite(value))
        {
            return NullableNumberConverter.MissingValueText;
        }

        string text = value.ToString(valueFormat, culture);
        return values is [_, double uncertainty, ..] && double.IsFinite(uncertainty)
            ? text + " ± " + uncertainty.ToString(uncertaintyFormat, culture)
            : text;
    }

    /// <inheritdoc />
    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Un renglón por punto con los resultados de los dos contadores lado a lado (vista de <c>CounterSummaries</c>, que trae un
/// renglón por punto y contador) y, si la hay, la fila de diferencias de ese punto (<c>ComparisonRows</c>).
/// </summary>
/// <param name="Index">Índice del punto (el mismo orden que la tabla resumen, para elegir el punto del detalle).</param>
/// <param name="Number">Número del punto.</param>
/// <param name="Label">Rótulo del punto («Punto 2 · Q = 301,47 L/min»).</param>
/// <param name="Fca">Resultado del FCA3100, o <c>null</c>.</param>
/// <param name="Fpga">Resultado del contador FPGA, o <c>null</c>.</param>
/// <param name="Comparison">Diferencias del punto, o <c>null</c>.</param>
public sealed record CounterPairRow(int Index, int Number, string Label, PointSummaryRow? Fca, PointSummaryRow? Fpga, CounterComparisonRow? Comparison)
{
    /// <summary>Caudal del IBP del punto (el del FCA3100 si existe; si no, el del FPGA).</summary>
    public double? Flow => Fca?.Flow ?? Fpga?.Flow;

    /// <summary><c>false</c> si alguno de los dos contadores no se pudo calcular (la fila se marca como la tabla resumen).</summary>
    public bool IsValid => Fca?.IsValid != false && Fpga?.IsValid != false;
}

/// <summary>
/// Reordena <c>CounterSummaries</c> (+ <c>ComparisonRows</c> opcional) en <see cref="CounterPairRow"/>: un renglón por
/// punto, en el orden de los puntos. Solo reagrupa; los números vienen tal cual del ViewModel.
/// </summary>
public sealed class CounterPairsConverter : IMultiValueConverter
{
    /// <inheritdoc />
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        List<PointSummaryRow> summaries = values.Length > 0 && values[0] is IEnumerable rows ? rows.OfType<PointSummaryRow>().ToList() : [];
        List<CounterComparisonRow> comparisons = values.Length > 1 && values[1] is IEnumerable others ? others.OfType<CounterComparisonRow>().ToList() : [];
        string fpgaName = CalibrationDocument.CounterName(CounterKind.Fpga);
        return summaries
            .GroupBy(row => row.Index)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                PointSummaryRow first = group.First();
                PointSummaryRow? fpga = group.FirstOrDefault(row => string.Equals(row.CounterName, fpgaName, StringComparison.Ordinal));
                PointSummaryRow? fca = group.FirstOrDefault(row => !string.Equals(row.CounterName, fpgaName, StringComparison.Ordinal));
                return new CounterPairRow(group.Key, first.Number, first.Label, fca, fpga, comparisons.FirstOrDefault(row => row.Number == first.Number));
            })
            .ToList();
    }

    /// <inheritdoc />
    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
