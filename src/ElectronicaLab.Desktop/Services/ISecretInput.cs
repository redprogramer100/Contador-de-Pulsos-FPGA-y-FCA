namespace ElectronicaLab.Desktop.Services;

/// <summary>
/// Campo de contraseña visto desde el ViewModel sin depender de WPF (implementado sobre <c>PasswordBox</c>).
/// El ViewModel lee el valor solo en el momento de usarlo, no lo guarda en propiedades enlazables y limpia el campo después.
/// </summary>
public interface ISecretInput
{
    /// <summary><c>true</c> si el campo está vacío.</summary>
    bool IsEmpty { get; }

    /// <summary>Devuelve el texto escrito (usar y descartar de inmediato; nunca registrar).</summary>
    /// <returns>Contraseña escrita.</returns>
    string Reveal();

    /// <summary>Borra el contenido del campo.</summary>
    void Clear();
}
