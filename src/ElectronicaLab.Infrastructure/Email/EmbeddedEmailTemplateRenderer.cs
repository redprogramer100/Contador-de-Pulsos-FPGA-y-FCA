using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.Email;

namespace ElectronicaLab.Infrastructure.Email;

/// <summary>
/// Plantillas HTML del diseñador (<c>Email/Templates/*.html</c>, recurso incrustado; QA-014). Cada marcador
/// <c>{{Nombre}}</c> se sustituye por su valor escapado con <see cref="WebUtility.HtmlEncode(string)"/>. Si queda algún
/// marcador sin valor se lanza <see cref="InvalidOperationException"/> para no enviar un correo a medias.
/// </summary>
public sealed partial class EmbeddedEmailTemplateRenderer : IEmailTemplateRenderer
{
    private const string ResourcePrefix = "ElectronicaLab.Infrastructure.Email.Templates.";
    private static readonly ConcurrentDictionary<string, string?> Cache = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string? Render(string templateName, IReadOnlyDictionary<string, string> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateName);
        ArgumentNullException.ThrowIfNull(values);
        string? template = Cache.GetOrAdd(templateName, LoadTemplate);
        if (template is null)
        {
            return null;
        }

        var missing = new List<string>();
        string html = PlaceholderPattern().Replace(template, match =>
        {
            string name = match.Groups["name"].Value;
            if (values.TryGetValue(name, out string? value))
            {
                return WebUtility.HtmlEncode(value);
            }

            missing.Add(name);
            return match.Value;
        });

        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"La plantilla «{templateName}» tiene marcadores sin valor: {string.Join(", ", missing)}.");
        }

        return html;
    }

    private static string? LoadTemplate(string templateName)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourcePrefix + templateName + ".html");
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"\{\{(?<name>[A-Za-z]+)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();
}
