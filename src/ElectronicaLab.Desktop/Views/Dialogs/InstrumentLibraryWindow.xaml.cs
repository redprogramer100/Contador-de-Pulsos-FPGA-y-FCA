using System.Windows;
using System.Windows.Data;
using ElectronicaLab.Desktop.Helpers;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>Ventana «Configuración de patrones». Sin lógica: todo está en <c>InstrumentLibraryViewModel</c>.</summary>
public partial class InstrumentLibraryWindow : Window
{
    /// <summary>Ancho preferido (pantallas grandes).</summary>
    internal const double PreferredWidth = 1240;

    /// <summary>Alto preferido (pantallas grandes).</summary>
    internal const double PreferredHeight = 860;

    /// <summary>Separación con los bordes del área de trabajo cuando la ventana no cabe a su tamaño preferido.</summary>
    private const double WorkAreaMargin = 12;

    /// <summary>Crea la vista.</summary>
    public InstrumentLibraryWindow()
    {
        InitializeComponent();
        // QA2-018: el área de trabajo es la del monitor de la ventana dueña, no la del monitor principal.
        WindowSizing.FitToOwnerMonitorWhenShown(this, FitToWorkArea);
    }

    /// <summary>
    /// Solo presentación (QA2-008): acota el tamaño inicial y el mínimo al área de trabajo de la pantalla (sin la barra de
    /// tareas, en unidades independientes del dispositivo, ya con el escalado de Windows aplicado). Así la barra de acciones
    /// (Restaurar copia, Descartar, Cerrar, Guardar) queda siempre dentro de la pantalla en 1366×768 o con escalado 125-150 %.
    /// </summary>
    /// <param name="workArea">Área de trabajo disponible.</param>
    internal void FitToWorkArea(Rect workArea)
    {
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Max(MinWidth, Math.Min(PreferredWidth, workArea.Width - (2 * WorkAreaMargin)));
        Height = Math.Max(MinHeight, Math.Min(PreferredHeight, workArea.Height - (2 * WorkAreaMargin)));
    }

    /// <summary>
    /// Solo presentación: al elegir otro instrumento el editor reutiliza la misma plantilla y conservaría el desplazamiento
    /// del anterior; se vuelve arriba para que el usuario empiece por los datos del certificado.
    /// </summary>
    private void OnEditorChanged(object? sender, DataTransferEventArgs e) => EditorScroll.ScrollToTop();
}
