# ADR 0009: Copia controlada del motor de cálculo de FlujoCal

- **Estado:** Aceptado
- **Fecha:** 2026-11-11

## Contexto
El asistente de calibración necesita MF, KF corregido, error e incertidumbre con las mismas ecuaciones que la planilla
DMIC-LFL-PE-01/F01. FlujoCal (`..\calculos\app\src\FlujoCal.Core`, net8.0) ya las implementa y está verificado contra la
planilla. La carpeta `..\calculos\` es de solo lectura para este proyecto, no hay control de versiones y FlujoCal no
compila con las reglas de esta solución (`TreatWarningsAsErrors` + `latest-recommended`). Ver `docs/estudio-calibracion.md` §3.

## Decisión
Copia controlada (opción 2 del estudio) en el proyecto `src/ElectronicaLab.Calibration` (net8.0, **sin dependencias**):

- **Origen:** `..\calculos\app\src\FlujoCal.Core`, carpetas `Calculo/` y `Modelo/` (archivos fechados el 2026-07-29) y
  `Persistencia/BibliotecaInstrumentos.cs` y `RepositorioServicio.cs`. **Fecha de la copia:** 2026-11-10.
- Solo cambia el espacio de nombres (`FlujoCal.Core` → `ElectronicaLab.Calibration`). Diferencias con el origen, todas
  marcadas con el comentario `Electrónica Lab (ADR 0009)`:
  - `ResultadoRepeticion` expone CTL y CPL del patrón y del IBP (y `MotorCalculo` los rellena) para la página «MF y error».
  - `BibliotecaInstrumentos` no tiene la carpeta por defecto en Documentos\FlujoCal: la ruta la decide
    `InstrumentLibraryFileProvider` (carpeta de datos de la app, archivo `instrumentos.json` con el mismo formato).
- No se copian `Reportes/` (QuestPDF, ClosedXML): el certificado PDF queda fuera de esta iteración y la exportación a
  Excel se hace en Infrastructure (`CalibrationFileExporter`).
- Solo en este proyecto se silencian CS1591, IDE0011, CA1051, CA1002, CA2227 y CA1819, para que el código siga
  comparable línea a línea con el origen.
- Application adapta la tabla al motor (`CalibrationCalculator`); el motor no conoce la UI ni el FCA3100.
- Verificación: `tests/ElectronicaLab.Tests/Calibration` (pruebas de agua, modelo y motor y los 4 `ejemplos/*.json` de FlujoCal).

## Consecuencias
- Hay dos copias que pueden divergir. **Electrónica Lab es la copia viva** a partir de esta fecha; si se corrige algo en
  FlujoCal hay que portarlo a mano y repetir las pruebas de equivalencia.
- Se unifica la definición de error con la planilla: **E = (1 − MF)·100**. La definición antigua del panel
  (`(V_IBP − V_patrón)/V_patrón·100`) deja de mostrarse.
- A medio plazo conviene extraer una librería común (opción 3 del estudio) si se permite modificar `..\calculos\`.
