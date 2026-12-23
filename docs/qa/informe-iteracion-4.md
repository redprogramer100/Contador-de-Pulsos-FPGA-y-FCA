# Informe de QA: iteración 4, dos contadores (FCA3100, contador FPGA o «Ambos»), versión v3

**Fecha:** 2026-12-23 · **Alcance:** todo lo nuevo del ADR 0012 (cliente y adaptador FPGA, transporte serie, orquestador
`MultiCounterRowAcquirer`, borrador formato 3, cálculo y comparación por contador, exportación con «Gráficas», UI de los pasos
1–3 y diálogo «Conexión contador FPGA»). También se re-verifican QA3-001…011 y QA2-012…018. · **Commit:** no se consultó git (no estaba permitido).

Ejecución con `Storage__DataDirectory=%TEMP%\ElectronicaLab-qa5`, `Fca3100__Simulate=true` y `Fpga__Simulate=true`. No se abrió
ningún puerto COM real. No se tocaron `%LOCALAPPDATA%\ElectronicaLab`, `publicado\`, `..\calculos\` ni `..\codigo FPGA\` (de la
guía del contador solo se leyó el texto).

## Veredicto
❌ **No apto**, porque hay un hallazgo 🔴: COM11 sigue siendo alcanzable por la vía del **FCA3100/VISA**. El diálogo del FCA3100
acepta como recurso cualquier texto escrito a mano, y `fca3100.json` también. Con `ASRL11::INSTR`, o el alias `COM11` de NI-VISA, la app
llega a `viOpen` y envía `*CLS` y `*IDN?` a la CNC. La parte del FPGA está bien blindada: tres barreras, solo nombres `COMn` e
`*IDN?` antes de cualquier otro comando. El cálculo por contador, la corrección ppm, la migración y el Excel son correctos.

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 1 | 0 | 3 | 4 | 3 |

## Verificación ejecutada
- `dotnet build ElectronicaLab.sln -c Release -warnaserror`: ✔ 0 errores, 0 advertencias.
- `dotnet test -c Release`: ✔ **1012 pasan / 2 omitidas / 1014** (línea base: 1002/1002). Las 2 omitidas son QA4-001 (teoría de 4 casos) y QA4-002. Sin el `Skip` fallan las dos.
- `dotnet list package --vulnerable --include-transitive`: ninguno en los 6 proyectos.
- **No verificado:** UI en vivo (FlaUI) y escalado al 125/150 %. La UX se revisó en XAML y en las capturas `docs/capturas/26-*.png`. Tampoco se probó Excel de escritorio real: el .xlsx se validó **entero** con `OpenXmlValidator` (Office 2010) y se recorrieron relaciones, dibujo y series. El alias `COM11` en VISA depende de la implementación instalada (NI-VISA lo trae por defecto). `ASRL11::INSTR` es universal.

## Estado de QA2-012…018 y QA3-001…011 (ronda del programador sin revisar)

| Hallazgo | Estado | Evidencia |
|---|---|---|
| QA2-012 Firma correcta no reinicia fallos | ✔ Corregido | `Sign_OccasionalTyposBetweenSuccessfulSignatures_DoNotLockTheAccount` pasa sin `Skip`. La prueba sigue igual de estricta. |
| QA2-013 Firma reutilizable / no ligada | ✔ Corregido | `Save_SameSignatureUsedTwice_SecondUseIsDenied` y `Restore_WithASignatureMadeForSaving_IsDeniedAndNothingIsWritten` pasan. Se añadió `Save_SignatureNotIssuedByTheSignatureService_IsDenied`. |
| QA2-014 Auditoría fallida cuesta una copia | ✔ Corregido | `Save_AuditFailsWithTenBackups_RevertKeepsTheTenBackups` pasa. La nueva `..._TheOldestIsDeletedOnlyAfterTheAudit` comprueba que no quedan copias apartadas. |
| QA2-015 `SignatureViewModel` sin `catch` | ✔ Corregido | `SignatureDialog_ServiceThrows_ShowsAMessageAndStaysUsable` pasa. |
| QA2-016 Texto del botón deducido en XAML | ✔ Corregido | `ActionText` (`SignatureDialog.xaml:59-61`), `SignatureViewModel.DeleteActionText = "Firmar y eliminar"`, `InstrumentLibraryService.DeleteMeaning` (`InstrumentLibraryViewModel.cs:513`). |
| QA2-017 Números con punto en el resumen | ✔ Corregido | `InstrumentLibraryChanges.DescribeForUser(change)` usa `CultureInfo.CurrentCulture` (`InstrumentLibraryChanges.cs:58`). |
| QA2-018 Ventanas ajustadas al monitor principal | ✘ Sigue | `FitToWorkArea(SystemParameters.WorkArea)` en `InstrumentLibraryWindow.xaml.cs:22`, `RestoreLibraryBackupDialog.xaml.cs:15` y ahora también `SignatureDialog.xaml.cs:12`. Responsable: csharp-wpf-ui-designer. |
| QA3-001 Copia v1 obsoleta | ✔ Corregido | `Save_WhenAStaleVersion1BackupExists_...` pasa. Copia con fecha `serie-borrador.v1-AAAAMMDD-HHMMSS` (`SeriesDraftFileStore.cs:379-390`). |
| QA3-002 Borrador ilegible / sin volcado | ✔ Corregido | `FileOptions.WriteThrough` (`:507,:514`) y cuarentena `respaldos\serie-borrador.danado-…` (`:396-411`). `Save_OverAnUnreadableDraft_KeepsACopyOfIt` pasa. |
| QA3-003 Restablecer conserva densidad/ambiente | ✔ Corregido | `Reset_Point_ClearsItsDensityAndAmbient_AsTheConfirmationSays` pasa. |
| QA3-004 Restablecer sin auditar | ✔ Corregido | `ResetAll_WithMeasuredPoints_IsAudited_LikeRemovePoint` pasa. |
| QA3-005 «Terminado ✓» sin T/P | ✔ Corregido | `FlowPointViewModel.MissingManualRowCount`/`HasMissingManualData` (`:98`). La captura 26-paso1 dice «puedes revisar y completar la temperatura y la presión». |
| QA3-006 «Restablecer» ambiguo | ✔ Corregido | `ResetLabel` → «Restablecer punto» (`AcquisitionPageViewModel.cs:307`). Se ve en la captura 26-paso1. |
| QA3-007 1366×768 | ⚠️ Parcial | Las pestañas ya son compactas («P1 · 150,5 L/min»). Con «Ambos», la tabla del paso 1 no cabe: ver QA4-007. |
| QA3-008 Ambiente a medias se pierde | ✔ Corregido | `_incompleteAmbient` + `IncompleteAmbientText` (`UncertaintyPageViewModel.cs:72-138, 279-331`). |
| QA3-009 CSV `\t` `\r` | ✔ Corregido | `CalibrationFileExporter.cs:137` (`=`,`+`,`-`,`@`,`\t`,`\r`). La nueva prueba con una nota `=HYPERLINK` en «Ambos» pasa. |
| QA3-010 `Version` ≤ 1 | ✔ Corregido | `<= LastVersion1 => Version1` (`SeriesDraftFileStore.cs:306`). |
| QA3-011 Copia manual antes de migrar | ✔ Superado | `OpenAsync` crea una copia automática en `respaldos\` al abrir (`:182`) y `serie-borrador.v2.json` intacta antes de guardar encima (prueba QA4 de fixtures). |

## Hallazgos (de más a menos grave)

### QA4-001 🔴 Crítico · Seguridad OT · El FCA3100 abre por VISA cualquier recurso, también COM11 (`ASRL11::INSTR`, alias `COM11`)
- **Dónde:** `src/ElectronicaLab.Infrastructure/Instruments/Fca3100/Fca3100Client.cs:115-141` (`ConnectAsync` solo hace `Trim`) y `Visa/VisaScpiTransport.cs:58-62` (`Open` → `viOpen` sin filtro). La entrada viene de `Fca3100ConnectionDialog.xaml:232` (`TextBox` libre de `ResourceName`) y de `fca3100.json` (`LastResource` se precarga en `Fca3100ConnectionViewModel.cs:175-177`). La misma `Connection.ConnectCommand` está en la tarjeta del paso 1.
- **Qué pasa:** `ForbiddenSerialPorts` solo protege el camino del FPGA (`System.IO.Ports`). VISA también abre puertos serie (`ASRLn::INSTR`) y NI-VISA crea por defecto los alias `COMn`. Si alguien escribe o pega `ASRL11::INSTR` (o `COM11`, `asrl11::instr`, `ASRL11`) y pulsa «Conectar», o si `fca3100.json` trae ese `LastResource`, la app abre COM11 y envía `*CLS` y `*IDN?` a la CNC. Con un error transitorio lo reintenta.
- **Cómo reproducirlo:** prueba `Qa/Iteration4/TwoCountersQaTests.Fca3100Connect_SerialVisaResourceOfTheCnc_NeverReachesVisaOpen` (4 casos, omitida con `Skip="QA4-001…"`). Sin el `Skip`, los 4 casos fallan con «Actually received 1 matching call» a `IScpiTransportFactory.Open`. Se usa una fábrica falsa, así que no se abrió nada real.
- **Impacto:** se envían bytes a la CNC del laboratorio, justo lo que ADR 0012 §7 y la guía del contador prohíben («nunca debe abrirla»). Puede bloquear o mover la máquina.
- **Recomendación:** lista blanca **antes de `viOpen`**, en `Fca3100Client.ConnectAsync` y otra vez en `VisaScpiTransportFactory.Open` (defensa en profundidad, como el FPGA). Solo se acepta `^USB\d*::0x[0-9A-F]{4}::0x[0-9A-F]{4}::[^:]+(::\d+)?::INSTR$` (opcionalmente fabricante 0x0699). Se rechaza `ASRL*`, `COM*`, `TCPIP*`, `GPIB*` y cualquier alias. Si se quieren aceptar alias, resolverlos con `viParseRsrc` y rechazar `intfType == VI_INTF_ASRL (4)`. En la UI, cambiar el `TextBox` por la lista de «Buscar» (solo lectura). Al cargar `fca3100.json`, descartar un `LastResource` que no pase el filtro (igual que `FpgaCounterSettingsFileStore.cs:58`). Añadir el caso a la prueba de arquitectura de COM11.
- **Responsable:** csharp-wpf-developer · **Referencia:** IEC 62443-3-3 SR 3.5 (validación de entradas) y SR 5.1 (segmentación); CWE-20.

### QA4-002 🟡 Medio · Robustez/Datos · El diálogo «Conexión contador FPGA» se puede usar durante una medición
- **Dónde:** `AcquisitionPageViewModel.cs:729-734` (`OpenFpgaSettings` sin `CanExecute`) y `MeasurementPanelViewModel.cs:136` (botón lateral «Contador FPGA» siempre activo). `FpgaCounterClient.ClearAsync` (`FpgaCounterClient.cs:283-299`) hace `_gateWait?.TrySetCanceled()`. `MultiCounterRowAcquirer.CaptureAsync` relanza `OperationCanceledException` (`MultiCounterRowAcquirer.cs:122-125`) y `AcquireAsync` aborta **las dos** compuertas (`:96-101`).
- **Qué pasa:** (1) Si se pulsa «Borrar alarmas» mientras el asistente mide con «Ambos», se envía `CLR` y la espera del `!FIN` termina como **cancelación**. El orquestador lo trata como «Parar»: aborta el FCA3100 y descarta también su lectura, que era válida. El mensaje dice «Medición detenida» aunque nadie pulsó Parar. (2) «Guardar configuración» entre dos filas de una misma secuencia (cuando no hay compuerta abierta: preparar, frecuencias o guardado) cambia el ppm a mitad de punto. La comprobación `DescribeCorrectionChange` (`:959-979`) solo se hace al pulsar «Iniciar». Esto queda **por confirmar en la UI**: la ventana de tiempo es corta. Se confirma leyendo el código: `FpgaPulseCounter.PrepareGateAsync` lee `AppliedSettings` en cada fila. (3) «Desconectar» invalida la lectura en curso, cosa esperable.
- **Cómo reproducirlo:** `TwoCountersQaTests.FpgaClear_DuringActiveGate_GateWaitFailsAsInstrumentError_NotAsUserCancellation` (omitida, `Skip="QA4-002…"`) falla con `TaskCanceledException`. `FpgaClear_DuringActiveGate_CurrentBehaviour_IsCancellation` (activa) documenta el comportamiento actual.
- **Impacto:** se pierde una fila válida del FCA3100 (120 s) con un mensaje engañoso. Además, en un punto se pueden mezclar factores ppm sin aviso, contra la regla del plan §4.5. Los números siguen siendo correctos porque cada lectura guarda su ppm, por eso la severidad es Medio y no Alto.
- **Recomendación:** en `ClearAsync` y `CloseSession`, completar `_gateWait` con `InstrumentException(InvalidState, "Se borró el contador durante la medición…")` en lugar de `TrySetCanceled`. En el asistente, desactivar «Guardar configuración», «Borrar alarmas», «Lectura de prueba» y «Desconectar» mientras `IsMeasuring`, o no abrir el diálogo (`CanExecute = !IsMeasuring`, también en la barra lateral). Opcional: congelar el ppm en `PrepareGateAsync` con el de la primera lectura del punto.
- **Responsable:** csharp-wpf-developer

### QA4-003 🟡 Medio · Exactitud/UX · El texto de ayuda del ppm tiene el signo al revés
- **Dónde:** `src/ElectronicaLab.Desktop/Views/Dialogs/FpgaConnectionDialog.xaml:331` («Negativo si el FPGA mide tiempos **de menos** (p. ej. −16)») y el comentario de `FpgaConnectionViewModel.cs:75`.
- **Qué pasa:** con la fórmula implementada, que es correcta (`t_corr = t_FPGA·(1 + ppm·10⁻⁶)`, `f_corr = f_FPGA/(1 + ppm·10⁻⁶)`), un ppm negativo **acorta** el tiempo. Eso corresponde a un FPGA que mide tiempos **de más** (y frecuencias de menos), que es el caso de la guía: −16 ppm respecto del generador. La prueba nueva `FpgaPulseCounter_WithSimulatedMinus16Ppm_AndCorrectionMinus16_RecoversTrueFlowAndFrequency` pasa: el simulador mide f·(1 − 16·10⁻⁶), se corrige con −16 y se recupera f y el caudal. La corrección sugerida (`aplicado + diferencia`) también es coherente: la captura 26-paso3 sugiere −16,0 con 0 aplicado.
- **Impacto:** el ejemplo (−16) es correcto, pero la regla escrita no. Con otra placa o tras recalibrar, quien siga la regla pondrá el signo contrario y duplicará el error de la base de tiempo. La «corrección sugerida» lo mitiga.
- **Recomendación:** «Negativo si el FPGA mide frecuencias de menos (sus tiempos salen largos), p. ej. −16. Usa la "corrección sugerida" del paso 3.»
- **Responsable:** csharp-wpf-ui-designer (texto)

### QA4-004 🟡 Medio · UX/Datos · El aviso «MODO SIMULACIÓN» del asistente solo mira el FCA3100
- **Dónde:** `AcquisitionPageView.xaml:110-112` (chip «SIMULACIÓN») y `:311-314` (aviso), ambos enlazados a `Connection.IsSimulated` (el FCA3100).
- **Qué pasa:** con «Contador FPGA», o con «Ambos» y solo el FPGA simulado (`Fpga:Simulate=true`, `Fca3100:Simulate=false`), el paso 1 no avisa de que los pulsos del FPGA son inventados. El diálogo FPGA y la exportación (`ExportHeaderSource.cs:62`) sí lo indican.
- **Impacto:** se podrían tomar datos simulados por reales en el panel. `Simulate` se lee de `appsettings.json` también en Release (ver QA4-010).
- **Recomendación:** `IsAnyCounterSimulated` en el ViewModel (de los contadores elegidos) y un aviso que diga cuál: «Contador FPGA en MODO SIMULACIÓN…».
- **Responsable:** csharp-wpf-ui-designer (vista) / csharp-wpf-developer (propiedad)

### QA4-005 🔵 Bajo · Mantenibilidad/UX · Veredicto y estado deducidos de textos con «contiene» sin distinguir mayúsculas
- **Dónde:** `UncertaintyPageView.xaml:570-592` (`TextContainsConverter` con `'Cumple:'` y `'No cumple'`), `AcquisitionPageView.xaml:197` (`FpgaStatusText` contiene `'Listo'`), `VisualConverters.cs:84` (`OrdinalIgnoreCase`).
- **Qué pasa:** «No cumple: …» también contiene «cumple:». **Los dos** disparadores coinciden y el color correcto sale solo porque «No cumple» va después en el XAML. Basta cambiar un texto o el orden para que un «No cumple» se pinte en verde.
- **Recomendación:** exponer `bool? ValidationWithinTolerance` (ya existe en `CounterValidationSummary.WithinTolerance`) y `bool IsFpgaReady`, y disparar sobre ellos.
- **Responsable:** csharp-wpf-ui-designer

### QA4-006 🔵 Bajo · UX · Mensaje informativo obsoleto en «Conexión contador FPGA»
- **Dónde:** captura `26-conexion-contador-fpga.png`: el estado dice «Conectado en COM5» y el aviso, «Elige el puerto del contador FPGA y pulsa «Conectar»». `RefreshPortsAsync` (`FpgaConnectionViewModel.cs:240-255`) sigue activo estando conectado (`IsIdle`) y pisa el `InfoMessage`.
- **Recomendación:** si ya hay conexión, «Conectado en COMx. Para cambiar de puerto, primero Desconectar», o desactivar «Buscar» mientras se está conectado.
- **Responsable:** csharp-wpf-ui-designer

### QA4-007 🔵 Bajo · UX · Paso 1 con «Ambos» a 1366×768
- **Dónde:** captura `26-asistente-paso1-ambos.png`.
- **Qué pasa:** la tabla muestra solo 2 filas. Las columnas de T/P quedan fuera y hay que desplazarse en horizontal. La cabecera se corta como «Temperatur a patrón [° C]». El estado del FCA3100 se trunca («Armado · Conteo A+B (com…»). La diferencia de arranque se muestra como «−0,0 ms».
- **Recomendación:** fijar la columna N.º, agrupar T/P en un panel plegable o en una segunda pestaña «Datos del agua», usar `TextWrapping` sin partir palabras en las cabeceras y formatear con `0.0;-0.0;0.0` para evitar el −0,0.
- **Responsable:** csharp-wpf-ui-designer

### QA4-008 🔵 Bajo · Protocolo · Un equipo mudo en el puerto recibe `*IDN?` varias veces
- **Dónde:** `FpgaCounterClient.ConnectAsync` (`:168-188`). Un `Timeout` al `*IDN?` es transitorio y se reintenta `ConnectAttempts` veces.
- **Qué pasa:** si el equipo responde algo que no es el contador, se cierra sin enviar nada más, que es lo correcto. Si **no responde**, se le vuelve a abrir y a enviar `*IDN?` hasta N veces. La guía pide cerrar sin enviar nada más.
- **Recomendación:** no reintentar cuando el fallo ocurre en el `*IDN?` de un puerto que nunca respondió (reintentar solo si la apertura falla).
- **Responsable:** csharp-wpf-developer

### ⚪ Info
- **QA4-009. Corrección sugerida y tolerancia.** Son coherentes (`CounterComparison.cs:150-163`, `p_nuevo = p_aplicado + d`). El «cumple» solo mira la media y no la desviación, como pide el plan. Es una decisión de producto que conviene documentar en el informe de validación del proyecto de grado.
- **QA4-010. `Simulate` en Release.** `Fca3100:Simulate` y `Fpga:Simulate` se leen de `appsettings.json` también en Release (`InfrastructureServiceCollectionExtensions.cs:90,118`), aunque el ADR 0012 §6 dice «solo DEBUG». Recomendación: en Release, ignorarlos (`#if DEBUG`) o exigir que el archivo esté firmado o verificado por `InstallationIntegrityChecker`.
- **QA4-011. COM11 por número.** La lista negra protege el **nombre**. Si Windows renumera (la CNC pasa a COM12, o el FT232RL del FPGA recibe COM11), la protección falla o bloquea el contador. Recomendación: guardar también el identificador del dispositivo de la CNC (VID/PID/serie) y, para puertos que no sean FT232RL `VID_0403+PID_6001`, pedir confirmación explícita antes de abrirlos. El ppm 0 de la captura es solo el valor por defecto: el usuario debe poner −16 o la corrección sugerida.

## Lo comprobado sin hallazgos
- **FPGA y COM11:** tres barreras (búsqueda, cliente y fábrica, más una cuarta en `OpenPort`) y solo nombres `^COM[1-9]\d{0,2}$`. `COM011`, `\\.\COM11`, `COM 11` y `COM11:` se rechazan. El simulador también rechaza COM11. Un `fpga.json` con `LastPortName` COM11 se descarta. No hay conexión automática al arrancar.
- **Protocolo:** `*IDN?` es el primer comando. Otro equipo → se cierra tras `*IDN?` (prueba existente). Un comando a la vez (`SemaphoreSlim`). Un hilo lector separa `!` de respuestas. Una respuesta tardía queda huérfana y se descarta, y cualquier `Timeout` cierra la sesión, así que no puede emparejarse con otro comando. `!FIN` perdido → `STAT?` + `FINAL?` con comprobación de la duración. `ERR 3` pone el modo en MAN. `!MODO MAN` invalida la lectura. Las alarmas de desborde y PLL invalidan, las demás avisan. Un USB perdido invalida la lectura y pasa a «Error». La placa reiniciada se detecta con `CH?` al preparar y se reaplica `CH:SRC`. Los comandos de configuración son solo `CH:SRC/EDGE/FILT`, `FREQ:GATE`, `GATE:DEL 0`, `ALM:CLR`, validados y ≤ 63 caracteres.
- **Orquestación:** preparación en paralelo y apertura en tareas separadas. Un fallo invalida solo la lectura de ese contador. La diferencia de arranque solo se guarda si las dos salieron bien (`AcquisitionPageViewModel.cs:797`). El reintento mide solo `PendingCounters`, y la fila queda no simultánea y fuera de la comparación. Parar aborta las dos.
- **Exactitud:** `CalculateAllCounters` da lo mismo que `CalibrationCalculator.Calculate` sobre `PointSeries(i, contador)` (3 puntos × 5 filas × 2 contadores, estadísticas, MF por fila y resultado del punto). La comparación excluye las filas no simultáneas y da la diferencia en ppm, la media y la corrección sugerida esperadas.
- **Borrador:** las 3 fixtures reales (v1 en curso, v1 terminada y v2 con dos puntos) se abren, se guardan como `Version: 3`, dejan una copia byte a byte (`.v1.json`/`.v2.json`) y conservan la suma de pulsos. Una versión más nueva va a cuarentena.
- **Excel:** con «Ambos» y 10 puntos el paquete entero valida con `OpenXmlValidator`, los nombres de hoja tienen ≤ 31 caracteres y son únicos, y cada serie tiene X/Y. Con un contador, el paquete entero también valida. El CSV sigue con «Contador» al final y una nota `=HYPERLINK(…)` queda neutralizada.

## Pruebas añadidas
| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration4/TwoCountersQaTests.cs` | COM11 por VISA (4 casos); CLR durante la compuerta (esperado y actual); ppm −16 de punta a punta; cálculo por contador = motor directo; comparación con filas no simultáneas y corrección sugerida; Excel de 10 puntos «Ambos» y de un contador validado entero; CSV con fórmula; migración de las 3 fixtures reales | 10 ✔, 2 omitidas (QA4-001 teoría ×4, QA4-002). Fallan sin `Skip`. |

## Lo que está bien
- El cliente FPGA sigue la arquitectura de la guía al pie de la letra (lector único, un comando a la vez, recuperación con `FINAL?`) y está muy bien probado contra un simulador con fallos inyectados.
- El motor no se tocó: cada contador se calcula con la misma proyección, y el ppm y la diferencia de arranque quedan trazados en cada lectura.
- La migración es conservadora: copias intactas, cuarentena y fixtures reales en las pruebas.
- Las gráficas nativas son válidas, editables y con barras de error = U, y el formato de un contador no cambió para el otro programa del laboratorio.
