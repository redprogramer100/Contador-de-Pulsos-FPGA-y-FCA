using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>
/// Página 2 del asistente: elección del patrón de la biblioteca (para MFp(Q)), tabla resumen con un renglón por punto de
/// caudal (caudal, MF, E, KF corregido y U) y, del punto seleccionado, los resultados por fila y su resumen: volúmenes
/// corregidos (CTL, CPL), MF, KF corregido y Error = (1 − MF)·100.
/// </summary>
public sealed partial class ResultsPageViewModel : ObservableObject, IDisposable
{
    private bool _activating;

    /// <summary>Patrón elegido.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStandardExpired))]
    private InstrumentOption? _selectedStandard;

    /// <summary>Crea la página.</summary>
    /// <param name="workspace">Estado compartido.</param>
    public ResultsPageViewModel(CalibrationWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;
        Workspace.Recalculated += OnRecalculated;
    }

    /// <summary>Estado compartido (resultado del motor).</summary>
    public CalibrationWorkspace Workspace { get; }

    /// <summary>Patrones de la biblioteca.</summary>
    public ObservableCollection<InstrumentOption> Standards { get; } = [];

    /// <summary>Tabla resumen: un renglón por punto de caudal.</summary>
    public IReadOnlyList<PointSummaryRow> PointSummaries => Workspace.PointSummaries;

    /// <summary><c>true</c> si hay más de un punto de caudal.</summary>
    public bool HasMultiplePoints => Workspace.HasMultiplePoints;

    /// <summary><c>true</c> con «Ambos»: la página muestra el selector de contador, el resumen por contador y la tabla de diferencias.</summary>
    public bool HasMultipleCounters => Workspace.HasMultipleCounters;

    /// <summary>Contadores de la calibración (opciones del selector).</summary>
    public IReadOnlyList<CounterKind> Counters => Workspace.Counters;

    /// <summary>Contador cuyo detalle se muestra; compartido entre las páginas 2 y 3.</summary>
    public CounterKind SelectedCounter
    {
        get => Workspace.SelectedCounter;
        set => Workspace.SelectedCounter = value;
    }

    /// <summary>Resumen por punto y contador (MF ± U y E ± U de cada contador).</summary>
    public IReadOnlyList<PointSummaryRow> CounterSummaries => Workspace.CounterSummaries;

    /// <summary>Tabla de diferencias entre contadores por punto (pulsos, frecuencia en ppm, MF y E).</summary>
    public IReadOnlyList<CounterComparisonRow> ComparisonRows => Workspace.ComparisonRows;

    /// <summary><c>true</c> si hay comparación entre contadores.</summary>
    public bool HasComparison => Workspace.HasComparison;

    /// <summary>Punto cuyo detalle se muestra (índice en <see cref="PointSummaries"/>); compartido con la página 3.</summary>
    public int SelectedPointIndex
    {
        get => Workspace.SelectedPointIndex;
        set => Workspace.SelectPoint(value);
    }

    /// <summary>Título del detalle: «Punto 2 · Q = 150,69 L/min».</summary>
    public string SelectedPointTitle => Workspace.SelectedPoint?.Label ?? string.Empty;

    /// <summary>Resultado del punto seleccionado, o <c>null</c>.</summary>
    public CalibrationOutcome? Outcome => Workspace.Outcome;

    /// <summary>Resultados por fila.</summary>
    public IReadOnlyList<CalibrationRowResult> RowResults => Workspace.Outcome?.Rows ?? [];

    /// <summary>Avisos del motor y de la preparación.</summary>
    public IReadOnlyList<string> Warnings => Workspace.Outcome?.Warnings ?? [];

    /// <summary><c>true</c> si hay avisos.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Por qué no se pudo calcular, o <c>null</c>.</summary>
    public string? ErrorMessage => Workspace.ErrorMessage;

    /// <summary><c>true</c> si el certificado del patrón elegido está vencido.</summary>
    public bool IsStandardExpired => SelectedStandard?.IsExpired == true;

    /// <summary>Cabecera de la columna de caudal (con unidad del patrón).</summary>
    public string ReferenceFlowHeader => Workspace.Series is { } series ? $"Caudal patrón [{SeriesUnits.ReferenceFlow(series.Settings.Method)}]" : "Caudal patrón";

    /// <summary>Método de la serie en texto.</summary>
    public string MethodText => Workspace.Series?.Settings.Method == CalibrationMethod.MassVolume
        ? "Masa–volumen: el patrón mide masa; se usa la densidad que indica el patrón."
        : "Volumen–volumen: el patrón mide volumen.";

    /// <summary>Carga la lista de patrones y selecciona el de los datos del cálculo (al entrar en la página).</summary>
    public void Activate()
    {
        _activating = true;
        try
        {
            Standards.Clear();
            foreach (InstrumentOption option in Workspace.StandardOptions())
            {
                Standards.Add(option);
            }

            SelectedStandard = Standards.FirstOrDefault(option => option.Code == Workspace.Inputs?.StandardCode);
        }
        finally
        {
            _activating = false;
        }

        RaiseResultsChanged();
    }

    /// <inheritdoc />
    public void Dispose() => Workspace.Recalculated -= OnRecalculated;

    partial void OnSelectedStandardChanged(InstrumentOption? value)
    {
        if (!_activating && value is not null && value.Code != Workspace.Inputs?.StandardCode)
        {
            Workspace.UpdateInputs(inputs => inputs with { StandardCode = value.Code });
        }
    }

    private void OnRecalculated(object? sender, EventArgs e) => RaiseResultsChanged();

    private void RaiseResultsChanged()
    {
        OnPropertyChanged(nameof(PointSummaries));
        OnPropertyChanged(nameof(HasMultiplePoints));
        OnPropertyChanged(nameof(HasMultipleCounters));
        OnPropertyChanged(nameof(Counters));
        OnPropertyChanged(nameof(SelectedCounter));
        OnPropertyChanged(nameof(CounterSummaries));
        OnPropertyChanged(nameof(ComparisonRows));
        OnPropertyChanged(nameof(HasComparison));
        OnPropertyChanged(nameof(SelectedPointIndex));
        OnPropertyChanged(nameof(SelectedPointTitle));
        OnPropertyChanged(nameof(Outcome));
        OnPropertyChanged(nameof(RowResults));
        OnPropertyChanged(nameof(Warnings));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(ReferenceFlowHeader));
        OnPropertyChanged(nameof(MethodText));
    }
}
