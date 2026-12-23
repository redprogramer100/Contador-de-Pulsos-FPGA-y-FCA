using System.Windows;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>Diálogo de mensaje o confirmación con el estilo de la app. Sin lógica: todo está en su ViewModel.</summary>
public partial class MessageDialog : Window
{
    /// <summary>Crea la vista.</summary>
    public MessageDialog()
    {
        InitializeComponent();
    }
}
