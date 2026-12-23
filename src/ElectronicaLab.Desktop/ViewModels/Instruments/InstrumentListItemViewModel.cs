using ElectronicaLab.Application.InstrumentLibrary;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Instrumento de la lista de la izquierda (solo lectura): código, descripción y vigencia del certificado.</summary>
/// <param name="Kind">Patrón o auxiliar.</param>
/// <param name="Code">Código.</param>
/// <param name="Description">Descripción.</param>
/// <param name="Validity">Vigencia del certificado en la fecha de hoy.</param>
public sealed record InstrumentListItemViewModel(InstrumentKind Kind, string Code, string Description, CertificateValidityInfo Validity)
{
    /// <summary>Grupo para la lista («Patrones» o «Instrumentos auxiliares»).</summary>
    public string Group => Kind == InstrumentKind.Standard ? "Patrones" : "Instrumentos auxiliares";

    /// <summary>Estado de vigencia (para el color del indicador).</summary>
    public CertificateValidityStatus ValidityStatus => Validity.Status;

    /// <summary>Texto de vigencia.</summary>
    public string ValidityText => Validity.Text;

    /// <summary>Texto para listas y lectores de pantalla.</summary>
    /// <returns>«FL PR 02 · Medidor electromagnético · Vigente hasta…».</returns>
    public override string ToString() => $"{Code} · {Description} · {ValidityText}";
}
