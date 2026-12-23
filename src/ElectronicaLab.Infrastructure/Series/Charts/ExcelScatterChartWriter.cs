using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace ElectronicaLab.Infrastructure.Series.Charts;

/// <summary>Una serie de una gráfica de dispersión: rangos de la hoja y los mismos valores en caché (para verla sin recalcular).</summary>
/// <param name="Name">Nombre de la serie en la leyenda (p. ej. «FCA3100»).</param>
/// <param name="XRange">Rango de las X en la hoja, sin el nombre de la hoja (p. ej. <c>$C$4:$C$7</c>).</param>
/// <param name="YRange">Rango de las Y.</param>
/// <param name="X">Valores X (los de la hoja, en el mismo orden).</param>
/// <param name="Y">Valores Y.</param>
/// <param name="ErrorRange">Rango de las barras de error ±U, o <c>null</c> sin barras.</param>
/// <param name="Errors">Valores de las barras de error, o <c>null</c>.</param>
/// <param name="LinearTrendline"><c>true</c> para añadir una línea de tendencia lineal (como la gráfica de MF de la planilla).</param>
internal sealed record ScatterSeriesSpec(
    string Name,
    string XRange,
    string YRange,
    IReadOnlyList<double> X,
    IReadOnlyList<double> Y,
    string? ErrorRange,
    IReadOnlyList<double>? Errors,
    bool LinearTrendline = false);

/// <summary>Una gráfica de dispersión y dónde va en la hoja (celdas de las esquinas, base 0).</summary>
/// <param name="Title">Título.</param>
/// <param name="XAxisTitle">Título del eje X (con unidad).</param>
/// <param name="YAxisTitle">Título del eje Y (con unidad).</param>
/// <param name="Series">Series (una por contador).</param>
/// <param name="FromColumn">Columna de la esquina superior izquierda (base 0).</param>
/// <param name="FromRow">Fila de la esquina superior izquierda (base 0).</param>
/// <param name="ToColumn">Columna de la esquina inferior derecha (base 0).</param>
/// <param name="ToRow">Fila de la esquina inferior derecha (base 0).</param>
internal sealed record ScatterChartSpec(
    string Title,
    string XAxisTitle,
    string YAxisTitle,
    IReadOnlyList<ScatterSeriesSpec> Series,
    int FromColumn,
    int FromRow,
    int ToColumn,
    int ToRow);

/// <summary>
/// Añade gráficas de dispersión nativas de Excel (<c>c:scatterChart</c>, editables en Excel como las de la planilla
/// DMIC-LFL-PE-01/F01) a una hoja de un libro ya guardado por ClosedXML, con <c>DocumentFormat.OpenXml</c> (ADR 0012, C.1).
/// Cada serie apunta a su rango de la hoja (<c>numRef</c>) y lleva también los valores (<c>numCache</c>), con barras de
/// error personalizadas ±U cuando se indican. El libro se modifica en memoria; quien llama lo escribe a disco.
/// </summary>
internal static class ExcelScatterChartWriter
{
    private const uint XAxisId = 500100;
    private const uint YAxisId = 500200;
    private const string GeneralFormat = "General";
    private const long ErrorBarLineWidth = 9525;
    private const long SeriesLineWidth = 19050;
    private const byte MarkerSize = 7;

    // Colores de las series (FCA3100 azul y FPGA naranja, distinguibles también en escala de grises por el marcador).
    private static readonly string[] SeriesColors = ["1F4E79", "C55A11", "548235", "7030A0"];
    private static readonly C.MarkerStyleValues[] SeriesMarkers = [C.MarkerStyleValues.Circle, C.MarkerStyleValues.Square, C.MarkerStyleValues.Triangle, C.MarkerStyleValues.Diamond];

    /// <summary>Añade las gráficas a la hoja <paramref name="sheetName"/> del libro contenido en <paramref name="workbook"/>.</summary>
    /// <param name="workbook">Libro .xlsx (lectura y escritura; queda modificado y posicionado al final).</param>
    /// <param name="sheetName">Nombre de la hoja (debe existir).</param>
    /// <param name="charts">Gráficas.</param>
    /// <exception cref="InvalidOperationException">Si la hoja no existe.</exception>
    public static void AddCharts(Stream workbook, string sheetName, IReadOnlyList<ScatterChartSpec> charts)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentException.ThrowIfNullOrWhiteSpace(sheetName);
        ArgumentNullException.ThrowIfNull(charts);
        if (charts.Count == 0)
        {
            return;
        }

        workbook.Position = 0;
        using (SpreadsheetDocument document = SpreadsheetDocument.Open(workbook, isEditable: true))
        {
            WorkbookPart workbookPart = document.WorkbookPart ?? throw new InvalidOperationException("El libro no tiene parte de libro.");
            Sheet sheet = workbookPart.Workbook.Descendants<Sheet>().FirstOrDefault(candidate => candidate.Name == sheetName)
                ?? throw new InvalidOperationException($"No existe la hoja «{sheetName}».");
            var worksheetPart = (WorksheetPart)workbookPart.GetPartById(sheet.Id!);
            DrawingsPart drawingsPart = worksheetPart.DrawingsPart ?? AddDrawingsPart(worksheetPart);
            drawingsPart.WorksheetDrawing ??= new Xdr.WorksheetDrawing();
            uint shapeId = (uint)drawingsPart.WorksheetDrawing.Elements<Xdr.TwoCellAnchor>().Count() + 2;
            foreach (ScatterChartSpec chart in charts)
            {
                ChartPart chartPart = drawingsPart.AddNewPart<ChartPart>();
                chartPart.ChartSpace = BuildChartSpace(chart, QuoteSheet(sheetName));
                chartPart.ChartSpace.Save();
                drawingsPart.WorksheetDrawing.Append(BuildAnchor(chart, drawingsPart.GetIdOfPart(chartPart), shapeId++));
            }

            drawingsPart.WorksheetDrawing.Save();
            worksheetPart.Worksheet.Save();
        }

        workbook.Position = workbook.Length;
    }

    /// <summary>Nombre de hoja entre comillas simples para fórmulas (las comillas internas se duplican).</summary>
    /// <param name="sheetName">Nombre.</param>
    /// <returns><c>'Nombre'</c>.</returns>
    internal static string QuoteSheet(string sheetName) => "'" + sheetName.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static DrawingsPart AddDrawingsPart(WorksheetPart worksheetPart)
    {
        DrawingsPart drawingsPart = worksheetPart.AddNewPart<DrawingsPart>();
        drawingsPart.WorksheetDrawing = new Xdr.WorksheetDrawing();
        var drawing = new Drawing { Id = worksheetPart.GetIdOfPart(drawingsPart) };

        // El esquema de la hoja fija el orden: <drawing> va antes de estos elementos (y después de márgenes, pie, saltos…).
        OpenXmlElement? before = worksheetPart.Worksheet.ChildElements.FirstOrDefault(element =>
            element is LegacyDrawing or LegacyDrawingHeaderFooter or DrawingHeaderFooter or Picture or OleObjects or Controls
                or WebPublishItems or TableParts or WorksheetExtensionList);
        if (before is null)
        {
            worksheetPart.Worksheet.Append(drawing);
        }
        else
        {
            worksheetPart.Worksheet.InsertBefore(drawing, before);
        }

        return drawingsPart;
    }

    private static Xdr.TwoCellAnchor BuildAnchor(ScatterChartSpec chart, string chartRelationshipId, uint shapeId) => new(
        new Xdr.FromMarker(
            new Xdr.ColumnId(Text(chart.FromColumn)),
            new Xdr.ColumnOffset("0"),
            new Xdr.RowId(Text(chart.FromRow)),
            new Xdr.RowOffset("0")),
        new Xdr.ToMarker(
            new Xdr.ColumnId(Text(chart.ToColumn)),
            new Xdr.ColumnOffset("0"),
            new Xdr.RowId(Text(chart.ToRow)),
            new Xdr.RowOffset("0")),
        new Xdr.GraphicFrame(
            new Xdr.NonVisualGraphicFrameProperties(
                new Xdr.NonVisualDrawingProperties { Id = shapeId, Name = chart.Title },
                new Xdr.NonVisualGraphicFrameDrawingProperties()),
            new Xdr.Transform(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = 0, Cy = 0 }),
            new A.Graphic(
                new A.GraphicData(new C.ChartReference { Id = chartRelationshipId })
                {
                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart",
                }))
        {
            Macro = string.Empty,
        },
        new Xdr.ClientData())
    {
        EditAs = Xdr.EditAsValues.OneCell,
    };

    private static C.ChartSpace BuildChartSpace(ScatterChartSpec chart, string quotedSheet)
    {
        var scatter = new C.ScatterChart(
            new C.ScatterStyle { Val = C.ScatterStyleValues.LineMarker },
            new C.VaryColors { Val = false });
        for (int index = 0; index < chart.Series.Count; index++)
        {
            scatter.Append(BuildSeries(chart.Series[index], (uint)index, quotedSheet));
        }

        scatter.Append(new C.AxisId { Val = XAxisId }, new C.AxisId { Val = YAxisId });
        var plotArea = new C.PlotArea(
            new C.Layout(),
            scatter,
            BuildAxis(XAxisId, YAxisId, C.AxisPositionValues.Bottom, chart.XAxisTitle, gridlines: false),
            BuildAxis(YAxisId, XAxisId, C.AxisPositionValues.Left, chart.YAxisTitle, gridlines: true));
        return new C.ChartSpace(
            new C.EditingLanguage { Val = "es-ES" },
            new C.RoundedCorners { Val = false },
            new C.Chart(
                BuildTitle(chart.Title),
                new C.AutoTitleDeleted { Val = false },
                plotArea,
                new C.Legend(new C.LegendPosition { Val = C.LegendPositionValues.Bottom }, new C.Overlay { Val = false }),
                new C.PlotVisibleOnly { Val = true },
                new C.DisplayBlanksAs { Val = C.DisplayBlanksAsValues.Gap }));
    }

    private static C.ScatterChartSeries BuildSeries(ScatterSeriesSpec series, uint index, string quotedSheet)
    {
        string color = SeriesColors[index % SeriesColors.Length];
        var element = new C.ScatterChartSeries(
            new C.Index { Val = index },
            new C.Order { Val = index },
            new C.SeriesText(new C.NumericValue(series.Name)),
            new C.ChartShapeProperties(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = color })) { Width = (int)SeriesLineWidth }),
            new C.Marker(
                new C.Symbol { Val = SeriesMarkers[index % SeriesMarkers.Length] },
                new C.Size { Val = MarkerSize },
                new C.ChartShapeProperties(new A.SolidFill(new A.RgbColorModelHex { Val = color }), new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = color })))));
        if (series.LinearTrendline)
        {
            element.Append(new C.Trendline(
                new C.ChartShapeProperties(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = color }), new A.PresetDash { Val = A.PresetLineDashValues.SystemDot }) { Width = (int)SeriesLineWidth }),
                new C.TrendlineType { Val = C.TrendlineValues.Linear },
                new C.DisplayRSquaredValue { Val = false },
                new C.DisplayEquation { Val = false }));
        }

        if (series.ErrorRange is not null && series.Errors is not null)
        {
            element.Append(new C.ErrorBars(
                new C.ErrorDirection { Val = C.ErrorBarDirectionValues.Y },
                new C.ErrorBarType { Val = C.ErrorBarValues.Both },
                new C.ErrorBarValueType { Val = C.ErrorValues.Custom },
                new C.NoEndCap { Val = false },
                new C.Plus(NumberReference(quotedSheet, series.ErrorRange, series.Errors)),
                new C.Minus(NumberReference(quotedSheet, series.ErrorRange, series.Errors)),
                new C.ChartShapeProperties(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = color })) { Width = (int)ErrorBarLineWidth })));
        }

        element.Append(
            new C.XValues(NumberReference(quotedSheet, series.XRange, series.X)),
            new C.YValues(NumberReference(quotedSheet, series.YRange, series.Y)),
            new C.Smooth { Val = false });
        return element;
    }

    private static C.NumberReference NumberReference(string quotedSheet, string range, IReadOnlyList<double> values)
    {
        var cache = new C.NumberingCache(new C.FormatCode(GeneralFormat), new C.PointCount { Val = (uint)values.Count });
        for (int index = 0; index < values.Count; index++)
        {
            cache.Append(new C.NumericPoint(new C.NumericValue(values[index].ToString("R", CultureInfo.InvariantCulture))) { Index = (uint)index });
        }

        return new C.NumberReference(new C.Formula(quotedSheet + "!" + range), cache);
    }

    private static C.ValueAxis BuildAxis(uint id, uint crossingId, C.AxisPositionValues position, string title, bool gridlines)
    {
        var axis = new C.ValueAxis(
            new C.AxisId { Val = id },
            new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
            new C.Delete { Val = false },
            new C.AxisPosition { Val = position });
        if (gridlines)
        {
            axis.Append(new C.MajorGridlines());
        }

        axis.Append(
            BuildTitle(title),
            new C.NumberingFormat { FormatCode = GeneralFormat, SourceLinked = true },
            new C.MajorTickMark { Val = C.TickMarkValues.Outside },
            new C.MinorTickMark { Val = C.TickMarkValues.None },
            new C.TickLabelPosition { Val = C.TickLabelPositionValues.Low },
            new C.CrossingAxis { Val = crossingId },
            new C.Crosses { Val = C.CrossesValues.AutoZero },
            new C.CrossBetween { Val = C.CrossBetweenValues.MidpointCategory });
        return axis;
    }

    private static C.Title BuildTitle(string text) => new(
        new C.ChartText(new C.RichText(
            new A.BodyProperties(),
            new A.ListStyle(),
            new A.Paragraph(new A.Run(new A.RunProperties { Language = "es-ES" }, new A.Text(text))))),
        new C.Overlay { Val = false });

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
