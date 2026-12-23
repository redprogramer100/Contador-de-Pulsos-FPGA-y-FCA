namespace ElectronicaLab.Application.Email;

/// <summary>
/// Genera el HTML de los correos a partir de las plantillas del diseñador (QA-014). La implementación escapa cada valor
/// con <c>WebUtility.HtmlEncode</c> y no deja marcadores sin reemplazar.
/// </summary>
public interface IEmailTemplateRenderer
{
    /// <summary>Plantilla del código de restablecimiento.</summary>
    const string ResetCodeTemplate = "codigo-restablecimiento";

    /// <summary>Plantilla del aviso de cambio de contraseña.</summary>
    const string PasswordChangedTemplate = "aviso-cambio-contrasena";

    /// <summary>Rellena una plantilla.</summary>
    /// <param name="templateName">Nombre sin extensión.</param>
    /// <param name="values">Valores de los marcadores <c>{{Nombre}}</c> (en texto plano; se escapan).</param>
    /// <returns>HTML, o <c>null</c> si la plantilla no existe (se envía solo texto plano o el HTML de reserva).</returns>
    string? Render(string templateName, IReadOnlyDictionary<string, string> values);
}
