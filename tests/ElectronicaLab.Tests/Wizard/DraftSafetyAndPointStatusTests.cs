using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using NSubstitute.Extensions;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>
/// Página 1 del asistente: aviso cuando el borrador no se pudo abrir (QA3-002, QA3-010), copia automática al empezar un
/// punto nuevo, estado «Completo» / «Faltan T/P» de cada punto (QA3-005), rótulo «Restablecer punto» (QA3-006) y auditoría
/// de los restablecimientos (QA3-004).
/// </summary>
public sealed class DraftSafetyAndPointStatusTests
{
    // ---------------------------------------------------------------- Borrador que no se pudo abrir

    [Fact]
    public async Task Load_UnreadableDraft_WarnsAndSaysWhereTheCopyIs()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.DraftStore.Configure().OpenAsync(default).ReturnsForAnyArgs(new SeriesDraftOpenResult(SeriesDraftOpenStatus.Unreadable, null, "serie-borrador.danado-20261124-101500-abcd1234.json"));

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage(
            "No se pudo recuperar la medición guardada",
            Arg.Is<string>(text => text.Contains("dañada", StringComparison.Ordinal) && text.Contains("serie-borrador.danado-20261124-101500-abcd1234.json", StringComparison.Ordinal)),
            DialogKind.Warning);
        Assert.Contains("calibración nueva", context.Page.InfoText, StringComparison.Ordinal);
        Assert.Single(context.Page.Points);
        Assert.True(context.Page.CanEditSettings);
    }

    [Fact]
    public async Task Load_DraftFromANewerVersion_SaysSo()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.DraftStore.Configure().OpenAsync(default).ReturnsForAnyArgs(new SeriesDraftOpenResult(SeriesDraftOpenStatus.NewerVersion, null, "serie-borrador.version-nueva-x.json"));

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage(Arg.Any<string>(), Arg.Is<string>(text => text.Contains("versión más nueva", StringComparison.Ordinal)), DialogKind.Warning);
    }

    [Fact]
    public async Task Load_UnreadableDraftWithoutCopy_SaysItWillNotBeOverwritten()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.DraftStore.Configure().OpenAsync(default).ReturnsForAnyArgs(new SeriesDraftOpenResult(SeriesDraftOpenStatus.Unreadable, null, null));

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage(Arg.Any<string>(), Arg.Is<string>(text => text.Contains("no se sobrescribirá", StringComparison.Ordinal)), DialogKind.Warning);
    }

    [Fact]
    public async Task Load_OpenFailsWithADiskError_StartsEmptyWithoutWarning()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.DraftStore.Configure().OpenAsync(default).ReturnsForAnyArgs(Task.FromException<SeriesDraftOpenResult>(new IOException("disco")));

        // Act
        Exception? error = await Record.ExceptionAsync(() => context.Page.LoadCommand.ExecuteAsync(null));

        // Assert
        Assert.Null(error);
        Assert.Single(context.Page.Points);
        context.Dialogs.DidNotReceiveWithAnyArgs().ShowMessage(default!, default!, default);
    }

    // ---------------------------------------------------------------- Copia automática al empezar un punto nuevo

    [Fact]
    public async Task AddPoint_BacksUpTheDraftBeforeSavingTheNewPoint()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.DraftStore.ClearReceivedCalls();

        // Act
        await context.Page.AddPointCommand.ExecuteAsync(null);

        // Assert
        Received.InOrder(() =>
        {
            _ = context.DraftStore.BackUpAsync(Arg.Any<CancellationToken>());
            _ = context.DraftStore.SaveAsync(Arg.Is<CalibrationDocument>(doc => doc.Points.Count == 2), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task AddPoint_WhenTheBackupFails_StillCreatesThePoint()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.DraftStore.BackUpAsync(default).ReturnsForAnyArgs(Task.FromException<string?>(new IOException("disco lleno")));
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Act
        await context.Page.AddPointCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(2, context.Page.Points.Count);
    }

    // ---------------------------------------------------------------- Estado del punto (QA3-005)

    [Fact]
    public async Task FinishedPoint_WithoutTemperatureAndPressure_SaysWhatIsMissing_UntilTheyAreWritten()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        FlowPointViewModel point = context.Page.Points[0];
        var changed = new List<string?>();
        point.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // Assert (antes): la adquisición terminó, pero faltan T y P.
        Assert.True(point.IsFinished);
        Assert.True(point.HasMissingManualData);
        Assert.Equal(2, point.MissingManualRowCount);
        Assert.Equal("Faltan T/P (2)", point.StatusText);
        Assert.Equal("Faltan T/P en 2 filas", point.MissingDataText);

        // Act
        context.FillManualData();

        // Assert (después)
        Assert.False(point.HasMissingManualData);
        Assert.Null(point.MissingDataText);
        Assert.Equal("Completo · 2 filas", point.StatusText);
        Assert.Contains(nameof(FlowPointViewModel.StatusText), changed);
        Assert.Contains(nameof(FlowPointViewModel.HasMissingManualData), changed);
    }

    [Fact]
    public async Task FinishedPoint_OneRowWithAnInvalidPressure_CountsOnlyThatRow()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 3);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();

        // Act
        context.Page.Rows[1].UnderTestPressureText = "-5";

        // Assert
        Assert.Equal("Faltan T/P (1)", context.Page.Points[0].StatusText);
        Assert.Equal("Faltan T/P en 1 fila", context.Page.Points[0].MissingDataText);
    }

    [Fact]
    public async Task MassVolume_RowsCompleteButNoDensity_SaysTheDensityIsMissing()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();

        // Act
        context.Page.ReferenceDensityText = string.Empty;

        // Assert
        FlowPointViewModel point = context.Page.Points[0];
        Assert.True(point.HasMissingManualData);
        Assert.Equal("Falta la densidad", point.StatusText);
        Assert.Equal("Falta la densidad del patrón", point.MissingDataText);
    }

    [Fact]
    public void PointNotMeasured_HasNothingMissing()
    {
        using var context = new WizardTestContext();

        Assert.False(context.Page.Points[0].HasMissingManualData);
        Assert.Equal("Sin medir", context.Page.Points[0].StatusText);
    }

    [Fact]
    public void ChangingTheMethod_UpdatesWhetherEachPointNeedsTheDensity()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        FlowPointViewModel point = context.Page.Points[0];
        Assert.False(point.RequiresDensity);

        // Act
        context.Page.Method = CalibrationMethod.MassVolume;

        // Assert
        Assert.True(point.RequiresDensity);
    }

    // ---------------------------------------------------------------- Restablecer (QA3-003, QA3-004, QA3-006)

    [Fact]
    public async Task ResetLabel_SaysPointOnlyWhenThereAreSeveralPoints()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        Assert.Equal("Restablecer", context.Page.ResetLabel);
        var changed = new List<string?>();
        context.Page.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // Act
        await context.Page.AddPointCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal("Restablecer punto", context.Page.ResetLabel);
        Assert.Contains(nameof(AcquisitionPageViewModel.ResetLabel), changed);
    }

    [Fact]
    public async Task Reset_SinglePointWithMeasuredRows_IsAuditedAndClearsTheManualData()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await context.Page.SetPointAmbientAsync(0, new AmbientReading(19, 48, 655), null);

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert
        await context.PointAudit.Received(1).PointResetAsync(1, 2, false, Arg.Any<CancellationToken>());
        Assert.Equal(string.Empty, context.Page.ReferenceDensityText);
        Assert.Null(context.Page.Points[0].AmbientInitial);
        context.Dialogs.Received(1).Confirm(Arg.Any<string>(), Arg.Is<string>(text => text.Contains("densidad del patrón y ambiente", StringComparison.Ordinal)), "Restablecer", "Cancelar", true);
    }

    [Fact]
    public async Task Reset_PointWithoutMeasuredRows_IsNotAudited()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert
        await context.PointAudit.DidNotReceiveWithAnyArgs().PointResetAsync(default, default, default, default);
    }

    [Fact]
    public async Task ResetAll_AuditsEachPointThatHadMeasuredRows()
    {
        // Arrange: punto 1 con 1 fila medida, punto 2 sin medir.
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);

        // Act
        await context.Page.ResetAllCommand.ExecuteAsync(null);

        // Assert
        await context.PointAudit.Received(1).PointResetAsync(1, 1, true, Arg.Any<CancellationToken>());
        await context.PointAudit.DidNotReceive().PointResetAsync(2, Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reset_DoesNotLeaveStrayAutosavesAfterDeletingTheDraft()
    {
        // Arrange: un único punto medido con densidad; al restablecerlo se borra el borrador.
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Page.ReferenceDensityText = "998,2";
        context.DraftStore.ClearReceivedCalls();

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert: borrar la densidad no vuelve a crear el borrador que se acaba de borrar.
        await context.DraftStore.Received(1).DeleteAsync(Arg.Any<CancellationToken>());
        await context.DraftStore.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }
}
