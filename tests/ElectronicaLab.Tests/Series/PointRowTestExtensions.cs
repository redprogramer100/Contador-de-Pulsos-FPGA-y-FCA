using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Tests.Series;

/// <summary>Atajos de prueba: la lectura del FCA3100 de una fila de formato 3, vista como fila de serie de siempre.</summary>
internal static class PointRowTestExtensions
{
    public static SeriesRow Fca(this PointRow row) => row.ToSeriesRow(CounterKind.Fca3100);

    public static SeriesRow Fpga(this PointRow row) => row.ToSeriesRow(CounterKind.Fpga);
}
