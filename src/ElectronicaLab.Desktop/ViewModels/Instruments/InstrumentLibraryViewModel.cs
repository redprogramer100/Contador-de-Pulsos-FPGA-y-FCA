using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Pantalla «Configuración de patrones»: lista de patrones e instrumentos auxiliares con su vigencia y, a la derecha, una
/// copia de trabajo del instrumento elegido. Nada se guarda hasta «Guardar»; al cambiar de instrumento, descartar o cerrar
/// con cambios pendientes se pide confirmación. Cada guardado (y cada borrado o restauración) se valida, se firma con la
/// contraseña del usuario, se audita y avisa al asistente para que recalcule. Si <c>instrumentos.json</c> no era válido se
/// avisa de forma visible. Contrato para el diseñador: <c>docs/plan/configuracion-patrones.md</c>.
/// </summary>
public sealed partial class InstrumentLibraryViewModel : ObservableObject, IDialogViewModel, IDisposable
{
    private const string DefaultAuxiliaryOrigin = "IBMETRO, Bolivia";
    private const int MaxChangesInSignatureSummary = 3;

    private readonly IInstrumentLibraryService _service;
    private readonly IDialogService _dialogs;
    private readonly IWindowService _windows;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<InstrumentLibraryViewModel> _logger;
    private InstrumentLibraryLoadResult? _loaded;
    private BibliotecaInstrumentos? _saved;
    private InstrumentListItemViewModel? _selectedInstrument;
    private string? _shownWarning;

    /// <summary>
    /// <c>true</c> mientras <see cref="ReloadAsync"/> reconstruye la lista. Al vaciarla, la lista de la vista empuja
    /// <c>SelectedInstrument = null</c>; ese cambio no lo pide el usuario y no debe preguntar por cambios sin guardar.
    /// </summary>
    private bool _isReloading;

    /// <summary>Copia de trabajo del instrumento elegido (o nuevo), o <c>null</c> si no hay ninguno.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditor), nameof(HasUnsavedChanges))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand), nameof(DeleteInstrumentCommand))]
    private InstrumentEditorViewModel? _editor;

    /// <summary><c>true</c> mientras se carga o se guarda.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand), nameof(DeleteInstrumentCommand), nameof(AddStandardCommand), nameof(AddAuxiliaryCommand), nameof(RestoreBackupCommand))]
    private bool _isBusy;

    /// <summary>Resultado de la última acción («Guardado: 3 cambios…»), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _statusText;

    /// <summary>Crea la pantalla.</summary>
    /// <param name="service">Biblioteca (cargar, validar, guardar, restaurar y auditar).</param>
    /// <param name="dialogs">Confirmaciones y mensajes.</param>
    /// <param name="windows">Diálogos de firma electrónica y de restaurar copia.</param>
    /// <param name="timeProvider">Fecha de hoy (vigencias).</param>
    /// <param name="logger">Log técnico.</param>
    public InstrumentLibraryViewModel(
        IInstrumentLibraryService service,
        IDialogService dialogs,
        IWindowService windows,
        TimeProvider timeProvider,
        ILogger<InstrumentLibraryViewModel> logger)
    {
        _service = service;
        _dialogs = dialogs;
        _windows = windows;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Patrones primero y después instrumentos auxiliares (agrupables por <see cref="InstrumentListItemViewModel.Group"/>).</summary>
    public ObservableCollection<InstrumentListItemViewModel> Instruments { get; } = [];

    /// <summary>Problemas que impidieron guardar (vacía si no hay).</summary>
    public ObservableCollection<string> ValidationProblems { get; } = [];

    /// <summary>
    /// Instrumento elegido. Si hay cambios sin guardar se pregunta antes de cambiar; si el usuario sigue editando, la
    /// selección no cambia.
    /// </summary>
    public InstrumentListItemViewModel? SelectedInstrument
    {
        get => _selectedInstrument;
        set => TrySelect(value);
    }

    /// <summary><c>true</c> si hay un instrumento en edición.</summary>
    public bool HasEditor => Editor is not null;

    /// <summary><c>true</c> si la copia de trabajo tiene cambios sin guardar.</summary>
    public bool HasUnsavedChanges => Editor?.IsDirty == true;

    /// <summary><c>true</c> si hay problemas que mostrar.</summary>
    public bool HasValidationProblems => ValidationProblems.Count > 0;

    /// <summary>
    /// Aviso completo si <c>instrumentos.json</c> no era válido (se usa la biblioteca de fábrica) o se corrigieron datos
    /// dañados al leerlo (QA2-001, QA2-003); <c>null</c> si no hay nada que avisar. Al cargar se muestra además en un
    /// mensaje modal.
    /// </summary>
    public string? LibraryWarningText => _loaded?.WarningText;

    /// <summary><c>true</c> si hay <see cref="LibraryWarningText"/>.</summary>
    public bool HasLibraryWarning => _loaded?.HasWarning == true;

    /// <summary><c>true</c> si se está mostrando la biblioteca de fábrica porque el archivo no era válido.</summary>
    public bool IsUsingDefaultsBecauseInvalid => _loaded?.UsedDefaultsBecauseInvalid == true;

    /// <summary>
    /// Avisos de la cabecera en una línea: el aviso corto de archivo no válido (si lo hay) y los certificados vencidos o por
    /// vencer; <c>null</c> si no hay nada que avisar.
    /// </summary>
    public string? ValidityWarningText
    {
        get
        {
            int expired = Instruments.Count(item => item.ValidityStatus == CertificateValidityStatus.Expired);
            int soon = Instruments.Count(item => item.ValidityStatus == CertificateValidityStatus.ExpiresSoon);
            string? validity = (expired, soon) switch
            {
                (0, 0) => null,
                _ => string.Create(CultureInfo.CurrentCulture, $"Certificados vencidos: {expired}. Vencen en menos de {CertificateValidity.ExpiresSoonDays} días: {soon}."),
            };
            string? file = _loaded?.ShortWarningText;
            return file is null ? validity : validity is null ? file : file + " " + validity;
        }
    }

    /// <summary>
    /// Pregunta si se puede cerrar la ventana (la llama <c>WindowService</c> al cerrarla). Con cambios sin guardar pide
    /// confirmación.
    /// </summary>
    /// <returns><c>true</c> si se puede cerrar.</returns>
    public bool ConfirmClose() => !HasUnsavedChanges || _dialogs.Confirm(
        "Cambios sin guardar",
        "Hay cambios sin guardar en «" + DisplayName(Editor) + "». Si cierras ahora se perderán. ¿Cerrar sin guardar?",
        "Cerrar sin guardar",
        "Seguir editando",
        isDestructive: true);

    /// <inheritdoc />
    public void Dispose() => Editor = null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        await ReloadAsync(_selectedInstrument?.Kind, _selectedInstrument?.Code).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (Editor is not { } editor || _saved is null)
        {
            return;
        }

        IReadOnlyList<string> problems = editor.Validate();
        if (problems.Count > 0)
        {
            ShowProblems(problems);
            return;
        }

        BibliotecaInstrumentos library = _saved.Clonar();
        editor.ApplyTo(library);
        InstrumentLibrarySaveResult? result = await SignAndSaveAsync(library).ConfigureAwait(true);
        if (result is null)
        {
            return;
        }

        switch (result.Status)
        {
            case InstrumentLibrarySaveStatus.Rejected:
                ShowProblems(result.Problems);
                break;
            case InstrumentLibrarySaveStatus.NoChanges:
                editor.MarkClean();
                ClearProblems();
                StatusText = "No había cambios que guardar.";
                break;
            default:
                // Ya está guardado: la copia de trabajo deja de tener cambios pendientes antes de recargar.
                editor.MarkClean();
                await ReloadAsync(editor.Kind, editor.Code.Trim()).ConfigureAwait(true);
                StatusText = result.Changes.Count == 1
                    ? "Guardado y firmado. Se registró 1 cambio en la auditoría y el asistente recalculará con los datos nuevos."
                    : string.Create(CultureInfo.CurrentCulture, $"Guardado y firmado. Se registraron {result.Changes.Count} cambios en la auditoría y el asistente recalculará con los datos nuevos.");
                break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private void Discard()
    {
        if (!_dialogs.Confirm("Descartar cambios", "Se perderán los cambios sin guardar de «" + DisplayName(Editor) + "». ¿Descartarlos?", "Descartar", "Seguir editando", isDestructive: true))
        {
            return;
        }

        ClearProblems();
        if (Editor?.IsNew == true || _selectedInstrument is null)
        {
            SelectFirst();
        }
        else
        {
            Editor = CreateEditor(_selectedInstrument);
        }

        StatusText = "Cambios descartados.";
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddStandard()
    {
        if (!ConfirmLeaveEditor())
        {
            return;
        }

        var standard = new PatronFlujo
        {
            EsMasico = false,
            Unidad = "L",
            FechaCalibracion = Today,
            VigenciaAnios = 1,
            Coeficientes = [1.0, 0.0, 0.0, 0.0],

            // Planilla, celda B26: MFp se evalúa con el caudal del patrón (dato confirmado por el usuario).
            CaudalEvaluacion = CaudalEvaluacionMF.CaudalPatron,
        };
        StartNew(new StandardEditorViewModel(standard, isNew: true, _dialogs, _timeProvider));
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddAuxiliary()
    {
        if (!ConfirmLeaveEditor())
        {
            return;
        }

        var auxiliary = new InstrumentoAuxiliar { FechaCalibracion = Today, VigenciaAnios = 1, Origen = DefaultAuxiliaryOrigin };
        StartNew(new AuxiliaryEditorViewModel(auxiliary, isNew: true, _timeProvider));
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteInstrumentAsync()
    {
        if (Editor is not { } editor || _saved is null)
        {
            return;
        }

        if (editor.IsNew)
        {
            // Nunca se guardó: borrarlo es descartarlo.
            DiscardCommand.Execute(null);
            return;
        }

        if (!_dialogs.Confirm(
                "Eliminar instrumento",
                $"Se quitará «{editor.OriginalCode}» de la biblioteca (queda registrado en la auditoría y el archivo anterior se guarda como copia de respaldo). ¿Eliminarlo?",
                "Eliminar",
                "Cancelar",
                isDestructive: true))
        {
            return;
        }

        BibliotecaInstrumentos library = _saved.Clonar();
        if (editor.Kind == InstrumentKind.Standard)
        {
            library.Patrones.RemoveAll(standard => standard.Codigo == editor.OriginalCode);
        }
        else
        {
            library.Auxiliares.RemoveAll(auxiliary => auxiliary.Codigo == editor.OriginalCode);
        }

        InstrumentLibrarySaveResult? result = await SignAndSaveAsync(library, isDeletion: true).ConfigureAwait(true);
        if (result is { Status: InstrumentLibrarySaveStatus.Rejected })
        {
            ShowProblems(result.Problems);
        }
        else if (result is not null)
        {
            editor.MarkClean();
            await ReloadAsync(null, null).ConfigureAwait(true);
            StatusText = $"Se eliminó «{editor.OriginalCode}».";
        }
    }

    /// <summary>
    /// «Restaurar copia anterior»: abre la lista de copias de respaldo (con vista previa, confirmación y firma) y, si se
    /// restauró una, recarga la biblioteca.
    /// </summary>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanRestoreBackup))]
    private async Task RestoreBackupAsync()
    {
        if (!ConfirmLeaveEditor())
        {
            return;
        }

        if (!_windows.ShowRestoreLibraryBackupDialog())
        {
            return;
        }

        Editor?.MarkClean();
        await ReloadAsync(_selectedInstrument?.Kind, _selectedInstrument?.Code).ConfigureAwait(true);
        StatusText = "Se restauró la copia elegida: quedó registrado en la auditoría y el asistente recalculará con esos datos.";
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(false));

    private bool CanSave() => !IsBusy && HasUnsavedChanges;

    private bool CanDiscard() => !IsBusy && HasUnsavedChanges;

    private bool CanEdit() => !IsBusy && _saved is not null;

    private bool CanDelete() => !IsBusy && Editor is not null;

    private bool CanRestoreBackup() => !IsBusy;

    private DateTime Today => _timeProvider.GetLocalNow().Date;

    partial void OnEditorChanged(InstrumentEditorViewModel? oldValue, InstrumentEditorViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnEditorPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnEditorPropertyChanged;
        }
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstrumentEditorViewModel.IsDirty))
        {
            OnPropertyChanged(nameof(HasUnsavedChanges));
            SaveCommand.NotifyCanExecuteChanged();
            DiscardCommand.NotifyCanExecuteChanged();
        }
    }

    private void TrySelect(InstrumentListItemViewModel? value)
    {
        if (_isReloading)
        {
            // Selección empujada por la lista al reconstruirse: se ignora; ReloadAsync elige el instrumento al terminar.
            return;
        }

        if (ReferenceEquals(value, _selectedInstrument) || IsBusy)
        {
            // También al estar ocupado: se vuelve a notificar para que la lista muestre la selección real.
            OnPropertyChanged(nameof(SelectedInstrument));
            return;
        }

        if (!ConfirmLeaveEditor())
        {
            OnPropertyChanged(nameof(SelectedInstrument));
            return;
        }

        SetSelection(value);
    }

    private void SetSelection(InstrumentListItemViewModel? value)
    {
        _selectedInstrument = value;
        OnPropertyChanged(nameof(SelectedInstrument));
        ClearProblems();
        Editor = value is null ? null : CreateEditor(value);
    }

    private bool ConfirmLeaveEditor() => !HasUnsavedChanges || _dialogs.Confirm(
        "Cambios sin guardar",
        "Hay cambios sin guardar en «" + DisplayName(Editor) + "». Si sigues se perderán. ¿Descartarlos?",
        "Descartar cambios",
        "Seguir editando",
        isDestructive: true);

    private void StartNew(InstrumentEditorViewModel editor)
    {
        _selectedInstrument = null;
        OnPropertyChanged(nameof(SelectedInstrument));
        ClearProblems();
        StatusText = null;
        Editor = editor;
    }

    private InstrumentEditorViewModel? CreateEditor(InstrumentListItemViewModel item)
    {
        if (_saved is null)
        {
            return null;
        }

        // Copia independiente: lo que se escriba no toca la biblioteca guardada hasta «Guardar».
        BibliotecaInstrumentos copy = _saved.Clonar();
        if (item.Kind == InstrumentKind.Standard)
        {
            PatronFlujo? standard = copy.Patrones.FirstOrDefault(candidate => candidate.Codigo == item.Code);
            return standard is null ? null : new StandardEditorViewModel(standard, isNew: false, _dialogs, _timeProvider);
        }

        InstrumentoAuxiliar? auxiliary = copy.Auxiliares.FirstOrDefault(candidate => candidate.Codigo == item.Code);
        return auxiliary is null ? null : new AuxiliaryEditorViewModel(auxiliary, isNew: false, _timeProvider);
    }

    private async Task ReloadAsync(InstrumentKind? kind, string? code)
    {
        IsBusy = true;
        try
        {
            _loaded = await _service.LoadAsync().ConfigureAwait(true);
            _saved = _loaded.Library;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogLoadFailed(ex);
            _dialogs.ShowMessage("No se pudo leer la biblioteca", "No se pudo leer el archivo de instrumentos. Cierra la ventana e inténtalo de nuevo.", DialogKind.Error);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        RebuildInstrumentList(_saved);

        OnPropertyChanged(nameof(ValidityWarningText));
        OnPropertyChanged(nameof(LibraryWarningText));
        OnPropertyChanged(nameof(HasLibraryWarning));
        OnPropertyChanged(nameof(IsUsingDefaultsBecauseInvalid));
        InstrumentListItemViewModel? match = Instruments.FirstOrDefault(item => item.Kind == kind && item.Code == code);
        if (match is null)
        {
            SelectFirst();
        }
        else
        {
            SetSelection(match);
        }

        AddStandardCommand.NotifyCanExecuteChanged();
        AddAuxiliaryCommand.NotifyCanExecuteChanged();
        ShowLibraryWarningOnce();
    }

    /// <summary>
    /// Vuelve a llenar <see cref="Instruments"/> desde la biblioteca guardada sin pedir confirmaciones: la lista de la vista
    /// pierde su selección al vaciarse y eso no es un cambio de instrumento hecho por el usuario.
    /// </summary>
    private void RebuildInstrumentList(BibliotecaInstrumentos library)
    {
        _isReloading = true;
        try
        {
            Instruments.Clear();
            DateTime today = Today;
            foreach (PatronFlujo standard in library.Patrones)
            {
                Instruments.Add(new InstrumentListItemViewModel(InstrumentKind.Standard, standard.Codigo, standard.Descripcion, CertificateValidity.Evaluate(standard.FechaCalibracion, Math.Max(0, standard.VigenciaAnios), today)));
            }

            foreach (InstrumentoAuxiliar auxiliary in library.Auxiliares)
            {
                Instruments.Add(new InstrumentListItemViewModel(InstrumentKind.Auxiliary, auxiliary.Codigo, auxiliary.Descripcion, CertificateValidity.Evaluate(auxiliary.FechaCalibracion, Math.Max(0, auxiliary.VigenciaAnios), today)));
            }
        }
        finally
        {
            _isReloading = false;
        }
    }

    /// <summary>
    /// Aviso modal (que no se puede pasar por alto) la primera vez que se carga un archivo no válido o corregido; no se
    /// repite al recargar con el mismo aviso.
    /// </summary>
    private void ShowLibraryWarningOnce()
    {
        string? warning = LibraryWarningText;
        if (warning is null || string.Equals(warning, _shownWarning, StringComparison.Ordinal))
        {
            return;
        }

        _shownWarning = warning;
        _dialogs.ShowMessage(
            IsUsingDefaultsBecauseInvalid ? "La biblioteca de instrumentos no es válida" : "Se corrigieron datos de la biblioteca",
            warning,
            DialogKind.Warning);
    }

    private void SelectFirst() => SetSelection(Instruments.FirstOrDefault());

    /// <summary>
    /// Comprueba en local que haya cambios reales y que la biblioteca sea válida (para no pedir la firma en balde), pide la
    /// firma electrónica y guarda. Devuelve <c>null</c> si no se llegó a guardar (cancelado o error ya mostrado).
    /// </summary>
    private async Task<InstrumentLibrarySaveResult?> SignAndSaveAsync(BibliotecaInstrumentos library, bool isDeletion = false)
    {
        BibliotecaInstrumentos normalized = InstrumentLibraryService.Normalize(library);
        IReadOnlyList<string> problems = _service.Validate(normalized);
        if (problems.Count > 0)
        {
            return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Rejected, [], problems);
        }

        IReadOnlyList<InstrumentLibraryChange> changes = InstrumentLibraryChanges.Compare(InstrumentLibraryService.Normalize(_saved!), normalized);
        if (changes.Count == 0 && !IsUsingDefaultsBecauseInvalid)
        {
            return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.NoChanges, [], []);
        }

        ElectronicSignature? signature = isDeletion
            ? _windows.ShowSignatureDialog(InstrumentLibraryService.DeleteMeaning, DescribeForSignature(changes), SignatureViewModel.DeleteActionText)
            : _windows.ShowSignatureDialog(InstrumentLibraryService.SaveMeaning, DescribeForSignature(changes), SignatureViewModel.SaveActionText);
        if (signature is null)
        {
            StatusText = "No se guardó: la firma se canceló. Los cambios siguen sin guardar.";
            return null;
        }

        IsBusy = true;
        try
        {
            return await _service.SaveAsync(library, signature).ConfigureAwait(true);
        }
        catch (Exception ex) when (InstrumentLibraryErrors.IsExpected(ex))
        {
            LogSaveFailed(ex);
            _dialogs.ShowMessage("No se pudo guardar", InstrumentLibraryErrors.MessageFor(ex), DialogKind.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string DescribeForSignature(IReadOnlyList<InstrumentLibraryChange> changes)
    {
        var lines = new List<string>();
        if (IsUsingDefaultsBecauseInvalid)
        {
            lines.Add("Se sustituirá el instrumentos.json no válido (su copia de cuarentena se conserva).");
        }

        if (changes.Count == 0)
        {
            return string.Join("\n", lines);
        }

        lines.Add(changes.Count == 1 ? "Se guardará 1 cambio:" : string.Create(CultureInfo.CurrentCulture, $"Se guardarán {changes.Count} cambios:"));
        lines.AddRange(changes.Take(MaxChangesInSignatureSummary).Select(change => "• " + InstrumentLibraryChanges.DescribeForUser(change, CultureInfo.CurrentCulture)));
        if (changes.Count > MaxChangesInSignatureSummary)
        {
            lines.Add(string.Create(CultureInfo.CurrentCulture, $"• … y {changes.Count - MaxChangesInSignatureSummary} más."));
        }

        return string.Join("\n", lines);
    }

    private void ShowProblems(IReadOnlyList<string> problems)
    {
        ValidationProblems.Clear();
        foreach (string problem in problems)
        {
            ValidationProblems.Add(problem);
        }

        OnPropertyChanged(nameof(HasValidationProblems));
        StatusText = null;
        _dialogs.ShowMessage("Revisa los datos", "No se guardó porque:\n\n• " + string.Join("\n• ", problems), DialogKind.Warning);
    }

    private void ClearProblems()
    {
        ValidationProblems.Clear();
        OnPropertyChanged(nameof(HasValidationProblems));
    }

    private static string DisplayName(InstrumentEditorViewModel? editor) => editor switch
    {
        null => "el instrumento",
        { IsNew: true } => editor.Title,
        _ => editor.OriginalCode,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer la biblioteca de instrumentos.")]
    private partial void LogLoadFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo guardar la biblioteca de instrumentos.")]
    private partial void LogSaveFailed(Exception exception);
}
