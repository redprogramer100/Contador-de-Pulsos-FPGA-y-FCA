using System.Windows;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>Diálogo de firma electrónica. Sin lógica: todo está en su ViewModel.</summary>
public partial class SignatureDialog : Window
{
    /// <summary>Crea la vista.</summary>
    public SignatureDialog()
    {
        InitializeComponent();
        FitToWorkArea(SystemParameters.WorkArea);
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
