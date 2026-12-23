using System.Reflection;

namespace ElectronicaLab.Tests.Architecture;

/// <summary>Guardianes de la regla de dependencias (ADR 0001): fallan si una capa interna referencia algo prohibido.</summary>
public class LayerDependencyTests
{
    private static readonly Assembly DomainAssembly = typeof(ElectronicaLab.Domain.Identity.User).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(ElectronicaLab.Application.Security.IPasswordHasher).Assembly;

    private static string[] ReferencedNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();

    [Fact]
    public void Domain_DoesNotReferenceOtherLayersOrFrameworks()
    {
        var forbidden = ReferencedNames(DomainAssembly)
            .Where(n => n.StartsWith("ElectronicaLab", StringComparison.Ordinal)
                     || n.StartsWith("Microsoft.", StringComparison.Ordinal)
                     || n.StartsWith("Presentation", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(forbidden);
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore")]
    [InlineData("MailKit")]
    [InlineData("System.IO.Ports")]
    [InlineData("PresentationFramework")]
    [InlineData("ElectronicaLab.Infrastructure")]
    [InlineData("ElectronicaLab.Desktop")]
    public void Application_DoesNotReference(string forbiddenPrefix)
    {
        var hits = ReferencedNames(ApplicationAssembly)
            .Where(n => n.StartsWith(forbiddenPrefix, StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(hits);
    }
}
