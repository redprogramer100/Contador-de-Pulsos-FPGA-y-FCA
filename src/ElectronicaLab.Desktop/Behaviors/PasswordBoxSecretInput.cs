using System.Windows.Controls;
using ElectronicaLab.Desktop.Services;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>Adaptador de <see cref="PasswordBox"/> a <see cref="ISecretInput"/>: el texto solo se lee al ejecutar el comando.</summary>
public sealed class PasswordBoxSecretInput : ISecretInput
{
    private readonly PasswordBox _passwordBox;

    /// <summary>Crea el adaptador.</summary>
    /// <param name="passwordBox">Campo de contraseña.</param>
    public PasswordBoxSecretInput(PasswordBox passwordBox)
    {
        ArgumentNullException.ThrowIfNull(passwordBox);
        _passwordBox = passwordBox;
    }

    /// <inheritdoc />
    public bool IsEmpty => _passwordBox.SecurePassword.Length == 0;

    /// <inheritdoc />
    public string Reveal() => _passwordBox.Password;

    /// <inheritdoc />
    public void Clear() => _passwordBox.Clear();
}
