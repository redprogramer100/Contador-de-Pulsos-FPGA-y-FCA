using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>Vigencia de certificados, validación de la biblioteca y lista de cambios para la auditoría.</summary>
public sealed class InstrumentLibraryRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 12);

    // ---------- Vigencia ----------

    [Theory]
    [InlineData("2025-11-12", 1, CertificateValidityStatus.Expired, 0)]
    [InlineData("2023-07-04", 3, CertificateValidityStatus.Expired, -131)]
    [InlineData("2025-11-13", 1, CertificateValidityStatus.ExpiresSoon, 1)]
    [InlineData("2025-12-11", 1, CertificateValidityStatus.ExpiresSoon, 29)]
    [InlineData("2025-12-12", 1, CertificateValidityStatus.Valid, 30)]
    [InlineData("2026-04-20", 1, CertificateValidityStatus.Valid, 159)]
    public void Validity_FollowsEngineRuleAndThirtyDayWarning(string date, int years, CertificateValidityStatus expected, int daysLeft)
    {
        // Act
        CertificateValidityInfo validity = CertificateValidity.Evaluate(DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), years, Today);

        // Assert
        Assert.Equal(expected, validity.Status);
        Assert.Equal(daysLeft, validity.DaysLeft);
    }

    [Fact]
    public void Validity_ExpiredMatchesEstaVigenteOfTheEngine()
    {
        var standard = new PatronFlujo { FechaCalibracion = new DateTime(2023, 7, 4), VigenciaAnios = 3 };

        CertificateValidityInfo validity = CertificateValidity.Evaluate(standard.FechaCalibracion, standard.VigenciaAnios, Today);

        Assert.Equal(standard.EstaVigente(Today), validity.Status != CertificateValidityStatus.Expired);
        Assert.StartsWith("Vencido desde", validity.Text, StringComparison.Ordinal);
    }

    // ---------- Validación ----------

    [Fact]
    public void Validate_DefaultLibrary_IsValid()
    {
        Assert.Empty(InstrumentLibraryValidator.Validate(BibliotecaInstrumentos.PorDefecto(), Today));
    }

    [Fact]
    public void Validate_DuplicateCodesIgnoringCaseAndSpaces_AreReported()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[1].Codigo = " fl pr 03 ";

        string problem = Assert.Single(InstrumentLibraryValidator.Validate(library, Today));

        Assert.Contains("repetido", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_StandardWithBadData_ListsEveryProblemWithItsCode()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        PatronFlujo standard = library.Patrones[2];
        standard.Coeficientes = [1.0, double.NaN, 0, 0];
        standard.IncertidumbreMF = -0.1;
        standard.FechaCalibracion = Today.AddDays(1);
        standard.VigenciaAnios = 0;
        standard.PuntosCertificado = [new(1000, 0.999, -1), new(1000, 0.998), new(-5, 0.997)];

        // Act
        IReadOnlyList<string> problems = InstrumentLibraryValidator.Validate(library, Today);

        // Assert
        Assert.All(problems, problem => Assert.Contains("FL PR 02", problem, StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("coeficientes", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("incertidumbre del MF", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("posterior a hoy", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("vigencia", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("punto 1: la incertidumbre", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("el mismo caudal", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("punto 3: el caudal", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void Validate_CoefficientCountOtherThanFour_IsRejected(int count)
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[0].Coeficientes = [.. Enumerable.Repeat(0.0, count)];

        string problem = Assert.Single(InstrumentLibraryValidator.Validate(library, Today));

        Assert.Contains("exactamente 4 coeficientes", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_AuxiliaryNegativeUncertaintyRepeatedIndicationAndMissingDate_AreReported()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        InstrumentoAuxiliar sensor = library.Auxiliares[0];
        sensor.FechaCalibracion = default;
        sensor.Puntos[0].Incertidumbre = -0.01;
        sensor.Puntos[1].Indicacion = sensor.Puntos[2].Indicacion;

        IReadOnlyList<string> problems = InstrumentLibraryValidator.Validate(library, Today);

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, problem => problem.Contains("fecha de calibración", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("incertidumbre", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("la misma indicación", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DefaultSensorRemoved_IsRejectedBecauseTheEngineUsesIt()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Auxiliares.RemoveAll(sensor => sensor.Codigo == library.CodigoTempPatron);

        string problem = Assert.Single(InstrumentLibraryValidator.Validate(library, Today));

        Assert.Contains("FL EA 01", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_WithoutStandards_IsRejected()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones.Clear();

        Assert.Contains(InstrumentLibraryValidator.Validate(library, Today), problem => problem.Contains("al menos un patrón", StringComparison.Ordinal));
    }

    // ---------- Cambios para la auditoría ----------

    [Fact]
    public void Compare_SameLibrary_HasNoChanges()
    {
        Assert.Empty(InstrumentLibraryChanges.Compare(BibliotecaInstrumentos.PorDefecto(), BibliotecaInstrumentos.PorDefecto()));
    }

    [Fact]
    public void Compare_EditedFields_ListsPreviousAndNewValuesInInvariantFormat()
    {
        // Arrange
        BibliotecaInstrumentos before = BibliotecaInstrumentos.PorDefecto();
        BibliotecaInstrumentos after = before.Clonar();
        after.Patrones[2].IncertidumbreMF = 0.0007;
        after.Patrones[2].CaudalEvaluacion = CaudalEvaluacionMF.CaudalIbp;
        after.Patrones[2].PuntosCertificado.Add(new PuntoCertificadoPatron(1500.5, 0.99876));

        // Act
        IReadOnlyList<InstrumentLibraryChange> changes = InstrumentLibraryChanges.Compare(before, after);

        // Assert
        Assert.Equal(3, changes.Count);
        Assert.All(changes, change => Assert.Equal("FL PR 02", change.Code));
        InstrumentLibraryChange uncertainty = Assert.Single(changes, change => change.Field == "U MF");
        Assert.Equal("0.0006955231197403591", uncertainty.Before);
        Assert.Equal("0.0007", uncertainty.After);
        Assert.Contains(changes, change => change.Field == "Caudal MFp" && change.Before == "CaudalPatron" && change.After == "CaudalIbp");
        Assert.Contains(changes, change => change.Field == "Punto Q=1500.5" && change.Before is null && change.After == "MF=0.99876; U=-");
        Assert.Equal("patron FL PR 02: U MF 0.0006955231197403591 -> 0.0007", InstrumentLibraryChanges.Describe(uncertainty));
    }

    [Theory]
    [InlineData("U MF", "0.0007", "0.0006955", "es-BO", "Patrón «FL PR 02» · U MF: 0,0007 → 0,0006955")]
    [InlineData("U MF", "0.0007", "0.0006955", "en-US", "Patrón «FL PR 02» · U MF: 0.0007 → 0.0006955")]
    [InlineData("Coeficientes", "[0.99; 1E-05]", "[0.98; 2.5]", "es-BO", "Patrón «FL PR 02» · Coeficientes: [0,99; 1E-05] → [0,98; 2,5]")]
    [InlineData("Punto Q=1500.5", null, "MF=0.99876; U=-", "es-BO", "Patrón «FL PR 02» · Punto Q=1500,5: (no estaba) → MF=0,99876; U=-")]
    [InlineData("Descripcion", "Medidor v1.2", "Medidor v1.3", "es-BO", "Patrón «FL PR 02» · Descripcion: Medidor v1.2 → Medidor v1.3")]
    [InlineData("Fecha calibracion", "2026-01-15", "2026-11-12", "es-BO", "Patrón «FL PR 02» · Fecha calibracion: 2026-01-15 → 2026-11-12")]
    public void DescribeForUser_NumbersUseTheGivenCulture_TextIsLeftAsIs(string field, string? before, string? after, string culture, string expected)
    {
        // Arrange (QA2-017: el resumen de la firma mostraba «0.0007» mientras el editor muestra «0,0007»)
        var change = new InstrumentLibraryChange(InstrumentKind.Standard, "FL PR 02", field, before, after);

        // Act
        string text = InstrumentLibraryChanges.DescribeForUser(change, CultureInfo.GetCultureInfo(culture));

        // Assert: la auditoría sigue en formato invariante.
        Assert.Equal(expected, text);
        Assert.DoesNotContain(",", InstrumentLibraryChanges.Describe(change).Replace("; ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_AddedAndRemovedInstruments_AreSummarized()
    {
        // Arrange
        BibliotecaInstrumentos before = BibliotecaInstrumentos.PorDefecto();
        BibliotecaInstrumentos after = before.Clonar();
        after.Patrones.RemoveAt(4);
        after.Auxiliares.Add(new InstrumentoAuxiliar { Codigo = "FL EA 10", Descripcion = "Sensor nuevo", FechaCalibracion = new DateTime(2026, 5, 1) });

        // Act
        IReadOnlyList<InstrumentLibraryChange> changes = InstrumentLibraryChanges.Compare(before, after);

        // Assert
        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, change => change.Kind == InstrumentKind.Standard && change.Code == "FL PT 04" && change.Field == InstrumentLibraryChanges.RemovedField && change.After is null);
        InstrumentLibraryChange added = Assert.Single(changes, change => change.Field == InstrumentLibraryChanges.AddedField);
        Assert.Equal("FL EA 10", added.Code);
        Assert.Contains("2026-05-01", added.After, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_CoefficientChange_DescriptionFitsTheAuditDetail()
    {
        BibliotecaInstrumentos before = BibliotecaInstrumentos.PorDefecto();
        BibliotecaInstrumentos after = before.Clonar();
        after.Patrones[0].Coeficientes = [0.9991234567890123, -4.123456789012345e-07, 4.123456789012345e-10, -9.123456789012345e-14];

        InstrumentLibraryChange change = Assert.Single(InstrumentLibraryChanges.Compare(before, after));

        Assert.Equal("Coeficientes", change.Field);
        Assert.True(InstrumentLibraryChanges.Describe(change).Length <= 256);
    }
}
