namespace ElectronicaLab.Tests.Architecture;

/// <summary>
/// QA4-001 (defensa en profundidad): <c>viOpen</c> solo se llama desde un sitio del código fuente y siempre después de la
/// lista blanca de <c>VisaResourcePolicy</c>. Así un cambio futuro no puede abrir COM11 (la CNC) por VISA sin que falle esta prueba.
/// </summary>
public sealed class VisaOpenGuardTests
{
    private const string ViOpenCall = "VisaNative.Open(";

    [Fact]
    public void ViOpen_IsCalledOnlyFromTheVisaFactory_AfterTheWhitelist()
    {
        // Arrange
        string sourceRoot = Path.Combine(FindRepositoryRoot(), "src");
        string[] callers = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => File.ReadAllText(path).Contains(ViOpenCall, StringComparison.Ordinal))
            .ToArray();

        // Act
        string caller = Assert.Single(callers);
        string text = File.ReadAllText(caller);
        int guard = text.IndexOf("VisaResourcePolicy.ThrowIfNotAllowed(resourceName)", StringComparison.Ordinal);
        int open = text.IndexOf(ViOpenCall, StringComparison.Ordinal);

        // Assert
        Assert.EndsWith("VisaScpiTransport.cs", caller, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(text, ViOpenCall));
        Assert.True(guard >= 0 && guard < open, "La lista blanca debe comprobarse antes de VisaNative.Open.");
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ElectronicaLab.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("No se encontró ElectronicaLab.sln por encima de la carpeta de las pruebas.");
    }
}
