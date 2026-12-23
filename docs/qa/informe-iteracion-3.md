# Informe de QA: iteración 3 · Varios puntos de caudal

**Fecha:** 2026-11-24 · **Alcance:** modificación «varios puntos de caudal» (ADR 0011): `CalibrationDocument`, `MultiPointCalculation`,
`CalibrationCompletionValidator`, `SeriesDraftFileStore` (formato 2 + migración), `CalibrationFileExporter`, `CalibrationPointAudit`,
`AcquisitionPageViewModel`, `FlowPointViewModel`, `CalibrationWorkspace`, `ResultsPageViewModel`, `UncertaintyPageViewModel` y vistas
del asistente · **Commit:** sin git

## Veredicto
✅ **Apto** — no hay hallazgos 🔴 ni 🟠. La migración del borrador del formato 1 conserva todas las filas, los datos escritos a mano y
la densidad, y no modifica el archivo al abrirlo; cada punto da **exactamente** el mismo resultado que una serie sola. Quedan 4 🟡:
dos casos en los que la copia de seguridad del borrador no protege (QA3-001, QA3-002), «Restablecer» que conserva la densidad y el
ambiente del punto (QA3-003) y borrados masivos sin auditoría (QA3-004). **Antes de abrir la versión nueva sobre el borrador real,
copiar el borrador a mano (QA3-011).**

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 0 | 5 | 3 | 3 |

## Verificación ejecutada
- Todo en **Debug** (`-c Debug`), con `Storage__DataDirectory=%TEMP%\ElectronicaLab-qa4` y `Fca3100__Simulate=true`; las pruebas usan
  carpetas temporales propias. No se tocó `bin\Release`, `obj\Release`, `%LOCALAPPDATA%\ElectronicaLab` ni `..\calculos\`, y no se
  cerró ningún `ElectronicaLab.exe` (el `.exe` de Release sigue con fecha 10:58).
- `dotnet build -c Debug`: ✔ 0 advertencias, 0 errores.
- `dotnet test -c Debug`: ✔ **769 pasan / 8 omitidas / 777** (antes: 751 + 4). Las 8 omitidas son QA2-012…015 (ya conocidas) y
  QA3-001…004 (nuevas; demuestran fallos y se dejaron con `Skip` para que la suite siga en verde).
- `dotnet list package --vulnerable --include-transitive`: ninguno.
- Rendimiento (medido en la prueba): recalcular 10 puntos × 30 filas = **6,7 ms** (las páginas 2 y 3 recalculan con cada cambio);
  borrador 10 × 30 = 238 KiB, guardar y leer en 121 ms.
- **No verificado:** la interfaz no se ejecutó (la app real está en uso). La revisión de UI es estática (XAML) y con las capturas
  `docs/capturas/25-*.png` a 1366×768. No se probó FlaUI ni un corte de luz real (QA3-002 es por diseño del código).

## Hallazgos (de más a menos grave)

### QA3-001 🟡 Medio · Datos · Si ya existe `serie-borrador.v1.json`, el borrador v1 actual se sobrescribe sin copia
- **Dónde:** `src/ElectronicaLab.Infrastructure/Series/SeriesDraftFileStore.cs:178`
  (`if (!File.Exists(FilePath) || File.Exists(LegacyBackupPath)) return;`).
- **Qué pasa:** la copia del formato 1 solo se hace si todavía no existe `serie-borrador.v1.json`. Si existe una copia anterior (de
  una migración previa: alguien probó la versión nueva sobre esa carpeta, volvió a la versión anterior y midió otra serie, que la
  versión anterior guarda en formato 1 encima del borrador, como dice el ADR 0011 en «Consecuencias»), la versión nueva migra el
  borrador actual y al primer autoguardado lo sobrescribe sin copiarlo. La copia que queda es la antigua, de otra calibración.
- **Cómo reproducirlo:** prueba `MultiPointQaTests.Save_WhenAStaleVersion1BackupExists_StillKeepsACopyOfTheCurrentVersion1Draft`
  (`Skip = "QA3-001…"`; falla sin el `Skip`).
- **Impacto:** las filas no se pierden (pasan al formato 2), pero se pierde la posibilidad de volver a la versión anterior con el
  borrador actual, que es justo para lo que existe la copia.
- **Severidad:** Medio: no hay pérdida directa de mediciones y el usuario puede volver a medir, pero la red de seguridad falla
  sin avisar.
- **Recomendación:** si la copia ya existe y su contenido es distinto, crear otra con marca de tiempo
  (`serie-borrador.v1-20261124-1015.json`) o con un número que no exista todavía (como las copias de `instrumentos.json`).
- **Responsable:** csharp-wpf-developer

### QA3-002 🟡 Medio · Datos · Un borrador ilegible se sobrescribe sin copia; la escritura no se vuelca a disco
- **Dónde:** `SeriesDraftFileStore.cs:98-101` (un JSON no válido devuelve `null` sin avisar), `:188-192` (`BackUpVersion1IfPresent`
  no copia lo que no es JSON) y `:119-124` (`File.Create` + `File.Move` sin `Flush(true)`).
- **Qué pasa:** si el borrador no se puede leer (truncado o dañado), la app empieza vacía sin decir nada y la primera fila medida lo
  sobrescribe sin copia. La escritura «atómica» no fuerza el volcado a disco (`Flush(flushToDisk: true)` o
  `FileOptions.WriteThrough`), así que tras un corte de luz NTFS puede dejar el archivo renombrado vacío o a medias (**por confirmar**:
  depende de la caché del disco; no se puede reproducir en una prueba).
- **Cómo reproducirlo:** prueba `MultiPointQaTests.Save_OverAnUnreadableDraft_KeepsACopyOfIt` (`Skip = "QA3-002…"`).
- **Impacto:** se pierde sin aviso un borrador con filas medidas que aún se podría recuperar a mano.
- **Severidad:** Medio: requiere un fallo previo (corte de luz, disco), pero la pérdida es silenciosa.
- **Recomendación:** (1) `stream.Flush(true)` antes del `Move`; (2) si el borrador no se puede leer, renombrarlo a
  `serie-borrador.danado-<fecha>.json` antes de guardar encima y avisar al usuario con un mensaje («No se pudo recuperar la medición
  guardada; se conservó una copia en…»).
- **Responsable:** csharp-wpf-developer

### QA3-003 🟡 Medio · Exactitud · «Restablecer» conserva la densidad del patrón y el ambiente del punto
- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/Wizard/AcquisitionPageViewModel.cs:433-461` (`ResetAsync`: `ClearRows` +
  `ResizeRows`; no toca `ReferenceDensityText` ni `AmbientInitial/AmbientFinal` de `FlowPointViewModel`).
- **Qué pasa:** la confirmación dice «Se borrarán las filas medidas del punto k **y sus datos escritos a mano**» (con un solo punto:
  «…y los datos escritos a mano»), pero la densidad del patrón y el ambiente inicial y final del punto se conservan y entran en el
  cálculo de la nueva medición. Con un solo punto pasa lo mismo: se borra el borrador, pero la página conserva la densidad y el
  ambiente y los vuelve a guardar al medir.
- **Cómo reproducirlo:** prueba `MultiPointQaTests.Reset_Point_ClearsItsDensityAndAmbient_AsTheConfirmationSays`
  (`Skip = "QA3-003…"`; falla con `Expected: "" Actual: "998,2"`).
- **Impacto:** en masa–volumen la densidad entra directamente en el MF; el ambiente entra en el presupuesto de incertidumbre. Un
  punto que se vuelve a medir (p. ej. otro día o con otra agua) usa datos de la medición borrada si el operario no los revisa.
- **Severidad:** Medio: el resultado puede quedar mal y el mensaje lleva a confiar, pero la densidad está a la vista en la página 1
  y el ambiente en la página 3, así que se puede corregir.
- **Recomendación:** en `ResetAsync`, poner `point.ReferenceDensityText = string.Empty` y `point.SetAmbient(null, null)`; o, si se
  prefiere conservarlos, cambiar el texto de la confirmación («Se conservan la densidad y el ambiente del punto»).
- **Responsable:** csharp-wpf-developer (lógica) · usuario (decidir qué debe conservarse)

### QA3-004 🟡 Medio · Auditoría · «Restablecer todo» y «Restablecer» borran filas medidas sin auditarlo
- **Dónde:** `AcquisitionPageViewModel.cs:464-488` (`ResetAllAsync`) y `:433-461` (`ResetAsync`); solo `RemovePointAsync` (`:538`)
  llama a `ICalibrationPointAudit`.
- **Qué pasa:** «Eliminar punto» deja `CalibrationPointRemoved` con el número de filas medidas, pero «Restablecer todo» (hasta
  10 puntos × 30 filas) y «Restablecer» de un punto borran mediciones sin dejar rastro.
- **Cómo reproducirlo:** prueba `MultiPointQaTests.ResetAll_WithMeasuredPoints_IsAudited_LikeRemovePoint` (`Skip = "QA3-004…"`).
- **Impacto:** el registro de auditoría no explica por qué desaparecieron mediciones; es inconsistente con «Eliminar punto».
- **Severidad:** Medio: no cambia resultados, pero deja un hueco en la trazabilidad de una acción destructiva.
- **Recomendación:** auditar `CalibrationPointRemoved` por cada punto con filas en `ResetAll`, o añadir un evento
  `CalibrationReset` («puntos=3; filas-medidas=12»). Igual para el restablecimiento de un punto. Tener en cuenta QA2-002 (auditoría
  que falla después de escribir).
- **Responsable:** csharp-wpf-developer

### QA3-005 🟡 Medio · UX · La pestaña del punto muestra «Terminado ✓» aunque falten temperatura y presión
- **Dónde:** `FlowPointViewModel.StatusText` (`FlowPointViewModel.cs`, «Terminado · N fila(s)») y la tira de puntos en
  `AcquisitionPageView.xaml:259-316`; captura `docs/capturas/25-asistente-paso1-tres-puntos.png` (tres pestañas con ✓ verde y todas
  las celdas de T y P vacías).
- **Qué pasa:** el ✓ verde y «Terminado» se refieren solo a la adquisición; el operario lo lee como «punto completo» y solo descubre
  lo que falta al pulsar «Siguiente».
- **Impacto:** confusión y vueltas entre puntos con hasta 10 pestañas (propuesta del diseñador: estado «faltan T/P»).
- **Severidad:** Medio: problema de UX que confunde, con una solución alternativa («Siguiente» lista lo que falta).
- **Recomendación:** exponer en `FlowPointViewModel` un `MissingManualCount` (filas completas sin T/P válidos, y densidad en
  masa–volumen) y mostrar «Medido · faltan T/P en 5 filas» con un icono de aviso (ámbar) en lugar del ✓ hasta que esté completo.
- **Responsable:** csharp-wpf-developer (propiedad) + csharp-wpf-ui-designer (pestaña)

### QA3-006 🔵 Bajo · UX · El botón «Restablecer» no dice que actúa solo sobre el punto elegido
- **Dónde:** `AcquisitionPageView.xaml:225-226` (solo el `ToolTip` lo explica); captura `25-asistente-paso1-tres-puntos.png`
  («Restablecer» en la tarjeta MEDICIÓN y «Restablecer todo» en la tira de puntos).
- **Recomendación:** con varios puntos, rótulo «Restablecer punto» (o «Restablecer punto 3»), y «Restablecer» con un solo punto.
- **Responsable:** csharp-wpf-ui-designer

### QA3-007 🔵 Bajo · UX · Tira de puntos y contadores a 1366×768
- **Dónde:** captura `25-asistente-paso1-tres-puntos.png` y `25-asistente-paso3-resumen.png`.
- **Qué pasa:** (1) con 3 puntos la tira ya necesita barra de desplazamiento y la primera pestaña aparece cortada por la izquierda
  (el ✓ del punto 1 está recortado); con 10 puntos solo se verán unos 3. (2) La barra de estado del paso 3 dice «Medición: 5 de 5
  filas completas», que se refiere solo al punto elegido.
- **Recomendación:** pestañas más compactas (solo «P1 · 150,8 L/min» + icono) o un desplegable a partir de 5 puntos; desplazar la
  tira para que el punto elegido quede entero a la vista; en la barra de estado, «Punto 2 · 5 de 5 filas» o el total de la
  calibración.
- **Responsable:** csharp-wpf-ui-designer

### QA3-008 🔵 Bajo · UX · Lo escrito a medias en el ambiente se pierde al cambiar de punto
- **Dónde:** `UncertaintyPageViewModel.cs:349-363` (`LoadSelectedAmbient`) y `:437-443` (`OnRecalculated`).
- **Qué pasa:** si el operario escribe T y HR del ambiente de un punto (aún no válido, porque falta P) y elige otro punto en la
  tabla resumen, los campos se rellenan con el ambiente del otro punto y se borra el mensaje de error; lo escrito no se guardó y
  desaparece sin aviso. Confirmado leyendo el código; no hay prueba.
- **Recomendación:** al cambiar de punto con un ambiente incompleto, avisar («El ambiente del punto 2 está incompleto y no se
  guardó») o guardar el texto por punto hasta que sea válido.
- **Responsable:** csharp-wpf-developer

### QA3-009 ⚪ Info · Seguridad · La neutralización de fórmulas del CSV no cubre tabulador ni retorno de carro
- **Dónde:** `CalibrationFileExporter.cs:123` (solo `=`, `+`, `-`, `@`). OWASP («CSV Injection») recomienda incluir también `\t` y `\r`
  al principio. Los únicos textos libres son el nombre de usuario (restringido al registrarse) y las notas de las filas (mensajes de
  la app), así que hoy no se puede explotar. En Excel, ClosedXML escribe texto, no fórmulas: la prueba
  `ExportResults_TenPoints_SheetNamesAreUniqueAndValidForExcel` exporta un usuario `=HYPERLINK(…)` y no aparece ninguna fórmula. Referencia: CWE-1236.
- **Responsable:** csharp-wpf-developer

### QA3-010 ⚪ Info · Datos · Un borrador con `"Version": 1` (o 0, o negativa) se trata como «de una versión más nueva»
- **Dónde:** `SeriesDraftFileStore.cs:83-88` (`int newer => LogNewerVersion`) y `:194` (la copia solo se hace si no hay `Version`).
- **Qué pasa:** se ignora como si fuera más nuevo y, al medir, se sobrescribe sin copia. La versión anterior de la app no escribía
  `Version`, así que hoy no ocurre; conviene que el `switch` use `> CurrentVersion` para «más nuevo» y trate `≤ 1` como formato 1.
  En general, ignorar un borrador de una versión más nueva y sobrescribirlo después también lo destruye sin copia.
- **Responsable:** csharp-wpf-developer

### QA3-011 ⚪ Info · Operación · Precaución antes de abrir la versión nueva con el borrador real
- **Para el usuario:** antes de abrir la versión nueva, **cerrar la versión actual** (para que no guarde encima mientras la otra
  migra) y **copiar a mano** `%LOCALAPPDATA%\ElectronicaLab\serie-borrador.json` a otra carpeta. Comprobar también si ya existe
  `serie-borrador.v1.json` en esa carpeta: si existe, la copia automática no se hará (QA3-001). QA no abrió esa carpeta.
- **Responsable:** usuario

## Pruebas añadidas
| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration3/MultiPointQaTests.cs` | **Migración:** v1 cerrado a mitad de una fila (fila `Running` → pendiente, filas completas idénticas, densidad); abrir no modifica el archivo ni crea la copia; guardar y volver a leer conserva todo y escribe `Version` 2 sin dejar `.tmp`; la página continúa el borrador real migrado y el v2 guardado conserva las filas antiguas, la densidad y la copia v1; 6 borradores dañados devuelven `null` sin excepción; punto con 31 filas rechazado. **Exactitud:** 3 puntos masa–volumen con densidad y ambiente distintos = `CalibrationCalculator` directo (igualdad exacta de MF, U, E, KF corregido, U %, caudal y densidad usada); el orden de los puntos no cambia los resultados. **Rendimiento:** 10×30 recálculo y borrador. **Flujo:** «Parar» a mitad del punto 2, cerrar y reabrir → sigue en el punto 2 desde la fila pendiente, configuración bloqueada, «Siguiente caudal» deshabilitado; mensajes «Punto 2 · Fila 2». **Exportación:** 10 puntos → 31 hojas con nombres únicos de ≤ 31 caracteres, sin fórmulas. | 18 pasan |
| (mismo archivo) | QA3-001, QA3-002, QA3-003, QA3-004 | 4 omitidas con `Skip` (fallan sin el `Skip`) |

## Lo que está bien
- **Migración:** lee el formato 1 sin modificar el archivo, conserva cada fila (pulsos, T, P, notas), la densidad (incluida la
  antigua por fila) y el estado terminado/en curso; la fila que quedó «midiendo» vuelve a estar pendiente. La versión más nueva se
  ignora sin tocarla. Hay pruebas con borradores reales del formato 1.
- **Exactitud:** `CalculateAll` usa la misma función que una serie sola, con la densidad y el ambiente de cada punto y sin estado
  compartido (mismo resultado en cualquier orden). Un punto con datos que faltan no impide calcular los demás.
- **Flujo:** no se puede cambiar de punto mientras se mide; «Siguiente caudal» solo se activa con todos los puntos terminados y se
  detiene en 10; la configuración común queda bloqueada mientras haya filas medidas; los mensajes dicen el punto y la fila.
- **Accesibilidad:** la tira de puntos tiene `AutomationId` por punto, `Name` = etiqueta e `ItemStatus` = estado; el uso con teclado
  está documentado en `HelpText`.
