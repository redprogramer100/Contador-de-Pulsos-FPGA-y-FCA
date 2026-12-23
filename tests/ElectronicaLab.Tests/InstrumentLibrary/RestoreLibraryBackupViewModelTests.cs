using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Instruments;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>Diálogo «Restaurar copia anterior»: lista, vista previa, confirmación, firma y restauración.</summary>
public sealed class RestoreLibraryBackupViewModelTests : IDisposable
{
    private static readonly InstrumentLibraryBackupInfo _newest = new("instrumentos-20261112-150000-000.json", new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero), "ana", 20_480);
    private static readonly InstrumentLibraryBackupInfo _oldest = new("instrumentos-20261101-080000-000.json", new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), null, 19_000);
    private static readonly ElectronicSignature _signature = new(Guid.NewGuid(), "ana", DateTimeOffset.UnixEpoch, InstrumentLibraryService.RestoreMeaning, "volver al certificado anterior");

    private readonly IInstrumentLibraryService _service = Substitute.For<IInstrumentLibraryService>();
    private readonly IWindowService _windows = Substitute.For<IWindowService>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly RestoreLibraryBackupViewModel _sut;
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private bool? _closedWith;

    public RestoreLibraryBackupViewModelTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-BO");
        _service.ListBackupsAsync(default).ReturnsForAnyArgs([_newest, _oldest]);
        _service.PreviewRestoreAsync(default!, default).ReturnsForAnyArgs(call => new InstrumentLibraryRestorePreview(
            call.Arg<InstrumentLibraryBackupInfo>(),
            [new InstrumentLibraryChange(InstrumentKind.Standard, "FL PR 02", "U MF", "0.0007", "0.0006955")],
            [],
            []));
        _service.RestoreAsync(default!, default!, default).ReturnsForAnyArgs(new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Saved, [], []));
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        _windows.ShowSignatureDialog(default!, default!, default!).ReturnsForAnyArgs(_signature);
        _sut = new RestoreLibraryBackupViewModel(_service, _windows, _dialogs, NullLogger<RestoreLibraryBackupViewModel>.Instance);
        _sut.CloseRequested += (_, e) => _closedWith = e.Result;
    }

    public void Dispose() => CultureInfo.CurrentCulture = _previousCulture;

    [Fact]
    public async Task Load_ListsTheBackupsWithUserAndSelectsTheNewestWithItsPreview()
    {
        // Act
        await LoadAsync();

        // Assert
        Assert.Equal(2, _sut.Backups.Count);
        Assert.Equal("Sustituida al guardar «ana»", _sut.Backups[0].ReplacedByText);
        Assert.Equal("Usuario desconocido", _sut.Backups[1].ReplacedByText);
        Assert.Equal("20,0 KB", _sut.Backups[0].SizeText);
        Assert.Same(_newest, _sut.SelectedBackup!.Backup);
        Assert.True(_sut.HasPreview);
        Assert.Equal("Restaurar esta copia supone 1 cambio:", _sut.PreviewSummary);
        // QA2-017: los números del resumen van con la cultura actual (coma decimal), no con el formato de la auditoría.
        Assert.Equal("Patrón «FL PR 02» · U MF: 0,0007 → 0,0006955", Assert.Single(_sut.PreviewChanges));
        Assert.True(_sut.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Load_NoBackups_ShowsTheEmptyState()
    {
        _service.ListBackupsAsync(default).ReturnsForAnyArgs([]);

        await LoadAsync();

        Assert.True(_sut.IsEmpty);
        Assert.False(_sut.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Preview_BackupThatCannotBeRestored_DisablesRestoreAndShowsWhy()
    {
        _service.PreviewRestoreAsync(default!, default).ReturnsForAnyArgs(call => new InstrumentLibraryRestorePreview(
            call.Arg<InstrumentLibraryBackupInfo>(), [], ["La copia no es válida: JSON roto"], []));

        await LoadAsync();

        Assert.True(_sut.HasPreviewProblems);
        Assert.Equal("Esta copia no se puede restaurar.", _sut.PreviewSummary);
        Assert.False(_sut.RestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Restore_ConfirmedAndSigned_RestoresTheSelectedBackupAndCloses()
    {
        // Arrange
        await LoadAsync();
        _sut.SelectedBackup = _sut.Backups[1];
        await _sut.LoadPreviewCommand.ExecutionTask!;

        // Act
        await _sut.RestoreCommand.ExecuteAsync(null);

        // Assert
        _dialogs.Received(1).Confirm("Restaurar copia anterior", Arg.Any<string>(), "Restaurar", "Cancelar", true);
        _windows.Received(1).ShowSignatureDialog(InstrumentLibraryService.RestoreMeaning, Arg.Is<string>(text => text.Contains("1 cambio", StringComparison.Ordinal)), ElectronicaLab.Desktop.ViewModels.SignatureViewModel.RestoreActionText);
        await _service.Received(1).RestoreAsync(_oldest, _signature, Arg.Any<CancellationToken>());
        Assert.True(_closedWith);
        Assert.NotNull(_sut.RestoredDescription);
    }

    [Fact]
    public async Task Restore_UserDoesNotConfirm_DoesNotAskForTheSignatureNorRestore()
    {
        await LoadAsync();
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        await _sut.RestoreCommand.ExecuteAsync(null);

        _windows.DidNotReceiveWithAnyArgs().ShowSignatureDialog(default!, default!, default!);
        await _service.DidNotReceiveWithAnyArgs().RestoreAsync(default!, default!, default);
        Assert.Null(_closedWith);
    }

    [Fact]
    public async Task Restore_SignatureCancelled_DoesNotRestore()
    {
        await LoadAsync();
        _windows.ShowSignatureDialog(default!, default!, default!).ReturnsForAnyArgs((ElectronicSignature?)null);

        await _sut.RestoreCommand.ExecuteAsync(null);

        await _service.DidNotReceiveWithAnyArgs().RestoreAsync(default!, default!, default);
        Assert.Contains("no se firmó", _sut.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restore_RejectedByValidation_ShowsTheProblemsAndStaysOpen()
    {
        await LoadAsync();
        _service.RestoreAsync(default!, default!, default).ReturnsForAnyArgs(new InstrumentLibrarySaveResult(
            InstrumentLibrarySaveStatus.Rejected, [], ["Patrón «FL PR 02»: la vigencia debe estar entre 1 y 10 años."]));

        await _sut.RestoreCommand.ExecuteAsync(null);

        Assert.Null(_closedWith);
        Assert.True(_sut.HasPreviewProblems);
        _dialogs.Received(1).ShowMessage("No se puede restaurar esta copia", Arg.Any<string>(), DialogKind.Warning);
    }

    [Fact]
    public async Task Restore_AuditFailed_ShowsTheMessageAndStaysOpen()
    {
        await LoadAsync();
        _service.RestoreAsync(default!, default!, default).ReturnsForAnyArgs(
            Task.FromException<InstrumentLibrarySaveResult>(new InstrumentLibraryAuditException(reverted: true, innerException: null)));

        await _sut.RestoreCommand.ExecuteAsync(null);

        Assert.Null(_closedWith);
        _dialogs.Received(1).ShowMessage("No se pudo restaurar", InstrumentLibraryAuditException.RevertedMessage, DialogKind.Error);
    }

    [Fact]
    public async Task Restore_BackupDeletedMeanwhile_ExplainsIt()
    {
        await LoadAsync();
        _service.RestoreAsync(default!, default!, default).ReturnsForAnyArgs(
            Task.FromException<InstrumentLibrarySaveResult>(new FileNotFoundException("La copia de respaldo ya no existe.")));

        await _sut.RestoreCommand.ExecuteAsync(null);

        _dialogs.Received(1).ShowMessage("No se pudo restaurar", Arg.Is<string>(text => text.Contains("ya no existe", StringComparison.Ordinal)), DialogKind.Error);
    }

    private async Task LoadAsync()
    {
        await _sut.LoadCommand.ExecuteAsync(null);
        if (_sut.LoadPreviewCommand.ExecutionTask is { } preview)
        {
            await preview;
        }
    }
}
