using System.Windows;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>Diálogo de configuración SMTP (solo administradores). Sin lógica: todo está en su ViewModel.</summary>
public partial class SmtpSettingsDialog : Window
{
    /// <summary>Crea la vista.</summary>
    public SmtpSettingsDialog()
    {
        InitializeComponent();
    }
}
