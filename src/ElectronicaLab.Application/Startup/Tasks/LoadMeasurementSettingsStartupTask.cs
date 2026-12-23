using ElectronicaLab.Application.Measurement;

namespace ElectronicaLab.Application.Startup.Tasks;

/// <summary>Paso crítico: carga los factores K guardados (o los de fábrica si nunca se cambiaron) en la sesión de medición.</summary>
public sealed class LoadMeasurementSettingsStartupTask : IStartupTask
{
    private readonly ICalibrationService _calibration;

    /// <summary>Crea el paso.</summary>
    /// <param name="calibration">Servicio de calibración.</param>
    public LoadMeasurementSettingsStartupTask(ICalibrationService calibration)
    {
        _calibration = calibration;
    }

    /// <inheritdoc />
    public int Order => StartupTaskOrder.MeasurementSettings;

    /// <inheritdoc />
    public double Weight => 1;

    /// <inheritdoc />
    public string Description => "Cargando la configuración de medición…";

    /// <inheritdoc />
    public bool IsCritical => true;

    /// <inheritdoc />
    public Task ExecuteAsync(CancellationToken cancellationToken) => _calibration.LoadAsync(cancellationToken);
}
