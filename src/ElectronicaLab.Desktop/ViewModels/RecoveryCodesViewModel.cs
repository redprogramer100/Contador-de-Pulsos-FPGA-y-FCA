using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Desktop.Services;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Muestra los códigos de recuperación UNA sola vez, con opciones para copiarlos, guardarlos o imprimirlos.
/// Solo deja cerrar cuando el usuario confirma que los guardó.
/// </summary>
public sealed partial class RecoveryCodesViewModel : ObservableObject, IDialogViewModel
{
    /// <summary>Nombre sugerido del archivo.</summary>
    public const string SuggestedFileName = "codigos-recuperacion-electronica-lab.txt";

    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private readonly IPrintService _printService;
    private bool _copiedToClipboard;

    /// <summary>El usuario confirma que guardó los códigos (habilita Cerrar).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    private bool _hasConfirmedSaved;

    /// <summary>Mensaje informativo (p. ej. "Códigos copiados").</summary>
    [ObservableProperty]
    private string? _infoMessage;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="clipboard">Portapapeles.</param>
    /// <param name="fileDialog">Guardar archivo.</param>
    /// <param name="printService">Impresión.</param>
    public RecoveryCodesViewModel(IClipboardService clipboard, IFileDialogService fileDialog, IPrintService printService)
    {
        _clipboard = clipboard;
        _fileDialog = fileDialog;
        _printService = printService;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Códigos en claro.</summary>
    public ObservableCollection<string> Codes { get; } = [];

    /// <summary>Carga los códigos a mostrar.</summary>
    /// <param name="codes">Códigos en claro.</param>
    public void Load(IReadOnlyList<string> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        Codes.Clear();
        foreach (string code in codes)
        {
            Codes.Add(code);
        }
    }

    /// <summary>Texto que se copia, guarda o imprime.</summary>
    /// <returns>Texto con instrucciones y los códigos.</returns>
    internal string BuildExportText()
    {
        var builder = new StringBuilder();
        builder.AppendLine("Electrónica Lab - Códigos de recuperación");
        builder.AppendLine("Guárdalos en un lugar seguro. Cada código sirve una sola vez para restablecer tu contraseña sin internet.");
        builder.AppendLine();
        foreach (string code in Codes)
        {
            builder.AppendLine(code);
        }

        return builder.ToString();
    }

    /// <summary>Intenta borrar los códigos del portapapeles si se copiaron (también al cerrar con la X).</summary>
    public void ClearCopiedCodes()
    {
        if (_copiedToClipboard)
        {
            _clipboard.ClearIfContains(BuildExportText());
            _copiedToClipboard = false;
        }
    }

    [RelayCommand]
    private void Copy()
    {
        if (!_clipboard.SetText(BuildExportText()))
        {
            InfoMessage = "No se pudo copiar: el portapapeles está en uso. Usa «Guardar en archivo…» o «Imprimir…».";
            return;
        }

        _copiedToClipboard = true;
        InfoMessage = "Códigos copiados. Pégalos en un lugar seguro; intentaremos borrarlos del portapapeles al cerrar.";
    }

    [RelayCommand]
    private void SaveToFile()
    {
        if (_fileDialog.SaveTextFile(SuggestedFileName, BuildExportText()))
        {
            InfoMessage = "Códigos guardados en el archivo. Guárdalo en un lugar seguro (por ejemplo, una memoria USB).";
        }
    }

    [RelayCommand]
    private void Print()
    {
        if (_printService.PrintText("Códigos de recuperación", BuildExportText()))
        {
            InfoMessage = "Códigos enviados a la impresora.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        ClearCopiedCodes();
        Codes.Clear();
        CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));
    }

    private bool CanClose() => HasConfirmedSaved;
}
