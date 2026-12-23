namespace ElectronicaLab.Desktop.Services;

/// <summary>Guarda los avisos no críticos de la última carga para mostrarlos en el panel.</summary>
public sealed class StartupWarningsStore
{
    private IReadOnlyList<string> _warnings = [];

    /// <summary>Avisos de la última carga.</summary>
    public IReadOnlyList<string> Warnings
    {
        get => Volatile.Read(ref _warnings);
        set => Volatile.Write(ref _warnings, value ?? []);
    }
}
