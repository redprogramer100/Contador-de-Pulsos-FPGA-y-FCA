using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Copia de trabajo editable de un instrumento de la biblioteca: los cambios no tocan la biblioteca hasta «Guardar».
/// Campos comunes a patrones y auxiliares; cualquier edición marca <see cref="IsDirty"/>.
/// </summary>
public abstract partial class InstrumentEditorViewModel : ObservableObject
{
    private static readonly HashSet<string> CommonEditableProperties =
    [
        nameof(Code), nameof(Description), nameof(Brand), nameof(Model), nameof(SerialNumber), nameof(Certificate),
        nameof(Origin), nameof(CalibrationDate), nameof(ValidityYearsText), nameof(ResolutionText), nameof(Unit),
    ];

    private readonly TimeProvider _timeProvider;
    private bool _tracking;

    /// <summary>Código (identifica al instrumento; el cálculo lo busca por código).</summary>
    [ObservableProperty]
    private string _code = string.Empty;

    /// <summary>Descripción.</summary>
    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>Marca.</summary>
    [ObservableProperty]
    private string _brand = string.Empty;

    /// <summary>Modelo.</summary>
    [ObservableProperty]
    private string _model = string.Empty;

    /// <summary>Número de serie.</summary>
    [ObservableProperty]
    private string _serialNumber = string.Empty;

    /// <summary>Número del certificado de calibración.</summary>
    [ObservableProperty]
    private string _certificate = string.Empty;

    /// <summary>Laboratorio que calibró (origen de la trazabilidad).</summary>
    [ObservableProperty]
    private string _origin = string.Empty;

    /// <summary>Fecha de calibración del certificado (<c>null</c> si falta).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Validity), nameof(ValidityStatus), nameof(ValidityText))]
    private DateTime? _calibrationDate;

    /// <summary>Vigencia del certificado en años (texto).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Validity), nameof(ValidityStatus), nameof(ValidityText), nameof(ValidityYearsInvalid))]
    private string _validityYearsText = string.Empty;

    /// <summary>Resolución del instrumento (texto, en sus unidades).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolutionInvalid))]
    private string _resolutionText = string.Empty;

    /// <summary>Unidad del instrumento (p. ej. «kg», «L», «°C», «Pa»).</summary>
    [ObservableProperty]
    private string _unit = string.Empty;

    /// <summary><c>true</c> si hay cambios sin guardar.</summary>
    [ObservableProperty]
    private bool _isDirty;

    /// <summary>Crea el editor.</summary>
    /// <param name="originalCode">Código guardado (vacío si el instrumento es nuevo).</param>
    /// <param name="isNew"><c>true</c> si el instrumento todavía no está en la biblioteca.</param>
    /// <param name="timeProvider">Fecha de hoy (vigencia).</param>
    protected InstrumentEditorViewModel(string originalCode, bool isNew, TimeProvider timeProvider)
    {
        OriginalCode = originalCode;
        IsNew = isNew;
        _timeProvider = timeProvider;
    }

    /// <summary>Tipo de instrumento.</summary>
    public abstract InstrumentKind Kind { get; }

    /// <summary>«Patrón» o «Instrumento auxiliar».</summary>
    public string KindText => Kind == InstrumentKind.Standard ? "Patrón" : "Instrumento auxiliar";

    /// <summary>Código con el que está guardado (vacío si es nuevo).</summary>
    public string OriginalCode { get; }

    /// <summary><c>true</c> si el instrumento todavía no está en la biblioteca.</summary>
    public bool IsNew { get; }

    /// <summary>Título para la cabecera del editor.</summary>
    public string Title => IsNew ? $"Nuevo {KindText.ToLower(CultureInfo.CurrentCulture)}" : $"{KindText} {OriginalCode}";

    /// <summary>Vigencia del certificado con la fecha y los años escritos, o <c>null</c> si faltan.</summary>
    public CertificateValidityInfo? Validity => CalibrationDate is { } date && TryParseValidityYears(out int years)
        ? CertificateValidity.Evaluate(date, years, Today)
        : null;

    /// <summary>Estado de vigencia (para el color del indicador), o <c>null</c> si faltan datos.</summary>
    public CertificateValidityStatus? ValidityStatus => Validity?.Status;

    /// <summary>Texto de vigencia («Vigente hasta…», «Vence en N días…», «Vencido desde…»).</summary>
    public string ValidityText => Validity?.Text ?? "Escribe la fecha de calibración y la vigencia.";

    /// <summary><c>true</c> si la vigencia está escrita y no es un entero válido.</summary>
    public bool ValidityYearsInvalid => !string.IsNullOrWhiteSpace(ValidityYearsText) && !TryParseValidityYears(out _);

    /// <summary><c>true</c> si la resolución está escrita y no es un número mayor o igual que cero.</summary>
    public bool ResolutionInvalid => !string.IsNullOrWhiteSpace(ResolutionText) && !(EditorNumber.TryParse(ResolutionText, out double value) && value >= 0);

    /// <summary>Fecha de hoy (hora local).</summary>
    protected DateTime Today => _timeProvider.GetLocalNow().Date;

    /// <summary>
    /// Comprueba lo escrito: primero que cada campo se pueda leer y después las reglas de la biblioteca para este
    /// instrumento (fechas, vigencia, coeficientes, puntos…).
    /// </summary>
    /// <returns>Problemas en lenguaje del usuario; vacía si se puede guardar.</returns>
    public abstract IReadOnlyList<string> Validate();

    /// <summary>
    /// Pone el instrumento editado en <paramref name="library"/>: sustituye al guardado con <see cref="OriginalCode"/>
    /// o lo agrega si es nuevo.
    /// </summary>
    /// <param name="library">Copia de la biblioteca que se va a guardar.</param>
    /// <exception cref="InvalidOperationException">Si hay campos no válidos (llamar antes a <see cref="Validate"/>).</exception>
    public abstract void ApplyTo(BibliotecaInstrumentos library);

    /// <summary>Marca la copia como guardada (sin cambios pendientes).</summary>
    public void MarkClean() => IsDirty = false;

    /// <summary>Empieza a detectar cambios (al terminar de cargar los valores iniciales).</summary>
    protected void StartTracking() => _tracking = true;

    /// <summary>Marca cambios pendientes (p. ej. al agregar o quitar un punto).</summary>
    protected void MarkDirty()
    {
        if (_tracking)
        {
            IsDirty = true;
        }
    }

    /// <summary>Indica si una propiedad es un dato editable (su cambio marca <see cref="IsDirty"/>).</summary>
    /// <param name="propertyName">Nombre de la propiedad.</param>
    /// <returns><c>true</c> si es editable.</returns>
    protected virtual bool IsEditableProperty(string? propertyName) => propertyName is not null && CommonEditableProperties.Contains(propertyName);

    /// <inheritdoc />
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);
        if (IsEditableProperty(e.PropertyName))
        {
            MarkDirty();
        }
    }

    /// <summary>Carga los campos comunes del modelo.</summary>
    /// <param name="code">Código.</param>
    /// <param name="description">Descripción.</param>
    /// <param name="brand">Marca.</param>
    /// <param name="model">Modelo.</param>
    /// <param name="serialNumber">Serie.</param>
    /// <param name="certificate">Certificado.</param>
    /// <param name="origin">Origen.</param>
    /// <param name="calibrationDate">Fecha de calibración.</param>
    /// <param name="validityYears">Vigencia en años.</param>
    /// <param name="resolution">Resolución.</param>
    /// <param name="unit">Unidad.</param>
    protected void LoadCommon(
        string? code,
        string? description,
        string? brand,
        string? model,
        string? serialNumber,
        string? certificate,
        string? origin,
        DateTime calibrationDate,
        int validityYears,
        double resolution,
        string? unit)
    {
        Code = code ?? string.Empty;
        Description = description ?? string.Empty;
        Brand = brand ?? string.Empty;
        Model = model ?? string.Empty;
        SerialNumber = serialNumber ?? string.Empty;
        Certificate = certificate ?? string.Empty;
        Origin = origin ?? string.Empty;
        CalibrationDate = calibrationDate == default ? null : calibrationDate.Date;
        ValidityYearsText = validityYears.ToString(CultureInfo.CurrentCulture);
        ResolutionText = EditorNumber.Format(resolution);
        Unit = unit ?? string.Empty;
    }

    /// <summary>Problemas de lectura de los campos comunes (antes de aplicar las reglas de la biblioteca).</summary>
    /// <param name="problems">Lista donde se añaden.</param>
    protected void AddCommonParseProblems(List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (CalibrationDate is null)
        {
            problems.Add("Elige la fecha de calibración del certificado.");
        }

        if (!TryParseValidityYears(out _))
        {
            problems.Add($"La vigencia debe ser un número entero de años entre {InstrumentLibraryValidator.MinValidityYears} y {InstrumentLibraryValidator.MaxValidityYears}.");
        }

        if (!(EditorNumber.TryParse(ResolutionText, out double resolution) && resolution >= 0))
        {
            problems.Add("La resolución debe ser un número mayor o igual que cero (escribe 0 si no aplica).");
        }
    }

    /// <summary>Vigencia leída (sin comprobar el rango; eso lo hace el validador de la biblioteca).</summary>
    /// <param name="years">Años.</param>
    /// <returns><c>true</c> si es un entero entre 0 y el máximo.</returns>
    protected bool TryParseValidityYears(out int years) =>
        int.TryParse((ValidityYearsText ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out years)
        && years <= InstrumentLibraryValidator.MaxValidityYears;

    /// <summary>Resolución leída (llamar después de comprobar con <see cref="AddCommonParseProblems"/>).</summary>
    /// <returns>Resolución.</returns>
    protected double ParsedResolution() => EditorNumber.TryParse(ResolutionText, out double value) ? value : double.NaN;

    /// <summary>Vigencia leída (llamar después de comprobar con <see cref="AddCommonParseProblems"/>).</summary>
    /// <returns>Años.</returns>
    protected int ParsedValidityYears() => TryParseValidityYears(out int years) ? years : 0;
}
