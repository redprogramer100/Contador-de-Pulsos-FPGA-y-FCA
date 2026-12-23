# ADR 0001: Solución WPF .NET 8 en cuatro capas con Generic Host y MVVM

- **Estado:** Aceptado. **Superado en parte por el ADR 0010** (2026-11-23) en lo relativo al marco de destino (TFM) de Desktop y Tests: ver la nota al final.
- **Fecha:** 2026-11-05

## Contexto
"Electrónica Lab" sustituye a una app WinForms (`PDG`) donde la lógica (login, adquisición FPGA/FCA3100, cálculos) vivía en los formularios. Necesitamos: probar la lógica sin hardware, cambiar la fuente de medición sin tocar la UI, y que programador y diseñador trabajen en paralelo. Restricción: solo hay SDK .NET 8.0.402 (LTS, soporte hasta nov-2026; ver riesgos). Un solo puesto de trabajo Windows, sin servidor.

Atributos de calidad (prioridad): seguridad de credenciales (alta), mantenibilidad/capacidad de prueba (alta), disponibilidad local sin red (alta), rendimiento de UI en tiempo real (media), portabilidad (baja: solo Windows por VISA/DPAPI).

## Opciones consideradas
1. **Un solo proyecto WPF con carpetas** — lo más rápido; pero nada impide que la UI hable con EF o con el puerto serie, y las pruebas arrastran WPF.
2. **Cuatro capas: Domain / Application / Infrastructure / Desktop (+ Tests)** — reglas de dependencia comprobables por compilador; coste: 4 proyectos y algo de ceremonia.
3. **Capas + proceso de adquisición separado (Worker Service)** — aísla el hardware de la HMI; sobredimensionado para un único puesto y un único usuario.

## Decisión
Opción 2. Dependencias solo hacia adentro: `Desktop → Application → Domain` e `Infrastructure → Application → Domain`; Desktop referencia Infrastructure **solo** para registrar la DI en `App.xaml.cs`. MVVM con CommunityToolkit.Mvvm, Generic Host (`Microsoft.Extensions.Hosting`) para DI, `IOptions` validadas al arrancar (`ValidateDataAnnotations().ValidateOnStart()`) y Serilog. `Directory.Build.props` (nullable, advertencias como errores, analizadores, metadatos © 2026 Electrónica Lab) y `Directory.Packages.props` (versiones exactas).

Marcos de destino: Domain/Application `net8.0` (sin nada de Windows), Infrastructure `net8.0-windows` (DPAPI, VISA), Desktop y Tests `net8.0-windows10.0.19041.0` (lo exige ScottPlot/SkiaSharp, ADR 0004). *Superado: desde que se retiró ScottPlot (ADR 0010, `docs/arquitectura.md` §12.4) Desktop y Tests vuelven a `net8.0-windows`; Calibration es `net8.0` (ADR 0009).*

## Consecuencias
- Se gana: lógica probable con xUnit + NSubstitute sin UI ni hardware; pruebas de arquitectura (`tests/.../Architecture/LayerDependencyTests.cs`) que fallan si Domain/Application referencian EF, MailKit o WPF.
- Trampa conocida: dentro de `ElectronicaLab.*` el nombre corto `Application` es el namespace de la capa. En WPF usar siempre `System.Windows.Application`.
- `DbContext` en WPF: no hay scope por petición → `IDbContextFactory<T>` detrás de `IIdentityUnitOfWorkFactory`.
- Tareas: programador → composition root, `AddApplication()` / `AddInfrastructure(config)`; diseñador → recursos XAML (ver `docs/arquitectura.md`).
- Vigilar: .NET 8 sale de soporte el 10-nov-2026. Planificar migración a .NET 10 LTS (cambiar TFM y paquetes 8.0.x → 10.0.x en `Directory.Packages.props`) en cuanto se instale el SDK 10.

## Nota (2026-11-23): superado en parte por el ADR 0010
La estructura en capas, el Generic Host y MVVM siguen vigentes. Lo que cambió: la fuente simulada del panel antiguo y la gráfica ScottPlot se retiraron del código (ver ADR 0004 y 0005, ambos superados) y, sin SkiaSharp, Desktop y Tests usan `net8.0-windows` en lugar de `net8.0-windows10.0.19041.0`. Detalle en `docs/arquitectura.md` §12.4.
