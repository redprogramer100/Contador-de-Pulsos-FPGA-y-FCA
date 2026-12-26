# Informe de QA: iteración 7, re-verificación de QA6 y veredicto de publicación de la v3.1

**Fecha:** 2026-12-26 · **Alcance:** `git diff a716824..HEAD` (commit `1f70607`, 27 archivos): correcciones QA6-001…008 y las mejoras aprobadas («Restaurar configuración de la placa», «Probar filtro» en dos pasadas, redondeo al par y las 4 líneas del FPGA al final del CSV). · **Commit:** `1f70607` (no se hicieron commits).

No se abrió ningún puerto COM ni recurso VISA real. Se usaron el cliente real del FPGA sobre `SimulatedFpgaTransport` v1.3, clientes falsos (NSubstitute) y `Fpga__Simulate=true` / `Fca3100__Simulate=true`. Los archivos temporales fueron a `%TEMP%\ElectronicaLabQa7\…` y al *scratchpad* de la sesión, donde se extrajeron copias de `v3.0` y `HEAD` con `git archive` para comparar los CSV. No se tocaron `%LOCALAPPDATA%\ElectronicaLab`, `publicado\`, `docs\manual\`, `..\calculos\` ni `..\codigo FPGA\` (la guía del firmware se leyó en modo solo lectura).

## Veredicto
⚠️ **Apto con reservas. Se puede publicar la v3.1.** No hay ningún 🔴 ni 🟠. **QA6-002 está corregido:** se puso el selector en MAN antes de cada una de las 14 llamadas de «Probar filtro» (dos pasadas y la restauración) y durante la espera de cada `!FIN`. En los 15 casos la placa queda como lo guardado, comprobada con `CH?`, y al volver a AUTO la fila siguiente se prepara y mide una compuerta **nueva** (1 s, no los 10 s de la prueba). Las líneas 1…fin de tabla del CSV son **idénticas byte a byte** a las de la v3.0.

Las reservas son 3 🟡 que no bloquean y el cierre del panel en vivo, que no se pudo verificar (solo se revisó el código). Recomiendo corregir QA7-001 antes de publicar: es un cambio de una línea y evita que «Restaurar» cambie en silencio el factor ppm.

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 0 | 3 | 2 | 3 |

## Verificación ejecutada
- `dotnet build ElectronicaLab.sln -c Release -warnaserror` (con las pruebas QA7): ✔ 0 errores, 0 advertencias.
- `dotnet test -c Release` **antes** de QA7: ✔ **1465 / 1465**, 0 omitidas. Las 4 pruebas QA6 que fallaban (QA6-001, QA6-002, QA6-003 ×2) ahora pasan.
- `dotnet test -c Release` **con** QA7: **1549 pasan / 5 fallan / 1554**, en 3 ejecuciones seguidas con el mismo resultado (no son intermitentes). Las 5 que fallan son pruebas QA7 que demuestran hallazgos y se dejan activas a propósito (QA7-001 ×2, QA7-002, QA7-003, QA7-004).
- `dotnet list package --vulnerable --include-transitive`: ninguno en los 6 proyectos.
- Comparación real con la v3.0: se compiló `git archive v3.0` y `git archive HEAD` en el *scratchpad* con el mismo generador de CSV (series «Ambos», volumen–volumen y masa–volumen) y un borrador guardado por la v3.0.
- **No verificado:** el bloqueo del cierre en la ventana real (`FpgaConnectionDialog.OnClosing`, X, Alt+F4, Esc), el aviso `CloseBlockedNotice` y el escalado al 125/150 % (no hubo FlaUI; otro agente estaba usando la app para las capturas). Tampoco se probó con la placa real.

## Re-verificación de QA6

| Hallazgo | Estado | Evidencia |
|---|---|---|
| QA6-002 🟠 MAN durante «Probar filtro» no restaura | ✔ **corregido** | `FpgaCounterClient.EnterManualMode` (`:1028-1041`) olvida la compuerta con `!MODO MAN` y con `ERR 3`. `FpgaBoardRestorer.RestoreAsync` tolera el `ERR 3` del `CLR` y envía los `CH:` igual. `FpgaPulseCounter.PrepareGateAsync` manda `CLR` antes de reaplicar (`:117-121`). Pasan `Qa6…SelectorToManualDuringGate_FailsAndRestoresChannels`, `…ThenBackToAuto…` y las 15 inyecciones de `Qa7ManualModeRestoreTests` |
| QA6-001 🟡 borrador sin traza indica el filtro de ahora | ⚠️ **parcial** (ver QA7-002) | Un borrador v3.0 **sin reanudar** exporta «— (no registrado al medir, borrador de la v3.0)» en CSV y Excel. Comprobado con un borrador real de la v3.0. Si se reanuda y se pulsa «Iniciar», se vuelve a atribuir el filtro v3.1 a todas las filas |
| QA6-003 🟡 «1.000» apaga el filtro | ✔ corregido | Separador de miles según la cultura y 3 cifras ambiguas rechazadas. Los decimales < 10 ns se rechazan y el mensaje dice «2550 ns». 22 casos con es-ES, es-BO y en-US en `TryParseNanoseconds_ByCulture_…` y `…AmbiguousOrOutOfRange…` |
| QA6-004 🟡 cerrar el panel durante la prueba | ✔ corregido (código y VM; ventana no verificada en vivo) | `CanClose` y `OnClosing` cancelan el cierre y muestran el aviso. «Cerrar» se desactiva y el pie de la ventana lo explica. `FpgaFilterTestHistory` muestra el último resultado al reabrir. `CanClose_IsFalseOnlyWhileTheFilterTestRuns` pasa |
| QA6-005 🟡 no dice qué filtro prueba | ✔ corregido | `FilterTestTargetText` y el aviso `HasUnsavedSettings` en el expander. `FilterTestTarget_NotConnected_UsesTheSavedSettings` pasa |
| QA6-006 🔵 «no se pudo restaurar» sin tocar nada | ✔ corregido | `FpgaRestoreOutcome.NotNeeded`: «No se cambió nada en la placa», `restaurado=no-hacia-falta`. También tras MAN en una fila con el firmware aún contando: solo se envía `STAT?` (`FilterTestAfterManualDuringACalibrationRow_…`) |
| QA6-007 🔵 `IsMeasurementInProgress` nunca se fija | ✔ corregido | `IWindowService.ShowFpgaConnectionDialog(bool)` y `AcquisitionPageViewModel.cs:801` |
| QA6-008 🔵 «Cancelar prueba» parece una casilla | ✔ corregido (revisión de XAML) | `Style.Button.Secondary`, `MinWidth=140` e icono `Icon.Close` |
| QA6-009 ⚪ redondeo distinto a la guía | ✔ adoptado | `MidpointRounding.ToEven`. 5 → 0, 15 → 2, 25 → 2, 205 → 20, 215 → 22, 2555 → 255 |
| QA6-010 ⚪ solo prueba BNC1 | ✔ adoptado | Dos pasadas, patrón y después IBP. «Sin señal» no cuenta como fallo |
| QA6-011 ⚪ traza al pulsar «Iniciar», no por fila | sigue abierto (Info) | Sin cambios. Es la causa de fondo de QA7-002 |

## Ataque a la restauración

| Escenario | Resultado | Prueba |
|---|---|---|
| MAN antes de cada llamada (2…14) y durante las dos esperas del `!FIN` | ✔ restaurada y verificada con `CH?`. `IsGateOpen = false`, cliente conectado y la fila siguiente mide una compuerta nueva (T = 1 s) | `RunAsync_ManualAtEachCall_…` (15 casos) |
| ERR 3, ERR 4, tiempo agotado, cancelación y puerto cerrado en cada paso de la **segunda** pasada | ✔ conserva el resultado del patrón, el IBP queda «sin medir», restaura con `CancellationToken.None` y manda `CLR` si la compuerta estaba abierta | `RunAsync_FaultInSecondPass_…` (25 casos) |
| El `CLR` de la restauración falla (ERR 3, tiempo agotado, `ObjectDisposedException`) | ✔ envía los `CH:` igual y los verifica | `Restore_ClrFails_…` (3) |
| `CLR` con tiempo agotado y puerto cerrado | ✔ no verificado, lo dice («ATENCIÓN… Pulsa «Restaurar configuración de la placa»…»), `restaurado=no` | `Restore_PortClosedAfterClrTimeout_…` |
| MAN en una fila de calibración, firmware aún contando y «Probar filtro» | ✔ no se ejecuta y no toca nada | `FilterTestAfterManualDuringACalibrationRow_…` |
| Cerrar el panel durante «Probar filtro» | ✔ `CanClose = false`. Al cancelar se restaura y `CanClose` vuelve a `true` | `CanClose_IsFalseOnlyWhileTheFilterTestRuns` |
| MAN justo entre el OK del `GATE` y la espera del `!FIN` | ✔ restaura, ✘ el mensaje no dice MANUAL (QA7-004) | `RunAsync_ManualJustBeforeWaitingForFin_…` (falla) |

### «Restaurar configuración de la placa»

| Escenario | Resultado | Prueba |
|---|---|---|
| Durante una medición de la página | ✔ desactivado (`IsMeasurementInProgress`). Además, la página no abre el panel mientras mide (`CanOpenCounterSettings`, `:809`) | `RestoreBoard_EnabledOnlyConnectedAndNotMeasuring` (del desarrollador) |
| En MAN | ✔ tolera el `ERR 3`, restaura y avisa de que hay que pasar a AUTO | `RestoreBoard_InManualMode_…` (del desarrollador) |
| Con una compuerta abierta | ✔ manda `CLR` primero. Si fuera la de una fila, la invalidaría (lectura descartada, no un dato malo). Desde la UI no se puede llegar a este caso (QA7-008) | `RestoreBoard_WithAStaleGateOpenOnTheBoard_…` (del desarrollador) |
| Cerrar el panel a mitad de la restauración | ✔ termina igual (no usa el token del panel) | `CanClose_RestoreBoardInProgress_…` |
| Placa que responde OK pero ignora los `CH:` | ✔ «Restaurar» lo detecta con `CH?`. ✘ la **fila** siguiente lo detecta pero mide igual (QA7-003) | `PrepareGate_BoardAcknowledgesButIgnores…` (falla) |
| `fpga.json` no se puede leer al abrir el panel | ✘ restaura los valores por defecto: ppm −16 → 0 y filtros → 200 ns (QA7-001) | `RestoreBoard_WhenThePanelCouldNotReadFpgaJson_…` (falla) |

## Hallazgos (de más a menos grave)

### QA7-001 🟡 Medio · Instrumento · «Restaurar configuración de la placa» restaura lo leído del disco, no la configuración en uso, y puede cambiar el factor ppm en silencio
- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/FpgaConnectionViewModel.cs:566` (`FpgaCounterSettings saved = _savedSettings;`) y `:391` (si `fpga.json` da `IOException` al abrir el panel, `_savedSettings = FpgaCounterSettings.Default`). En cambio, «Probar filtro» restaura `_client.AppliedSettings` (`FpgaFilterTest.cs`, `RunAsync`).
- **Qué pasa:** `ApplySettingsAsync` cambia los canales **y también** `AppliedSettings`, que incluye el factor ppm que usa cada fila (`FpgaPulseCounter.cs:193`, `:216`). Si al reabrir el panel no se pudo leer `fpga.json` (bloqueado por el antivirus o la sincronización), «Restaurar» deja la placa con 200 ns y el ppm en 0 aunque se estuviera midiendo con −16 ppm y 500/1000 ns. Además dice «Se restauró la configuración guardada». La auditoría registra los filtros y las fuentes, pero **no el ppm**. Un segundo caso: si «Guardar» aplica el cambio en la placa pero falla al escribir en el disco, «Restaurar» vuelve al valor anterior, mientras que «Probar filtro» deja el nuevo. Los dos botones dejan la placa distinta.
- **Cómo reproducirlo:** `Qa7PanelRestoreTests.RestoreBoard_WhenThePanelCouldNotReadFpgaJson_DoesNotReplaceTheConfigurationInUse` (falla: `Expected -16, Actual 0`) y `RestoreBoard_AndFilterTest_RestoreTheSameConfiguration` (falla: `Expected 100, Actual 50`).
- **Impacto:** las filas siguientes se corrigen con otro ppm (16 ppm de error en tiempo y frecuencia) y otro filtro, sin que nada lo indique. Necesita un fallo de lectura del disco, por eso no es 🟠.
- **Recomendación:** restaurar `_client.AppliedSettings ?? _savedSettings`, igual que «Probar filtro». Si `LoadAsync` falló, no permitir «Restaurar» o avisar. Añadir `ppm=` al detalle de `FpgaBoardRestoredAsync`.
- **Responsable:** csharp-wpf-developer.

### QA7-002 🟡 Medio · Trazabilidad · QA6-001 parcial: si se reanuda un borrador v3.0, sus filas quedan atribuidas al filtro de la v3.1
- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/Wizard/AcquisitionPageViewModel.cs:1280` (`_fpgaConfigurations = draft.FpgaConfigurations.ToList()`, vacía en un borrador v3.0) y `:1087-1099` (`RecordFpgaConfiguration` añade la traza actual al pulsar «Iniciar»). Afecta a `SeriesTableLayout.FpgaTraces`.
- **Qué pasa:** el export solo marca «no registrado» si **no hay ninguna** traza. Si el borrador v3.0 ya tenía filas del FPGA y el usuario mide una fila más en la v3.1, la lista pasa a tener una traza (200 ns) y el CSV y el Excel dicen «Filtro de ruido del FPGA, patrón [ns];200» para todas las filas, también las de la v3.0, que se midieron sin `CH:FILT`.
- **Cómo reproducirlo:** `Qa7ExportAndInputTests.Version30Draft_ResumedInV31_RowsMeasuredInV30_AreNotAttributedToTheV31Filter` (falla). Usa el borrador real de la v3.0 con la traza que añade «Iniciar».
- **Impacto:** el mismo dato falso de QA6-001, ahora solo en los borradores v3.0 **reanudados**. Es una situación de transición que desaparece cuando no quedan borradores de la v3.0.
- **Recomendación:** en `RecordFpgaConfiguration`, si la lista está vacía y ya hay lecturas del FPGA, añadir antes una traza «no registrada» (o guardar una marca `HasUnrecordedFpgaRows`) para que el export muestre «— (no registrado…); 200». La solución completa es QA6-011 (traza por fila).
- **Responsable:** csharp-wpf-developer.

### QA7-003 🟡 Medio · Instrumento · Al preparar una fila se reaplica la configuración, pero no se vuelve a comprobar con `CH?` (anterior a esta ronda)
- **Dónde:** `src/ElectronicaLab.Application/Instruments/Counters/FpgaPulseCounter.cs:118-124`.
- **Qué pasa:** si `CH?` muestra una diferencia, se reaplica y se da la fila por preparada sin leer otra vez. Una placa que responde `OK` a `CH:` pero no lo aplica (fallo de firmware, de alimentación o de los BNC) mediría con CH2 en la entrada del patrón. «Restaurar» y «Probar filtro» sí comprueban después de aplicar.
- **Cómo reproducirlo:** `Qa7RestoreFaultTests.PrepareGate_BoardAcknowledgesButIgnoresChannelCommands_DoesNotMeasure` (falla: `PrepareGateAsync` no lanza).
- **Impacto:** poco probable con el firmware v1.3 sano, pero se mediría mal sin aviso. El comportamiento ya existía antes de esta ronda; esta ronda solo cambió el orden del `CLR`.
- **Recomendación:** después de `ApplySettingsAsync`, leer otra vez `CH? 1` y `CH? 2`. Si siguen sin coincidir, lanzar `InstrumentException` («La placa no aceptó la configuración: desconecta y vuelve a conectar…»).
- **Responsable:** csharp-wpf-developer.

### QA7-004 🔵 Bajo · Mensaje · Si el `!MODO MAN` llega entre el OK del `GATE` y la espera, el usuario lee «No hay ninguna compuerta abierta en el contador FPGA»
- **Dónde:** `FpgaCounterClient.cs:1036` (`EnterManualMode` pone `_gateWait = null`) y `:413` (`WaitForGateEndAsync` sin espera).
- **Qué pasa:** antes de esta ronda, la espera ya fallada se recogía y el mensaje era «Se movió el selector… a MANUAL». Ahora la espera se olvida, y si `WaitForGateEndAsync` llega después, el mensaje no explica la causa. Pasa en «Probar filtro» y en las filas de calibración. La placa queda bien restaurada.
- **Cómo reproducirlo:** `Qa7ManualModeRestoreTests.RunAsync_ManualJustBeforeWaitingForFin_VerdictMentionsManual` (falla).
- **Recomendación:** en `WaitForGateEndAsync`, si no hay espera y `Mode == Manual`, lanzar con `ManualDuringGateMessage`. O conservar la espera fallada hasta que alguien la recoja.
- **Responsable:** csharp-wpf-developer.

### QA7-005 🔵 Bajo · Log · `GATE` con `ERR 3` deja una tarea con excepción que nadie observa (Por confirmar)
- **Dónde:** `FpgaCounterClient.StartGateAsync` (`:362` crea la espera antes de enviar) y `ResponseError` → `EnterManualMode` (`:1039`, `TrySetException`).
- **Qué pasa:** si el selector pasa a MAN entre el `STAT?` y el `GATE`, la espera recién creada se marca como fallida y nadie la espera. Cuando el GC la recoja, `TaskScheduler.UnobservedTaskException` escribirá «Excepción no observada en una tarea» en el log (`App.xaml.cs:268`). Es solo ruido en el log, pero confunde al revisarlo.
- **Cómo confirmarlo:** revisión de código. Para reproducirlo: `GC.Collect()` + `GC.WaitForPendingFinalizers()` después de un `GATE` rechazado con ERR 3 y comprobar el evento.
- **Recomendación:** en `EnterManualMode`, llamar a `TrySetException` solo si `_gateActive` era `true`, o observar la tarea (`_ = wait.Task.Exception`).
- **Responsable:** csharp-wpf-developer.

### QA7-006 ⚪ Info · CSV: la tabla empieza en la misma línea que en la v3.0, pero el archivo ya no termina en la tabla
Las líneas 1…35 (series «Ambos», 2 puntos) son idénticas byte a byte a las de la v3.0, con la cabecera `Punto;N.º;…` en la línea 23, el mismo BOM UTF-8 y CRLF. Lo mismo ocurre en volumen–volumen (línea 27) y masa–volumen (línea 30). Al final se añaden una línea en blanco y 4 líneas `clave;valor`. Un programa que lea filas **hasta el final del archivo** encontrará esas 5 líneas. Por confirmar con el usuario si su programa externo se para en la primera línea vacía.

### QA7-007 ⚪ Info · «5» ns apaga el filtro
El redondeo al par de la guía convierte 5 ns en 0 ciclos. Los decimales menores de 10 ns se rechazan, pero el **entero** 5 no: el panel muestra «se usará 0 ns» y queda la traza. Es coherente con la guía. Si se quiere, se puede rechazar cualquier valor entre 1 y 9 ns.

### QA7-008 ⚪ Info · «Restaurar» manda `CLR` aunque la compuerta abierta sea de la app
Si en el futuro se pudiera abrir el panel mientras se mide, «Restaurar» invalidaría la fila en curso sin pedir confirmación. Hoy no se puede: el panel es modal, la página no lo abre mientras mide y `IsMeasurementInProgress` desactiva el botón. Conviene añadir `!_client.IsGateOpen` a `CanRestoreBoard`, o pedir confirmación.

## Trazabilidad (CSV y Excel)
- **Comparación con la v3.0:** con el mismo generador compilado sobre `git archive v3.0` y sobre `HEAD`, `diff` solo muestra líneas añadidas **después** de la última fila (`35a36,40`). El BOM es igual y la cabecera está en la misma línea (23, 27 o 30, según el método).
- **Borrador real de la v3.0** (guardado con `SeriesDraftFileStore` de la etiqueta v3.0, incluido en la prueba): se carga sin perder filas (2 del FCA3100 y 2 del FPGA) y con `FpgaConfigurations` vacía. El CSV termina con las 4 líneas «— (no registrado al medir, borrador de la v3.0)».
- **Excel:** el libro de la serie y el de resultados (con comparación «Ambos») pasan `OpenXmlValidator` (Office2010) **completos**, sin errores, y contienen el texto «no registrado».

## Seguridad OT (COM11)
- Con «COM11», «com11», « COM11 » y `\\.\COM11`, la conexión se rechaza. `FpgaBoardRestorer.RestoreAsync` (ruta nueva) y «Probar filtro» en dos pasadas no abren ningún puerto: `OpenAttempts == 0`, `LastOpened == null` (`Com11_NeverOpened_IncludingRestoreAndTwoPassFilterTest`, 4 casos).
- Las rutas nuevas (`FpgaBoardRestorer`, `FpgaFilterTestHistory`, `RestoreBoardCommand`) solo usan la sesión ya abierta. Nunca se envía `*RST`. Cada restauración queda en la auditoría (`restaurar-placa=si/no`). Falta el ppm (QA7-001).

## Pruebas añadidas
| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration7/Qa7ManualModeRestoreTests.cs` | 17: MAN antes de cada una de las 14 llamadas y durante las 2 esperas (con un `DispatchProxy` sobre el cliente real), mensaje de MAN y MAN en una fila con el firmware contando | 16 ✔ / 1 ✘ (QA7-004) |
| `tests/ElectronicaLab.Tests/Qa/Iteration7/Qa7RestoreFaultTests.cs` | 30: 5 fallos × 5 pasos de la segunda pasada, `CLR` de la restauración fallido (3), puerto cerrado y placa que ignora `CH:` | 29 ✔ / 1 ✘ (QA7-003) |
| `tests/ElectronicaLab.Tests/Qa/Iteration7/Qa7PanelRestoreTests.cs` | 5: «Restaurar» con `fpga.json` ilegible y con guardado fallido, `CanClose`, cierre a mitad de la restauración y texto del filtro probado | 3 ✔ / 2 ✘ (QA7-001) |
| `tests/ElectronicaLab.Tests/Qa/Iteration7/Qa7ExportAndInputTests.cs` | 37: borrador real de la v3.0 (carga, CSV, Excel de serie y de resultados con `OpenXmlValidator`, borrador reanudado), lectura de ns en es-ES/es-BO/en-US, redondeo al par y COM11 | 36 ✔ / 1 ✘ (QA7-002) |

En total son 89 pruebas QA7: 84 pasan y 5 fallan a propósito para que los fallos se vean. Si hace falta tener la integración en verde antes de corregirlas, se pueden marcar con `Skip = "QA7-00X"`, siempre que el usuario lo apruebe.

## Lo que está bien
- La corrección de QA6-002 es sólida. Olvidar la compuerta tanto con `!MODO MAN` como con `ERR 3`, tolerar el `ERR 3` del `CLR` y mandar `CLR` antes de reaplicar resisten el MAN en cualquier punto. Además, ningún `!FIN` de una compuerta anterior se cuela en la fila siguiente.
- «Probar filtro» en dos pasadas mantiene las garantías de la v1: restaura sin el token del usuario, con `finally`, lo comprueba con `CH?` y no toca nada si ya hay otra medición en curso.
- El CSV es compatible con la v3.0 hasta el último byte de la tabla, y los borradores de la v3.0 se cargan sin pérdidas.
- La lectura del filtro en ns ya no adivina: separador de miles según la cultura, valores ambiguos rechazados y mensajes sin separador.
