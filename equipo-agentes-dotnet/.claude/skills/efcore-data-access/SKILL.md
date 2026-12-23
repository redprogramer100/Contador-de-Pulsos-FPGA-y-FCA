---
name: efcore-data-access
description: "Acceso a datos con Entity Framework Core 8+ y SQL en .NET: diseño de entidades y configuración con IEntityTypeConfiguration, migraciones, repositorios y unidad de trabajo, consultas eficientes (AsNoTracking, proyecciones, paginación, evitar N+1), concurrencia optimista, DbContext en WPF vs web, y almacenamiento de series de tiempo para histórico industrial. Úsala al crear o revisar modelos de datos, consultas o migraciones."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Temas inspirados en "efcore-patterns" y "database-performance" de Aaronontheweb/dotnet-skills
  (MIT License, (c) 2025 Aaron Stannard) https://github.com/Aaronontheweb/dotnet-skills
  y en la documentación oficial de EF Core (https://learn.microsoft.com/ef/core/).
-->

# Acceso a datos con EF Core

## Ubicación en la arquitectura

- Entidades en `Domain` (sin atributos de EF si se puede). Configuración EF y `DbContext` en `Infrastructure`.
- `Application` define interfaces (`IOrderRepository`, `IUnitOfWork`) o casos de uso que usan el contexto a través de abstracciones mínimas. No crees repositorios genéricos que solo envuelven `DbSet`: aportan poco.

## Configuración

```csharp
/// <summary>Mapeo de la entidad ProductionOrder.</summary>
internal sealed class ProductionOrderConfiguration : IEntityTypeConfiguration<ProductionOrder>
{
    public void Configure(EntityTypeBuilder<ProductionOrder> builder)
    {
        builder.ToTable("ProductionOrders");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Code).HasMaxLength(30).IsRequired();
        builder.HasIndex(o => o.Code).IsUnique();
        builder.Property(o => o.Quantity).HasPrecision(18, 3);
        builder.Property(o => o.RowVersion).IsRowVersion();   // concurrencia optimista (SQL Server)
    }
}
// En el DbContext: modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
```

## Ciclo de vida del DbContext

| App | Cómo |
|---|---|
| Web | `AddDbContext<AppDbContext>` (Scoped, uno por petición) |
| WPF / Avalonia | `AddDbContextFactory<AppDbContext>` y `await using var db = await factory.CreateDbContextAsync(ct);` por operación. **Nunca** un DbContext vivo durante toda la app. |
| Worker / adquisición | Factory o `IServiceScopeFactory` por ciclo de trabajo |
| Blazor Server | Factory por operación (el circuito vive mucho) |

## Consultas eficientes

- Lecturas: `AsNoTracking()` y **proyección** a DTO con `Select`, en lugar de cargar entidades completas.
- Paginación siempre en la BD: `OrderBy(...).Skip(...).Take(...)`, y límite máximo de filas.
- Evita N+1: `Include` puntual o, mejor, proyección; revisa el SQL con `LogTo` o `ToQueryString()`.
- `AsSplitQuery()` cuando un `Include` de varias colecciones explota en filas.
- Async en todo (`ToListAsync(ct)`), con `CancellationToken`.
- Operaciones masivas: `ExecuteUpdateAsync` / `ExecuteDeleteAsync` (EF Core 7+) en lugar de cargar y guardar fila a fila.

## Migraciones

```bash
dotnet ef migrations add AddProductionOrders -p src/MiApp.Infrastructure -s src/MiApp.Wpf
dotnet ef migrations script --idempotent -o migrations.sql
```

- Revisa cada migración generada antes de aplicarla; nombres descriptivos.
- En producción aplica scripts idempotentes o *migration bundles* (`dotnet ef migrations bundle`), no `Database.Migrate()` a ciegas en un equipo de planta sin respaldo.
- Cambios destructivos (borrar columna) en dos versiones: dejar de usar → borrar.

## Concurrencia y transacciones

- Concurrencia optimista con `RowVersion` (SQL Server) o token de concurrencia; captura `DbUpdateConcurrencyException` y explica al usuario: "Otra persona modificó esta receta. Recarga para ver los cambios."
- `SaveChangesAsync` ya es transaccional; usa transacción explícita solo si abarcas varias operaciones.

## Proveedores

| BD | Paquete | Cuándo |
|---|---|---|
| SQL Server | `Microsoft.EntityFrameworkCore.SqlServer` | Entorno Microsoft corporativo |
| PostgreSQL | `Npgsql.EntityFrameworkCore.PostgreSQL` | Libre, robusto; con TimescaleDB para series de tiempo |
| SQLite | `Microsoft.EntityFrameworkCore.Sqlite` | Escritorio local, panel HMI autónomo |

## Histórico industrial (series de tiempo)

- Tabla estrecha `(TagId int, Timestamp datetime2/timestamptz, Value float, Quality smallint)`, clave/índice `(TagId, Timestamp)`.
- Inserción por lotes (cada 1–5 s) desde un `Channel`, no un `SaveChanges` por valor. Para alto volumen usa `SqlBulkCopy` / `COPY` de Npgsql.
- Retención y compactación (agregados por minuto/hora) planificadas; particionado por tiempo o hypertables de TimescaleDB.
- Guarda siempre en **UTC**; convierte a hora local solo al mostrar.

## Lista de verificación

- [ ] ¿Configuración con `IEntityTypeConfiguration` y longitudes/precisiones definidas?
- [ ] ¿DbContext de vida corta en escritorio (factory)?
- [ ] ¿Lecturas con AsNoTracking + proyección + paginación?
- [ ] ¿Migraciones revisadas y estrategia de despliegue segura?
- [ ] ¿Conflictos de concurrencia manejados con un mensaje claro?
- [ ] ¿Fechas en UTC?
