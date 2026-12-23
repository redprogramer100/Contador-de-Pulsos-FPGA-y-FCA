using System.Windows;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>
/// Puente de enlace para elementos que no están en el árbol visual (p. ej. <c>DataGridColumn.Visibility</c>): se declara
/// como recurso con <c>Data="{Binding}"</c> y la columna enlaza a <c>Data.Propiedad</c>. Solo es lógica de vista.
/// </summary>
public sealed class BindingProxy : Freezable
{
    /// <summary>Propiedad de dependencia de <see cref="Data"/>.</summary>
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    /// <summary>Objeto enlazado (normalmente el DataContext).</summary>
    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <inheritdoc />
    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
