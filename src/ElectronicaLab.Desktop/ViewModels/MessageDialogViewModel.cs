using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Desktop.Services;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>ViewModel del diálogo de mensaje/confirmación con el estilo de la app (lo usa <c>DialogService</c>).</summary>
public sealed partial class MessageDialogViewModel : IDialogViewModel
{
    /// <summary>Crea el ViewModel.</summary>
    /// <param name="title">Título.</param>
    /// <param name="message">Texto.</param>
    /// <param name="kind">Tipo (icono y color).</param>
    /// <param name="acceptText">Texto del botón principal.</param>
    /// <param name="cancelText">Texto del botón secundario o <c>null</c> si no hay.</param>
    /// <param name="isDestructive"><c>true</c> si aceptar es irreversible (estilo de peligro; Enter = cancelar).</param>
    public MessageDialogViewModel(string title, string message, DialogKind kind, string acceptText, string? cancelText, bool isDestructive = false)
    {
        IsDestructive = isDestructive && !string.IsNullOrEmpty(cancelText);
        Title = title;
        Message = message;
        Kind = kind;
        AcceptText = acceptText;
        CancelText = cancelText;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Título.</summary>
    public string Title { get; }

    /// <summary>Mensaje.</summary>
    public string Message { get; }

    /// <summary>Tipo.</summary>
    public DialogKind Kind { get; }

    /// <summary>Texto del botón Aceptar.</summary>
    public string AcceptText { get; }

    /// <summary>Texto del botón Cancelar.</summary>
    public string? CancelText { get; }

    /// <summary><c>true</c> si aceptar es irreversible: botón de peligro y el botón seguro es el predeterminado.</summary>
    public bool IsDestructive { get; }

    /// <summary>Nombre accesible del tipo de mensaje (icono).</summary>
    public string KindText => Kind switch
    {
        DialogKind.Warning => "Advertencia",
        DialogKind.Error => "Error",
        _ => "Información",
    };

    /// <summary><c>true</c> si se muestra el botón Cancelar.</summary>
    public bool ShowCancel => !string.IsNullOrEmpty(CancelText);

    [RelayCommand]
    private void Accept() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(false));
}
