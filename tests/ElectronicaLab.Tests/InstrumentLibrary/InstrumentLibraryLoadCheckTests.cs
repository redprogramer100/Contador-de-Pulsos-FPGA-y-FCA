using System.Text.Json.Nodes;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Tests.Series;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>
/// Validación y saneado al cargar (QA2-003, QA2-004), tolerancia de caudales casi repetidos (QA2-010), vigencia sin
/// desbordes, patrón sin polinomio en el cálculo y caudal por defecto de MFp(Q) (planilla B26).
/// </summary>
public sealed class InstrumentLibraryLoadCheckTests
{
    private static readonly DateTime _today = new(2026, 11, 12);

    [Fact]
    public void Parse_ValidLibrary_IsUsableWithoutCorrections()
    {
        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(BibliotecaInstrumentos.PorDefecto().ATexto());

        Assert.True(result.IsUsable);
        Assert.Empty(result.Corrections);
        Assert.Empty(result.FatalProblems);
    }

    [Fact]
    public void Parse_NullEntriesAndNullTexts_AreRemovedOrEmptiedAndReported()
    {
        // Arrange
        string text = Manipulate(root =>
        {
            root["Patrones"]!.AsArray().Add(null);
            root["Auxiliares"]!.AsArray().Insert(0, null);
            root["Patrones"]![0]!["Descripcion"] = null;
            root["Patrones"]![0]!["PuntosCertificado"] = JsonNode.Parse("[null]");
            root["Auxiliares"]![1]!["Puntos"] = null;
        });

        // Act
        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(text);

        // Assert
        BibliotecaInstrumentos library = Assert.IsType<BibliotecaInstrumentos>(result.Library);
        Assert.Equal(5, library.Patrones.Count);
        Assert.Equal(7, library.Auxiliares.Count);
        Assert.Equal(string.Empty, library.Patrones[0].Descripcion);
        Assert.Empty(library.Patrones[0].PuntosCertificado);
        Assert.Empty(library.Auxiliares[0].Puntos);
        Assert.Contains(result.Corrections, correction => correction.Contains("2 entrada(s) vacía(s)", StringComparison.Ordinal));
        Assert.Contains(result.Corrections, correction => correction.Contains("punto(s) vacío(s)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[0.99]")]
    public void Parse_StandardWithoutAValidPolynomial_LoadsButIsMarkedAsNotUsableForCalculation(string coefficients)
    {
        string text = Manipulate(root => root["Patrones"]![0]!["Coeficientes"] = JsonNode.Parse(coefficients));

        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(text);

        PatronFlujo standard = result.Library!.Patrones[0];
        Assert.NotNull(standard.Coeficientes);
        Assert.False(InstrumentLibraryLoadCheck.HasUsablePolynomial(standard));
        Assert.Contains(result.Corrections, correction => correction.Contains("no se podrá calcular", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(51)]
    [InlineData(100000)]
    public void Parse_ImpossibleValidity_BecomesZeroYears(int years)
    {
        string text = Manipulate(root => root["Auxiliares"]![0]!["VigenciaAnios"] = years);

        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(text);

        Assert.Equal(0, result.Library!.Auxiliares[0].VigenciaAnios);
        Assert.Contains(result.Corrections, correction => correction.Contains("vigencia", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Patrones", "IncertidumbreMF", "1e400")]
    [InlineData("Patrones", "Resolucion", "-1e400")]
    [InlineData("Auxiliares", "Resolucion", "1e400")]
    public void Parse_NonFiniteNumber_MakesTheFileUnusable(string list, string field, string literal)
    {
        string text = Manipulate(root => root[list]![0]![field] = 0.123456789).Replace("0.123456789", literal, StringComparison.Ordinal);

        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(text);

        Assert.False(result.IsUsable);
        Assert.NotEmpty(result.FatalProblems);
    }

    [Fact]
    public void Parse_TooManyPoints_MakesTheFileUnusable()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Auxiliares[0].Puntos = [.. Enumerable.Range(0, InstrumentLibraryLoadCheck.MaxPointsPerInstrument + 1).Select(index => new PuntoCertificado(index, 0, 0.1))];

        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(library.ATexto());

        Assert.False(result.IsUsable);
    }

    [Fact]
    public void Parse_FileWithoutTheFlowField_EvaluatesMfpWithTheStandardFlow()
    {
        // Planilla, celda B26 (confirmado por el usuario): MFp se evalúa con el caudal del patrón.
        string text = Manipulate(root =>
        {
            foreach (JsonNode? standard in root["Patrones"]!.AsArray())
            {
                standard!.AsObject().Remove("CaudalEvaluacion");
            }
        });

        InstrumentLibraryParseResult result = InstrumentLibraryLoadCheck.Parse(text);

        Assert.All(result.Library!.Patrones, standard => Assert.Equal(CaudalEvaluacionMF.CaudalPatron, standard.CaudalEvaluacion));
    }

    [Fact]
    public void DefaultLibraryAndNewStandard_EvaluateMfpWithTheStandardFlow()
    {
        Assert.All(BibliotecaInstrumentos.PorDefecto().Patrones, standard => Assert.Equal(CaudalEvaluacionMF.CaudalPatron, standard.CaudalEvaluacion));
        Assert.Equal(CaudalEvaluacionMF.CaudalPatron, new PatronFlujo().CaudalEvaluacion);
        Assert.Contains("\"CaudalEvaluacion\": \"CaudalPatron\"", BibliotecaInstrumentos.PorDefecto().ATexto(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2026, 100000)]
    [InlineData(9999, 1)]
    public void CertificateValidity_HugeValues_DoNotThrowAndAreCappedAtTheMaximumDate(int year, int years)
    {
        CertificateValidityInfo info = CertificateValidity.Evaluate(new DateTime(year, 1, 1), years, _today);

        Assert.Equal(DateTime.MaxValue.Date, info.NextCalibration);
        Assert.Equal(CertificateValidityStatus.Valid, info.Status);
    }

    [Fact]
    public void AbscissaTolerance_GroupsValuesCloserThanOnePartPerMillionOfTheLargest()
    {
        IReadOnlyList<IReadOnlyList<double>> groups = AbscissaTolerance.Group([1600, 1600 + 1e-9, 800, 100, 100.5]);

        Assert.Equal(4, groups.Count);
        Assert.Equal(2, groups[^1].Count);
        Assert.Equal(1.6e-3, AbscissaTolerance.For([1600, -10]), 15);
    }

    [Fact]
    public void Validate_AlmostRepeatedFlows_AreReportedAsRepeated()
    {
        PatronFlujo standard = BibliotecaInstrumentos.PorDefecto().Patrones[2];
        standard.PuntosCertificado = [new(1600, 0.995), new(1600 + 1e-6, 0.995), new(800, 0.996)];

        IReadOnlyList<string> problems = InstrumentLibraryValidator.ValidateStandard(standard, _today);

        Assert.Contains(problems, problem => problem.Contains("el mismo caudal", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(new double[0])]
    [InlineData(new double[] { 0.99 })]
    [InlineData(new double[] { 1, double.PositiveInfinity, 0, 0 })]
    [InlineData(new double[] { -1, 0, 0, 0 })]
    public void Calculate_StandardWithoutAUsablePolynomial_ExplainsItInsteadOfCalculating(double[] coefficients)
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        foreach (PatronFlujo standard in library.Patrones)
        {
            standard.Coeficientes = coefficients;
        }

        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, CalibrationMethod.VolumeVolume, _today);

        // Act
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new CalibrationCalculator().Calculate(SeriesTestData.Completed(), inputs, library));

        // Assert
        Assert.Contains("MFp(Q)", error.Message, StringComparison.Ordinal);
        Assert.Contains("Configuración de patrones", error.Message, StringComparison.Ordinal);
    }

    private static string Manipulate(Action<JsonNode> change)
    {
        JsonNode root = JsonNode.Parse(BibliotecaInstrumentos.PorDefecto().ATexto())!;
        change(root);
        return root.ToJsonString();
    }
}
