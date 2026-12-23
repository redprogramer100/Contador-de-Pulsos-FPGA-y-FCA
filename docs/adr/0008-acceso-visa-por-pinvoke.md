# ADR 0008: Acceso VISA al FCA3100 por P/Invoke mínimo a `visa64.dll`

- **Estado:** Aceptado
- **Fecha:** 2026-11-09

## Contexto
El contador Tektronix FCA3100 se conecta por USB (USBTMC/USB488) y se programa con SCPI a través de VISA
(recurso `USB0::0x0699::0x3xxx::<serie>::INSTR`). En el PC hay `C:\Windows\System32\visa64.dll` (componentes
compartidos de la IVI Foundation) e `Ivi.Visa.dll` 8.0 en la GAC. La app es .NET 8 y debe arrancar aunque VISA no esté
instalado o no haya equipo, y todo debe poder probarse sin hardware. El ADR 0005 dejó pendiente elegir el wrapper.

## Opciones consideradas
| Opción | Ventajas | Desventajas |
|---|---|---|
| Paquete NuGet `Kelary.Ivi.Visa` | API orientada a objetos | Paquete de terceros no oficial; distribuye un ensamblado de la IVI Foundation (licencia a verificar); sigue necesitando una implementación VISA instalada |
| Referencia a `Ivi.Visa.dll` de la GAC (ruta fija) | API oficial IVI.NET | Ensamblado .NET Framework referenciado por ruta absoluta de la GAC: frágil entre equipos y versiones; el build depende del PC |
| **P/Invoke mínimo a `visa64.dll`** | Sin dependencias ni licencias extra; API C estable desde hace décadas (VPP-4.3.2); unas 10 funciones; fallo controlado si falta la DLL | Hay que mantener las firmas a mano (pocas) y gestionar los códigos de estado |

## Decisión
P/Invoke con `LibraryImport` (generado en compilación) a `viOpenDefaultRM`, `viFindRsrc`/`viFindNext`, `viOpen`, `viWrite`,
`viRead`, `viSetAttribute(VI_ATTR_TMO_VALUE)`, `viClear`, `viStatusDesc` y `viClose`
(`Infrastructure/Instruments/Visa/VisaNative.cs`). Todo queda detrás de `IScpiTransport`/`IScpiTransportFactory`;
la lógica SCPI vive en `Fca3100Client` (Infrastructure) y el contrato `IFca3100Client` en Application.

- El gestor de recursos se abre al primer uso. Si falta `visa64.dll` (`DllNotFoundException`) o `viOpenDefaultRM` falla
  (p. ej. `0xBFFF009E` VI_ERROR_LIBRARY_NFOUND: solo están los componentes IVI, sin NI-VISA/TekVISA/Keysight), se lanza
  `InstrumentException(DriverMissing)` con un mensaje claro; la app no se cae.
- Solo procesos de 64 bits (`visa64.dll`, `ViAttrState` = 64 bits). La app ya es x64 de hecho (Windows 10 2004+, ADR 0004).
- `SimulatedFca3100Transport` responde como el equipo (IDN, SYST:ERR?, totalizado con compuerta, READ?, rango del nivel
  de disparo, fallos inyectados). Se usa en las pruebas y, con `Fca3100:Simulate = true`, en la app con rótulo "MODO SIMULACIÓN".
- Infrastructure activa `AllowUnsafeBlocks` solo porque `LibraryImport` genera código con punteros.

## Consecuencias
- Para usar el equipo real hay que instalar **NI-VISA** (recomendado; incluye el controlador USBTMC) o TekVISA/Keysight IO
  Libraries. En este PC, hoy, `viOpenDefaultRM` devuelve `0xBFFF009E`: falta esa instalación.
- Sin dependencias NuGet nuevas ni licencias que revisar.
- `Fca3100MeasurementSource : IMeasurementSource` (siguiente paso) usará `IFca3100Client` sin tocar el transporte.
