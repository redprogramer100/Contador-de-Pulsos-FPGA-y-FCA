---
name: dotnet-solution-architecture
description: "Estructura de soluciones .NET 8+ por capas (Domain, Application, Infrastructure, presentación) para apps de escritorio WPF, web ASP.NET Core/Blazor e industriales HMI/SCADA. Úsala al crear una solución nueva, añadir un proyecto, configurar Directory.Build.props, gestión central de paquetes NuGet, inyección de dependencias con Generic Host o configuración con IOptions."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Temas inspirados en las skills "project-structure", "package-management", "dependency-injection" y
  "configuration" de Aaronontheweb/dotnet-skills (MIT License, (c) 2025 Aaron Stannard)
  https://github.com/Aaronontheweb/dotnet-skills
  Formato SKILL.md según la especificación Agent Skills (anthropics/skills, Apache-2.0).
-->

# Arquitectura de soluciones .NET

Objetivo: que cualquier aplicación (escritorio, web o industrial) tenga **la misma forma reconocible**, para que una persona nueva sepa dónde está cada cosa sin preguntar.

## 1. Elige el tipo de aplicación

| Necesidad del usuario | Presentación recomendada | Notas |
|---|---|---|
| App de escritorio Windows, rica, con hardware local | **WPF** (.NET 8+) | Madura, MVVM, mucho control visual. |
| Escritorio multiplataforma (Windows/Linux/macOS, paneles industriales Linux) | **Avalonia UI** (MIT) | XAML muy parecido a WPF; útil en paneles HMI con Linux. |
| Web interna, panel de gestión, formularios | **Blazor Web App** (Server o WebAssembly) | C# en todo el stack; Server para intranet, WASM si hay muchos usuarios. |
| API para otras apps, móviles o PLC/edge | **ASP.NET Core Minimal API** o controladores | OpenAPI, versionado. |
| HMI / SCADA local junto a la máquina | **WPF o Avalonia** + servicio de adquisición | La UI nunca habla directo con el PLC: pasa por un servicio. |
| SCADA distribuido / supervisión remota | **Worker Service** (adquisición) + **ASP.NET Core + SignalR** + Blazor | El worker lee los PLC, publica a la web en tiempo real. |

Si dudas entre dos, dilo al usuario con la ventaja principal de cada una.

## 2. Estructura estándar

```
MiApp.sln
├── Directory.Build.props          # Ajustes comunes a todos los proyectos
├── Directory.Packages.props       # Versiones NuGet centralizadas (CPM)
├── .editorconfig
├── src/
│   ├── MiApp.Domain/              # Entidades, value objects, reglas. Sin dependencias externas.
│   ├── MiApp.Application/         # Casos de uso, interfaces (IRepository, IPlcClient, IDialogService), DTOs
│   ├── MiApp.Infrastructure/      # EF Core, archivos, HTTP, drivers de PLC (OPC UA, Modbus, S7)
│   ├── MiApp.Wpf/                 # Escritorio (o MiApp.Avalonia)
│   ├── MiApp.Web/                 # Blazor / API (si aplica)
│   └── MiApp.Acquisition/         # Worker Service de adquisición industrial (si aplica)
└── tests/
    ├── MiApp.Domain.Tests/
    ├── MiApp.Application.Tests/
    ├── MiApp.Infrastructure.Tests/   # Integración (Testcontainers, simuladores de PLC)
    └── MiApp.Wpf.Tests/              # ViewModels
```

Reglas de dependencia (de afuera hacia adentro, nunca al revés):
`Wpf/Web/Acquisition → Application → Domain` y `Infrastructure → Application → Domain`.
La presentación solo conoce `Infrastructure` en el *composition root* (`App.xaml.cs` o `Program.cs`).

## 3. Directory.Build.props

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>latest</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <AnalysisLevel>latest-recommended</AnalysisLevel>
    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
  </PropertyGroup>
</Project>
```

En el proyecto WPF: `<TargetFramework>net8.0-windows</TargetFramework>` y `<UseWPF>true</UseWPF>`.
Si `GenerateDocumentationFile` produce CS1591 en tests, desactívalo solo en `tests/Directory.Build.props`.

## 4. Gestión central de paquetes (CPM)

`Directory.Packages.props`:

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="CommunityToolkit.Mvvm" Version="8.*" />
    <PackageVersion Include="Microsoft.Extensions.Hosting" Version="8.*" />
  </ItemGroup>
</Project>
```

En cada `.csproj` solo `<PackageReference Include="CommunityToolkit.Mvvm" />` (sin versión).
Antes de fijar versiones exactas, consulta la versión estable real con `dotnet package search <id>` o nuget.org; **no inventes números de versión**. Fija versiones exactas (no `*`) antes de publicar.

## 5. Composition root con Generic Host

Escritorio (WPF):

```csharp
/// <summary>Punto de entrada: configura el host, la DI y abre la ventana principal.</summary>
public partial class App : Application
{
    private readonly IHost _host = Host.CreateDefaultBuilder()
        .ConfigureServices((context, services) =>
        {
            services.Configure<PlcOptions>(context.Configuration.GetSection(PlcOptions.SectionName));
            services.AddSingleton<IPlcClient, S7PlcClient>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();
        })
        .Build();

    protected override async void OnStartup(StartupEventArgs e)
    {
        await _host.StartAsync();
        _host.Services.GetRequiredService<MainWindow>().Show();
        base.OnStartup(e);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        await _host.StopAsync(TimeSpan.FromSeconds(5));
        _host.Dispose();
        base.OnExit(e);
    }
}
```

Web: `var builder = WebApplication.CreateBuilder(args);` y registra igual en `builder.Services`.
Agrupa registros por capa en métodos de extensión: `services.AddInfrastructure(configuration)`.

Tiempos de vida: `Singleton` para servicios sin estado o conexiones compartidas (cliente PLC), `Scoped` para `DbContext` en web, `Transient` para objetos ligeros. En WPF no hay *scope* por petición: crea un `IServiceScope` o usa `IDbContextFactory<T>`.

## 6. Configuración

- Clases de opciones con `SectionName` constante y validación: `services.AddOptions<PlcOptions>().Bind(...).ValidateDataAnnotations().ValidateOnStart();`
- `appsettings.json` + `appsettings.{Environment}.json`. **Nunca** secretos en el repositorio: usa `dotnet user-secrets` en desarrollo y variables de entorno / almacén seguro en producción.
- Parámetros de planta (IP de PLC, rack/slot, periodos de muestreo) van en configuración, no en código.

## 7. Lista de verificación

- [ ] ¿Cada proyecto tiene una responsabilidad y las dependencias van hacia adentro?
- [ ] ¿Domain no referencia EF Core, WPF, ASP.NET ni drivers?
- [ ] ¿Versiones NuGet centralizadas y verificadas (no inventadas)?
- [ ] ¿`Nullable` y advertencias como errores activos?
- [ ] ¿Configuración validada al arrancar y sin secretos en el repo?
