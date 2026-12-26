# Informe de QA: iteración 6, v3.1 (firmware FPGA v1.3 y filtro de ruido CH:FILT)

**Fecha:** 2026-12-24 · **Alcance:** `git diff v3.0..HEAD` en la rama `v3.1-filtro-ruido` (commits `53ef345` y `9e30b79`, 41 archivos): filtro de ruido en ns, valores por defecto v1.3, reenvío del filtro, verificación con CH?, «Probar filtro», aviso de límite, estado de la placa y trazabilidad en Excel, CSV y borrador. · **Commit:** `9e30b79` (no se hicieron commits).

No se abrió ningún puerto COM ni recurso VISA real. Todo se probó con el cliente real del FPGA sobre `SimulatedFpgaTransport` (v1.3) o con un cliente falso (NSubstitute), con `Fpga__Simulate=true` y `Fca3100__Simulate=true`. Los archivos temporales fueron a `%TEMP%\ElectronicaLabQa6\…`. No se tocaron `%LOCALAPPDATA%\ElectronicaLab`, `publicado\`, `..\calculos\` ni `..\codigo FPGA\` (la guía se leyó en modo solo lectura).

## Veredicto
⚠️ **Apto con reservas.** El riesgo más grave que se pidió revisar, que una calibración mida mal sin que nadie lo note, **no se da**. Después de cualquier fallo de «Probar filtro», la siguiente fila lee la placa con `CH?` antes de medir y, si no coincide con lo guardado, la vuelve a configurar o se niega a medir. Se probó con fallos y cancelaciones en cada paso, USB perdido, apagado de la placa, MAN y ERR 4.

Hay un 🟠 (QA6-002). Si alguien pasa el selector a MAN durante «Probar filtro», la placa **no se restaura**: CH2 se queda en la entrada del patrón y CH1 sin filtro, y la app no deja medir hasta desconectar y volver a conectar, con un mensaje que confunde («medición en curso»). Esto incumple el requisito aprobado de «siempre restaura». Recomiendo corregir QA6-002 y QA6-001 antes de publicar.

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 1 | 4 | 3 | 3 |

## Verificación ejecutada
- `dotnet build -c Release -warnaserror` (solución completa, con las pruebas QA6): ✔ 0 errores, 0 advertencias.
- `dotnet test -c Release` **antes** de añadir QA6: ✔ **1329 / 1329**, 0 omitidas.
- `dotnet test -c Release` **con** QA6: **1403 pasan / 4 fallan / 1407**. Las 4 que fallan son pruebas QA6 que demuestran hallazgos y se dejan activas a propósito: QA6-002 (1), QA6-001 (1) y QA6-003 (2). Las pruebas QA6 se ejecutaron 3 veces con el mismo resultado: no son intermitentes.
- `dotnet list package --vulnerable --include-transitive`: ninguno en los 6 proyectos.
- Revisado contra la guía del firmware (§0, §2, §3.3–§3.5, §4, §6, §9) y `analisis_senal_entrada.md` §4.
- **No verificado:** la UI en vivo (FlaUI) y los estados ámbar, «ATENCIÓN» y aviso de límite en pantalla (no salen en las capturas `28-*`). Tampoco el escalado al 125/150 % ni la placa real (el NAN del primer `FREQ?` tras cambiar el filtro solo se comprobó en el código: `Hz = null` → no avisa).

## Conformidad con la guía del firmware v1.3

| Punto | Resultado | Evidencia |
|---|---|---|
| Comandos `CH:SRC n s`, `CH:EDGE n R/F/B/O`, `CH:FILT n 0..255`, `CH? n` | ✔ | `FpgaProtocol.BuildChannelSequence` / `BuildConfigureSequence`; ≤ 63 caracteres; prueba `BuildConfigureSequence_StillSendsSourcesAndFilters` |
| `CH:SRC 1 1` / `CH:SRC 2 3` se siguen enviando (decisión aprobada) | ✔ | misma prueba |
| `CH:FILT` reenviado al conectar, reconectar y reaplicar; nunca `*RST` | ✔ | `FpgaCounterClient.ConfigureAsync` (`:680`); grep `*RST` en `src`: solo comentarios, el simulador y el FCA3100 |
| Verificación `CH?` antes de cada fila (fuente, flanco y **filtro**) | ✔ | `FpgaPulseCounter.cs:110-115` y `:236`; pruebas `PrepareGate_AfterFailedRestore_…` y `PrepareGate_OnlyFilterLostAfterPowerCycle_…` |
| Rango 0..2550 ns, redondeo a múltiplos de 10 ns | ✔ (ver QA6-003 y QA6-008) | `FpgaNoiseFilter.TryParseNanoseconds`; 16 casos límite (0, 4, 204,9, 206, 2549, 2550, 2550,1, −1, NaN, ∞, texto) |
| FrecMax = 1/(2·n·10 ns), 0 → 50 MHz | ✔ | `MaxFrequencyHz_MatchesGuideTable` (0, 10, 20, 100, 255) |
| Parseo de `CH?` con `^CH(\d) SRC=(\d+) EDGE=([RFBO]) FILT=(\d+)$` | ✔ | `ParseChannel_GuideLiterals` y `ParseChannel_Malformed_Throws` |
| Simulador tras `*RST`: CH1 = 1, CH2 = 3, FILT = 0 | ✔ | `Simulator_AfterRst_SourcesAre1And3AndFilterIsZero` |
| `CH:` admitido en MAN, `GATE` → ERR 3 (§3.5, §2) | ✔ simulador | `Simulator_ChannelCommandsAllowedInManual_GateRejected` |
| Fuera de rango → ERR 2 | ✔ simulador | `Simulator_OutOfRange_Err2` |

## Ataque a «Probar filtro»

| Escenario | ¿Restaura? | ¿La siguiente fila es segura? | Prueba |
|---|---|---|---|
| Fallo de instrumento (ERR 3/ERR 4) en cada uno de los 5 pasos | ✔ verificado con CH? | ✔ | `RunAsync_FaultAtEachStep_…` (20 casos) |
| Cancelación en cada paso | ✔ (restaura con `CancellationToken.None`) | ✔ | ídem |
| `ObjectDisposedException` / `InvalidOperationException` en cada paso | ✔ | ✔ | ídem |
| Excepción inesperada (`TimeoutException`) | ✔ restaura antes de propagar | ✔ | `RunAsync_UnexpectedExceptionAtStep_…` |
| Cancelación durante la restauración | ✔ no se interrumpe | ✔ | `RunAsync_CancelledDuringRestoreWindow_…` |
| La restauración recibe ERR 4 | ✘ (lo dice: «ATENCIÓN», `restaurado=no`) | ✔ | `RunAsync_RestoreRejectedBusy_…` |
| La placa responde OK pero no aplica | ✘ detectado con CH? | ✔ | `RunAsync_BoardIgnoresRestore_…` |
| USB perdido a mitad | ✘ (lo dice) | ✔ el cliente no queda «Conectado» y no se puede preparar una fila | `RunAsync_PortLostDuringGate_…` |
| Apagado y encendido de la placa a mitad | ✔ | ✔ | `RunAsync_BoardPowerCycledDuringGate_…` |
| **Selector a MAN a mitad** | **✘ no restaura (QA6-002)** | ✔ se niega a medir, pero bloquea hasta reconectar | `RunAsync_SelectorToManualDuringGate_…` (falla), `…ThenBackToAuto_…` (pasa) |
| Con otra compuerta abierta | No toca nada (ni CH:, ni CLR, ni GATE); la medición en curso termina bien | ✔ | `RunAsync_WhileAnotherGateIsOpen_…` (ver QA6-006) |
| Durante una medición de la página | No se puede: el diálogo no se abre al medir (`AcquisitionPageViewModel.cs:793`, `MeasurementPanelViewModel.cs:139`) | — | revisión de código |
| Otra operación del panel en curso | No se puede: `CanRunFilterTest` exige `!IsBusy` | — | revisión de código |
| Cerrar el panel durante la prueba | ✔ restaura en segundo plano y queda auditada | ✔ | `Panel_ClosedDuringFilterTest_…` (ver QA6-004) |

## Hallazgos (de más a menos grave)

### QA6-002 🟠 Alto · Instrumento · «Probar filtro» no restaura la placa si el selector pasa a MAN durante la prueba
- **Dónde:** `src/ElectronicaLab.Infrastructure/Instruments/Fpga/FpgaCounterClient.cs:938-952` (el `!MODO MAN` hace fallar la espera pero deja `_gateActive = true`), `:257` y `:292` (`ApplySettingsAsync`/`ApplyChannelAsync` se niegan si `IsGateActive()`), `src/ElectronicaLab.Application/Instruments/Fpga/FpgaFilterTest.cs:255-270` (el `CLR` de la restauración da ERR 3 en MAN y se ignora) y `src/ElectronicaLab.Application/Instruments/Counters/FpgaPulseCounter.cs:112-120` (al ver la diferencia, reaplica **antes** de mandar `CLR`).
- **Qué pasa:** la prueba falla bien («esta lectura no vale»), pero la restauración responde «No se puede cambiar la configuración del contador FPGA con una medición en curso». La placa se queda con CH2 en la fuente 1 (entrada del patrón) y CH1 sin filtro. El cliente sigue «Conectado». Al volver a AUTO, la siguiente fila detecta la diferencia con `CH?` (bien) pero no puede reaplicar por la misma razón. La calibración se queda bloqueada con un mensaje que no explica la causa hasta que el usuario desconecta y vuelve a conectar.
- **Cómo reproducirlo:** `Qa6FilterTestAdversarialTests.RunAsync_SelectorToManualDuringGate_FailsAndRestoresChannels` (falla). Salida: `Failed :: … ATENCIÓN: No se pudo restaurar la configuración guardada: No se puede cambiar la configuración del contador FPGA con una medición en curso. … | … GATE 10000 1,2 / CLR | estado=Connected`.
- **Impacto:** no se mide mal, porque la comprobación con `CH?` antes de cada fila lo impide (`…ThenBackToAuto_…` pasa). Pero incumple el requisito aprobado de «SIEMPRE restaura», deja la placa en la configuración del diagnóstico y bloquea la calibración con un mensaje engañoso. Es alcanzable con un gesto normal: mover el selector o pulsar los botones de la placa durante los 10 s de la prueba.
- **Recomendación:** (1) cuando `!MODO MAN` invalida la espera, poner `_gateActive = false` y olvidar la espera, o mandar `CLR` en cuanto se vuelva a AUTO. (2) En `RestoreAsync`, si el `CLR` falla, mandar igual `CH:SRC/EDGE/FILT`: la guía §3.5 los admite en MAN y con la compuerta abierta. Por ejemplo, una variante de `ApplySettingsAsync` que no se bloquee por `IsGateActive` y la use solo la restauración. (3) En `FpgaPulseCounter.PrepareGateAsync`, mandar `CLR` antes de reaplicar. Después, quitar la prueba de la lista de fallos y repetir `…ThenBackToAuto_…` comprobando que la fila sí se puede preparar.
- **Responsable:** csharp-wpf-developer.

### QA6-001 🟡 Medio · Trazabilidad · Los metadatos de un borrador sin traza indican como «medido con» el filtro de ahora
- **Dónde:** `src/ElectronicaLab.Infrastructure/Series/SeriesTableLayout.cs:194-203` (`FpgaTraces`) y `src/ElectronicaLab.Desktop/Services/ExportHeaderSource.cs` (pasa `AppliedSettings` actual).
- **Qué pasa:** si la calibración no guardó `FpgaConfigurations` (borrador de v3.0 que se termina o exporta en v3.1) y **ya tiene filas del FPGA medidas**, el Excel y el CSV muestran el filtro y la entrada que la placa tiene **ahora** sin ninguna marca. En v3.0 se medía con `FILT=0`. Si ahora está en 200 ns, el registro dice «Filtro de ruido del FPGA, patrón [ns];200». El factor ppm no tiene este problema: solo usa el configurado si no hay lecturas (`SeriesTableLayout.cs:346`).
- **Cómo reproducirlo:** `Qa6FirmwareAndTraceTests.Csv_DraftWithoutTrace_WithMeasuredFpgaRows_DoesNotClaimTheCurrentFilterAsTheMeasuredOne` (falla). La prueba existente `FpgaTraceExportTests.Csv_WithoutSavedTrace_UsesTheAppliedConfiguration_OrDash` da por bueno este comportamiento.
- **Impacto:** un dato falso en el registro de una calibración. Solo afecta a los borradores en curso que vienen de v3.0, y por eso no es 🟠.
- **Recomendación:** usar la configuración aplicada solo si no hay lecturas del FPGA (igual que el ppm). Si las hay, poner «— (no registrado al medir; v3.0)».
- **Responsable:** csharp-wpf-developer.

### QA6-003 🟡 Medio · Validación/UX · «1.000» o «2.550» apagan el filtro
- **Dónde:** `src/ElectronicaLab.Application/Instruments/Fpga/FpgaNoiseFilter.cs:203-204` (`Replace(',', '.')`, el punto siempre es decimal) y el mensaje de error de `:124` (`{MaxNanoseconds:N0}` → «2.550 ns» en es-ES).
- **Qué pasa:** el propio mensaje de error enseña el formato «2.550». Si el usuario escribe «1.000» queriendo 1 µs, se lee como 1 ns, se redondea a 0 ciclos y el filtro se **apaga**. La lista pasa a «Apagado» y sale «se usará 0 ns», pero es fácil no verlo.
- **Cómo reproducirlo:** `Qa6FirmwareAndTraceTests.TryParseNanoseconds_ThousandsSeparatorAsShownInTheErrorMessage_DoesNotSilentlyTurnTheFilterOff` (2 casos que fallan). Captura `28-fpga-filtro-personalizado-error.png`.
- **Impacto:** se mide sin filtro creyendo que hay uno, con la señal ruidosa de los BNC. Hay solución: el aviso visible y la trazabilidad lo registran.
- **Recomendación:** mostrar el límite sin separador de miles («2550 ns») y rechazar con un error los valores entre 0 y 10 ns no enteros (o cualquier valor con 3 cifras tras el punto), en vez de redondearlos a 0.
- **Responsable:** csharp-wpf-developer (parser) y csharp-wpf-ui-designer (texto).

### QA6-004 🟡 Medio · UX · Cerrar el panel durante «Probar filtro» no se impide ni se avisa
- **Dónde:** `src/ElectronicaLab.Desktop/Services/WindowService.cs:71` (sin `Closing`, a diferencia de `:78`) y `FpgaConnectionViewModel.Dispose` (cancela).
- **Qué pasa:** con la X o con «Cerrar» (activo en `28-fpga-probar-filtro-en-curso.png`), la prueba se cancela y la restauración sigue en segundo plano. La placa queda bien (prueba `Panel_ClosedDuringFilterTest_BoardIsStillRestored` pasa), pero el usuario no ve el resultado. Si la restauración fallara, el «ATENCIÓN… desconecta y vuelve a conectar» solo queda en la auditoría.
- **Recomendación:** al cerrar con la prueba en marcha, pedir confirmación («Se cancelará la prueba y se restaurará la configuración») o desactivar «Cerrar». Si la restauración no se verifica, mostrar también el aviso en la página de adquisición.
- **Responsable:** csharp-wpf-ui-designer (y `ConfirmClose` en el ViewModel, csharp-wpf-developer).

### QA6-005 🟡 Medio · UX · «Probar filtro» no dice qué filtro va a probar (declarado)
- **Dónde:** `FpgaConnectionViewModel.RunFilterTestAsync` (pasa `null` → `DefaultFilterCycles(AppliedSettings)`) y el texto del expander.
- **Qué pasa:** si el usuario cambió el filtro a 1 µs sin guardar y pulsa «Probar filtro», se prueba el guardado (200 ns). Antes de empezar nada lo indica, y el resultado solo lo dice dentro del párrafo.
- **Recomendación:** poner en el botón o en la línea «Necesita…» el filtro que se va a probar («Probará 200 ns, el guardado»). Si hay cambios sin guardar, avisar o desactivar el botón hasta guardar.
- **Responsable:** csharp-wpf-ui-designer.

### QA6-006 🔵 Bajo · Mensaje · Una prueba rechazada sin tocar nada dice «no se pudo restaurar»
- **Dónde:** `FpgaFilterTest.cs:221-237` y `:255-285`.
- **Qué pasa:** si ya había una compuerta abierta, la prueba no envía nada (correcto, `RunAsync_WhileAnotherGateIsOpen_…`), pero la restauración también se rechaza y el usuario lee «ATENCIÓN: No se pudo restaurar… Desconecta y vuelve a conectar», aunque la placa no se tocó. Hoy casi no se puede alcanzar desde la UI.
- **Recomendación:** si no se llegó a enviar ningún `CH:`, no restaurar y decir «No se cambió nada».
- **Responsable:** csharp-wpf-developer.

### QA6-007 🔵 Bajo · Código · `IsMeasurementInProgress` del panel nunca se fija (declarado)
- **Dónde:** `FpgaConnectionViewModel.cs` (propiedad) y `WindowService.cs:71`.
- **Qué pasa:** es una protección que nunca se activa. Hoy no importa porque la página no deja abrir el diálogo al medir, pero un cambio futuro podría quitar esa protección sin que nada lo detecte.
- **Recomendación:** fijarla al abrir el diálogo, o eliminarla y documentar que la protección es el bloqueo de la página.
- **Responsable:** csharp-wpf-developer.

### QA6-008 🔵 Bajo · UI · «Cancelar prueba» parece una casilla
- **Dónde:** `FpgaConnectionDialog.xaml` (botón `Style.Button.Ghost` con el icono de parada) y la captura `28-fpga-probar-filtro-en-curso.png`.
- **Recomendación:** usar el icono de parada relleno o el texto «Cancelar» con el estilo de los demás botones de cancelar.
- **Responsable:** csharp-wpf-ui-designer.

### QA6-009 ⚪ Info · Redondeo distinto al de la guía
`NDesdeNs` de la guía usa `Math.Round` (redondeo al par: 5 ns → 0, 25 ns → 2) y la app usa `AwayFromZero` (5 → 1, 25 → 3). Solo cambia con valores terminados en 5 ns, y la app muestra «se usará X ns». No es un defecto: conviene anotarlo en el ADR.

### QA6-010 ⚪ Info · «Probar filtro» solo prueba la entrada del patrón
Usa la fuente del patrón (BNC1). El filtro del IBP (BNC2) no se comprueba, aunque sea distinto. Se puede añadir una opción «probar la entrada del IBP».

### QA6-011 ⚪ Info · La traza se guarda al pulsar «Iniciar», no por fila
`AcquisitionPageViewModel.RecordFpgaConfiguration` (`:548`). Con dos configuraciones, el export muestra «200; 0» sin decir a qué filas corresponde cada una. Es suficiente para v3.1, pero si se necesita trazabilidad fila a fila, añadirla a `CounterReading`.

## Trazabilidad
- Excel: el libro **completo** pasa `OpenXmlValidator` (Office2010) con dos trazas (`Excel_WithTwoTraces_WholeWorkbookIsValidOpenXml`).
- CSV: la tabla (desde la cabecera `Punto;…`) es idéntica con y sin traza. El código de `Headers`/`Values` no cambió en `git diff v3.0..HEAD`. Las 4 líneas nuevas van al final del bloque de metadatos y solo si se usa el FPGA. **Aviso:** la tabla empieza 4 líneas más abajo que en v3.0. Si el programa externo busca la cabecera por su contenido, no le afecta. Si salta un número fijo de líneas, sí. Por confirmar con el usuario.
- Borradores v3.0 (sin `FpgaConfigurations`): se cargan con la lista vacía (`FpgaTraceExportTests.Draft_WithoutTheField_…`). Los valores manipulados se descartan sin perder filas.

## Seguridad OT (COM11)
- `ApplyChannelAsync`, `FpgaFilterTestRunner` y `FpgaFilterLimitMonitor` no abren puertos: usan la sesión ya abierta o no hacen E/S. Con «COM11», «com11», « COM11 » y `\\.\COM11` la conexión se rechaza y `OpenAttempts == 0` (`Com11_NeverOpened_AndNewPathsDoNotOpenPorts`).
- La app nunca envía `*RST` al FPGA. Las escrituras del diagnóstico quedan en la auditoría (`prueba-filtro=…; restaurado=si/no`).

## Pruebas añadidas
| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration6/Qa6FilterTestAdversarialTests.cs` | 34 (fallo, cancelación y excepción en cada paso; ERR 4 y placa que ignora la restauración; otra compuerta abierta; MAN; apagado; USB perdido; cancelación en la restauración; seguridad de la siguiente fila) | 33 ✔ / 1 ✘ (QA6-002) |
| `tests/ElectronicaLab.Tests/Qa/Iteration6/Qa6FirmwareAndTraceTests.cs` | 44 (FrecMax, ns ↔ ciclos, CH?, secuencia, simulador tras `*RST`, ERR 2/ERR 3, COM11, CSV, Excel completo, cerrar el panel) | 41 ✔ / 3 ✘ (QA6-001, QA6-003 ×2) |

Las 4 pruebas que fallan se dejan activas a propósito para que los fallos se vean. Si hace falta tener la integración en verde antes de corregirlas, se pueden marcar con `Skip = "QA6-00X"`, siempre que el usuario lo apruebe.

## Lo que está bien
- La comprobación con `CH?` antes de cada fila incluye el filtro y protege la calidad de la calibración ante cualquier estado de la placa que se probó.
- `FpgaFilterTestRunner` restaura siempre, sin el token del usuario, con `finally` ante excepciones inesperadas, y verifica con `CH?`. Solo falla el caso de MAN (QA6-002).
- Se respetan las decisiones aprobadas: 200 ns por defecto sin migrar `fpga.json`, `CH:SRC` reenviado, ns con lista y frecuencia máxima, simulador v1.3 fiel a la guía y aviso de límite no bloqueante.
- Accesibilidad del diálogo: `AutomationId`, `Name`, `HelpText` y `LiveSetting` en los controles nuevos. Los errores van junto al campo.
