namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>
/// Último resultado de «Probar filtro» durante la sesión de la app (singleton): el panel del FPGA se crea de nuevo cada vez
/// que se abre, y así el usuario vuelve a ver el resultado aunque haya cerrado el panel durante la prueba (QA6-004).
/// </summary>
public sealed class FpgaFilterTestHistory
{
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private FpgaFilterTestResult? _last;
    private DateTimeOffset? _recordedAt;

    /// <summary>Crea el historial.</summary>
    /// <param name="timeProvider">Reloj (hora del resultado).</param>
    public FpgaFilterTestHistory(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    /// <summary>Último resultado, o <c>null</c> si aún no se probó el filtro en esta sesión.</summary>
    public FpgaFilterTestResult? Last
    {
        get
        {
            lock (_sync)
            {
                return _last;
            }
        }
    }

    /// <summary>Hora local en que terminó la última prueba, o <c>null</c>.</summary>
    public DateTimeOffset? RecordedAt
    {
        get
        {
            lock (_sync)
            {
                return _recordedAt;
            }
        }
    }

    /// <summary>Guarda un resultado como el último.</summary>
    /// <param name="result">Resultado.</param>
    public void Record(FpgaFilterTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_sync)
        {
            _last = result;
            _recordedAt = _timeProvider.GetLocalNow();
        }
    }
}
