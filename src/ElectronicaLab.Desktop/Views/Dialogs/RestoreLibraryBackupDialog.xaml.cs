using System.Windows;
using ElectronicaLab.Desktop.Helpers;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>Diálogo «Restaurar copia anterior» de la biblioteca. Sin lógica: todo está en su ViewModel.</summary>
public partial class RestoreLibraryBackupDialog : Window
{
    /// <summary>Separación con los bordes del área de trabajo cuando el diálogo no cabe a su tamaño preferido.</summary>
    private const double WorkAreaMargin = 12;

    /// <summary>Crea la vista.</summary>
    public RestoreLibraryBackupDialog()
    {
        InitializeComponent();
        // QA2-018: el área de trabajo es la del monitor de la ventana dueña, no la del monitor principal.
        WindowSizing.FitToOwnerMonitorWhenShown(this, FitToWorkArea);
    }

    /// <summary>
    /// Solo presentación: acota el tamaño inicial y el mínimo al área de trabajo (pantallas de 1366×768 o con escalado
    /// 125-150 %) para que los botones Cerrar / Restaurar queden siempre dentro de la pantalla.
    /// </summary>
    /// <param name="workArea">Área de trabajo disponible.</param>
    internal void FitToWorkArea(Rect workArea)
    {
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width - (2 * WorkAreaMargin)));
        Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height - (2 * WorkAreaMargin)));
    }
}
