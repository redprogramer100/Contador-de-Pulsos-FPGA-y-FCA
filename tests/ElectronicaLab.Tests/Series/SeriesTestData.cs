using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Tests.Series;

/// <summary>Series de ejemplo para las pruebas (valores típicos del banco: 250 Hz, T = 120 s).</summary>
internal static class SeriesTestData
{
    public const double ReferenceKFactor = 100;
    public const double UnderTestKFactor = 100;
    public const double GateSeconds = 120;
    public const double ReferenceDensity = 998.2;

    public static SeriesSettings Settings(CalibrationMethod method = CalibrationMethod.VolumeVolume, int rows = 3) =>
        new(method, ReferenceKFactor, UnderTestKFactor, GateSeconds, rows);

    /// <summary>Fila completa con datos manuales válidos.</summary>
    public static SeriesRow CompletedRow(int number, long referencePulses = 30_000, long underTestPulses = 30_090)
    {
        RowComputation computed = RowCalculator.Compute(referencePulses, underTestPulses, GateSeconds, ReferenceKFactor, UnderTestKFactor);
        return new SeriesRow(
            number, SeriesRowStatus.Completed, referencePulses, underTestPulses, GateSeconds, 250.0, 250.75, computed,
            20.0 + (number * 0.1), 20.1 + (number * 0.1), 250, 240, null);
    }

    public static SeriesRow PendingRow(int number) =>
        new(number, SeriesRowStatus.Pending, 0, 0, 0, null, null, null, null, null, null, null, null);

    /// <summary>Serie con todas las filas completas (con la densidad del patrón en masa–volumen).</summary>
    public static SeriesDocument Completed(CalibrationMethod method = CalibrationMethod.VolumeVolume, int rows = 3)
    {
        var list = Enumerable.Range(1, rows)
            .Select(number => CompletedRow(number, 30_000 + (number * 7), 30_090 + (number * 11)))
            .ToList();
        return new SeriesDocument(Settings(method, rows), list, IsFinished: true, method == CalibrationMethod.MassVolume ? ReferenceDensity : null);
    }
}
