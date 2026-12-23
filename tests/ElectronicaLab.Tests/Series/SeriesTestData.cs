using ElectronicaLab.Application.Instruments.Counters;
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

    /// <summary>Lectura completa de un contador (tiempo 120 s; en el FPGA con el factor ppm indicado).</summary>
    public static CounterReading Reading(CounterKind counter, long referencePulses, long underTestPulses, double ppm = 0, double gateSeconds = GateSeconds)
    {
        RowComputation computed = RowCalculator.Compute(referencePulses, underTestPulses, gateSeconds, ReferenceKFactor, UnderTestKFactor);
        double raw = gateSeconds / (1 + (ppm * 1e-6));
        return new CounterReading(
            counter, SeriesRowStatus.Completed, referencePulses, underTestPulses, gateSeconds, raw, ppm,
            referencePulses / gateSeconds, underTestPulses / gateSeconds, computed, DateTimeOffset.UnixEpoch, null);
    }

    /// <summary>Fila medida a la vez con los dos contadores (diferencia de arranque 3 ms) y T/P válidas.</summary>
    public static PointRow BothRow(int number, long fcaReference = 30_000, long fcaUnderTest = 30_090, long fpgaReference = 30_003, long fpgaUnderTest = 30_093, double ppm = 0, double? skew = 3) =>
        new(
            number,
            [Reading(CounterKind.Fca3100, fcaReference, fcaUnderTest), Reading(CounterKind.Fpga, fpgaReference, fpgaUnderTest, ppm)],
            20.0 + (number * 0.1), 20.1 + (number * 0.1), 250, 240, skew);

    /// <summary>Calibración «Ambos» con varios puntos de N filas simultáneas (el punto k multiplica los pulsos por k).</summary>
    public static CalibrationDocument Both(int points = 2, int rows = 3, CalibrationMethod method = CalibrationMethod.VolumeVolume) =>
        new(
            Settings(method, rows),
            Enumerable.Range(1, points)
                .Select(k => new FlowPointDocument(
                    Enumerable.Range(1, rows).Select(n => BothRow(n, (30_000 * k) + (n * 7), (30_090 * k) + (n * 11), (30_000 * k) + (n * 7) + 3, (30_090 * k) + (n * 11) + 3)).ToList(),
                    true,
                    method == CalibrationMethod.MassVolume ? ReferenceDensity : null))
                .ToList())
        { Counters = CounterSelection.Both };
}
