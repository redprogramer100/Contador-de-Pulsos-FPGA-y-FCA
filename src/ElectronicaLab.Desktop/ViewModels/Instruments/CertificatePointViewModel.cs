using CommunityToolkit.Mvvm.ComponentModel;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Fila editable de la tabla de puntos de un certificado (los valores son texto para validar al vuelo).</summary>
public abstract class CertificatePointViewModel : ObservableObject
{
    /// <summary><c>true</c> si todos los campos obligatorios están escritos y son válidos.</summary>
    public abstract bool IsComplete { get; }

    /// <summary>Problemas de la fila en lenguaje del usuario.</summary>
    /// <param name="owner">Instrumento y número de punto (p. ej. «Punto 3»).</param>
    /// <returns>Problemas; vacía si la fila es válida.</returns>
    public abstract IReadOnlyList<string> Describe(string owner);
}
