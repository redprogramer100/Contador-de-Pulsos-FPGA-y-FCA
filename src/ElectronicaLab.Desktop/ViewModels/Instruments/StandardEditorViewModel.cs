using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.Services;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Opción de la lista «MFp(Q) se evalúa con…».</summary>
/// <param name="Value">Valor guardado.</param>
/// <param name="Text">Texto para el usuario.</param>
public sealed record FlowSourceOption(CaudalEvaluacionMF Value, string Text)
{
    /// <summary>Texto para listas y lectores de pantalla.</summary>
    /// <returns><see cref="Text"/>.</returns>
    public override string ToString() => Text;
}

/// <summary>
/// Copia de trabajo de un patrón: datos del certificado, polinomio MFp(Q) (b0..b3), con qué caudal se evalúa, incertidumbres
/// y puntos del certificado, con el ajuste cúbico por mínimos cuadrados hecho en la aplicación.
/// </summary>
public sealed partial class StandardEditorViewModel : CertificateEditorViewModel<StandardPointViewModel>
{
    private static readonly HashSet<string> StandardEditableProperties =
    [
        nameof(IsMass), nameof(FlowSource), nameof(B0Text), nameof(B1Text), nameof(B2Text), nameof(B3Text),
        nameof(MeterFactorUncertaintyText), nameof(DensityUncertaintyText),
    ];

    private readonly IDialogService _dialogs;

    /// <summary><c>true</c> si el patrón entrega masa (masa–volumen: aplica 1000/ρ).</summary>
    [ObservableProperty]
    private bool _isMass;

    /// <summary>Caudal con el que se evalúa MFp(Q).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlowUnitHint), nameof(SelectedFlowSource))]
    private CaudalEvaluacionMF _flowSource = CaudalEvaluacionMF.CaudalPatron;

    /// <summary>Coeficiente b0 (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(B0Invalid))]
    private string _b0Text = string.Empty;

    /// <summary>Coeficiente b1 (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(B1Invalid))]
    private string _b1Text = string.Empty;

    /// <summary>Coeficiente b2 (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(B2Invalid))]
    private string _b2Text = string.Empty;

    /// <summary>Coeficiente b3 (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(B3Invalid))]
    private string _b3Text = string.Empty;

    /// <summary>Incertidumbre expandida (k = 2) del MF del patrón (texto).</summary>
    [ObservableProperty]
    private string _meterFactorUncertaintyText = string.Empty;

    /// <summary>Incertidumbre expandida (k = 2) de la densidad que indica el patrón [kg/m³] (texto).</summary>
    [ObservableProperty]
    private string _densityUncertaintyText = string.Empty;

    /// <summary>Ajuste calculado y pendiente de confirmar, o <c>null</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFitPreview))]
    [NotifyCanExecuteChangedFor(nameof(ApplyFitCommand), nameof(DiscardFitCommand))]
    private PolynomialFitPreview? _fitPreview;

    /// <summary>Por qué no se pudo ajustar, o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _fitErrorText;

    /// <summary>Crea el editor a partir de una copia del patrón.</summary>
    /// <param name="standard">Copia del patrón (no se modifica).</param>
    /// <param name="isNew"><c>true</c> si todavía no está en la biblioteca.</param>
    /// <param name="dialogs">Confirmación antes de aplicar el ajuste.</param>
    /// <param name="timeProvider">Fecha de hoy.</param>
    public StandardEditorViewModel(PatronFlujo standard, bool isNew, IDialogService dialogs, TimeProvider timeProvider)
        : base(isNew ? string.Empty : standard?.Codigo ?? string.Empty, isNew, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(standard);
        _dialogs = dialogs;
        LoadCommon(standard.Codigo, standard.Descripcion, standard.Marca, standard.Modelo, standard.NumeroSerie, standard.Certificado, standard.Origen,
            standard.FechaCalibracion, standard.VigenciaAnios, standard.Resolucion, standard.Unidad);
        IsMass = standard.EsMasico;
        FlowSource = standard.CaudalEvaluacion;
        double[] coefficients = standard.Coeficientes ?? [];
        B0Text = coefficients.Length > 0 ? EditorNumber.Format(coefficients[0]) : string.Empty;
        B1Text = coefficients.Length > 1 ? EditorNumber.Format(coefficients[1]) : string.Empty;
        B2Text = coefficients.Length > 2 ? EditorNumber.Format(coefficients[2]) : string.Empty;
        B3Text = coefficients.Length > 3 ? EditorNumber.Format(coefficients[3]) : string.Empty;
        MeterFactorUncertaintyText = EditorNumber.Format(standard.IncertidumbreMF);
        DensityUncertaintyText = EditorNumber.Format(standard.IncertidumbreDensidad);
        foreach (PuntoCertificadoPatron point in standard.PuntosCertificado ?? [])
        {
            Points.Add(StandardPointViewModel.FromModel(point));
        }

        StartTracking();
        if (isNew)
        {
            MarkDirty();
        }
    }

    /// <inheritdoc />
    public override InstrumentKind Kind => InstrumentKind.Standard;

    /// <summary>Opciones de «MFp(Q) se evalúa con…».</summary>
    public IReadOnlyList<FlowSourceOption> FlowSourceOptions { get; } =
    [
        new(CaudalEvaluacionMF.CaudalPatron, "Caudal del patrón (unidades de su KF: kg/min o L/min)"),
        new(CaudalEvaluacionMF.CaudalIbp, "Caudal del IBP (L/min)"),
    ];

    /// <summary>Opción elegida (para un ComboBox enlazado a <see cref="FlowSourceOptions"/>).</summary>
    public FlowSourceOption? SelectedFlowSource
    {
        get => FlowSourceOptions.FirstOrDefault(option => option.Value == FlowSource);
        set
        {
            if (value is not null)
            {
                FlowSource = value.Value;
            }
        }
    }

    /// <summary>Unidades del caudal de los puntos según la opción elegida.</summary>
    public string FlowUnitHint => FlowSource == CaudalEvaluacionMF.CaudalIbp
        ? "Caudal en L/min (el del IBP)."
        : "Caudal en las unidades del KF del patrón (kg/min si es másico, L/min si es volumétrico).";

    /// <summary><c>true</c> si hay un ajuste pendiente de confirmar.</summary>
    public bool HasFitPreview => FitPreview is not null;

    /// <summary><c>true</c> si b0 está escrito y no es un número.</summary>
    public bool B0Invalid => EditorNumber.IsWrittenAndInvalid(B0Text);

    /// <summary><c>true</c> si b1 está escrito y no es un número.</summary>
    public bool B1Invalid => EditorNumber.IsWrittenAndInvalid(B1Text);

    /// <summary><c>true</c> si b2 está escrito y no es un número.</summary>
    public bool B2Invalid => EditorNumber.IsWrittenAndInvalid(B2Text);

    /// <summary><c>true</c> si b3 está escrito y no es un número.</summary>
    public bool B3Invalid => EditorNumber.IsWrittenAndInvalid(B3Text);

    /// <inheritdoc />
    public override IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        AddCommonParseProblems(problems);
        if (!TryParseCoefficients(out _))
        {
            problems.Add("Escribe los cuatro coeficientes b0, b1, b2 y b3 del polinomio MFp(Q) (se admite notación científica, p. ej. -4,85E-07).");
        }

        if (!(EditorNumber.TryParse(MeterFactorUncertaintyText, out double meterFactorUncertainty) && meterFactorUncertainty >= 0))
        {
            problems.Add("La incertidumbre del MF debe ser un número mayor o igual que cero.");
        }

        if (!(EditorNumber.TryParse(DensityUncertaintyText, out double densityUncertainty) && densityUncertainty >= 0))
        {
            problems.Add("La incertidumbre de la densidad debe ser un número mayor o igual que cero (escribe 0 si el patrón es volumétrico).");
        }

        AddPointProblems(problems);
        if (problems.Count == 0)
        {
            problems.AddRange(InstrumentLibraryValidator.ValidateStandard(BuildModel(), Today));
        }

        return problems;
    }

    /// <inheritdoc />
    public override void ApplyTo(BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(library);
        PatronFlujo model = BuildModel();
        int index = IsNew ? -1 : library.Patrones.FindIndex(standard => standard.Codigo == OriginalCode);
        if (index >= 0)
        {
            library.Patrones[index] = model;
        }
        else
        {
            library.Patrones.Add(model);
        }
    }

    /// <inheritdoc />
    protected override StandardPointViewModel CreatePoint() => new();

    /// <inheritdoc />
    protected override StandardPointViewModel ClonePoint(StandardPointViewModel point) => point.Clone();

    /// <inheritdoc />
    protected override bool IsEditableProperty(string? propertyName) =>
        base.IsEditableProperty(propertyName) || (propertyName is not null && StandardEditableProperties.Contains(propertyName));

    /// <inheritdoc />
    protected override void OnPointsChanged()
    {
        // Los puntos ya no son los del ajuste mostrado: hay que volver a ajustar.
        FitPreview = null;
        FitErrorText = null;
    }

    /// <summary>Ajusta MFp(Q) cúbico a los puntos del certificado y lo muestra (no cambia b0..b3 hasta confirmar).</summary>
    [RelayCommand]
    private void FitPolynomial()
    {
        FitPreview = null;
        FitErrorText = null;
        var problems = new List<string>();
        AddPointProblems(problems);
        if (problems.Count > 0)
        {
            FitErrorText = "Corrige los puntos antes de ajustar: " + string.Join(" ", problems);
            return;
        }

        var points = Points
            .Select(point => point.TryGetFlowAndFactor(out double flow, out double factor) ? (Flow: flow, Factor: factor) : (Flow: double.NaN, Factor: double.NaN))
            .OrderBy(point => point.Flow)
            .ToList();
        try
        {
            PolynomialFitResult result = PolynomialLeastSquares.Fit(points.Select(point => point.Flow).ToList(), points.Select(point => point.Factor).ToList());
            FitPreview = new PolynomialFitPreview(result);
        }
        catch (PolynomialFitException ex)
        {
            // Mensaje escrito para el usuario, sin el sufijo «(Parameter '…')» de ArgumentException (QA2-009).
            FitErrorText = ex.Message;
        }
    }

    /// <summary>Copia los coeficientes del ajuste a b0..b3 si el usuario lo confirma.</summary>
    [RelayCommand(CanExecute = nameof(HasFitPreview))]
    private void ApplyFit()
    {
        if (FitPreview is not { } preview)
        {
            return;
        }

        bool accepted = _dialogs.Confirm(
            "Aplicar el polinomio ajustado",
            "Se reemplazarán los coeficientes b0, b1, b2 y b3 actuales por los del ajuste:\n\n" + string.Join("\n", preview.Coefficients.Select(coefficient => $"{coefficient.Name} = {coefficient.Text}"))
                + "\n\n" + preview.Summary + "\n\nEl cambio se guarda al pulsar «Guardar». ¿Aplicar los coeficientes?",
            "Aplicar coeficientes",
            "Cancelar");
        if (!accepted)
        {
            return;
        }

        B0Text = preview.Coefficients[0].Text;
        B1Text = preview.Coefficients[1].Text;
        B2Text = preview.Coefficients[2].Text;
        B3Text = preview.Coefficients[3].Text;
        FitPreview = null;
    }

    /// <summary>Descarta el ajuste mostrado sin tocar b0..b3.</summary>
    [RelayCommand(CanExecute = nameof(HasFitPreview))]
    private void DiscardFit() => FitPreview = null;

    private bool TryParseCoefficients(out double[] coefficients)
    {
        coefficients = new double[InstrumentLibraryValidator.CoefficientCount];
        return EditorNumber.TryParse(B0Text, out coefficients[0]) && EditorNumber.TryParse(B1Text, out coefficients[1])
            && EditorNumber.TryParse(B2Text, out coefficients[2]) && EditorNumber.TryParse(B3Text, out coefficients[3]);
    }

    private PatronFlujo BuildModel()
    {
        if (CalibrationDate is not { } date || !TryParseCoefficients(out double[] coefficients)
            || !EditorNumber.TryParse(MeterFactorUncertaintyText, out double meterFactorUncertainty)
            || !EditorNumber.TryParse(DensityUncertaintyText, out double densityUncertainty)
            || Points.Any(point => !point.IsComplete))
        {
            throw new InvalidOperationException("Hay campos del patrón sin completar o no válidos.");
        }

        return new PatronFlujo
        {
            Codigo = Code.Trim(),
            Descripcion = Description.Trim(),
            Marca = Brand.Trim(),
            Modelo = Model.Trim(),
            NumeroSerie = SerialNumber.Trim(),
            Certificado = Certificate.Trim(),
            Origen = Origin.Trim(),
            FechaCalibracion = date,
            VigenciaAnios = ParsedValidityYears(),
            Resolucion = ParsedResolution(),
            Unidad = Unit.Trim(),
            EsMasico = IsMass,
            CaudalEvaluacion = FlowSource,
            Coeficientes = coefficients,
            IncertidumbreMF = meterFactorUncertainty,
            IncertidumbreDensidad = densityUncertainty,
            PuntosCertificado = [.. Points.Select(point => point.ToModel())],
        };
    }
}
