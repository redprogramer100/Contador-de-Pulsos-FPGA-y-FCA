using ElectronicaLab.Desktop.Services;

namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>Campo de contraseña falso para probar ViewModels sin WPF.</summary>
public sealed class FakeSecretInput(string value) : ISecretInput
{
    public string Value { get; private set; } = value;

    public bool WasCleared { get; private set; }

    public bool IsEmpty => Value.Length == 0;

    public string Reveal() => Value;

    public void Clear()
    {
        Value = string.Empty;
        WasCleared = true;
    }

    public static SecretInputs Many(params FakeSecretInput[] inputs) => new(inputs);
}
