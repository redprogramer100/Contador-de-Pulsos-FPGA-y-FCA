using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ElectronicaLab.Infrastructure.Persistence;

/// <summary>
/// Fábrica solo para las herramientas <c>dotnet ef</c> (generar migraciones). No se usa en tiempo de ejecución.
/// Uso: <c>dotnet ef migrations add Nombre -p src/ElectronicaLab.Infrastructure -o Persistence/Migrations</c>.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ElectronicaLabDbContext>
{
    /// <inheritdoc />
    public ElectronicaLabDbContext CreateDbContext(string[] args)
    {
        DbContextOptions<ElectronicaLabDbContext> options = new DbContextOptionsBuilder<ElectronicaLabDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;
        return new ElectronicaLabDbContext(options);
    }
}
