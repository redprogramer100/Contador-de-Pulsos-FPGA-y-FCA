---
name: dotnet-testing
description: "Estrategia y técnicas de pruebas para .NET: xUnit, dobles de prueba con NSubstitute, pruebas de ViewModels WPF, integración con WebApplicationFactory y Testcontainers, componentes Blazor con bUnit, extremo a extremo con Playwright, UI de escritorio con FlaUI, pruebas contra simuladores de PLC, cobertura con coverlet y mutación con Stryker.NET. Úsala al escribir, organizar o revisar pruebas, o al decidir qué probar primero."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Temas inspirados en las skills de pruebas de Aaronontheweb/dotnet-skills (testcontainers, playwright-blazor,
  snapshot-testing, crap-analysis; MIT License, (c) 2025 Aaron Stannard) https://github.com/Aaronontheweb/dotnet-skills
  Licencias de herramientas indicadas según sus repositorios a la fecha de escritura: verifícalas.
-->

# Pruebas en .NET

## Qué probar primero (por riesgo)

1. Reglas de negocio y cálculos (dominio): precios, recetas, escalado de señales, conversiones de unidades.
2. Lógica que puede **perder o corromper datos** o **mover una máquina**: guardados, escrituras al PLC, alarmas.
3. ViewModels: comandos, `CanExecute`, validación, estados de carga/error.
4. Integración con BD, API y PLC (con contenedores o simuladores).
5. Flujos de usuario críticos de extremo a extremo (pocos, estables).

## Herramientas

| Necesidad | Herramienta | Licencia |
|---|---|---|
| Marco de pruebas | xUnit (v2 o v3) | Apache-2.0 |
| Dobles de prueba | NSubstitute | BSD-3-Clause |
| Aserciones legibles | Las de xUnit, **Shouldly** o **AwesomeAssertions** (fork comunitario de FluentAssertions) | Verificar |
| Tiempo controlado | `TimeProvider` + `FakeTimeProvider` (`Microsoft.Extensions.TimeProvider.Testing`) | MIT |
| Integración web | `Microsoft.AspNetCore.Mvc.Testing` (WebApplicationFactory) | MIT |
| BD/Broker reales | Testcontainers for .NET | MIT |
| Componentes Blazor | bUnit | MIT |
| Extremo a extremo web | Microsoft.Playwright | Apache-2.0 |
| UI de escritorio WPF | FlaUI (UIA3) | MIT |
| Cobertura | coverlet.collector + ReportGenerator | MIT / Apache-2.0 |
| Mutación | Stryker.NET | Apache-2.0 |

> **Ojo:** FluentAssertions 8+ cambió a licencia comercial para uso comercial. Si el proyecto ya lo usa, avisa al usuario; para proyectos nuevos usa Shouldly, AwesomeAssertions o las aserciones de xUnit.

## Convenciones

- Proyecto de prueba por proyecto de producción: `MiApp.Domain.Tests`, etc.
- Nombre: `Metodo_Escenario_ResultadoEsperado` (`Write_ValueAboveMax_ThrowsAndDoesNotWrite`).
- Patrón **Arrange / Act / Assert** con una línea en blanco entre bloques. Una razón de fallo por prueba.
- Sin `Thread.Sleep`: usa `FakeTimeProvider`, `TaskCompletionSource` o esperas con condición y timeout.
- Datos de prueba con `[Theory]` + `[InlineData]` / `[MemberData]` para casos límite.

```csharp
[Theory]
[InlineData(-0.1)]
[InlineData(100.1)]
public async Task WriteSetpoint_OutOfRange_IsRejectedAndNotSentToPlc(double value)
{
    var plc = Substitute.For<IPlcClient>();
    var sut = new SetpointService(plc, TankLevelTag(min: 0, max: 100), Substitute.For<IAuditLog>());

    var result = await sut.WriteAsync(value, CancellationToken.None);

    Assert.False(result.IsSuccess);
    await plc.DidNotReceiveWithAnyArgs().WriteAsync(default!, default!, default);
}
```

## Casos límite que siempre se revisan

Nulos y vacíos · límites exactos (0, máx, máx+1) · textos largos y Unicode · fechas (cambio de horario, zona horaria, 29-feb) · cultura (`,` vs `.` decimal: prueba con `es-ES` y `en-US`) · cancelación · timeout · excepción del servicio · concurrencia (doble clic, dos usuarios) · reconexión · **calidad de dato mala** · PLC desconectado a mitad de escritura.

## Integración

- Web: `WebApplicationFactory<Program>` (expón `public partial class Program;` en el proyecto web) y sustituye servicios externos con `ConfigureTestServices`.
- BD: Testcontainers con la misma BD que producción (PostgreSQL/SQL Server). SQLite en memoria solo para pruebas rápidas, sabiendo que difiere.
- PLC: contenedor `opc-plc` para OPC UA, esclavo Modbus en proceso, o `SimulatedPlcClient` con fallos inyectados (ver `industrial-plc-communication`).
- Marca las pruebas lentas: `[Trait("Category", "Integration")]` y filtra con `dotnet test --filter Category!=Integration` en el ciclo rápido.

## UI

- Blazor: bUnit para componentes; Playwright para 3–10 flujos críticos (login, crear orden, reconocer alarma).
- WPF: la mayoría de la lógica se prueba en ViewModels. FlaUI solo para humo de pantallas clave, en Windows y con `AutomationProperties.AutomationId` en los controles.

## Comandos

```bash
dotnet test --collect:"XPlat Code Coverage"
reportgenerator -reports:"**/coverage.cobertura.xml" -targetdir:"coverage" -reporttypes:Html
dotnet stryker   # en el proyecto de pruebas, para medir la calidad de las pruebas en código crítico
```

Cobertura orientativa: dominio y servicios críticos ≥ 80 %. La cobertura no prueba calidad; la mutación sí ayuda.

## Lista de verificación

- [ ] ¿Las reglas de negocio y escrituras críticas tienen pruebas con casos límite?
- [ ] ¿Pruebas deterministas (sin Sleep, sin depender de la hora real ni de la cultura del equipo)?
- [ ] ¿Integración con dependencias reales en contenedor o simulador?
- [ ] ¿Pruebas lentas separadas por categoría?
- [ ] ¿Licencias de las herramientas de prueba revisadas?
