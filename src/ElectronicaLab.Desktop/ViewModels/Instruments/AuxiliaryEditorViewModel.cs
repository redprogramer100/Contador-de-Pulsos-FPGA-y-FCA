using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Copia de trabajo de un instrumento auxiliar (sensor de temperatura o presión, estación ambiental): datos del
/// certificado y puntos (indicación, corrección, incertidumbre). Las rectas de corrección y de incertidumbre las calcula
/// el motor con mínimos cuadrados; aquí se muestran para revisarlas.
/// </summary>
public sealed class AuxiliaryEditorViewModel : CertificateEditorViewModel<AuxiliaryPointViewModel>
{
    private const int MinimumPointsForLine = 2;

    /// <summary>Crea el editor a partir de una copia del instrumento.</summary>
    /// <param name="auxiliary">Copia del instrumento (no se modifica).</param>
    /// <param name="isNew"><c>true</c> si todavía no está en la biblioteca.</param>
    /// <param name="timeProvider">Fecha de hoy.</param>
    public AuxiliaryEditorViewModel(InstrumentoAuxiliar auxiliary, bool isNew, TimeProvider timeProvider)
        : base(isNew ? string.Empty : auxiliary?.Codigo ?? string.Empty, isNew, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(auxiliary);
        LoadCommon(auxiliary.Codigo, auxiliary.Descripcion, auxiliary.Marca, auxiliary.Modelo, auxiliary.NumeroSerie, auxiliary.Certificado, auxiliary.Origen,
            auxiliary.FechaCalibracion, auxiliary.VigenciaAnios, auxiliary.Resolucion, auxiliary.Unidad);
        foreach (PuntoCertificado point in auxiliary.Puntos ?? [])
        {
            Points.Add(AuxiliaryPointViewModel.FromModel(point));
        }

        StartTracking();
        if (isNew)
        {
            MarkDirty();
        }
    }

    /// <inheritdoc />
    public override InstrumentKind Kind => InstrumentKind.Auxiliary;

    /// <summary>
    /// Recta de corrección de la lectura (indicación + corrección frente a indicación) con los puntos válidos, p. ej.
    /// «Lectura corregida = 0,99876·x + 0,0123»; o qué falta para calcularla.
    /// </summary>
    public string CorrectionLineText => TryBuildPointsModel(out InstrumentoAuxiliar? model)
        ? Describe("Lectura corregida", model.RectaCorreccionMedicion())
        : "Escribe al menos dos puntos válidos para ver la recta de corrección.";

    /// <summary>Recta de la incertidumbre expandida frente a la lectura; o qué falta para calcularla.</summary>
    public string UncertaintyLineText => TryBuildPointsModel(out InstrumentoAuxiliar? model)
        ? Describe("Incertidumbre", model.RectaIncertidumbre())
        : string.Empty;

    /// <inheritdoc />
    public override IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        AddCommonParseProblems(problems);
        AddPointProblems(problems);
        if (problems.Count == 0)
        {
            problems.AddRange(InstrumentLibraryValidator.ValidateAuxiliary(BuildModel(), Today));
        }

        return problems;
    }

    /// <inheritdoc />
    public override void ApplyTo(BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(library);
        InstrumentoAuxiliar model = BuildModel();
        int index = IsNew ? -1 : library.Auxiliares.FindIndex(auxiliary => auxiliary.Codigo == OriginalCode);
        if (index >= 0)
        {
            library.Auxiliares[index] = model;
        }
        else
        {
            library.Auxiliares.Add(model);
        }
    }

    /// <inheritdoc />
    protected override AuxiliaryPointViewModel CreatePoint() => new();

    /// <inheritdoc />
    protected override AuxiliaryPointViewModel ClonePoint(AuxiliaryPointViewModel point) => point.Clone();

    /// <inheritdoc />
    protected override void OnPointsChanged()
    {
        OnPropertyChanged(nameof(CorrectionLineText));
        OnPropertyChanged(nameof(UncertaintyLineText));
    }

    private static string Describe(string what, RectaAjuste line) =>
        string.Create(CultureInfo.CurrentCulture, $"{what} = {line.Pendiente:G8}·x {(line.Interseccion < 0 ? "−" : "+")} {Math.Abs(line.Interseccion):G8}");

    private bool TryBuildPointsModel([NotNullWhen(true)] out InstrumentoAuxiliar? model)
    {
        List<PuntoCertificado> points = Points.Where(point => point.IsComplete).Select(point => point.ToModel()).ToList();
        model = points.Count >= MinimumPointsForLine ? new InstrumentoAuxiliar { Puntos = points } : null;
        return model is not null;
    }

    private InstrumentoAuxiliar BuildModel()
    {
        if (CalibrationDate is not { } date || Points.Any(point => !point.IsComplete))
        {
            throw new InvalidOperationException("Hay campos del instrumento sin completar o no válidos.");
        }

        return new InstrumentoAuxiliar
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
            Puntos = [.. Points.Select(point => point.ToModel())],
        };
    }
}
