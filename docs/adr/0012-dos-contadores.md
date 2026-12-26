# ADR 0012: Dos contadores de pulsos (FCA3100 y contador FPGA) con selección «FCA3100», «Contador FPGA» o «Ambos»

- **Estado:** Aceptado (decisiones de producto aprobadas por el usuario el 2026-12-22; contratos en `src/`, implementación pendiente)
- **Fecha:** 2026-12-22

## Contexto
La app mide cada fila con el Tektronix FCA3100 (ADR 0008, `Fca3100RowAcquirer`: compuerta de T s controlada por el PC,
A = patrón, B = IBP, frecuencias al final). El usuario hizo su propio contador en FPGA (IBMETRO CONTADOR-FPGA EP2C5T144,
puerto serie FT232RL VID 0403 PID 6001, 115200 8N1, protocolo ASCII con `GATE <ms>` exacto, `!FIN` espontáneo, `COUNT?`
coherente, `FREQ? n` recíproca, base de tiempo de ≈ −16 ppm) y quiere elegir en el paso 1 «FCA3100», «Contador FPGA» o
«Ambos». Con «Ambos» las mismas señales (patrón e IBP) llegan a los dos equipos a la vez; cada contador da su propio
resultado (MF ± U) y además se muestra una tabla de diferencias. La validación FPGA frente al FCA3100 es secundaria. No hay
gráfica en la interfaz: el Excel exportado debe tener todo y las gráficas del Excel original.

Restricciones: el motor (`CalibrationCalculator` + copia de FlujoCal) no se toca; hay borradores reales del formato 2 en
uso; los archivos exportados se usan en otro programa; COM11 es la CNC del laboratorio y nunca se abre.

Atributos de calidad, por prioridad: **integridad de los datos** (no perder filas ni mezclar contadores), **seguridad**
(COM11), **compatibilidad** (borradores y exportaciones de un contador), **mantenibilidad** (un segundo equipo no debe
duplicar el asistente), rendimiento (arranque casi simultáneo, pocos ms).

## Opciones consideradas

### A. Abstracción del contador
| Opción | Ventajas | Desventajas | Coste / riesgo |
|---|---|---|---|
| 1. Un `IRowAcquirer` por equipo y `Task.WhenAll` de los dos `AcquireAsync` | Mínimo código | El FCA3100 reaplica toda la configuración antes de `TOT:GATE ON` (cientos de ms): el arranque no sería simultáneo | Bajo / alto (diferencias de pulsos grandes) |
| **2. `IPulseCounter` con fases (preparar → abrir con un comando → en vivo → terminar → frecuencias) y un orquestador `IMultiCounterRowAcquirer`** | Arranque en pocos ms; un fallo de un equipo no afecta al otro; el mismo camino con uno o dos contadores | Partir `OpenGateAsync` del FCA3100 en dos (interfaz nueva `IFca3100GateControl`, sin tocar `IFca3100Client`) | Medio / bajo |
| 3. Disparo por hardware (una señal de compuerta común a los dos) | Simultaneidad real | Hay que cablear y cambiar el firmware; el FCA3100 tendría que usar compuerta externa | Alto / medio |

### B. Modelo de datos del borrador
| Opción | Ventajas | Desventajas | Coste / riesgo |
|---|---|---|---|
| 1. Una lista de `SeriesRow` por contador dentro de cada punto | Proyección inmediata al motor | T/P del agua duplicados: pueden divergir | Bajo / medio |
| **2. `PointRow` = datos del agua una vez + una `CounterReading` por contador; se proyecta a `SeriesRow` por contador** | Refleja la realidad (una fila = un instante, mismo agua); el motor, el `SeriesTableLayout` y los validadores por serie no cambian | Hay que adaptar los ViewModels y el borrador (formato 3 con migración) | Medio / bajo |
| 3. Una calibración (documento) por contador | Nada nuevo en el modelo | La fila «simultánea» se pierde; T/P duplicados; dos borradores que sincronizar | Bajo / alto |

### C. Gráficas en el Excel
| Opción | Ventajas | Desventajas | Coste / riesgo |
|---|---|---|---|
| **1. Gráficas nativas de Excel con `DocumentFormat.OpenXml` 3.1.1 (ya viene con ClosedXML) añadidas tras guardar con ClosedXML** | Editables en Excel, igual que la planilla original; sin dependencias nuevas | XML de gráficas verboso (≈ 300 líneas, aisladas en una clase) | Medio / bajo |
| 2. Imagen PNG insertada | Fácil si hubiera librería de gráficas | ScottPlot/SkiaSharp se retiraron (§12.4); reintroducirlos pesa ≈ 30 MB | Medio / medio |
| 3. Sin gráficas (el usuario las hace) | Nada que hacer | No cumple lo pedido | — |

### D. Transporte serie del FPGA
| Opción | Ventajas | Desventajas |
|---|---|---|
| **1. `System.IO.Ports` (paquete oficial de Microsoft) en Infrastructure, detrás de `ISerialLineTransport`** | Oficial, MIT; el patrón recomendado por la guía del contador (hilo lector + un comando a la vez) | Paquete NuGet nuevo (verificar versión 8.0.x en nuget.org antes de fijarla) |
| 2. Win32 `CreateFile` por P/Invoke | Sin paquete | Más código y más riesgo que el beneficio |

## Decisión
1. **Selección de contadores** (`CounterSelection`: `Fca3100`, `Fpga`, `Both`) en la configuración común del paso 1; queda
   fija al medir la primera fila, como método, KF, T y N. Con «Ambos» se requieren los dos equipos listos para «Iniciar».
2. **Abstracción** `IPulseCounter` (Application, `Instruments/Counters/`) con las fases preparar/abrir/en vivo/terminar/
   frecuencias/abortar; adaptadores `Fca3100PulseCounter` (sobre `IFca3100Client` + `IFca3100GateControl`) y
   `FpgaPulseCounter` (sobre `IFpgaCounterClient`). El orquestador `IMultiCounterRowAcquirer` sustituye a `IRowAcquirer`
   en el asistente; con un contador hace exactamente la secuencia de hoy.
3. **«Ambos»**: preparar los dos en paralelo; abrir las dos compuertas en paralelo con un único comando cada uno;
   registrar el timestamp del PC tras escribir cada comando y guardar la **diferencia de arranque** (FPGA − FCA3100, ms) en
   la fila; el FCA3100 se cierra a los T s del PC desde su propia apertura y el FPGA se cierra solo (espera de `!FIN` con
   tiempo máximo T + margen). Un fallo de un contador marca **solo su lectura** como inválida; la del otro queda válida.
   La secuencia se detiene tras esa fila (como hoy). Al pulsar «Iniciar» se repiten las lecturas que faltan **solo con el
   contador que falta**; esa fila queda «no simultánea» (sin diferencia de arranque) y no entra en la tabla de diferencias.
   «Parar» aborta las dos compuertas y descarta la fila de los dos.
4. **Modelo**: borrador **versión 3** con `CalibrationDocument.Counters` y `PointRow` (T/P una vez + `CounterReading` por
   contador, con tiempo crudo, tiempo corregido y ppm usados). Migración 1 → 2 → 3 al leer (todo lo anterior es
   «FCA3100»), copia intacta `serie-borrador.v2.json` antes de guardar encima de un formato 2 (como con el 1), y la versión
   anterior de la app ya pone en cuarentena un borrador de versión mayor sin perderlo.
5. **Cálculo**: el motor se ejecuta igual, una vez por punto **y por contador**, con la proyección
   `CalibrationDocument.PointSeries(índice, contador)`. Resultado `CounterCalculation`. Comparación y validación en una
   clase pura (`CounterComparison`) sin tocar el motor.
6. **FPGA**: `System.IO.Ports`; hilo lector único que separa respuestas de mensajes `!`; un comando a la vez
   (`SemaphoreSlim`); `*IDN?` obligatorio antes de configurar; `CH:SRC 1 1` y `CH:SRC 2 3` (BNC a 5 V) al conectar y tras
   cada reconexión; factor de corrección ppm configurable (tiempo·(1 + ppm·10⁻⁶), frecuencia/(1 + ppm·10⁻⁶)); simulador
   `SimulatedFpgaTransport` con `Fpga__Simulate=true` (solo DEBUG, como el FCA3100).
7. **COM11**: lista negra fija en el código (`ForbiddenSerialPorts`), comprobada en tres sitios (búsqueda de puertos,
   cliente y fábrica del transporte). No hay opción para quitarla. Prueba de arquitectura que lo verifica.
8. **Exportación**: con un contador, los nombres de hojas y columnas del Excel no cambian; el CSV gana la columna
   «Contador» **al final**. Con «Ambos», hojas por contador con sufijo « FCA»/« FPGA», hoja «Comparación contadores»,
   hoja «Validación FPGA» (secundaria) y hoja **«Gráficas»** con gráficas nativas (opción C.1): Error relativo vs caudal
   volumétrico [L/min], MF vs caudal [L/min] y Error vs Qn [m³/h], una serie por contador.
9. **Sin gráfica en la interfaz.** La tabla de diferencias va en los pasos 2 y 3 bajo el resumen; la validación, al final,
   en un expansor cerrado con texto secundario.

## Consecuencias
- Se gana: un segundo equipo sin duplicar el asistente; resultados por contador con el mismo motor; trazabilidad del
  ppm y de la diferencia de arranque en cada fila; Excel completo con gráficas editables.
- Se pierde / cambia: el borrador pasa al formato 3 (la versión anterior no lo abre: lo pone en cuarentena y hay copias
  en `respaldos\` y `serie-borrador.v2.json`); `ICalibrationExporter.ExportResultsAsync` cambia de firma
  (`CalibrationResultsExport`); `IRowAcquirer`/`Fca3100RowAcquirer` se retiran cuando el asistente use el orquestador.
- La diferencia de pulsos entre contadores **no** mide solo el error del FPGA: incluye f·(diferencia de arranque) y la
  incertidumbre del cierre por PC del FCA3100 (decenas de ms). La validación justa es la de frecuencia (ppm).
- Paquetes nuevos: `System.IO.Ports` (Infrastructure) y referencia directa a `DocumentFormat.OpenXml` 3.1.1 (la misma que
  trae ClosedXML 0.105.1, para no provocar NU1605). Verificar versiones en nuget.org antes de fijarlas.
- Tareas por agente y archivos: `docs/plan/dos-contadores.md` §10.
- Vigilar: modo MAN del FPGA durante una compuerta (se trata como fallo de esa lectura); `!FIN` perdido por una
  reconexión (se recupera con `FINAL?`); que nadie añada un campo de configuración que «permita» COM11.

## Actualización v3.1 (firmware FPGA v1.3, filtro de ruido)

El firmware v1.3 arranca con CH1 = 1 y CH2 = 3 (BNC a 5 V) y documenta el filtro `CH:FILT` (no se guarda en la placa).
La decisión no cambia: el contador FPGA sigue detrás de `IFpgaCounterClient`/`IPulseCounter`. Se añaden el filtro de
200 ns por defecto, el aviso de límite del filtro, la prueba «Probar filtro» (con restauración verificada) y la traza
del filtro y la fuente en el borrador y las exportaciones. Detalle en `docs/plan/dos-contadores.md` §16.

