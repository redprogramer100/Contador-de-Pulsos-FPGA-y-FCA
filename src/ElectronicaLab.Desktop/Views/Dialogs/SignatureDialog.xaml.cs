using System.Windows;
using ElectronicaLab.Desktop.Helpers;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>Diálogo de firma electrónica. Sin lógica: todo está en su ViewModel.</summary>
public partial class SignatureDialog : Window
{
    /// <summary>Crea la vista.</summary>
    public SignatureDialog()
    {
        InitializeComponent();
        // QA2-018: el área de trabajo es la del monitor de la ventana dueña, no la del monitor principal.
        WindowSizing.FitToOwnerMonitorWhenShown(this, FitToWorkArea);
    }

    /// <summary>
    /// Solo presentación: el alto se ajusta al contenido, pero nunca supera el área de trabajo de la pantalla; si no cabe
    /// (resumen largo, escalado 150 %), el cuerpo se desplaza y los botones Cancelar / Firmar siguen visibles.
    /// </summary>
    /// <param name="workArea">Área de trabajo disponible.</param>
    internal void FitToWorkArea(Rect workArea)
    {
        MaxHeight = workArea.Height;
        Width = Math.Min(Width, workArea.Width);
    }
}
