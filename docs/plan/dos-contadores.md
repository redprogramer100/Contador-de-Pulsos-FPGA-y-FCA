# Plan: dos contadores (FCA3100 y contador FPGA) — ADR 0012

> Contrato de trabajo para `industrial-automation-engineer`, `csharp-wpf-developer` y `csharp-wpf-ui-designer`.
> Los tipos citados ya existen en `src/` (con comentarios XML) salvo los marcados «(nuevo, a crear)».
> Protocolo del FPGA: `..\codigo FPGA\PruebasCodigoFPGAContador\docs\guia_programa_csharp.md` (solo lectura).

## 1. Qué pidió el usuario (decisiones aprobadas)
| # | Requisito | Origen |
|---|---|---|
| R1 | Elegir en el paso 1 «FCA3100», «Contador FPGA» o «Ambos» | Usuario |
| R2 | Con «Ambos», las mismas señales llegan a los dos equipos (patrón e IBP repartidos) | Usuario |
| R3 | FPGA: C1 = patrón (`CH:SRC 1 1`, BNC1 a 5 V), C2 = IBP (`CH:SRC 2 3`, BNC2 a 5 V) | Usuario |
| R4 | Arranque casi simultáneo (ms), misma T; registrar y mostrar la diferencia de arranque | Usuario |
| R5 | Factor de corrección en ppm configurable para la base de tiempo del FPGA | Usuario |
| R6 | Dos resultados separados (MF ± U por contador en pasos 2 y 3) + tabla de diferencias (pulsos y %) | Usuario |
| R7 | Validación FPGA frente al FCA3100: información secundaria, abajo y discreta (sirve para calibrar el FPGA) | Usuario |
| R8 | Sin gráfica en la interfaz; el Excel exportado lleva todo (ambos contadores) y gráficas | Usuario |
| R9 | Varios caudales siguen igual (cada punto tiene filas por contador); máximo 30 filas por caudal | Usuario |
| R10 | Los archivos exportados se usan en otro programa: no romper su formato | Usuario |
| R11 | Nunca abrir COM11 (CNC del laboratorio) | Usuario / guía del FPGA |

Supuestos (S) que hay que confirmar: ver §12.

## 2. Atributos de calidad
| Atributo | Prioridad | Cómo se cumple |
|---|---|---|
| Integridad de datos | 1 | Borrador v3 con migración y copias; una lectura por contador con su ppm; fallo aislado por contador |
| Seguridad (COM11) | 1 | `ForbiddenSerialPorts` en tres capas, no configurable, con pruebas |
| Compatibilidad | 2 | Con un contador el Excel no cambia; CSV con «Contador» al final; borradores 1 y 2 se migran |
| Mantenibilidad | 2 | `IPulseCounter` común; el motor y `SeriesTableLayout` no cambian |
| Rendimiento | 3 | Apertura en paralelo con un solo comando por equipo (objetivo: diferencia < 20 ms) |

## 3. Contratos creados (compilan, sin lógica)
| Archivo | Tipos |
|---|---|
| `src/ElectronicaLab.Application/Instruments/Counters/PulseCounterContracts.cs` | `CounterKind`, `CounterSelection`, `CounterGateStart`, `CounterLiveCounts`, `CounterGateResult`, `CounterFrequencies`, `IPulseCounter`, `IFca3100GateControl` |
| `src/ElectronicaLab.Application/Instruments/Fpga/FpgaCounterContracts.cs` | `ForbiddenSerialPorts` (única lógica: la regla de seguridad), `FpgaEdge`, `FpgaMode`, `FpgaMeasurementState`, `FpgaAlarms`, `FpgaErrorCode`, `FpgaChannelSettings`, `FpgaCounterSettings` (+ `Default`), `FpgaCounts`, `FpgaFrequency`, `FpgaStatus`, `SerialPortCandidate`, `IFpgaCounterClient`, `IFpgaCounterSettingsStore` |
| `src/ElectronicaLab.Application/Series/MultiCounterContracts.cs` | `CounterReading`, `PointRow`, `CounterRowProgress`, `CounterRowOutcome`, `MultiCounterRowAcquisition`, `IMultiCounterRowAcquirer`, `CounterCalculation`, `CounterRowDifference`, `CounterPointComparison`, `ValidationStatistic`, `CounterValidationSummary`, `CounterComparisonReport`, `CounterExportInfo`, `CalibrationResultsExport` |

No se cambió ningún tipo existente (833 pruebas en verde). Los cambios a tipos existentes están descritos abajo y los hace
quien implementa.

## 4. Modelo de datos (borrador versión 3)

### 4.1 Cambios en `CalibrationDocument.cs` (csharp-wpf-developer)
```csharp
public sealed record FlowPointDocument(
    IReadOnlyList<PointRow> Rows,            // antes IReadOnlyList<SeriesRow>
    bool IsFinished,
    double? ReferenceDensity = null,
    AmbientReading? AmbientInitial = null,
    AmbientReading? AmbientFinal = null);

public sealed record CalibrationDocument(SeriesSettings Settings, IReadOnlyList<FlowPointDocument> Points)
{
    public const int CurrentVersion = 3;
    public CounterSelection Counters { get; init; } = CounterSelection.Fca3100;   // común, fijo al medir
    public IReadOnlyList<CounterKind> SelectedCounters { get; }                    // [Fca3100], [Fpga] o [Fca3100, Fpga]
    public SeriesDocument PointSeries(int index, CounterKind counter);            // proyección (§4.3)
    public SeriesDocument PointSeries(int index);                                 // = PointSeries(index, SelectedCounters[0])
}
```
- `FlowPointDocument.MeanUnderTestFlow` y la etiqueta «Punto k · Q = …» usan el **primer contador de la selección**
  (FCA3100 con «Ambos»). Añadir `MeanUnderTestFlowFor(CounterKind)`.
- `CompletedRows` pasa a `CompletedRowsFor(CounterKind)`; `HasMeasuredRows` = alguna lectura completa de cualquier contador.
- Una `PointRow` está **completa** cuando todas las lecturas de la selección están completas.
- Orden fijo de `Readings`: FCA3100 y luego FPGA (para que el JSON sea estable).

### 4.2 JSON (`serie-borrador.json`, enums como texto como hoy)
```json
{
  "Settings": { "Method": "VolumeVolume", "ReferenceKFactor": 100, "UnderTestKFactor": 100, "GateSeconds": 60, "RowCount": 5 },
  "Counters": "Both",
  "Points": [ {
    "Rows": [ {
      "Number": 1,
      "Readings": [
        { "Counter": "Fca3100", "Status": "Completed", "ReferencePulses": 6000, "UnderTestPulses": 5998, "GateSeconds": 60.012,
          "RawGateSeconds": 60.012, "TimeBaseCorrectionPpm": 0, "ReferenceFrequencyHz": 100.0, "UnderTestFrequencyHz": 99.97,
          "Computed": { … }, "StartedAt": "2026-12-22T15:01:02.123-04:00", "Note": null },
        { "Counter": "Fpga", "Status": "Completed", "ReferencePulses": 6000, "UnderTestPulses": 5997, "GateSeconds": 60.000960,
          "RawGateSeconds": 60.000000000, "TimeBaseCorrectionPpm": 16, … }
      ],
      "ReferenceTemperatureCelsius": 20.1, "UnderTestTemperatureCelsius": 20.2,
      "ReferencePressureKilopascal": 150, "UnderTestPressureKilopascal": 148,
      "StartSkewMilliseconds": 3.4
    } ],
    "IsFinished": false, "ReferenceDensity": null, "AmbientInitial": null, "AmbientFinal": null
  } ],
  "Version": 3
}
```

### 4.3 Proyección a `SeriesRow` (para el motor, validadores y `SeriesTableLayout`, que no cambian)
`PointSeries(i, c)` → `SeriesDocument(Settings, rows, point.IsFinished, point.ReferenceDensity)` con, por cada `PointRow`:
`new SeriesRow(row.Number, r.Status, r.ReferencePulses, r.UnderTestPulses, r.GateSeconds, r.ReferenceFrequencyHz,
r.UnderTestFrequencyHz, r.Computed, row.ReferenceTemperatureCelsius, row.UnderTestTemperatureCelsius,
row.ReferencePressureKilopascal, row.UnderTestPressureKilopascal, r.Note)` donde `r` es la lectura del contador `c`; si no
existe, fila `Pending` sin pulsos. `RowComputation` del FPGA se calcula con `RowCalculator.Compute(..., r.GateSeconds, ...)`
(tiempo **corregido**).

### 4.4 Migración (`SeriesDraftFileStore`)
- Formato 1 → 2 (ya existe) → 3. Formato 2 → 3: `Counters = Fca3100`; cada `SeriesRow` → `PointRow` con una
  `CounterReading(Fca3100, …, RawGateSeconds = GateSeconds, TimeBaseCorrectionPpm = 0, StartedAt = null)` y los T/P de la
  fila; `StartSkewMilliseconds = null`. Las filas «Running»/inválidas vuelven a pendientes como hoy.
- Antes de **guardar encima** de un formato 2: copia intacta `serie-borrador.v2.json` (o `serie-borrador.v2-AAAAMMDD-HHMMSS.json`
  si ya existe con otro contenido), igual que con el formato 1. La copia automática de `OpenAsync` sigue igual.
- Versión > 3: `NewerVersion` y cuarentena (ya implementado). La app anterior (formato 2) ya trata un formato 3 como
  versión más nueva: no lo pierde.
- Validación al cargar: contadores de `Readings` ⊆ selección, sin repetir; `TimeBaseCorrectionPpm` finito y |ppm| ≤ 1000;
  si no, `Unreadable` (cuarentena).
- Fixtures: añadir a `tests/ElectronicaLab.Tests/Series/Fixtures/` un borrador real del formato 2 generado con el código
  actual **antes** de cambiarlo.

### 4.5 Factor ppm y trazabilidad
- Cada lectura del FPGA guarda el ppm con que se midió. Al pulsar «Iniciar», si la calibración ya tiene lecturas del FPGA
  con otro ppm, no se empieza: «El factor de corrección del contador FPGA cambió de 16 a 12 ppm. Vuelve a poner 16 ppm o
  restablece el punto para medir con el nuevo». Así un punto nunca mezcla factores.
- Cambiar el ppm en la configuración del FPGA se audita (`AuditEventType.InstrumentSettingsChanged`, nuevo, guardado como
  texto: sin migración de BD): «contador=FPGA; ppm=0->16».

## 5. Orquestación de una fila (`MultiCounterRowAcquirer`, Application/Series, nuevo, a crear)
Recibe `IEnumerable<IPulseCounter>` y `TimeProvider`. Por cada contador pedido ejecuta un **pipeline independiente**:

```
1. PrepareGateAsync(T)                    ── en paralelo (Task.WhenAll)
2. StartGateAsync()                       ── en paralelo, lanzados uno tras otro sin await intermedio
3. cada 0,5 s mientras falte tiempo: ReadLiveCountsAsync → onProgress   (por contador)
4. CompleteGateAsync(start, T)            ── FCA3100: espera hasta T desde SU apertura y TOT:GATE OFF
                                             FPGA: espera !FIN (máx. T + GateEndMargin)
5. MeasureFrequenciesAsync()
```
- **Requisito para la simultaneidad:** las implementaciones de `StartGateAsync` no deben bloquear de forma síncrona antes
  de su primer `await` (la escritura VISA/serie va en el hilo del cliente o en `Task.Run`), para que los dos comandos salgan
  con pocos ms de diferencia. Objetivo verificable con los simuladores: < 20 ms.
- Diferencia de arranque = `(fpga.Timestamp − fca.Timestamp)` en ms con `TimeProvider.GetElapsedTime`. Se guarda en
  `PointRow.StartSkewMilliseconds` solo si las dos lecturas del ciclo terminaron bien.
- Si falla el paso 1 de un contador, ese contador no abre compuerta y el otro sigue (su lectura vale; la fila quedará no
  simultánea). Si **todos** fallan en el paso 1, se devuelven los fallos sin abrir nada.

| Situación | Lectura FCA3100 | Lectura FPGA | Fila | Secuencia |
|---|---|---|---|---|
| Los dos bien | Completa | Completa | Simultánea (con diferencia de arranque) | Sigue |
| Uno falla (comunicación, `ERR`, sin `!FIN`, desborde, PLL, cambio a MAN) | La que falló: Inválida con nota | La otra: Completa | No simultánea | Se detiene tras la fila, mensaje con qué equipo falló |
| Un contador sin pulsos en patrón o IBP | Esa lectura Inválida («Sin pulsos en …») | La otra según su resultado | No simultánea | Se detiene (como hoy) |
| «Parar» | Descartada (pendiente) | Descartada (pendiente) | Pendiente | `AbortGateAsync` en los dos; `OperationCanceledException` |
| Alarma «pérdida de señal» (bit 1) | — | Completa con nota de aviso | Simultánea | Sigue |

Al volver a «Iniciar», el asistente pide para cada fila **solo los contadores cuya lectura falta**. Una fila con una
lectura repetida a solas tiene `StartSkewMilliseconds = null` y se excluye de la tabla de diferencias
(`CounterPointComparison.NonSimultaneousRows`).

`IRowAcquirer` y `Fca3100RowAcquirer` se retiran cuando `AcquisitionPageViewModel` use el orquestador (las pruebas de
`Fca3100RowAcquirerTests` pasan a `Fca3100PulseCounter` + orquestador con un contador; deben dar exactamente la misma
secuencia SCPI que hoy).

## 6. Contador FPGA (industrial-automation-engineer)

### 6.1 Transporte (Infrastructure/Instruments/Serial, nuevo, a crear)
- `ISerialLineTransport` (`WriteLine(string)`, `ReadLine(TimeSpan timeout)` → `string?`, `Close`, `IsOpen`) e
  `ISerialLineTransportFactory.Open(string portName)`. `SerialPortLineTransportFactory` con `System.IO.Ports.SerialPort`
  (115200, 8N1, sin control de flujo, `NewLine = "\r\n"`, ASCII, DTR/RTS apagados, `DiscardInBuffer` al abrir).
- **Primera línea de `Open`:** `if (ForbiddenSerialPorts.IsForbidden(portName)) throw new InstrumentException(InvalidState, ForbiddenSerialPorts.Message)`.
- `SerialPortDiscovery`: `SerialPort.GetPortNames()` + registro `HKLM\SYSTEM\CurrentControlSet\Enum\FTDIBUS\VID_0403+PID_6001*`
  (`Device Parameters\PortName`) para marcar los FT232RL; sin `System.Management`. Filtra `ForbiddenSerialPorts`.
- Paquete: `System.IO.Ports` en `Directory.Packages.props` (línea 8.0.x; **verificar la versión exacta con
  `dotnet package search System.IO.Ports` antes de fijarla**). `LayerDependencyTests`: añadir `System.IO.Ports` a lo
  prohibido en Application.

### 6.2 Cliente (`Infrastructure/Instruments/Fpga/FpgaCounterClient.cs` + `FpgaProtocol.cs`, nuevos)
- `FpgaProtocol`: funciones puras con las expresiones de la guía §6 (`CNT|FIN|!FIN`, `FRQ`, `STAT`, `ALM`, `WARN`, `MODO`,
  `ERR`); tiempos con `decimal` y `CultureInfo.InvariantCulture`; comandos ≤ 63 caracteres.
- Un **hilo lector** de fondo: líneas que empiezan por `!` → eventos internos (`!FIN` completa el `TaskCompletionSource`
  creado **antes** de enviar `GATE`; `!ALM` acumula `Alarms`; `!MODO` actualiza `Mode`; `!WARN` se registra); el resto →
  respuesta del comando pendiente. Un `SemaphoreSlim(1,1)`: un comando a la vez. Antes de cada comando se descartan
  respuestas huérfanas.
- Al conectar: `*IDN?` (si no empieza por `IBMETRO,CONTADOR-FPGA` → cerrar sin enviar nada más, `InvalidResponse`),
  `CH:SRC 1 1`, `CH:SRC 2 3`, `CH:EDGE`, `CH:FILT`, `FREQ:GATE`, `GATE:DEL 0`, `ALM:CLR`, `STAT?`. Auditar
  `InstrumentConnected`/`InstrumentDisconnected` como el FCA3100 (detalle «contador=FPGA; puerto=COM5»).
- `PrepareGateAsync` (en `FpgaPulseCounter`): `STAT?` (MAN → `InvalidState` «Pon el selector del contador FPGA en AUTO»;
  EST=CONT/ARM → `CLR`), `CLR`, `ALM:CLR`.
- `StartGateAsync`: `GATE <round(T·1000)> 1,2` (canales de la configuración). `ERR 3` → modo manual; `ERR 4` → ocupado.
- `WaitForGateEndAsync`: espera `!FIN` hasta T + `GateEndMarginMilliseconds`; si no llega, `STAT?` y, con `EST=FIN`,
  `FINAL?`; si no, `Timeout`. `!MODO MAN` durante la compuerta → fallo de esa lectura.
- Alarmas que **invalidan** la lectura: `CounterOverflow`, `PllUnlocked`. Las demás → nota/aviso en `CounterGateResult.Warnings`.
- Corrección ppm (en `FpgaPulseCounter`): `Duration = Raw·(1 + ppm·10⁻⁶)`; frecuencias `/ (1 + ppm·10⁻⁶)`; pulsos sin
  corregir. Signo: ppm > 0 alarga el tiempo (FPGA lento). La validación propone el valor (§8).
- Errores de E/S o puerto desaparecido (USB desenchufado) → estado `Error`, se cierra el puerto, `LastError` claro. Sin
  reconexión automática en mitad de una fila; `ConnectAsync` reintenta 3 veces con espera creciente (0,5 s, 1 s, 2 s).
  Tras reconectar se reenvían `CH:SRC` (la placa los pierde al apagarse).
- `DisconnectAsync`: `CLR` si hay medición y cierre del puerto. `App.ShutdownAsync` lo llama como al FCA3100.

### 6.3 Simulador
`SimulatedFpgaTransport(Factory)` (Infrastructure/Instruments/Fpga): responde `*IDN?`, `CH:*`, `FREQ:GATE`, `GATE:*`,
`STAT?`, `ALM?`, `ALM:CLR`, `CLR`, `GATE` (OK y `!FIN` a los T con `TimeProvider`), `COUNT?`, `FINAL?`, `FREQ? n`, `*RST`;
frecuencias de patrón e IBP configurables y desviación de base de tiempo simulada (−16 ppm por defecto); fallos inyectables
(sin respuesta, `ERR 3`, `!MODO MAN` a mitad, `!ALM 00000001`, puerto perdido, `!FIN` perdido). Con `Fpga:Simulate = true`
(solo DEBUG, como `Fca3100:Simulate`) la UI rotula «MODO SIMULACIÓN». Recomendado: una fuente de señal simulada común
(`SimulatedFlowSignal`) para que con «Ambos» los dos simuladores vean las mismas frecuencias.

### 6.4 Adaptadores (Application/Instruments/Counters, nuevos)
- `Fca3100PulseCounter : IPulseCounter` sobre `IFca3100Client` + `IFca3100GateControl` (que implementa `Fca3100Client`:
  `OpenGateAsync` = `PrepareGateAsync` + `StartPreparedGateAsync`, sin cambiar su secuencia SCPI). `IsReady` = `Armed`.
- `FpgaPulseCounter : IPulseCounter` sobre `IFpgaCounterClient` + `IFpgaCounterSettingsStore`/configuración aplicada.
  `IsReady` = `Connected` y `Mode == Auto` y sin `CounterOverflow`/`PllUnlocked` pendientes.

## 7. Exportación (csharp-wpf-developer)
- `CalibrationFileExporter.ExportResultsAsync(CalibrationResultsExport export, string path, CancellationToken)` (sustituye
  a la firma actual) y `ExportSeriesAsync(CalibrationDocument, ExportHeader, IReadOnlyList<CounterExportInfo>, string, CancellationToken)`.
  `IExportHeaderSource` devuelve también la lista de `CounterExportInfo` (identidad y ppm de cada contador elegido).

| Hoja | Un contador | «Ambos» |
|---|---|---|
| Resumen | Igual que hoy | + columna «Contador» después de «Punto»; un renglón por punto y contador; líneas de cabecera «Contador FCA3100» y «Contador FPGA (corrección X ppm)» |
| Punto k | Igual que hoy | «Punto k FCA» y «Punto k FPGA» (mismas columnas de `SeriesTableLayout`) |
| MF y error Pk / Incertidumbre Pk | Igual que hoy | Con sufijo « FCA» / « FPGA» (≤ 31 caracteres: «Incertidumbre P10 FPGA» = 22) |
| Comparación contadores | — | Por punto: MF y E de cada contador y diferencia; por fila simultánea: pulsos patrón/IBP de cada uno, diferencia en pulsos y %, T de cada uno, diferencia de arranque [ms]; filas no simultáneas indicadas |
| Gráficas | **Nueva, al final** | Penúltima |
| Validación FPGA | — | Última (secundaria): ppm de frecuencia por fila, media, desviación, tolerancia, cumple/no cumple, corrección sugerida |

- Exportación de mediciones (paso 1) con «Ambos»: Resumen, «Punto k FCA», «Punto k FPGA» y «Comparación contadores»
  (solo pulsos; sin MF). Sin gráficas (no hay resultados todavía).
- **CSV**: columna «Contador» (texto `FCA3100` o `FPGA`) **al final de cada línea**, también con un solo contador, para no
  mover las columnas que lee el otro programa. Con «Ambos», primero todas las filas del FCA3100 y después las del FPGA, por
  punto. Se mantiene la neutralización de fórmulas.
- **Gráficas nativas** (`Infrastructure/Series/Charts/ExcelScatterChartWriter.cs`, nuevo): ClosedXML guarda el libro en
  un `MemoryStream`; después se abre con `SpreadsheetDocument.Open(stream, true)`, se busca la hoja «Gráficas», se crea un
  `DrawingsPart` y un `ChartPart` por gráfica (`c:scatterChart`, estilo `lineMarker`, series con `numRef` a la tabla de la
  propia hoja **y** `numCache` con los valores, para que se vean sin recalcular), ejes de valores con título y leyenda; el
  archivo se escribe al final de una vez. La hoja «Gráficas» lleva arriba la tabla de datos (Punto, Contador,
  Q [L/min], Qn [m³/h] = Q·0,06, MF, U(MF), E [%], U(E)) y debajo tres gráficas:
  1. **Error relativo [%] vs caudal volumétrico [L/min]** (con barras de error ±U(E) personalizadas).
  2. **MF vs caudal [L/min]** (barras ±U(MF)).
  3. **Error [%] vs Qn [m³/h]**.
  Una serie por contador (con «Ambos», FCA3100 y FPGA en la misma gráfica). Caudal = «Caudal IBP [L/min]» del resumen.
  Paquete: `PackageReference` directo a `DocumentFormat.OpenXml` con `PackageVersion` **3.1.1** (la que ya trae ClosedXML
  0.105.1; otra versión provocaría NU1605). Prueba: el archivo pasa `OpenXmlValidator` sin errores y ClosedXML lo vuelve a
  abrir; revisión visual del usuario en Excel.

## 8. Cálculo, comparación y validación (csharp-wpf-developer)
- `MultiPointCalculation.CalculateAllCounters(calculator, calibration, inputs, library)` →
  `IReadOnlyList<CounterCalculation>`: para cada contador de la selección, el mismo bucle de hoy con
  `PointSeries(i, contador)`. `CalculateAll` (un contador) se mantiene = primer contador.
- `CounterComparison` (Application/Series, estática y pura, nuevo): construye `CounterComparisonReport` a partir de la
  calibración y de las dos `CounterCalculation`. Diferencia % = (N_FPGA − N_FCA)/N_FCA·100 (null si N_FCA = 0). Frecuencia
  en ppm = (f_FPGA − f_FCA)/f_FCA·10⁶ (con la frecuencia del FPGA ya corregida). Desviación estándar muestral.
  `WithinTolerance` = |media ppm| ≤ tolerancia en patrón e IBP. `SuggestedCorrectionPpm` = ppm_actual + media de los ppm de
  frecuencia de patrón e IBP (redondeado a 0,1 ppm; con signo tal que, aplicado, la media pase a ≈ 0). Explicar en la UI y
  en el Excel que la diferencia de pulsos incluye el efecto de la diferencia de arranque.
- `CalibrationCompletionValidator`: T/P por fila una sola vez; con «Ambos», «Siguiente» exige al menos una lectura
  completa de **cada** contador por punto (decisión: cada contador se calcula con sus filas completas).

## 9. Interfaz (csharp-wpf-ui-designer, con propiedades que expone csharp-wpf-developer)
Sin gráficas en pantalla. Textos en español sencillo.
- **Barra lateral, EQUIPOS:** botón «Conexión contador FPGA» → `FpgaConnectionDialog` ↔ `FpgaConnectionViewModel`
  (`Ports`, `SelectedPort`, `RefreshPortsCommand`, `ConnectCommand`, `DisconnectCommand`, `StateText`, `IdentityText`,
  `ModeText` AUTO/MAN, `AlarmsText`, `ClearAlarmsCommand`, `CorrectionPpmText`, `ReferenceFilterText`,
  `UnderTestFilterText`, `FrequencyGateText`, `SaveSettingsCommand`, `TestReadCommand` (compuerta de 1 s), `Log`,
  `IsSimulated`). COM11 no aparece nunca en la lista.
- **Paso 1:** selector «Contador: FCA3100 · Contador FPGA · Ambos» (`CounterOptions`, `SelectedCounterSelection`,
  `IsCounterSelectionLocked`) junto a método/KF/T/N; chips de estado por equipo (`Fca3100StatusText`, `FpgaStatusText`).
  Tabla: N.º, estado y, por contador, un grupo de columnas (pulsos patrón, pulsos IBP, tiempo, caudales); T/P una sola vez.
  En vivo, cada grupo muestra sus pulsos. Debajo de la tabla, discreto: «Diferencia de arranque de la última fila: 3 ms»
  (`LastStartSkewText`); filas no simultáneas con un icono y tooltip.
- **Pasos 2 y 3:** tabla resumen por punto con columnas por contador (MF ± U, E ± U); selector «Ver detalle de:
  FCA3100 | Contador FPGA» (`SelectedCounter`) para la tabla de filas o el presupuesto; debajo, «Diferencias entre
  contadores» (`ComparisonRows`: pulsos y %, solo con «Ambos», `HasComparison`). Al final, un expansor **cerrado** y con
  texto secundario: «Validación del contador FPGA frente al FCA3100 (información)» (`Validation`: ppm medios, desviación,
  tolerancia, «cumple»/«no cumple», «Corrección sugerida: +15,8 ppm» con la nota de que se aplica en la configuración del
  FPGA).
- Probar a 1366×768 (pendiente QA3-007).

## 10. Tareas por agente
| # | Agente | Tarea | Archivos | Depende de |
|---|---|---|---|---|
| 1 | industrial-automation-engineer | Transporte serie, descubrimiento de puertos y guardas de COM11 | `Infrastructure/Instruments/Serial/*`, `Directory.Packages.props`, `Infrastructure.csproj`, `tests/.../Architecture/LayerDependencyTests.cs` | — |
| 2 | industrial-automation-engineer | `FpgaProtocol`, `FpgaCounterClient`, `SimulatedFpgaTransport(Factory)`, `FpgaCounterSettingsFileStore` (`fpga.json`), `FpgaCounterSettingsValidator` (Application/Instruments/Fpga), `FpgaOptions` (`Infrastructure/Options`), registro DI y `appsettings.json` (`Fpga`) | `Infrastructure/Instruments/Fpga/*`, `Application/Instruments/Fpga/FpgaCounterSettingsValidator.cs` | 1 |
| 3 | industrial-automation-engineer | `Fca3100Client : IFca3100GateControl`; `Fca3100PulseCounter`, `FpgaPulseCounter`; `MultiCounterRowAcquirer` y su registro | `Infrastructure/Instruments/Fca3100/Fca3100Client.cs`, `Application/Instruments/Counters/*`, `Application/Series/MultiCounterRowAcquirer.cs` | 2 |
| 4 | csharp-wpf-developer | Modelo v3 (`CalibrationDocument`, `FlowPointDocument`, proyección), validadores, `SeriesDraftFileStore` v3 + migración + copia v2 + fixture real v2 (antes de cambiar) | `Application/Series/CalibrationDocument.cs`, `SeriesRules.cs`, `Infrastructure/Series/SeriesDraftFileStore.cs`, `tests/.../Series/*` | — (en paralelo con 1–2) |
| 5 | csharp-wpf-developer | `CalculateAllCounters`, `CounterComparison`, auditoría `InstrumentSettingsChanged` | `Application/Series/MultiPointCalculation.cs`, `Application/Series/CounterComparison.cs`, `Domain/Auditing/AuditEventType.cs` | 4 |
| 6 | csharp-wpf-developer | ViewModels: `AcquisitionPageViewModel` (selección, orquestador, fallos parciales, ppm, diferencia de arranque), `SeriesRowViewModel` por contador, `FpgaConnectionViewModel`, `MeasurementPanelViewModel.OpenFpgaConnectionCommand`, `IWindowService.ShowFpgaConnectionDialog`, `CalibrationWorkspace`/páginas 2 y 3 por contador + comparación + validación, `ExportHeaderSource`, `App.ShutdownAsync` | `Desktop/ViewModels/**`, `Desktop/Services/*`, `App.xaml.cs` | 3, 5 |
| 7 | csharp-wpf-developer | Exportación (hojas por contador, comparación, validación, CSV «Contador», `ExcelScatterChartWriter` + `DocumentFormat.OpenXml` 3.1.1) | `Infrastructure/Series/CalibrationFileExporter.cs`, `SeriesTableLayout.cs`, `Infrastructure/Series/Charts/*`, `Application/Series/SeriesPorts.cs` | 5 |
| 8 | csharp-wpf-ui-designer | `FpgaConnectionDialog.xaml`, selector y columnas por contador del paso 1, resumen por contador, comparación y expansor de validación en pasos 2 y 3, botón de la barra lateral | `Desktop/Views/**`, `Desktop/Themes/*` | 6 (propiedades de §9) |
| 9 | latex-docs-writer (opcional) | Capítulo de decisiones con el ADR 0012 | `docs/` LaTeX | 1–8 |

## 11. Pruebas mínimas
- `ForbiddenSerialPorts.IsForbidden`: «COM11», «com11», « COM11 », `\\.\COM11`, «COM011», vacío/nulo → `true`; «COM1»,
  «COM5», «COM110» → `false`. La fábrica real y la simulada rechazan COM11 **sin** tocar `SerialPort`. `FindPortsAsync`
  nunca devuelve COM11 aunque el sistema lo liste. Prueba de arquitectura: ninguna clase de opciones tiene una propiedad
  que permita puertos prohibidos.
- `FpgaProtocol`: todas las líneas reales de la guía (§3–§5), `NAN`, `ERR n`, 40 bits, 9 decimales.
- Cliente con el simulador: `!FIN` que llega antes de esperar; `!FIN` perdido + `FINAL?`; `ERR 3`; `!MODO MAN` a mitad;
  alarmas que invalidan y que avisan; puerto perdido → `Error`; un comando a la vez bajo concurrencia.
- Orquestador (con `FakeTimeProvider` o el `TimeProvider` de pruebas que ya usa el proyecto): un contador = misma secuencia
  que hoy; «Ambos» con diferencia de arranque < 20 ms en simulación; fallo de uno → el otro completo; «Parar» aborta los dos.
- Borrador: fixture real v2 → v3 sin pérdidas; copia `serie-borrador.v2.json`; v1 → v3; ppm distinto bloquea «Iniciar».
- Cálculo: con lecturas idénticas en los dos contadores, `CounterCalculation` idénticas al cálculo de hoy (regresión).
- Exportación: con un contador, el Excel de resultados tiene las mismas hojas y celdas que hoy + «Gráficas» al final; el
  CSV, mismas columnas + «Contador» al final; con «Ambos», nombres de hoja ≤ 31 caracteres y gráficas válidas.

## 12. Preguntas abiertas y supuestos
1. **(S) Programa que lee los exportados:** ¿cuál es y lee por nombre de columna o por posición? Se supuso que añadir
   «Contador» **al final** del CSV y no tocar el Excel de un contador no lo rompe.
2. **(S) Tolerancia de la validación:** 50 ppm por defecto (configurable en `fpga.json`). ¿Qué tolerancia quieres para tu
   proyecto de grado?
3. **(S) Signo del factor ppm:** ppm > 0 alarga el tiempo del FPGA. Con los −16 ppm de la guía, la corrección sugerida la
   dará la propia validación frente al FCA3100; confirmar que la quieres aplicar a mano (no automática).
4. **(S) Fallo de un contador a mitad de una serie:** se detiene la secuencia (como hoy). Alternativa: seguir midiendo solo
   con el contador sano y repetir después las lecturas del otro (filas no simultáneas). ¿Prefieres esa?
5. **(S) Gráficas:** ejes y unidades según el Excel original (Error % vs Q [L/min], MF vs Q [L/min], Error % vs Qn [m³/h])
   con barras de U. ¿El original tiene barras de incertidumbre y líneas de tolerancia (EMP)? Si las tiene, se añaden.
6. **(S) Modo MAN del FPGA durante una compuerta:** se trata como fallo de esa lectura. Confirmar con el firmware si la
   compuerta sigue o se corta.
7. La tabla de diferencias por fila es por pulsos y %; con la compuerta del FCA3100 cerrada por el PC (± decenas de ms)
   las diferencias de pulsos serán del orden de f·0,02 s. Si quieres comparar pulsos con más finura, la opción C.3 del
   ADR (compuerta común por hardware) sería el siguiente paso.

## 13. Vuelta atrás
La versión publicada actual (formato 2) y su código quedan en el repositorio (etiqueta que crea el orquestador antes de
empezar). Si hay que volver: la versión anterior pone el borrador v3 en cuarentena sin borrarlo y se puede seguir con
`serie-borrador.v2.json` o con la copia automática de `respaldos\serie-borrador-*.json` previa a la migración.

## 14. Hecho por industrial-automation-engineer (2026-12-22): API lista para el programador
Tareas 1–3 de §10 terminadas. `dotnet build` 0 avisos / 0 errores; `dotnet test` 953 en verde (833 previas + 120 nuevas),
tres ejecuciones seguidas. Ninguna prueba abre un puerto serie real (simulador o abridor falso inyectado).

### 14.1 Lo que usa el asistente (Application)
| Tipo | API exacta | Notas |
|---|---|---|
| `IMultiCounterRowAcquirer` → `MultiCounterRowAcquirer` (`Application/Series/`, singleton en `AddApplication`) | `Task<MultiCounterRowAcquisition> AcquireAsync(IReadOnlyList<CounterKind> counters, TimeSpan gate, Action<CounterRowProgress>? onProgress, CancellationToken ct)` | **No lanza `InstrumentException`**: cada fallo de equipo va en su `CounterRowOutcome` (`Succeeded`, `FailureMessage`, `FailureKind`). Lanza `ArgumentException` (lista vacía, repetida o contador no registrado), `OperationCanceledException` («Parar»: ya abortó todas las compuertas) y, si hay un error de programación, lo propaga tras abortar. `Outcomes` en el orden pedido. `onProgress` llega desde hilos de fondo y **a la vez** desde los dos contadores: pasarlo al hilo de UI. |
| | `MultiCounterRowAcquisition.StartSkewMilliseconds` | FPGA − FCA3100 [ms], no nulo si **se abrieron** las dos compuertas. El VM lo guarda en `PointRow.StartSkewMilliseconds` **solo si las dos lecturas tienen `Succeeded`** (§5). |
| | `static double StartSkewMilliseconds(TimeProvider, long fcaTimestamp, long fpgaTimestamp)`, `IReadOnlyCollection<CounterKind> RegisteredCounters` | Para pruebas o para comprobar en el paso 1 que «Ambos» es posible. |
| `IEnumerable<IPulseCounter>` (DI, en este orden: FCA3100, FPGA) | `Kind`, `DisplayName` («FCA3100» / «Contador FPGA»), `IsSimulated`, `Identity`, `IsReady`, `NotReadyReason`, `StateChanged` | Para los chips de estado del paso 1 y para bloquear «Iniciar» (`NotReadyReason` ya trae la acción a seguir). `StateChanged` llega desde hilos de fondo. |
| `Fca3100PulseCounter(IFca3100Client, IFca3100GateControl, TimeProvider)` | — | Misma secuencia SCPI que `Fca3100RowAcquirer` (probado comando a comando, también al «Parar»). `IsReady` = `Armed`. |
| `FpgaPulseCounter(IFpgaCounterClient, TimeProvider, TimeSpan? gateEndMargin = 3 s)` | `static double CorrectionFactor(double ppm)` = 1 + ppm·10⁻⁶ | Preparar = `STAT?` (MAN → `InvalidState`), `CH? 1`, `CH? 2` (si la placa se reinició y perdió `CH:SRC`, reaplica la configuración), `CLR`, `ALM:CLR`. Abrir = `GATE <ms> 1,2`. Terminar = `!FIN` (o `FINAL?`). `CounterGateResult.Duration` = crudo·(1+ppm·10⁻⁶); frecuencias / (1+ppm·10⁻⁶); pulsos sin corregir. El ppm es el de la configuración aplicada **al preparar la fila**. Desborde o PLL → fallo de la lectura; pérdida de señal y avisos UART → `Warnings`. |

**De `CounterRowOutcome` a `CounterReading`** (lo hace el VM): `ReferencePulses/UnderTestPulses` = `Acquisition`;
`GateSeconds` = `Gate.Duration.TotalSeconds`; `RawGateSeconds` = `Gate.RawDuration.TotalSeconds`;
`TimeBaseCorrectionPpm` = `Gate.TimeBaseCorrectionPpm`; frecuencias = `Acquisition.ReferenceFrequencyHz/UnderTestFrequencyHz`;
`StartedAt` = `Start.StartedAt`; `Note` = `string.Join(" ", Gate.Warnings)` (o `FailureMessage` si falló).
`RowAcquisition.GateDuration` ya es el tiempo **corregido**, así que `RowCalculator.Compute` recibe lo correcto.

Con un solo contador: `AcquireAsync([CounterKind.Fca3100], …)` reproduce la fila de hoy; la diferencia de API es que un
fallo ya no es una excepción sino `Outcomes[0].Succeeded == false` (el VM debe tratarlo como hoy trata la excepción).
`IRowAcquirer`/`Fca3100RowAcquirer` siguen registrados y sin cambios hasta que el VM use el orquestador.

### 14.2 Contador FPGA (para `FpgaConnectionViewModel`)
| Tipo | API |
|---|---|
| `IFpgaCounterClient` (singleton `FpgaCounterClient`) | `FindPortsAsync()` (sin COM11; FT232RL primero) · `ConnectAsync(port, settings)` (rechaza COM11 **antes** de tocar la fábrica; `*IDN?` → si no es IBMETRO cierra sin enviar nada más; luego `CH:SRC 1 1`, `CH:SRC 2 3`, `CH:EDGE`, `CH:FILT`, `FREQ:GATE`, `GATE:DEL 0`, `ALM:CLR`, `STAT?`; 3 intentos 0,5 s / 1 s) · `DisconnectAsync()` (`CLR` si hay compuerta) · `ApplySettingsAsync(settings)` (no con compuerta abierta) · `ReadStatusAsync()` · `ClearAsync()` (`CLR` + `ALM:CLR`) · `StartGateAsync(ms)` · `ReadCountsAsync()` · `WaitForGateEndAsync(timeout)` · `ReadChannelAsync(n)` **(nuevo en el contrato: `CH? n`)** · `MeasureFrequencyAsync(n)` · propiedades `State`, `Identity`, `PortName`, `AppliedSettings`, `Mode`, `Alarms`, `LastError`, `IsSimulated` · eventos `StateChanged`, `CommandLogged` (hilos de fondo). Solo en la clase: `MeasureAllFrequenciesAsync()` (`FREQ?`, 4 líneas). |
| `IFpgaCounterSettingsStore` (`FpgaCounterSettingsFileStore`, `fpga.json` en la carpeta de datos) | `LoadAsync()` (por defecto si falta o no vale; un `LastPortName` prohibido se descarta) · `SaveAsync(settings)` (escritura atómica; **lanza `ArgumentException`** si no pasa el validador) |
| `FpgaCounterSettingsValidator.Validate(settings)` → `FpgaSettingsValidationResult(Errors, Warnings, IsValid)` | Canales 1..4 distintos, fuentes 0..11 distintas, flanco no apagado (ambos flancos = aviso), filtro 0..255, ventana 1..40 000 ms, \|ppm\| ≤ 1000, tolerancia (0, 10 000] ppm, `LastPortName` no prohibido. |

Sugerencias para el VM: «Lectura de prueba» = `IPulseCounter` del FPGA con `PrepareGateAsync(1 s)` → `StartGateAsync` →
`CompleteGateAsync` → `MeasureFrequenciesAsync` (así ya sale con el ppm). Tras conectar, guardar
`settings with { LastPortName = port }`. Al cambiar el ppm: `SaveAsync` + `ApplySettingsAsync` + auditoría
`InstrumentSettingsChanged` (§4.5, del programador). En `App.ShutdownAsync` añadir
`IFpgaCounterClient.DisconnectAsync()` junto a la del FCA3100 (al cerrar, DI también libera el cliente y cierra el puerto).

### 14.3 Infraestructura y configuración
- `Instruments/Serial/`: `ISerialLineTransport`, `ISerialLineTransportFactory` (`FindPorts`, `Open`, `IsSimulated`),
  `SerialPortLineTransport(Factory)` (System.IO.Ports 8.0.0, MIT; 115200 8N1, sin control de flujo, ASCII, DTR/RTS
  apagados, `DiscardInBuffer`; solo acepta «COMn»), `SerialPortDiscovery` (`GetPortNames` + registro FTDIBUS de solo
  lectura, sin abrir nada). COM11 se comprueba en: búsqueda (descubrimiento, fábrica y cliente), cliente
  (`ConnectAsync`) y apertura (fábrica y `OpenPort`).
- `Instruments/Fpga/`: `FpgaProtocol` (parseo y comandos), `FpgaCounterClient`, `SimulatedFpgaTransport(Factory)`
  (puerto «COM5»; fuente 1 = patrón, fuente 3 = IBP, las demás sin señal; error de base de tiempo −16 ppm; fallos:
  `SwallowResponses`, `SetMode`, `RaiseAlarm`, `IsPortLost`, `DropNextFin`, `PowerCycle`, `ResponseLatency`,
  `OverlapDetected`), `FpgaCounterSettingsFileStore`. `Instruments/SimulatedFlowSignal` (250 / 252 Hz) es común a los dos
  simuladores: con «Ambos» simulado los dos ven las mismas señales.
- `Options/FpgaOptions` (sección `Fpga`: `Simulate` false, `TimeoutMilliseconds` 2000, `ConnectAttempts` 3,
  `GateEndMarginMilliseconds` 3000). Ninguna opción toca la lista de puertos (prueba de arquitectura).
- DI: `Fca3100Client` es un único singleton para `IFca3100Client` e `IFca3100GateControl`. El simulador del FPGA de la
  app responde con 50 ms de latencia, como la placa.
- `Fca3100Client : IFca3100GateControl` (`PrepareGateAsync`, `StartPreparedGateAsync`); `OpenGateAsync` no cambia.
- `LayerDependencyTests`: Application no puede referenciar `System.IO.Ports`.

### 14.4 Decisiones tomadas al implementar (revisar si no convencen)
1. **Signo del ppm (pregunta 3 de §12):** el simulador modela que el FPGA mide f·(1 + e·10⁻⁶) con e = −16 ppm. Con la
   fórmula aprobada, el factor que lo anula es **−16 ppm**, no +16 como en el ejemplo JSON de §4.2. La «corrección
   sugerida» de §8 (ppm actual + media de las diferencias) da ese mismo valor, así que basta con confiar en la
   validación frente al FCA3100. El signo real del contador del usuario se sabrá con la primera medición «Ambos».
2. Los tiempos de espera de **comunicación** (respuesta a un comando) usan el reloj real; los de la **medición**
   (espera del `!FIN`, reintentos de conexión, instante de apertura) usan el `TimeProvider`.
3. Un tiempo agotado o un fallo de E/S **cierra el puerto** y deja el cliente en `Error` (como el FCA3100); no hay
   reconexión automática a mitad de una fila. La cancelación solo se atiende antes de enviar cada comando.
4. Tras el `!FIN` se pregunta `ALM?`: las alarmas se mantienen hasta `ALM:CLR`, y así se ven también las que llegan
   detrás del `!FIN`. Si el `!FIN` se pierde, `STAT?` + `FINAL?`, y solo se acepta si su T coincide con el pedido.
5. `!MODO MAN` con la compuerta abierta invalida la lectura (pregunta 6 de §12); el simulador sigue contando.
6. `Fpga:Simulate` funciona como `Fca3100:Simulate` (desde `appsettings.json` también en Release; las variables de
   entorno solo en Debug). §6.3 decía «solo DEBUG», pero el FCA3100 tampoco lo restringe así: hace falta decidir si se
   cierra para los dos.
7. **Seguridad de dependencias:** al restaurar con el paquete nuevo, la auditoría NuGet detectó
   `Microsoft.Bcl.Cryptography` 10.0.13 (de MailKit → MimeKit → System.Security.Cryptography.Pkcs) con la vulnerabilidad
   alta GHSA-jhxf-6qff-p2jg. Ya estaba en la versión publicada, pero no salía porque nadie había vuelto a restaurar. Se
   fijó la 10.0.16 (la primera corregida) con referencia directa en Infrastructure. `dotnet list package --vulnerable
   --include-transitive`: limpio.
8. El bucle en vivo redondea hacia arriba las esperas de menos de 1 ms (`Task.Delay` trunca a ms y volvería sin esperar).

### 14.5 Pendiente del programador / diseñador (hecho: ver §15)
ViewModels (§9), borrador v3 y migración (§4), cálculo por contador y comparación (§8), exportación (§7),
`App.ShutdownAsync`, auditoría `InstrumentSettingsChanged`, retirar `IRowAcquirer` cuando el VM use el orquestador.

## 15. Hecho por csharp-wpf-developer (2026-12-23): contrato final de ViewModels para el diseñador
Las vistas tienen ya una versión **mínima funcional** de cada cosa nueva (sin estilo fino). El diseñador puede
rehacerlas, siempre que mantenga los bindings y los AutomationId de abajo, porque las pruebas y QA los usan.

### 15.1 Paso 1 — `AcquisitionPageViewModel`
| Miembro | Tipo | Uso |
|---|---|---|
| `CounterOptions` | `IReadOnlyList<CounterOption>` (estático; `Value`, `Label`) | ComboBox «Contador» (`DisplayMemberPath=Label`, `SelectedValuePath=Value`) |
| `SelectedCounterSelection` | `CounterSelection` (Fca3100 / Fpga / Both) | Se ignora si `IsCounterSelectionLocked` |
| `IsCounterSelectionLocked` | `bool` | `true` en cuanto hay una lectura medida (como el resto de ajustes); se libera con «Restablecer todo» |
| `UsesFca3100`, `UsesFpga`, `UsesBothCounters` | `bool` | Visibilidad del bloque FCA3100, del bloque FPGA y de las columnas FPGA de la tabla |
| `Fca3100StatusText`, `FpgaStatusText` | `string` | Chips de estado (motivo si no está listo: MANUAL, alarma, desconectado) |
| `LastStartSkewText` | `string?` | «Diferencia de arranque de la última fila: 3,4 ms»; `null` → oculto |
| `OpenFpgaSettingsCommand` | `IRelayCommand` | Abre `FpgaConnectionDialog` |
| `ValidationTolerancePpm` | `double` | Tolerancia del FPGA (50 ppm si no está conectado); la usa el asistente |

`SeriesRowViewModel` (filas de la tabla): las propiedades de siempre (`ReferencePulses`, `UnderTestFlow`, `GateSeconds`,
`Computed`, `ProgressPercent`, `StatusText`, T/P manuales…) son las del contador **principal** (FCA3100, o el FPGA si es
el único). Además: `Readings`, `Fca3100Reading`, `FpgaReading` (`CounterReadingViewModel`: `ReferencePulses`,
`UnderTestPulses`, `ReferenceFlow`, `UnderTestFlow`, `GateSeconds`, `RawGateSeconds`, `TimeBaseCorrectionPpm`,
`StatusText`, `IsCompleted`, `IsRunning`, `IsInvalid`, `ProgressPercent`, `ProgressText`), `StartSkewMilliseconds`,
`StartSkewText`, `IsSimultaneous`, `IsNonSimultaneous`, `SeriesRowViewModel.NonSimultaneousToolTip` (const),
`PendingCounters`. `StatusText` dice «Falta Contador FPGA» en una fila con una sola lectura.
`FlowPointViewModel.CompletedByCounterText` resume lo medido por contador.

AutomationId: `CounterSelection`, `FpgaCounterStatus`, `FpgaSettingsButton`, `LastStartSkew`, `FpgaReadingState`
(celda de estado FPGA con «No simultánea»), y los de siempre (`SeriesGrid`, `StartButton`, …).

### 15.2 Diálogo «Conexión contador FPGA» — `FpgaConnectionViewModel`
Propiedades: `Ports` (`SerialPortCandidate`; nunca COM11), `SelectedPort`, `State`, `StateText`, `IsConnected`,
`IsSimulated`, `IsBusy`, `BusyText`, `IdentityText`, `ModeText` (avisa «MANUAL»), `HasAlarms`, `AlarmsText`,
`CorrectionPpmText` (admite negativos), `ToleranceText`, `ReferenceFilterText`, `UnderTestFilterText`,
`FrequencyGateText`, `TestResultText`, `InfoMessage`, `ErrorMessage`, `WarningMessage`, `Log`.
Comandos: `LoadCommand` (al abrir), `RefreshPortsCommand`, `ConnectCommand`, `DisconnectCommand`, `SaveSettingsCommand`
(aplica si está conectado, guarda `fpga.json` y audita `InstrumentSettingsChanged`), `ReadStatusCommand`,
`ClearAlarmsCommand`, `TestReadCommand` (compuerta de 1 s), `CancelCommand`, `CloseCommand`.
AutomationId: `FpgaConnectionDialog`, `FpgaPortCombo`, `FpgaRefreshPortsButton`, `FpgaConnectButton`,
`FpgaDisconnectButton`, `FpgaStateText`, `FpgaIdentityText`, `FpgaModeText`, `FpgaAlarmsText`, `FpgaReadStatusButton`,
`FpgaClearAlarmsButton`, `FpgaCorrectionPpm`, `FpgaReferenceFilter`, `FpgaUnderTestFilter`, `FpgaFrequencyGate`,
`FpgaTolerancePpm`, `FpgaSaveSettingsButton`, `FpgaTestReadButton`, `FpgaTestResult`, `FpgaLog`, `FpgaInfoMessage`,
`FpgaErrorMessage`, `FpgaCancelButton`, `FpgaCloseButton`, `FpgaSimulatedNotice`. Barra lateral: `SidebarFpgaButton`
(`MeasurementPanelViewModel.OpenFpgaConnectionCommand`).

### 15.3 Pasos 2 y 3 — `ResultsPageViewModel` / `UncertaintyPageViewModel` (vía `CalibrationWorkspace`)
| Miembro | Tipo | Uso |
|---|---|---|
| `HasMultipleCounters` | `bool` | Muestra la sección «RESULTADOS POR CONTADOR» |
| `Counters` | `IReadOnlyList<CounterKind>` | Opciones del selector «Ver detalle de» (hoy muestra el nombre del enum; refinar con un conversor) |
| `SelectedCounter` | `CounterKind` | Cambia `Outcome`, la tabla de filas y el presupuesto; compartido entre pasos 2 y 3 |
| `CounterSummaries` | `IReadOnlyList<PointSummaryRow>` | Un renglón por punto y contador (`CounterName`, MF ± U, E ± U, estado) |
| `HasComparison` | `bool` | Solo con «Ambos» |
| `ComparisonRows` | `IReadOnlyList<CounterComparisonRow>` | MF/E por contador y diferencias, pulsos %, frecuencia ppm, filas comparadas / no simultáneas |
| `ComparisonRowDifferences` (paso 3) | `IReadOnlyList<CounterRowDifference>` | Detalle fila a fila (para el expansor) |
| `ValidationRows` (paso 3) | `IReadOnlyList<ValidationRow>` | ppm medios y desviación (patrón, IBP), pulsos %, diferencia de arranque |
| `ValidationVerdictText`, `SuggestedCorrectionText` (paso 3) | `string` | «Cumple / no cumple ±50 ppm», «Corrección sugerida: −16,0 ppm (se aplica en Conexión contador FPGA)» |

AutomationId: `ResultsCounterSelector`, `ResultsCounterSummaryGrid`, `ResultsComparisonGrid`,
`UncertaintyCounterSelector`, `UncertaintyCounterSummaryGrid`, `UncertaintyComparisonGrid`, `ValidationExpander`
(cerrado por defecto), `ValidationGrid`, `ValidationVerdict`, `SuggestedCorrection`. Sin gráficas en pantalla.

### 15.4 Decisiones al implementar (revisar si no convencen)
1. «Terminar punto» conserva las filas con una sola lectura (cuentan para su contador y salen de la comparación);
   solo quita las filas sin ninguna lectura.
2. Si falla un contador, la lectura del otro se guarda; al pulsar «Iniciar» solo se mide el que falta (la fila queda
   «no simultánea», sin diferencia de arranque). Si solo falta el FPGA, no se exige que el FCA3100 esté listo.
3. Cambiar el factor ppm a mitad de un punto bloquea «Iniciar» con un mensaje que dice cómo resolverlo.
4. Excel de mediciones: hojas «Punto k FCA» / «Punto k FPGA» (sufijo solo con «Ambos»), columnas de trazabilidad del
   FPGA **al final** solo si se usa el FPGA; con «Ambos», hoja «Comparación contadores» (solo pulsos y frecuencia).
5. Excel de resultados: Resumen → por punto y contador (Punto, MF y error, Incertidumbre) → Comparación contadores →
   **Gráficas** (tabla + 3 gráficas nativas de dispersión: E vs Q [L/min], MF vs Q con línea de tendencia, E vs Qn [m³/h];
   una serie por contador; barras de error Y = U) → Validación FPGA (última, información secundaria). Se omitieron las
   barras de error X de la gráfica 3 de la planilla original.
6. CSV: mismas columnas que antes y «Contador» (FCA3100 / FPGA) **al final** de cada línea; con «Ambos», por punto
   primero las filas del FCA3100 y luego las del FPGA.
7. Tolerancia de validación: la de `fpga.json` (por defecto 50 ppm).

## 16. v3.1: firmware FPGA v1.3 y filtro de ruido `CH:FILT`

Fuente: guía del firmware (`codigo FPGA/.../docs/guia_programa_csharp.md` §0, §3.4, §3.5) y
`docs/analisis_senal_entrada.md` §3–§4.

### 16.1 Cambios del firmware que afectan a la app
- Fuentes de encendido, de `*RST` y de modo manual: **CH1 = 1 (BNC1 5 V), CH2 = 3 (BNC2 5 V)**, CH3 = 6, CH4 = 10. El
  `CH:SRC 1 1` / `CH:SRC 2 3` del arranque se sigue enviando (inocuo).
- `CH:FILT n 0..255` (ciclos de 10 ns) **no se guarda**: vuelve a 0 al apagar y con `*RST`. La app lo envía al conectar,
  al reconectar y al reaplicar, y `FpgaPulseCounter` lo comprueba con `CH?` antes de cada fila. **La app no envía nunca
  `*RST`** al contador (comentado en `IFpgaCounterClient.ApplySettingsAsync`).
- Frecuencia máxima ≈ 1 / (2·n·10 ns) (n = 0 → ~50 MHz). Recomendado: 20 (200 ns, ~2,5 MHz).

### 16.2 Decisiones
1. `FpgaCounterSettings.Default` usa filtro 20 en los dos canales. Un `fpga.json` existente se respeta tal cual (no se
   migra el filtro).
2. Helpers puros en Application: `FpgaNoiseFilter` (`ToNanoseconds`, `MaxFrequencyHz`, `CyclesFromNanoseconds`,
   `TryParseNanoseconds`, `DescribeMaxFrequency`, `IsNearLimit`, `Presets`) y `FpgaBoardDescriptions` (nombres de las
   fuentes 0..11, resumen de la placa, aviso de límite).
3. Aviso de límite (no bloquea): si `FREQ?` de un canal supera el 50 % de la frecuencia máxima de su filtro.
   `FpgaFilterLimitMonitor` (singleton) lo comparten el panel del FPGA (al conectar, en la lectura de prueba y al guardar)
   y la página de adquisición (se actualiza con cada `FREQ?` de `FpgaPulseCounter`).
4. «Probar filtro» (`FpgaFilterTestRunner`), **dos pasadas** (QA6-010): primero CH1 y CH2 en la fuente del patrón y
   después en la del IBP; en cada una C1 sin filtro y C2 con el filtro guardado del canal de esa entrada (si no tiene, el
   del otro canal; si ninguno, 200 ns), `GATE T 1,2` (10 s por pasada por defecto), pasa si |C1 − C2| ≤ 1. Una entrada sin
   señal (0 cuentas) se informa («Sin señal en BNC2 5 V: no se pudo probar…») y no cuenta como fallo; si una pasada se
   cancela o falla, no se hace la siguiente. Siempre restaura la configuración guardada (`FpgaBoardRestorer`: `CLR` si la
   compuerta quedó abierta, tolerando `ERR 3`; `CH:SRC/EDGE/FILT`; `CH?`). Con otra compuerta abierta no toca nada y dice
   «No se ejecutó: hay una medición o compuerta en curso» (QA6-006). Auditoría:
   `prueba-filtro=pasa|no-pasa|cancelada|fallo|no-ejecutada; restaurado=si|no|no-hacia-falta; compuerta-ms=…; patron=… ; ibp=…`.
   Nuevo en el contrato: `IFpgaCounterClient.ApplyChannelAsync(channel)` y `IsGateOpen`.
5. Auditoría de configuración: además de ppm/tolerancia/puerto, `filtro-patron-ns=0->200`, `fuente-ibp=3->2`,
   `flanco-…`.
6. Trazabilidad: `CalibrationDocument.FpgaConfigurations` (opcional en el borrador formato 3; las configuraciones
   distintas usadas al pulsar «Iniciar») y 4 metadatos: «Filtro de ruido del FPGA, patrón [ns]», «… IBP [ns]», «Entrada del
   FPGA, patrón», «… IBP». En el Excel van al final del bloque de «Resumen»; en el **CSV van al final del archivo** (una
   línea en blanco después de la tabla), para que la cabecera y la tabla empiecen en la misma línea que en la v3.0. Sin
   traza guardada (borrador v3.0): si ya hay lecturas del FPGA, «— (no registrado al medir, borrador de la v3.0)»
   (QA6-001); si aún no hay, la configuración aplicada ahora (como el ppm).
7. Simulador v1.3: defaults 1/3, `*RST` pone el filtro a 0; un canal no cuenta si la señal supera la frecuencia máxima
   de su filtro; picos de ruido opcionales (`NoiseGlitchesPerSecond`) que solo cuentan los canales con filtro más corto
   que el pico.
8. Cliente: `!MODO MAN` o un `ERR 3` invalidan la espera **y olvidan la compuerta** (`IsGateOpen = false`), así la
   restauración y la reaplicación se admiten en MAN (QA6-002). `FpgaPulseCounter.PrepareGateAsync` envía `CLR` antes de
   reaplicar si la placa no coincide; un `ERR 3` ahí se explica («pasó a MANUAL… ponlo en AUTO»).
9. Filtro en ns (QA6-003, QA6-009): redondeo al par como `NDesdeNs` de la guía (205 → 200 ns, 215 → 220 ns); se admite el
   separador de miles de la cultura («1.000», «2.550» en es-BO) y decimales de 1–2 cifras; se rechaza lo ambiguo (3 cifras
   tras un separador que no es el de miles) y los decimales por debajo de 10 ns. El límite se muestra como «2550 ns».
10. Borrador v3.0 reanudado en la v3.1 (QA7-002). **Decisión: marca de «configuración mixta» a nivel de documento**, no
   traza por fila. Al pulsar «Iniciar», `CalibrationDocument.WithFpgaTrace` añade la configuración aplicada; si es la
   primera traza y ya hay lecturas del FPGA completas (filas medidas en la v3.0, sin `CH:FILT`), fija
   `CalibrationDocument.HasUnrecordedFpgaRows = true` (campo opcional del formato 3: falta en los borradores anteriores =
   `false`; se guarda en el borrador y la v3.0 lo ignora). La exportación muestra entonces en los 4 metadatos
   «— (no registrado para las filas medidas en la v3.0); 200» (texto, no número), es decir, la configuración solo vale
   para las filas nuevas. Por qué así: es veraz con un solo `bool`, no cambia el formato de las filas ni la tabla del CSV
   (sigue idéntica a la v3.0 hasta la última fila) y no obliga a decidir a qué fila pertenece cada traza. La traza por
   fila (QA6-011) sigue pendiente; si se hace, esta marca se puede derivar de las filas sin traza. Si el usuario vuelve a
   medir todas las filas antiguas, la marca se mantiene (conservador: nunca afirma una configuración no registrada).
11. Correcciones QA7: «Restaurar configuración de la placa» restaura la configuración **en uso**
   (`IFpgaCounterClient.AppliedSettings`, con su ppm), igual que «Probar filtro»; solo si no hay ninguna aplicada usa la
   guardada en el disco y lo dice. La auditoría incluye `ppm=` (QA7-001). `FpgaPulseCounter.PrepareGateAsync` vuelve a
   leer `CH?` tras reaplicar y, si la placa sigue sin coincidir, no mide la fila (QA7-003). Si el `!MODO MAN` llega
   entre el OK del `GATE` y la espera del `!FIN`, `WaitForGateEndAsync` da el aviso de MANUAL (QA7-004). Las esperas del
   `!FIN` que fallan se marcan como observadas para no dejar «excepciones no observadas» en el log (QA7-005).

### 16.3 Propiedades para la vista (sin XAML todavía)
Panel `FpgaConnectionViewModel`: `FilterPresets`, `SelectedReferenceFilterPreset` / `SelectedUnderTestFilterPreset`,
`ReferenceFilterNs` / `UnderTestFilterNs`, `ReferenceMaxFrequencyText` / `UnderTestMaxFrequencyText`,
`ReferenceFilterError` / `UnderTestFilterError`, `BoardSummaryText`, `FilterLimitWarningText` + `HasFilterLimitWarning`,
`FilterTestDurationText`, `RunFilterTestCommand` (se cancela con `CancelCommand`), `IsFilterTestRunning`,
`FilterTestResultText` + `HasFilterTestResult`, `FilterTestPasses`, `IsMeasurementInProgress` (la página lo pasa con
`IWindowService.ShowFpgaConnectionDialog(isMeasurementInProgress)`, QA6-007), `CanClose` (falso mientras corre la prueba;
la vista impide cerrar, QA6-004), `FilterTestTargetText` y `HasUnsavedSettings` (QA6-005), `RestoreBoardCommand`
(«Restaurar configuración de la placa»; resultado en `InfoMessage` o `ErrorMessage`). El último resultado de la prueba se
guarda en `FpgaFilterTestHistory` (singleton) y se muestra al reabrir («Última prueba (HH:mm): …»). Se conservan
`ReferenceFilterText` / `UnderTestFilterText` (ciclos) para la vista actual.
Página `AcquisitionPageViewModel`: `FilterLimitWarningText`, `HasFilterLimitWarning`.
