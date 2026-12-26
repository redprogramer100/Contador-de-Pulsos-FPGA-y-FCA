using System.Globalization;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Instruments;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>Pantalla «Configuración de patrones»: lista, copia de trabajo, avisos de cambios, puntos, ajuste y guardado.</summary>
public sealed class InstrumentLibraryViewModelTests : IDisposable
{
    private readonly IInstrumentLibraryService _service = Substitute.For<IInstrumentLibraryService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IWindowService _windows = Substitute.For<IWindowService>();
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero));
    private readonly InstrumentLibraryViewModel _sut;
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private BibliotecaInstrumentos _stored = BibliotecaInstrumentos.PorDefecto();
    private InstrumentLibraryOrigin _origin = InstrumentLibraryOrigin.File;

    public InstrumentLibraryViewModelTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-BO");
        _service.LoadAsync(default).ReturnsForAnyArgs(_ => new InstrumentLibraryLoadResult(
            _stored.Clonar(),
            _origin,
            _origin == InstrumentLibraryOrigin.File ? [] : ["El archivo no tiene el formato de la biblioteca de instrumentos."],
            _origin == InstrumentLibraryOrigin.File ? null : "instrumentos.invalido-20261112-150000-abcdef12.json"));
        _service.Validate(default!).ReturnsForAnyArgs([]);
        _windows.ShowSignatureDialog(default!, default!, default!).ReturnsForAnyArgs(TestSignatures.For(
            new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch), _clock));
        _service.SaveAsync(default!, default!, default).ReturnsForAnyArgs(call =>
        {
            // Al reconfigurar el doble en una prueba, NSubstitute llama a este código con argumentos nulos.
            _stored = call.Arg<BibliotecaInstrumentos?>()?.Clonar() ?? _stored;
            return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Saved, [new InstrumentLibraryChange(InstrumentKind.Standard, "x", "y", "1", "2")], []);
        });
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        _sut = new InstrumentLibraryViewModel(_service, _dialogs, _windows, _clock, NullLogger<InstrumentLibraryViewModel>.Instance);
    }

    public void Dispose()
    {
        _sut.Dispose();
        CultureInfo.CurrentCulture = _previousCulture;
    }

    [Fact]
    public async Task Load_ListsStandardsThenAuxiliariesWithValidity_AndSelectsTheFirst()
    {
        // Act
        await _sut.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(5 + 7, _sut.Instruments.Count);
        Assert.All(_sut.Instruments.Take(5), item => Assert.Equal("Patrones", item.Group));
        InstrumentListItemViewModel expired = Assert.Single(_sut.Instruments, item => item.Code == "FL PR 03");
        Assert.Equal(CertificateValidityStatus.Expired, expired.ValidityStatus);
        Assert.Equal("FL PR 03", _sut.SelectedInstrument?.Code);
        StandardEditorViewModel editor = Assert.IsType<StandardEditorViewModel>(_sut.Editor);
        Assert.False(editor.IsDirty);
        Assert.False(_sut.SaveCommand.CanExecute(null));
        Assert.NotNull(_sut.ValidityWarningText);
    }

    [Fact]
    public async Task Edit_MarksUnsavedChanges_AndEnablesSaveAndDiscard()
    {
        await _sut.LoadCommand.ExecuteAsync(null);

        _sut.Editor!.Description = "Otra descripción";

        Assert.True(_sut.HasUnsavedChanges);
        Assert.True(_sut.SaveCommand.CanExecute(null));
        Assert.True(_sut.DiscardCommand.CanExecute(null));
    }

    [Fact]
    public async Task SelectAnother_WithUnsavedChangesAndUserKeepsEditing_StaysOnTheSameInstrument()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        InstrumentEditorViewModel editor = _sut.Editor!;
        editor.Description = "cambio";
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        // Act
        _sut.SelectedInstrument = _sut.Instruments[3];

        // Assert
        Assert.Equal("FL PR 03", _sut.SelectedInstrument?.Code);
        Assert.Same(editor, _sut.Editor);
        _dialogs.Received(1).Confirm("Cambios sin guardar", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), true);
    }

    [Fact]
    public async Task SelectAnother_WithUnsavedChangesAndUserDiscards_OpensTheOtherInstrument()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";

        _sut.SelectedInstrument = _sut.Instruments[2];

        Assert.Equal("FL PR 02", _sut.Editor?.OriginalCode);
        Assert.False(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task Save_ValidEdit_SavesTheWholeLibraryWithTheChangeAndReloads()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL PR 02");
        var editor = (StandardEditorViewModel)_sut.Editor!;
        editor.MeterFactorUncertaintyText = "0,0007";
        editor.SelectedFlowSource = editor.FlowSourceOptions[1];

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        await _service.Received(1).SaveAsync(
            Arg.Is<BibliotecaInstrumentos>(library => library.Patrones.Count == 5
                && library.BuscarPatron("FL PR 02")!.IncertidumbreMF == 0.0007
                && library.BuscarPatron("FL PR 02")!.CaudalEvaluacion == CaudalEvaluacionMF.CaudalIbp),
            Arg.Any<ElectronicSignature>(),
            Arg.Any<CancellationToken>());
        Assert.Equal("FL PR 02", _sut.SelectedInstrument?.Code);
        Assert.False(_sut.HasUnsavedChanges);
        Assert.Contains("auditoría", _sut.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_InvalidFields_ShowsProblemsInSpanishAndDoesNotCallTheService()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        var editor = (StandardEditorViewModel)_sut.Editor!;
        editor.B3Text = "abc";
        editor.ValidityYearsText = "dos";

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        await _service.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
        Assert.True(_sut.HasValidationProblems);
        Assert.Contains(_sut.ValidationProblems, problem => problem.Contains("b0, b1, b2 y b3", StringComparison.Ordinal));
        Assert.Contains(_sut.ValidationProblems, problem => problem.Contains("vigencia", StringComparison.Ordinal));
        Assert.True(editor.B3Invalid);
        _dialogs.Received(1).ShowMessage("Revisa los datos", Arg.Any<string>(), DialogKind.Warning);
    }

    [Fact]
    public async Task Save_RejectedByTheService_ShowsItsProblems()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Code = "FL PR 02";
        _service.SaveAsync(default!, default!, default).ReturnsForAnyArgs(new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Rejected, [], ["El código «FL PR 02» está repetido."]));

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal("El código «FL PR 02» está repetido.", Assert.Single(_sut.ValidationProblems));
        Assert.True(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task Save_DiskError_ShowsFriendlyMessageWithoutPaths()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";
        _service.SaveAsync(default!, default!, default).ReturnsForAnyArgs(Task.FromException<InstrumentLibrarySaveResult>(new IOException(@"C:\datos\instrumentos.json bloqueado")));

        await _sut.SaveCommand.ExecuteAsync(null);

        _dialogs.Received(1).ShowMessage("No se pudo guardar", Arg.Is<string>(text => !text.Contains(@"C:\", StringComparison.Ordinal)), DialogKind.Error);
        Assert.True(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task Discard_AfterConfirmation_RestoresTheSavedValues()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";

        _sut.DiscardCommand.Execute(null);

        Assert.Equal("Medidor másico tipo Coriolis (modo masa)", _sut.Editor!.Description);
        Assert.False(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task ConfirmClose_OnlyAsksWhenThereAreUnsavedChanges()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        Assert.True(_sut.ConfirmClose());
        _dialogs.DidNotReceiveWithAnyArgs().Confirm(default!, default!, default!, default!, default);

        _sut.Editor!.Description = "cambio";
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        Assert.False(_sut.ConfirmClose());
    }

    [Fact]
    public async Task AddStandard_ThenSave_AddsANewStandardToTheLibrary()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);

        // Act
        _sut.AddStandardCommand.Execute(null);
        var editor = (StandardEditorViewModel)_sut.Editor!;
        editor.Code = "FL PT 09";
        editor.Description = "Patrón de prueba";
        editor.MeterFactorUncertaintyText = "0,0005";
        editor.DensityUncertaintyText = "0";
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        Assert.True(editor.IsNew);
        await _service.Received(1).SaveAsync(Arg.Is<BibliotecaInstrumentos>(library => library.Patrones.Count == 6 && library.BuscarPatron("FL PT 09") != null), Arg.Any<ElectronicSignature>(), Arg.Any<CancellationToken>());
        Assert.Equal("FL PT 09", _sut.SelectedInstrument?.Code);
    }

    [Fact]
    public async Task DeleteInstrument_AfterConfirmation_SavesTheLibraryWithoutIt()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL PT 01");

        await _sut.DeleteInstrumentCommand.ExecuteAsync(null);

        await _service.Received(1).SaveAsync(Arg.Is<BibliotecaInstrumentos>(library => library.BuscarPatron("FL PT 01") == null && library.Patrones.Count == 4), Arg.Any<ElectronicSignature>(), Arg.Any<CancellationToken>());
        Assert.DoesNotContain(_sut.Instruments, item => item.Code == "FL PT 01");
    }

    [Fact]
    public async Task Points_AddDuplicateDelete_EditTheWorkingCopy()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        var editor = (StandardEditorViewModel)_sut.Editor!;

        // Act
        editor.AddPointCommand.Execute(null);
        editor.Points[0].FlowText = "500";
        editor.Points[0].MeterFactorText = "0,9991";
        editor.DuplicatePointCommand.Execute(null);
        editor.Points[1].FlowText = "1000";
        editor.AddPointCommand.Execute(null);
        editor.DeletePointCommand.Execute(null);

        // Assert
        Assert.Equal(2, editor.Points.Count);
        Assert.Equal("0,9991", editor.Points[1].MeterFactorText);
        Assert.Same(editor.Points[1], editor.SelectedPoint);
        Assert.True(editor.IsDirty);
        Assert.Equal("2 puntos", editor.PointsSummary);
    }

    [Fact]
    public async Task FitPolynomial_ShowsPreview_AndAppliesCoefficientsOnlyAfterConfirmation()
    {
        // Arrange: puntos sobre MFp(Q) del FL PR 02 de la planilla.
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL PR 02");
        var editor = (StandardEditorViewModel)_sut.Editor!;
        string originalB3 = editor.B3Text;
        double[] coefficients = [0.9949296817534797, -3.2346458321215113e-06, 2.4121420811479365e-09, -6.207219107767528e-13];
        foreach (double flow in new double[] { 150, 400, 700, 1000, 1300, 1600 })
        {
            editor.AddPointCommand.Execute(null);
            editor.SelectedPoint!.FlowText = flow.ToString(CultureInfo.InvariantCulture);
            editor.SelectedPoint.MeterFactorText = (coefficients[0] + (coefficients[1] * flow) + (coefficients[2] * flow * flow) + (coefficients[3] * flow * flow * flow)).ToString("R", CultureInfo.InvariantCulture);
        }

        // Act 1: ajustar muestra la vista previa sin tocar b0..b3.
        editor.FitPolynomialCommand.Execute(null);

        // Assert 1
        Assert.True(editor.HasFitPreview, editor.FitErrorText);
        Assert.Equal(originalB3, editor.B3Text);
        Assert.Equal(6, editor.FitPreview!.Residuals.Count);
        Assert.Equal("1,00000000", editor.FitPreview.RSquaredText);

        // Act 2: el usuario cancela la confirmación.
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        editor.ApplyFitCommand.Execute(null);
        Assert.Equal(originalB3, editor.B3Text);

        // Act 3: el usuario confirma.
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        editor.ApplyFitCommand.Execute(null);

        // Assert 3
        Assert.False(editor.HasFitPreview);
        Assert.True(double.TryParse(editor.B3Text, NumberStyles.Float, CultureInfo.GetCultureInfo("es-BO"), out double b3));
        Assert.Equal(coefficients[3], b3, 1e-18);
    }

    [Fact]
    public async Task FitPolynomial_TooFewPoints_ExplainsWhy()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        var editor = (StandardEditorViewModel)_sut.Editor!;
        foreach (string flow in new[] { "100", "200", "300" })
        {
            editor.AddPointCommand.Execute(null);
            editor.SelectedPoint!.FlowText = flow;
            editor.SelectedPoint.MeterFactorText = "0,999";
        }

        editor.FitPolynomialCommand.Execute(null);

        Assert.False(editor.HasFitPreview);
        Assert.Contains("al menos 4 caudales distintos", editor.FitErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuxiliaryEditor_ShowsCorrectionLineAndEditsPoints()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);

        // Act
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL EA 01");

        // Assert
        AuxiliaryEditorViewModel editor = Assert.IsType<AuxiliaryEditorViewModel>(_sut.Editor);
        Assert.Equal(8, editor.Points.Count);
        Assert.StartsWith("Lectura corregida = ", editor.CorrectionLineText, StringComparison.Ordinal);
        Assert.Equal(CertificateValidityStatus.Valid, editor.ValidityStatus);

        editor.Points[0].CorrectionText = "x";
        Assert.True(editor.Points[0].CorrectionInvalid);
        Assert.Contains(editor.Validate(), problem => problem.StartsWith("Punto 1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2026-11-20", CertificateValidityStatus.ExpiresSoon)]
    [InlineData("2025-11-01", CertificateValidityStatus.Expired)]
    public async Task EditorValidity_FollowsTheTypedDateAndYears(string date, CertificateValidityStatus expected)
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        InstrumentEditorViewModel editor = _sut.Editor!;

        editor.ValidityYearsText = "1";
        editor.CalibrationDate = DateTime.Parse(date, CultureInfo.InvariantCulture).AddYears(-1);

        Assert.Equal(expected, editor.ValidityStatus);
    }

    [Fact]
    public async Task Save_AsksForTheSignatureWithASummaryOfTheChanges()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "Descripción nueva";

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        _windows.Received(1).ShowSignatureDialog(
            InstrumentLibraryService.SaveMeaning,
            Arg.Is<string>(text => text.Contains("1 cambio", StringComparison.Ordinal) && text.Contains("Descripción nueva", StringComparison.Ordinal)),
            ElectronicaLab.Desktop.ViewModels.SignatureViewModel.SaveActionText);
        Assert.Contains("firmado", _sut.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_SignatureCancelled_DoesNotSaveAndKeepsTheChanges()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";
        _windows.ShowSignatureDialog(default!, default!, default!).ReturnsForAnyArgs((ElectronicSignature?)null);

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        await _service.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
        Assert.True(_sut.HasUnsavedChanges);
        Assert.Contains("firma se canceló", _sut.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_EditedBackToTheSavedValue_ReportsNoChangesWithoutAskingForTheSignature()
    {
        // Arrange: el campo cambia y vuelve a su valor; si la copia queda marcada, no hay cambios reales (QA2-006).
        await _sut.LoadCommand.ExecuteAsync(null);
        string original = _sut.Editor!.Description;
        _sut.Editor.Description = "cambio";
        _sut.Editor.Description = original;

        // Act
        if (_sut.SaveCommand.CanExecute(null))
        {
            await _sut.SaveCommand.ExecuteAsync(null);
        }

        // Assert
        _windows.DidNotReceiveWithAnyArgs().ShowSignatureDialog(default!, default!, default!);
        await _service.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
        Assert.False(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task Save_AuditFailed_ShowsTheAuditMessageAndKeepsTheChanges()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";
        _service.SaveAsync(default!, default!, default).ReturnsForAnyArgs(Task.FromException<InstrumentLibrarySaveResult>(new InstrumentLibraryAuditException(reverted: true, innerException: null)));

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        _dialogs.Received(1).ShowMessage("No se pudo guardar", InstrumentLibraryAuditException.RevertedMessage, DialogKind.Error);
        Assert.True(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task Save_StorageError_ShowsTheMessageWrittenForTheUser()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";
        _service.SaveAsync(default!, default!, default).ReturnsForAnyArgs(Task.FromException<InstrumentLibrarySaveResult>(new InstrumentLibraryStorageException("No se pudo hacer la copia de respaldo.")));

        await _sut.SaveCommand.ExecuteAsync(null);

        _dialogs.Received(1).ShowMessage("No se pudo guardar", "No se pudo hacer la copia de respaldo.", DialogKind.Error);
    }

    [Fact]
    public async Task Load_InvalidFile_WarnsOnceWithAModalMessageAndInTheHeader()
    {
        // Arrange
        _origin = InstrumentLibraryOrigin.DefaultsBecauseInvalid;

        // Act: dos cargas con el mismo aviso.
        await _sut.LoadCommand.ExecuteAsync(null);
        await _sut.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.True(_sut.IsUsingDefaultsBecauseInvalid);
        Assert.Contains("instrumentos.invalido-20261112-150000-abcdef12.json", _sut.LibraryWarningText, StringComparison.Ordinal);
        Assert.StartsWith("instrumentos.json no es válido", _sut.ValidityWarningText, StringComparison.Ordinal);
        _dialogs.Received(1).ShowMessage("La biblioteca de instrumentos no es válida", Arg.Any<string>(), DialogKind.Warning);
    }

    [Fact]
    public async Task Save_OverAnInvalidFile_AsksToSignTheReplacementOfTheFile()
    {
        // Arrange: se muestra la biblioteca de fábrica porque el archivo no era válido.
        _origin = InstrumentLibraryOrigin.DefaultsBecauseInvalid;
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "Revisado";

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        _windows.Received(1).ShowSignatureDialog(InstrumentLibraryService.SaveMeaning, Arg.Is<string>(text => text.Contains("no válido", StringComparison.Ordinal)), ElectronicaLab.Desktop.ViewModels.SignatureViewModel.SaveActionText);
    }

    [Fact]
    public async Task RestoreBackup_Restored_ReloadsTheLibrary()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        _windows.ShowRestoreLibraryBackupDialog().Returns(true);
        _stored.Patrones[0].Descripcion = "Restaurada";

        // Act
        await _sut.RestoreBackupCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal("Restaurada", _sut.Editor!.Description);
        Assert.Contains("restauró", _sut.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreBackup_WithUnsavedChangesAndUserKeepsEditing_DoesNotOpenTheDialog()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        _sut.Editor!.Description = "cambio";
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        await _sut.RestoreBackupCommand.ExecuteAsync(null);

        _windows.DidNotReceive().ShowRestoreLibraryBackupDialog();
    }

    [Fact]
    public async Task AddStandard_UsesTheStandardFlowByDefault()
    {
        await _sut.LoadCommand.ExecuteAsync(null);

        _sut.AddStandardCommand.Execute(null);

        var editor = (StandardEditorViewModel)_sut.Editor!;
        Assert.Equal(CaudalEvaluacionMF.CaudalPatron, editor.SelectedFlowSource!.Value);
    }


    [Fact]
    public async Task Save_WhenTheListDropsItsSelectionOnReload_DoesNotAskToDiscardAndReselectsTheSavedInstrument()
    {
        // Arrange: la lista de la vista pone la selección en null al vaciarse; el usuario respondería «Seguir editando».
        await _sut.LoadCommand.ExecuteAsync(null);
        SimulateListBoxSelectionBinding();
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL PR 02");
        _sut.Editor!.Description = "Descripción nueva";
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        // Act
        await _sut.SaveCommand.ExecuteAsync(null);

        // Assert
        _dialogs.DidNotReceive().Confirm("Cambios sin guardar", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        Assert.Equal("FL PR 02", _sut.SelectedInstrument?.Code);
        Assert.Contains(_sut.SelectedInstrument, _sut.Instruments);
        Assert.Equal("Descripción nueva", _sut.Editor?.Description);
        Assert.False(_sut.HasUnsavedChanges);
        Assert.Contains("firmado", _sut.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteInstrument_WhenTheListDropsItsSelectionOnReload_DoesNotAskToDiscard()
    {
        // Arrange
        await _sut.LoadCommand.ExecuteAsync(null);
        SimulateListBoxSelectionBinding();
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL PT 01");
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        _dialogs.Confirm("Eliminar instrumento", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);

        // Act
        await _sut.DeleteInstrumentCommand.ExecuteAsync(null);

        // Assert
        _dialogs.DidNotReceive().Confirm("Cambios sin guardar", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        Assert.DoesNotContain(_sut.Instruments, item => item.Code == "FL PT 01");
        Assert.Contains(_sut.SelectedInstrument, _sut.Instruments);
        Assert.False(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task RestoreBackup_AfterDiscardingChanges_AsksOnlyOnceAndReselectsTheInstrument()
    {
        // Arrange: la única pregunta legítima es la de antes de abrir el diálogo de copias.
        await _sut.LoadCommand.ExecuteAsync(null);
        SimulateListBoxSelectionBinding();
        _sut.SelectedInstrument = _sut.Instruments.Single(item => item.Code == "FL PR 02");
        _sut.Editor!.Description = "cambio";
        _windows.ShowRestoreLibraryBackupDialog().Returns(true);

        // Act
        await _sut.RestoreBackupCommand.ExecuteAsync(null);

        // Assert
        _dialogs.Received(1).Confirm("Cambios sin guardar", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        Assert.Equal("FL PR 02", _sut.SelectedInstrument?.Code);
        Assert.Contains(_sut.SelectedInstrument, _sut.Instruments);
        Assert.False(_sut.HasUnsavedChanges);
    }

    [Fact]
    public async Task SelectAnother_AfterASaveWithNewUnsavedChanges_StillAsksBeforeLeaving()
    {
        // Arrange: tras guardar (y recargar) el usuario vuelve a editar y elige otro instrumento.
        await _sut.LoadCommand.ExecuteAsync(null);
        SimulateListBoxSelectionBinding();
        _sut.Editor!.Description = "primer cambio";
        await _sut.SaveCommand.ExecuteAsync(null);
        InstrumentEditorViewModel editor = _sut.Editor!;
        editor.Description = "segundo cambio";
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        // Act
        _sut.SelectedInstrument = _sut.Instruments[3];

        // Assert
        _dialogs.Received(1).Confirm("Cambios sin guardar", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), true);
        Assert.Same(editor, _sut.Editor);
        Assert.True(_sut.HasUnsavedChanges);
    }

    /// <summary>
    /// Imita el <c>ListBox</c> enlazado con <c>SelectedItem="{Binding SelectedInstrument, Mode=TwoWay}"</c>: si el elemento
    /// elegido sale de la colección (p. ej. al vaciarla en una recarga), la lista escribe <c>null</c> en la propiedad.
    /// </summary>
    private void SimulateListBoxSelectionBinding()
    {
        _sut.Instruments.CollectionChanged += (_, _) =>
        {
            if (_sut.SelectedInstrument is { } selected && !_sut.Instruments.Contains(selected))
            {
                _sut.SelectedInstrument = null;
            }
        };
    }

    [Fact]
    public void EditorNumber_AcceptsCommaPointSignAndExponent_RejectsThousands()
    {
        Assert.True(EditorNumber.TryParse("-4,85561906971104E-07", out double small));
        Assert.Equal(-4.85561906971104e-07, small);
        Assert.True(EditorNumber.TryParse("0.9991", out double factor));
        Assert.Equal(0.9991, factor);
        Assert.False(EditorNumber.TryParse("1.000,5", out _));
        Assert.False(EditorNumber.TryParse("abc", out _));
        Assert.Equal(-9.01887014822592e-14, double.Parse(EditorNumber.Format(-9.01887014822592e-14).Replace(',', '.'), CultureInfo.InvariantCulture));
    }
}
