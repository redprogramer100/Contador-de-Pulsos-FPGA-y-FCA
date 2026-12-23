using System.Collections;

namespace ElectronicaLab.Desktop.Services;

/// <summary>
/// Conjunto ordenado de campos de contraseña que la vista pasa como parámetro de comando
/// (p. ej. [actual, nueva, confirmación]). El orden lo documenta cada comando.
/// </summary>
public sealed class SecretInputs : IReadOnlyList<ISecretInput>
{
    private readonly IReadOnlyList<ISecretInput> _inputs;

    /// <summary>Crea el conjunto.</summary>
    /// <param name="inputs">Campos en el orden que espera el comando.</param>
    public SecretInputs(IEnumerable<ISecretInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        _inputs = inputs.ToList();
    }

    /// <inheritdoc />
    public int Count => _inputs.Count;

    /// <inheritdoc />
    public ISecretInput this[int index] => _inputs[index];

    /// <summary>Lee el campo indicado o devuelve vacío si no existe.</summary>
    /// <param name="index">Posición.</param>
    /// <returns>Texto escrito.</returns>
    public string RevealAt(int index) => index >= 0 && index < _inputs.Count ? _inputs[index].Reveal() : string.Empty;

    /// <summary>Borra todos los campos.</summary>
    public void ClearAll()
    {
        foreach (ISecretInput input in _inputs)
        {
            input.Clear();
        }
    }

    /// <inheritdoc />
    public IEnumerator<ISecretInput> GetEnumerator() => _inputs.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
