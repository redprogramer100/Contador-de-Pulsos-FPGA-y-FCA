# ADR 0005: Fuente de medición enchufable (`IMeasurementSource`) con simulador en esta iteración

- **Estado:** Superado por el ADR 0010 (2026-11-23). `IMeasurementSource`, `SimulatedMeasurementSource`, `IMeasurementSession`/`MeasurementSession` y la fórmula de error (V_IBP − V_patrón)/V_patrón se retiraron del código: la adquisición la hace el asistente con `IRowAcquirer`/`Fca3100RowAcquirer` (ADR 0008, 0009) y el cálculo el motor copiado de FlujoCal (MF y E = (1 − MF)·100). Ver `docs/arquitectura.md` §11 y §12.4. Se conserva como historia.
- **Fecha:** 2026-11-05

## Contexto
El banco compara un IBP contra un patrón. Los pulsos y la frecuencia vienen de un contador FPGA (puerto serie) y de un Tektronix FCA3100 (USB/VISA, SCPI). En esta iteración no se conecta hardware: se quiere evaluar la UI con datos realistas y, después, enchufar los equipos sin tocar la UI. La conversión es la misma para cualquier equipo: Q [L/min] = f / K × 60; V [L] = N / K; E [%] = (V_IBP − V_patrón) / V_patrón × 100.

## Opciones consideradas
1. **Interfaz de fuente cruda (`IMeasurementSource`) + sesión de dominio (`IMeasurementSession`)** — el equipo solo entrega pulsos/frecuencia; los cálculos con factores K están en un solo sitio y se prueban sin hardware.
2. La fuente entrega ya caudal y volumen — duplica la conversión en cada driver.
3. Worker Service separado con IPC — sobredimensionado para un puesto.

**Forma de publicación:** eventos .NET (elegido; varios consumidores: números y gráfica) vs `IAsyncEnumerable` (un consumidor) vs `System.Reactive` (dependencia extra).

## Decisión
Opción 1 con eventos:
- `IMeasurementSource` (Application) → implementaciones en Infrastructure: `SimulatedMeasurementSource` (ahora; parámetros en `SimulatedSource`: frecuencia nominal, sesgo del IBP, ruido, rampa), `Fca3100MeasurementSource` (VISA/SCPI) y `FpgaSerialMeasurementSource` (futuro).
- Se elige la implementación con `Measurement:Source` en appsettings (registro condicional en DI).
- `IMeasurementSession` (Application) aplica factores K, cronometra con `TimeProvider`, calcula error y publica `MeasurementSnapshot`.
- Calidad del dato (`ReadingQuality`) obligatoria; ante fallo de comunicación la fuente pasa a `Faulted` y la UI lo muestra (no congela el último valor como si fuera bueno).
- Hilos: eventos en segundo plano; el ViewModel guarda la última fotografía y refresca la UI con `DispatcherTimer` de ~100 ms.

## Consecuencias
- La UI y las pruebas no cambian al pasar a hardware real.
- Para FCA3100 hará falta NI-VISA o Keysight IO Libraries instalado (en el PC ya existe `IVI Foundation\VISA` en el PATH) y decidir el wrapper .NET (`Ivi.Visa` / NationalInstruments.Visa): **ADR futuro** cuando se integre.
- Pendiente (fuera del MVP): termohigrómetro/transmisores (`AmbientConditions`, hoy `null`), histórico de mediciones y reportes de calibración.
- Tareas: programador → `MeasurementSession`, `SimulatedMeasurementSource`, `ConnectMeasurementSourceStartupTask`, `MeasurementPanelViewModel`; pruebas → fórmulas, cronómetro con `FakeTimeProvider` propio, reinicio, K inválido.
