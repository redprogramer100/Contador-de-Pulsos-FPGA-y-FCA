using ElectronicaLab.Application.Instruments.Counters;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>Opción del selector de contador del paso 1.</summary>
/// <param name="Value">Selección.</param>
/// <param name="Label">Texto para el usuario.</param>
public sealed record CounterOption(CounterSelection Value, string Label);
