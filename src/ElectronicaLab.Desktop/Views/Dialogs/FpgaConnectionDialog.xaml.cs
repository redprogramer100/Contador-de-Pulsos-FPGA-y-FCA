using System.ComponentModel;
using System.Windows;
using System.Windows.Data;

namespace ElectronicaLab.Desktop.Views.Dialogs;

/// <summary>
/// Panel «Conexión contador FPGA». Sin lógica de negocio: todo está en su ViewModel. El code-behind solo impide cerrar
/// el panel mientras corre «Probar filtro» (QA6-004) y muestra un aviso visual; la decisión la da <c>CanClose</c>.
/// </summary>
public partial class FpgaConnectionDialog : Window
{
    /// <summary>Copia de <c>CanClose</c> del ViewModel (verdadero si falta la propiedad, para no bloquear nunca el cierre).</summary>
    public static readonly DependencyProperty CanCloseDialogProperty = DependencyProperty.Register(
        nameof(CanCloseDialog),
        typeof(bool),
        typeof(FpgaConnectionDialog),
        new PropertyMetadata(true, OnCanCloseDialogChanged));

    /// <summary>Crea la vista.</summary>
    public FpgaConnectionDialog()
    {
        InitializeComponent();
        SetBinding(CanCloseDialogProperty, new Binding("CanClose") { Mode = BindingMode.OneWay, FallbackValue = true });
    }

    /// <summary>Indica si el panel se puede cerrar ahora.</summary>
    public bool CanCloseDialog
    {
        get => (bool)GetValue(CanCloseDialogProperty);
        set => SetValue(CanCloseDialogProperty, value);
    }

    /// <inheritdoc />
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!CanCloseDialog)
        {
            // Prueba del filtro en curso: no se cierra; se avisa y se lleva el foco a «Cancelar prueba».
            e.Cancel = true;
            CloseBlockedNotice.Visibility = Visibility.Visible;
            CloseBlockedNotice.BringIntoView();
            if (CancelFilterTestButton.IsVisible)
            {
                CancelFilterTestButton.Focus();
            }
        }

        base.OnClosing(e);
    }

    private static void OnCanCloseDialogChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Al terminar (o cancelar) la prueba el aviso ya no aplica.
        if (d is FpgaConnectionDialog dialog && e.NewValue is true && dialog.CloseBlockedNotice is not null)
        {
            dialog.CloseBlockedNotice.Visibility = Visibility.Collapsed;
        }
    }
}
