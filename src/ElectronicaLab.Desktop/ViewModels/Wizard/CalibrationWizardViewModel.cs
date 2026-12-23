using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels.Wizard;

/// <summary>Un paso del indicador de pasos.</summary>
public sealed partial class WizardStepViewModel : ObservableObject
{
    /// <summary>Paso actual.</summary>
    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>Paso ya superado.</summary>
    [ObservableProperty]
    private bool _isDone;

    /// <summary>Crea el paso.</summary>
    /// <param name="number">Número (1..3).</param>
    /// <param name="title">Título.</param>
    public WizardStepViewModel(int number, string title)
    {
        Number = number;
        Title = title;
    }

    /// <summary>Número.</summary>
    public int Number { get; }

    /// <summary>Título.</summary>
    public string Title { get; }
}

/// <summary>
/// Asistente por pasos de la ventana principal: 1) conexión y adquisición (uno o varios puntos de caudal), 2) MF y error,
/// 3) incertidumbre. «Siguiente» solo avanza si la página actual está completa en todos los puntos; si no, dice qué falta
/// (punto y fila).
/// </summary>
public sealed partial class CalibrationWizardViewModel : ObservableObject, IDisposable
{
    /// <summary>Número de pasos.</summary>
    public const int StepCount = 3;

    private readonly IDialogService _dialogs;
    private readonly IInstrumentLibraryService _library;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<CalibrationWizardViewModel> _logger;
    private bool _disposed;
    private string? _shownLibraryWarning;

    /// <summary>Paso actual (1..3).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(IsLastStep), nameof(CurrentStepTitle), nameof(IsNavigationVisible), nameof(IsFooterNextVisible))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand))]
    private int _currentStep = 1;

    /// <summary>Crea el asistente.</summary>
    /// <param name="acquisition">Página 1.</param>
    /// <param name="calculator">Motor de cálculo.</param>
    /// <param name="library">Biblioteca de instrumentos (y aviso de cambios para recalcular).</param>
    /// <param name="exporter">Exportación.</param>
    /// <param name="files">Diálogo de guardado.</param>
    /// <param name="dialogs">Mensajes.</param>
    /// <param name="headerSource">Cabecera de exportación.</param>
    /// <param name="dispatcher">Hilo de UI (el aviso de biblioteca cambiada puede llegar desde otro hilo).</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="logger">Log técnico.</param>
    public CalibrationWizardViewModel(
        AcquisitionPageViewModel acquisition,
        ICalibrationCalculator calculator,
        IInstrumentLibraryService library,
        ICalibrationExporter exporter,
        IFileDialogService files,
        IDialogService dialogs,
        IExportHeaderSource headerSource,
        IUiDispatcher dispatcher,
        TimeProvider timeProvider,
        ILogger<CalibrationWizardViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(acquisition);
        ArgumentNullException.ThrowIfNull(library);
        _dialogs = dialogs;
        _library = library;
        _dispatcher = dispatcher;
        _logger = logger;
        Acquisition = acquisition;
        Workspace = new CalibrationWorkspace(calculator, library, timeProvider);
        Results = new ResultsPageViewModel(Workspace);
        Uncertainty = new UncertaintyPageViewModel(Workspace, exporter, files, dialogs, headerSource, logger);
        Steps =
        [
            new WizardStepViewModel(1, "Conexión y adquisición"),
            new WizardStepViewModel(2, "MF y error"),
            new WizardStepViewModel(3, "Incertidumbre"),
        ];
        Acquisition.PropertyChanged += OnAcquisitionPropertyChanged;
        Workspace.PointAmbientChanged += OnPointAmbientChanged;
        _library.LibraryChanged += OnLibraryChanged;
        UpdateSteps();
    }

    /// <summary>Página 1.</summary>
    public AcquisitionPageViewModel Acquisition { get; }

    /// <summary>Página 2.</summary>
    public ResultsPageViewModel Results { get; }

    /// <summary>Página 3.</summary>
    public UncertaintyPageViewModel Uncertainty { get; }

    /// <summary>Estado compartido de las páginas 2 y 3.</summary>
    public CalibrationWorkspace Workspace { get; }

    /// <summary>Pasos para el indicador.</summary>
    public IReadOnlyList<WizardStepViewModel> Steps { get; }

    /// <summary>Página visible (la vista elige la plantilla por tipo).</summary>
    public object CurrentPage => CurrentStep switch
    {
        2 => Results,
        3 => Uncertainty,
        _ => Acquisition,
    };

    /// <summary>Título del paso actual.</summary>
    public string CurrentStepTitle => Steps[CurrentStep - 1].Title;

    /// <summary><c>true</c> en el último paso (oculta «Siguiente»).</summary>
    public bool IsLastStep => CurrentStep == StepCount;

    /// <summary><c>true</c> si se muestra la barra inferior con «Anterior» (páginas 2 y 3).</summary>
    public bool IsNavigationVisible => CurrentStep > 1;

    /// <summary><c>true</c> si la barra inferior muestra «Siguiente» (en la página 1 está junto a los mandos; la 3 es la última).</summary>
    public bool IsFooterNextVisible => CurrentStep > 1 && CurrentStep < StepCount;

    /// <summary><c>true</c> mientras se mide.</summary>
    public bool IsMeasuring => Acquisition.IsMeasuring;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _library.LibraryChanged -= OnLibraryChanged;
        Workspace.PointAmbientChanged -= OnPointAmbientChanged;
        Acquisition.PropertyChanged -= OnAcquisitionPropertyChanged;
        Acquisition.Dispose();
        Results.Dispose();
        Uncertainty.Dispose();
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        if (CurrentStep == 1)
        {
            IReadOnlyList<string> problems = Acquisition.ValidateForNext();
            if (problems.Count > 0)
            {
                _dialogs.ShowMessage("Faltan datos para continuar", "Para pasar a «MF y error» falta:\n\n• " + string.Join("\n• ", problems), DialogKind.Warning);
                return;
            }

            Workspace.ValidationTolerancePpm = Acquisition.ValidationTolerancePpm;
            await Workspace.PrepareAsync(Acquisition.CurrentDocument!).ConfigureAwait(true);
            Results.Activate();
            CurrentStep = 2;
            ShowLibraryWarningOnce();
        }
        else if (CurrentStep == 2)
        {
            if (!Workspace.AllPointsValid)
            {
                string? invalid = Workspace.DescribeInvalidPoints();
                _dialogs.ShowMessage(
                    "No hay resultado",
                    Workspace.HasMultiplePoints && invalid is not null
                        ? "Estos puntos de caudal no se pudieron calcular:\n\n" + invalid
                        : invalid ?? "Elige el patrón de la biblioteca para calcular MF y el error.",
                    DialogKind.Warning);
                return;
            }

            Uncertainty.Activate();
            CurrentStep = 3;
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Previous()
    {
        CurrentStep--;
    }

    private bool CanGoNext() => CurrentStep < StepCount && !Acquisition.IsMeasuring;

    private bool CanGoBack() => CurrentStep > 1;

    partial void OnCurrentStepChanged(int value) => UpdateSteps();

    private void UpdateSteps()
    {
        foreach (WizardStepViewModel step in Steps)
        {
            step.IsCurrent = step.Number == CurrentStep;
            step.IsDone = step.Number < CurrentStep;
        }
    }

    /// <summary>
    /// Recarga la biblioteca y recalcula las páginas 2 y 3 (las filas medidas no cambian). Lo llama el aviso de biblioteca
    /// cambiada, ya en el hilo de UI.
    /// </summary>
    /// <returns>Tarea.</returns>
    internal async Task RefreshLibraryAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (await Workspace.ReloadLibraryAsync().ConfigureAwait(true) && Workspace.Inputs is not null)
            {
                // Las listas de patrones y sensores pueden haber cambiado (altas, bajas, vencimientos).
                Results.Activate();
                Uncertainty.Activate();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogLibraryReloadFailed(ex);
        }
    }

    /// <summary>
    /// Si la biblioteca cargada no era válida (o se corrigió al leerla), lo dice con un mensaje que no se puede pasar por
    /// alto al entrar en el paso 2 (QA2-001); el aviso queda además en la lista de avisos del resultado.
    /// </summary>
    private void ShowLibraryWarningOnce()
    {
        if (Workspace.LibraryWarning is not { } warning || string.Equals(warning, _shownLibraryWarning, StringComparison.Ordinal))
        {
            return;
        }

        _shownLibraryWarning = warning;
        _dialogs.ShowMessage("Revisa la biblioteca de instrumentos", warning, DialogKind.Warning);
    }

    private void OnLibraryChanged(object? sender, InstrumentLibraryChangedEventArgs e) => _dispatcher.Post(() => _ = RefreshLibraryAsync());

    // El ambiente se escribe en la página 3 pero es un dato del punto: se guarda en el borrador de la página 1.
    private void OnPointAmbientChanged(object? sender, PointAmbientChangedEventArgs e) =>
        _ = Acquisition.SetPointAmbientAsync(e.PointIndex, e.Initial, e.Final);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo recargar la biblioteca de instrumentos en el asistente.")]
    private partial void LogLibraryReloadFailed(Exception exception);

    private void OnAcquisitionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AcquisitionPageViewModel.IsMeasuring))
        {
            OnPropertyChanged(nameof(IsMeasuring));
            NextCommand.NotifyCanExecuteChanged();
        }
    }
}
