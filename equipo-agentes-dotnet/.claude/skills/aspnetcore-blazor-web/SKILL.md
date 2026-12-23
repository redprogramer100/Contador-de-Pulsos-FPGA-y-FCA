---
name: aspnetcore-blazor-web
description: "Desarrollo web con .NET 8+: ASP.NET Core (Minimal APIs, controladores, OpenAPI), Blazor Web App (Server/WebAssembly/Auto), SignalR para datos en tiempo real, autenticación y autorización, validación, manejo de errores y despliegue. Úsala al crear o revisar una aplicación web, una API REST, un panel de supervisión web o un dashboard que muestre datos de planta en vivo."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Basada en la documentación oficial de ASP.NET Core y Blazor (Microsoft Learn)
  https://learn.microsoft.com/aspnet/core/  y en OWASP ASVS / Top 10 (CC BY-SA 4.0) https://owasp.org
-->

# Web con ASP.NET Core y Blazor

## Elegir el modelo

| Modelo | Cuándo | Cuidado con |
|---|---|---|
| **Blazor Server** (render interactivo en servidor) | Intranet, pocos cientos de usuarios, acceso directo a servicios y BD | Requiere conexión estable; cada usuario mantiene un circuito en memoria. |
| **Blazor WebAssembly** | Muchos usuarios, trabajo offline, alojar como estáticos | El código se descarga al navegador: **ningún secreto ni regla de seguridad solo en el cliente**. |
| **Auto** | Primera carga rápida y luego WASM | Más complejo de depurar. |
| **Minimal API** | Endpoints simples, microservicios, edge | Agrupa con `MapGroup`, no un `Program.cs` de 2000 líneas. |
| **Controladores MVC/API** | APIs grandes con filtros y convenciones | — |

Plantillas: `dotnet new blazor -int Server` (o `WebAssembly`/`Auto`), `dotnet new webapi`.

## Estructura de una API Minimal limpia

```csharp
/// <summary>Endpoints de órdenes de producción.</summary>
public static class ProductionOrderEndpoints
{
    public static RouteGroupBuilder MapProductionOrders(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/production-orders")
                       .WithTags("Órdenes de producción")
                       .RequireAuthorization();

        group.MapGet("/{id:int}", GetByIdAsync);
        group.MapPost("/", CreateAsync).RequireAuthorization("Supervisor");
        return group;
    }

    private static async Task<Results<Ok<ProductionOrderDto>, NotFound>> GetByIdAsync(
        int id, IProductionOrderService service, CancellationToken ct)
    {
        var order = await service.GetAsync(id, ct);
        return order is null ? TypedResults.NotFound() : TypedResults.Ok(order);
    }

    private static async Task<Results<Created<ProductionOrderDto>, ValidationProblem>> CreateAsync(
        CreateProductionOrderRequest request, IProductionOrderService service, CancellationToken ct)
    {
        var errors = request.Validate();
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        var created = await service.CreateAsync(request, ct);
        return TypedResults.Created($"/api/production-orders/{created.Id}", created);
    }
}
```

- La lógica vive en `Application`; los endpoints solo traducen HTTP ↔ casos de uso.
- DTOs de entrada y salida separados de las entidades (nunca expongas la entidad EF directamente).
- Errores con `ProblemDetails`: `builder.Services.AddProblemDetails(); app.UseExceptionHandler();`.
- OpenAPI: en .NET 9+ `builder.Services.AddOpenApi(); app.MapOpenApi();`; en .NET 8 se usa Swashbuckle. Verifica la versión del SDK antes de elegir.

## Blazor: componentes claros

- Un componente = una responsabilidad. Lógica en una clase de servicio o en un `@code` corto; si crece, pásalo a `Componente.razor.cs` (partial).
- Parámetros con `[Parameter]` y `[EditorRequired]` cuando sean obligatorios.
- Formularios con `EditForm` + `DataAnnotationsValidator` + `ValidationMessage`. La validación del cliente es **comodidad**; la del servidor es **obligatoria**.
- Estados visibles siempre: cargando (skeleton/spinner), vacío ("Aún no hay órdenes. Crea la primera."), error (qué pasó y qué hacer).
- Accesibilidad: `<label for>`, roles ARIA solo cuando el HTML no basta, foco gestionado al abrir diálogos.

## Tiempo real con SignalR (dashboards de planta)

```csharp
/// <summary>Hub al que se conectan los paneles para recibir valores de proceso.</summary>
[Authorize]
public sealed class ProcessHub : Hub<IProcessClient> { }

public interface IProcessClient
{
    Task TagValuesChanged(IReadOnlyList<TagValueDto> values);
}
```

Un `BackgroundService` lee del servicio de adquisición y publica **lotes** con `IHubContext<ProcessHub, IProcessClient>` a 1–5 Hz, no un mensaje por cada cambio. Usa grupos (`Groups.AddToGroupAsync`) por línea o área para no enviar todo a todos.

## Seguridad web (mínimo obligatorio)

- HTTPS y HSTS en producción; cookies `Secure`, `HttpOnly`, `SameSite`.
- Autenticación: ASP.NET Core Identity, o OpenID Connect contra el proveedor de la empresa (Entra ID, Keycloak). No inventes tu propio sistema de contraseñas.
- Autorización por **políticas** y roles (`Operador`, `Supervisor`, `Mantenimiento`, `Administrador`); comprueba permisos en el servidor en cada endpoint y cada hub.
- Antiforgery en formularios (Blazor lo trae con `app.UseAntiforgery()`).
- CORS con orígenes explícitos, nunca `AllowAnyOrigin` con credenciales.
- Limitación de peticiones: `builder.Services.AddRateLimiter(...)` en login y endpoints costosos.
- Cabeceras: Content-Security-Policy, `X-Content-Type-Options: nosniff`.
- Detalle completo en la skill `dotnet-security`.

## Observabilidad y salud

- Logging estructurado (`ILogger` con plantillas: `logger.LogInformation("Orden {OrderId} creada", id)`), sin datos sensibles.
- `builder.Services.AddHealthChecks()` + `app.MapHealthChecks("/health")`, incluyendo comprobación de BD y de conexión a PLC si aplica.

## Pruebas

- Integración con `WebApplicationFactory<Program>` (paquete `Microsoft.AspNetCore.Mvc.Testing`).
- Componentes Blazor con **bUnit**; extremo a extremo con **Playwright**. Ver skill `dotnet-testing`.

## Lista de verificación

- [ ] ¿Endpoints finos, lógica en Application y DTOs separados?
- [ ] ¿Validación en el servidor y errores como ProblemDetails?
- [ ] ¿Autorización comprobada en servidor, incluido SignalR?
- [ ] ¿Estados de carga, vacío y error en cada pantalla?
- [ ] ¿Tiempo real por lotes y con frecuencia limitada?
