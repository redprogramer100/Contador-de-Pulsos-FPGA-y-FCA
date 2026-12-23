using System.Windows;
using System.Windows.Input;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Desktop.Views.Dialogs;

namespace ElectronicaLab.Desktop.Services;

/// <summary>Mensajes y confirmaciones con <see cref="MessageDialog"/> (estilo de la app, no <c>MessageBox</c>).</summary>
public sealed class DialogService : IDialogService
{
    /// <inheritdoc />
    public void ShowMessage(string title, string message, DialogKind kind = DialogKind.Information) =>
        Show(new MessageDialogViewModel(title, message, kind, "Aceptar", null));

    /// <inheritdoc />
    public bool Confirm(string title, string message, string acceptText = "Aceptar", string cancelText = "Cancelar", bool isDestructive = false) =>
        Show(new MessageDialogViewModel(title, message, DialogKind.Warning, acceptText, cancelText, isDestructive));

    private static bool Show(MessageDialogViewModel viewModel)
    {
        var dialog = new MessageDialog { DataContext = viewModel };

        // Foco inicial: el botón seguro en las confirmaciones destructivas; si no, el principal (QA-009, QA-016).
        FocusManager.SetFocusedElement(dialog, viewModel.IsDestructive ? dialog.CancelButton : dialog.AcceptButton);
        Window? owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
            ?? System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, dialog))
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        void OnCloseRequested(object? sender, DialogCloseRequestedEventArgs e) => dialog.DialogResult = e.Result;
        viewModel.CloseRequested += OnCloseRequested;
        try
        {
            return dialog.ShowDialog() == true;
        }
        finally
        {
            viewModel.CloseRequested -= OnCloseRequested;
        }
    }
}
