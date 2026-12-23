using System.Windows.Controls;

namespace ElectronicaLab.Desktop.Views.Wizard;

/// <summary>Página 1 del asistente (solo vista).</summary>
public partial class AcquisitionPageView
{
    /// <summary>Crea la vista.</summary>
    public AcquisitionPageView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Solo presentación: lleva a la vista la pestaña del punto elegido (p. ej. el punto nuevo de «Siguiente caudal» o el
    /// que vuelve a elegir el ViewModel al rechazar un cambio durante la medición) cuando la tira tiene desplazamiento.
    /// </summary>
    private void OnPointsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } item } list)
        {
            list.ScrollIntoView(item);
        }
    }
}
