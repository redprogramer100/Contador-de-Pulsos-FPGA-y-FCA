using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Diálogo «Restaurar copia anterior» de la biblioteca de instrumentos: lista las copias de respaldo con fecha, hora y
/// usuario, muestra un resumen de lo que cambiaría y restaura la elegida tras confirmar y firmar. La restauración se
/// valida, se audita como un cambio normal y avisa al asistente para que recalcule (lo hace
/// <see cref="IInstrumentLibraryService.RestoreAsync"/>). Contrato para el diseñador: <c>docs/plan/configuracion-patrones.md</c> §9.
/// </summary>
public sealed partial class RestoreLibraryBackupViewModel : ObservableObject, IDialogViewModel
{
    /// <summary>Máximo de cambios que se listan en la vista previa.</summary>
    public const int MaxPreviewLines = 40;

    private readonly IInstrumentLibraryService _service;
    private readonly IWindowService _windows;
    private readonly IDialogService _dialogs;
    private readonly ILogger<RestoreLibraryBackupViewModel> _logger;
    private InstrumentLibraryRestorePreview? _preview;

    /// <summary>Copia elegida (al cambiar se calcula su vista previa).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private LibraryBackupItemViewModel? _selectedBackup;

    /// <summary>Resumen de la vista previa («Restaurar esta copia cambiaría 5 datos.»), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _previewSummary;

    /// <summary><c>true</c> mientras se lee la lista, se calcula la vista previa o se restaura.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private bool _isBusy;

    /// <summary>Resultado de la última acción, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _statusText;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="service">Biblioteca (copias, vista previa y restauración).</param>
    /// <param name="windows">Diálogo de firma electrónica.</param>
    /// <param name="dialogs">Confirmación y mensajes.</param>
    /// <param name="logger">Log técnico.</param>
    public RestoreLibraryBackupViewModel(IInstrumentLibraryService service, IWindowService windows, IDialogService dialogs, ILogger<RestoreLibraryBackupViewModel> logger)
    {
        _service = service;
        _windows = windows;
        _dialogs = dialogs;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Copias de respaldo, de la más reciente a la más antigua.</summary>
    public ObservableCollection<LibraryBackupItemViewModel> Backups { get; } = [];

    /// <summary>Qué cambiaría al restaurar la copia elegida (como mucho <see cref="MaxPreviewLines"/> líneas).</summary>
    public ObservableCollection<string> PreviewChanges { get; } = [];

    /// <summary>Por qué no se puede restaurar la copia elegida (vacía si se puede).</summary>
    public ObservableCollection<string> PreviewProblems { get; } = [];

    /// <summary><c>true</c> si ya se leyó la lista y no hay ninguna copia (estado vacío).</summary>
    public bool IsEmpty => IsLoaded && Backups.Count == 0;

    /// <summary><c>true</c> si hay una vista previa que mostrar.</summary>
    public bool HasPreview => _preview is not null;

    /// <summary><c>true</c> si la copia elegida no se puede restaurar.</summary>
    public bool HasPreviewProblems => PreviewProblems.Count > 0;

    /// <summary><c>true</c> después de leer la lista.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Texto de la copia restaurada (después de cerrar con <c>true</c>).</summary>
    public string? RestoredDescription { get; private set; }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            IReadOnlyList<InstrumentLibraryBackupInfo> backups = await _service.ListBackupsAsync().ConfigureAwait(true);
            Backups.Clear();
            foreach (InstrumentLibraryBackupInfo backup in backups)
            {
                Backups.Add(new LibraryBackupItemViewModel(backup));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogListFailed(ex);
            StatusText = "No se pudo leer la carpeta de copias de respaldo.";
        }
        finally
        {
            IsBusy = false;
            IsLoaded = true;
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(IsEmpty));
        }

        SelectedBackup = Backups.FirstOrDefault();
    }

    /// <summary>Calcula la vista previa de la copia elegida (se ejecuta solo al cambiar <see cref="SelectedBackup"/>).</summary>
    /// <returns>Tarea.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadPreviewAsync()
    {
        SetPreview(null);
        if (SelectedBackup is not { } item)
        {
            return;
        }

        IsBusy = true;
        try
        {
            InstrumentLibraryRestorePreview preview = await _service.PreviewRestoreAsync(item.Backup).ConfigureAwait(true);
            if (ReferenceEquals(item, SelectedBackup))
            {
                SetPreview(preview);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPreviewFailed(ex);
            PreviewSummary = InstrumentLibraryErrors.MessageFor(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        if (_preview is not { CanRestore: true } preview || SelectedBackup is not { } item)
        {
            return;
        }

        bool confirmed = _dialogs.Confirm(
            "Restaurar copia anterior",
            string.Create(CultureInfo.CurrentCulture, $"La biblioteca actual se sustituirá por la copia del {item.CreatedText} ({Plural(preview.Changes.Count)}). Antes se guarda una copia de la biblioteca actual, así que se puede volver atrás. ¿Restaurar?"),
            "Restaurar",
            "Cancelar",
            isDestructive: true);
        if (!confirmed)
        {
            return;
        }

        ElectronicSignature? signature = _windows.ShowSignatureDialog(
            InstrumentLibraryService.RestoreMeaning,
            $"Restaurar la copia del {item.CreatedText}: {Plural(preview.Changes.Count)} en la biblioteca de instrumentos.",
            SignatureViewModel.RestoreActionText);
        if (signature is null)
        {
            StatusText = "Restauración cancelada: no se firmó.";
            return;
        }

        InstrumentLibrarySaveResult result;
        IsBusy = true;
        try
        {
            result = await _service.RestoreAsync(item.Backup, signature).ConfigureAwait(true);
        }
        catch (Exception ex) when (InstrumentLibraryErrors.IsExpected(ex))
        {
            LogRestoreFailed(ex);
            _dialogs.ShowMessage("No se pudo restaurar", InstrumentLibraryErrors.MessageFor(ex), DialogKind.Error);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        switch (result.Status)
        {
            case InstrumentLibrarySaveStatus.Saved:
                RestoredDescription = $"Se restauró la copia del {item.CreatedText}.";
                CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));
                break;
            case InstrumentLibrarySaveStatus.NoChanges:
                StatusText = "La biblioteca ya es igual a esta copia: no se cambió nada.";
                break;
            default:
                ReplaceAll(PreviewProblems, result.Problems);
                OnPropertyChanged(nameof(HasPreviewProblems));
                RestoreCommand.NotifyCanExecuteChanged();
                _dialogs.ShowMessage("No se puede restaurar esta copia", "No se restauró porque:\n\n• " + string.Join("\n• ", result.Problems), DialogKind.Warning);
                break;
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(false));

    private bool CanRestore() => !IsBusy && _preview is { CanRestore: true } && SelectedBackup is not null;

    partial void OnSelectedBackupChanged(LibraryBackupItemViewModel? value)
    {
        StatusText = null;
        LoadPreviewCommand.Execute(null);
    }

    private void SetPreview(InstrumentLibraryRestorePreview? preview)
    {
        _preview = preview;
        ReplaceAll(PreviewProblems, preview?.Problems ?? []);
        List<string> lines = (preview?.Changes ?? []).Take(MaxPreviewLines).Select(change => InstrumentLibraryChanges.DescribeForUser(change, CultureInfo.CurrentCulture)).ToList();
        int hidden = (preview?.Changes.Count ?? 0) - lines.Count;
        if (hidden > 0)
        {
            lines.Add(string.Create(CultureInfo.CurrentCulture, $"… y {hidden} cambio(s) más."));
        }

        ReplaceAll(PreviewChanges, lines);
        PreviewSummary = preview switch
        {
            null => null,
            { Problems.Count: > 0 } => "Esta copia no se puede restaurar.",
            { Changes.Count: 0 } => "Esta copia es igual a la biblioteca actual: no hay nada que restaurar.",
            _ => $"Restaurar esta copia supone {Plural(preview.Changes.Count)}:",
        };
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(HasPreviewProblems));
        RestoreCommand.NotifyCanExecuteChanged();
    }

    private static void ReplaceAll(ObservableCollection<string> target, IEnumerable<string> items)
    {
        target.Clear();
        foreach (string item in items)
        {
            target.Add(item);
        }
    }

    private static string Plural(int changes) => changes == 1
        ? "1 cambio"
        : string.Create(CultureInfo.CurrentCulture, $"{changes} cambios");

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer la lista de copias de respaldo de la biblioteca.")]
    private partial void LogListFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo comparar una copia de respaldo de la biblioteca.")]
    private partial void LogPreviewFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo restaurar una copia de respaldo de la biblioteca.")]
    private partial void LogRestoreFailed(Exception exception);
}
