# Informe de QA: Iteración 2 (densidad por serie, CaudalEvaluacion, limpieza de código muerto y «Configuración de patrones»)

**Fecha:** 2026-11-23 · **Alcance:** la última modificación: método por defecto, densidad por serie, `CaudalEvaluacion`, borrado de código muerto y TFM, `Application/InstrumentLibrary/*`, `Infrastructure/Series/InstrumentLibraryFileStore.cs`, `Desktop/ViewModels/Instruments/*`, `Views/Dialogs/InstrumentLibraryWindow.xaml`, estilos y atajos del asistente · **Commit:** sin git (la carpeta no es un repositorio)

## Veredicto

⚠️ **Apto con reservas.** No hay hallazgos críticos. El ajuste cúbico es exacto (incluso con Q ≈ 1600 L/min y rangos estrechos), la escritura del archivo es atómica, el código muerto se retiró sin dejar referencias en el código y no hay paquetes vulnerables. Pero hay tres problemas altos en la biblioteca de instrumentos que conviene corregir antes de usarla en calibraciones reales:
- si `instrumentos.json` no es válido, la app usa la biblioteca de fábrica **sin avisar** y, después de dos guardados, el archivo original del usuario se pierde;
- si la auditoría falla después de escribir el archivo, el cambio queda guardado **sin auditar** para siempre;
- un `instrumentos.json` manipulado o dañado (entrada `null`, `VigenciaAnios` enorme, `Coeficientes: null`) deja inutilizable la pantalla de configuración o el paso 2 del asistente.

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 3 | 4 | 3 | 3 |

## Verificación ejecutada

- Variables de la ejecución: `Storage__DataDirectory=%TEMP%\ElectronicaLab-qa2`, `Fca3100__Simulate=true`. Las pruebas de QA usan carpetas en `%TEMP%\ElectronicaLab-qa2\tests\<guid>` que se borran al terminar. No se tocó el `%LOCALAPPDATA%\ElectronicaLab` real ni `..\calculos\`.
- `dotnet build ElectronicaLab.sln -c Release`: ✔ 0 errores, 0 advertencias.
- `dotnet test -c Release`: ✔ **595 pasan / 12 omitidas / 607 en total**. Antes de esta revisión había 578, todas en verde. Se añaden 29 pruebas: 17 pasan y 12 quedan omitidas con `Skip = "QA2-00X: ..."` porque demuestran fallos reales. Se ejecutó 3 veces y el resultado no cambió.
- `dotnet list package --vulnerable --include-transitive`: ninguno en los 6 proyectos.
- `dotnet format --verify-no-changes` sobre las pruebas nuevas: ✔.
- Código muerto (punto 4): `grep` de `ScottPlot`, `ChartWarmUp`, `MeasurementSession` y fuente simulada antigua en `src/`, `tests/`, `*.csproj` y `Directory.Packages.props`: sin coincidencias, salvo un comentario explicativo en `ElectronicaLab.Desktop.csproj:5`. TFM: `net8.0` (Domain, Application, Calibration) y `net8.0-windows` (Infrastructure, Desktop, Tests). ✔ En código no quedó nada huérfano; solo en la documentación (QA2-011).
- **No verificado:** la UI en ejecución (escalado 125/150 %, contraste, orden de tabulación) y la cobertura. QA2-008 sale de la revisión estática del XAML.

## Hallazgos (de más a menos grave)

### QA2-001 🟠 Alto · Datos · Un `instrumentos.json` no válido se sustituye sin aviso y se pierde
- **Dónde:** `src/ElectronicaLab.Infrastructure/Series/InstrumentLibraryFileStore.cs:56-74` (devuelve `PorDefecto()` y solo lo registra en el log) y `:96` (`File.Replace` deja como `.bak` solo la versión anterior).
- **Qué pasa:** si el archivo tiene un error de sintaxis (por ejemplo, editado a mano o copiado de FlujoCal a medias), la pantalla muestra la biblioteca de fábrica como si fuera la del usuario. El primer guardado deja el original en `.bak` y el segundo lo sobrescribe: los certificados del usuario desaparecen.
- **Cómo reproducirlo:** prueba `CorruptFile_IsNotLostAfterTwoSavesFromTheScreen` (omitida).
- **Impacto:** se pierden en silencio los datos de certificados de los patrones, y entretanto se calibra con coeficientes de fábrica sin que el usuario lo sepa. Es Alto y no Crítico porque hace falta un archivo dañado y los datos se pueden volver a escribir desde el certificado en papel.
- **Recomendación:** si el archivo no es válido, copiarlo como `instrumentos.json.invalido-<fecha>` antes de usar la biblioteca por defecto, y exponer un indicador (`LoadResult.UsedDefaultsBecauseInvalid`) para que la pantalla y el paso 2 muestren un aviso que no se pueda pasar por alto.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-460 / integridad de datos

### QA2-002 🟠 Alto · Auditoría · Si la auditoría falla después de escribir, el cambio queda sin auditar
- **Dónde:** `src/ElectronicaLab.Application/InstrumentLibrary/InstrumentLibraryService.cs:83-96`. `src/ElectronicaLab.Desktop/ViewModels/Instruments/InstrumentLibraryViewModel.cs:417` solo captura `IOException` y `UnauthorizedAccessException`.
- **Qué pasa:** el archivo se escribe primero (línea 83) y después se auditan los cambios (líneas 91-96). Si `IAuditLog.WriteAsync` lanza una excepción (por ejemplo, SQLite «database is locked»), esta sale del comando y llega al manejador global, que muestra «Ocurrió un problema inesperado». No se lanza `LibraryChanged`, así que el asistente no recarga la biblioteca. Si el usuario reintenta, el servicio responde `NoChanges` porque el archivo ya tiene esos cambios, y la entrada de auditoría no se escribe nunca.
- **Cómo reproducirlo:** prueba `Save_AuditFailsAfterWritingTheFile_UserGetsAMessageAndTheAppDoesNotCrash` (omitida).
- **Impacto:** la cadena de auditoría queda con un hueco permanente justo en los datos que determinan el resultado de una calibración.
- **Recomendación:** auditar antes de reemplazar el archivo, o dentro de la misma sección crítica con compensación (restaurar el `.bak` si la auditoría falla). Capturar la excepción en el ViewModel y mostrar un mensaje claro. Lanzar `LibraryChanged` siempre que el archivo haya cambiado.
- **Responsable:** csharp-wpf-developer · **Referencia:** IEC 62443-3-3 SR 2.8 / CWE-778

### QA2-003 🟠 Alto · Robustez · Un `instrumentos.json` manipulado bloquea la configuración o el paso 2
- **Dónde:**
  - `InstrumentLibraryFileStore.cs:58`: solo comprueba `Patrones.Count > 0` y que `Auxiliares` no sea `null`; no valida el contenido.
  - `InstrumentLibraryViewModel.cs:383-385`: `standard.Codigo` con `standard == null`, y `CertificateValidity.Evaluate` llama a `AddYears(100000)` (`CertificateValidity.cs:53`).
  - `src/ElectronicaLab.Calibration/Modelo/Instrumentos.cs:264`: `Coeficientes.Length` con `Coeficientes == null`, desde `MotorCalculo.cs:202`.
- **Qué pasa:**
  - Con una entrada `null` en `Patrones` o con `"VigenciaAnios": 100000`, la pantalla «Configuración de patrones» lanza `NullReferenceException` o `ArgumentOutOfRangeException` y no carga la lista. No se puede usar la propia pantalla para corregir el archivo.
  - Con `"Coeficientes": null`, «Siguiente» en el paso 1 lanza `NullReferenceException`: no se puede calcular ninguna serie.
- **Cómo reproducirlo:** pruebas `NullStandardEntry_ConfigurationScreenLoadsWithoutCrashing`, `ManipulatedStandardField_ConfigurationScreenLoadsWithoutCrashing(VigenciaAnios, 100000)` y `ManipulatedStandardField_WizardStepTwoDoesNotCrashAndDoesNotCalculateSilently(Coeficientes, null)` (omitidas). Los casos `VigenciaAnios -5`, `Codigo null`, `Coeficientes [0.99]` y `PuntosCertificado null` sí se toleran.
- **Impacto:** el manejador global evita que la app se cierre, pero el usuario ve «problema inesperado» y no puede avanzar hasta que alguien edite el archivo a mano.
- **Recomendación:** al cargar, pasar la biblioteca por `Normalize` + `InstrumentLibraryValidator`: descartar las entradas `null`, limitar `VigenciaAnios` (por ejemplo, de 0 a 50) y marcar como «no utilizable» el patrón con coeficientes no válidos, con un mensaje en el paso 2 en lugar de una excepción.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-20

### QA2-004 🟡 Medio · Exactitud · Un coeficiente `1e400` se carga como `Infinity`
- **Dónde:** `InstrumentLibraryFileStore.cs:57-61`. La validación (`InstrumentLibraryValidator.cs:96`) solo se ejecuta al guardar, y el asistente usa la biblioteca sin validarla (`CalibrationCalculator.cs`).
- **Qué pasa:** `System.Text.Json` lee `1e400` como `double.PositiveInfinity` sin lanzar excepción, así que la biblioteca se carga con un coeficiente infinito. Los literales `"NaN"` e `"Infinity"` sí se rechazan.
- **Cómo reproducirlo:** prueba `NonFiniteCoefficient_LoadsTheDefaultLibraryAndNeverANonFiniteNumber("1e400")` (omitida).
- **Impacto (por confirmar):** `MFp(Q)` sería ±∞ o NaN en el paso 2. No se comprobó qué muestra la pantalla: confirmarlo pasando al paso 2 con ese archivo. Es Medio porque exige manipular el archivo.
- **Recomendación:** la misma validación al cargar que en QA2-003, y en `CalibrationCalculator` rechazar con un mensaje cualquier `MFp` no finito.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-1339

### QA2-005 🟡 Medio · Auditoría · La auditoría compara los puntos por posición (sospecha confirmada)
- **Dónde:** `src/ElectronicaLab.Application/InstrumentLibrary/InstrumentLibraryChanges.cs:149-154` (campo `Punto {index + 1}`).
- **Qué pasa:** los puntos se guardan ordenados por caudal. Si se añade un punto de 250 L/min entre los de 100 y 400, la auditoría registra 5 cambios («Punto 2: 400 → 250», «Punto 3: 800 → 400», …, «Punto 6: alta») en lugar de uno.
- **Cómo reproducirlo:** prueba `Compare_PointInsertedBetweenExistingFlows_AuditsOnlyTheNewPoint` (omitida).
- **Impacto:** las entradas de auditoría son falsas o engañosas y es difícil saber qué cambió de verdad.
- **Recomendación:** emparejar los puntos por caudal (clave `Q` en formato invariante): un caudal nuevo es un alta, uno que desaparece es una baja y uno con el mismo caudal pero otro MF o U es una modificación.
- **Responsable:** csharp-wpf-developer

### QA2-006 🟡 Medio · Auditoría · Un archivo con puntos desordenados genera cambios falsos al guardar
- **Dónde:** `InstrumentLibraryService.cs:76-77`: se compara `saved` sin normalizar con `normalized`.
- **Qué pasa:** si `instrumentos.json` viene de FlujoCal o se editó a mano con los puntos sin ordenar, al pulsar «Guardar» sin cambiar ningún dato el resultado es `Saved` y se escriben entradas de auditoría por puntos que no cambiaron.
- **Cómo reproducirlo:** prueba `Save_FileWithSamePointsInOtherOrder_IsNotReportedAsChange` (omitida).
- **Recomendación:** `InstrumentLibraryChanges.Compare(Normalize(saved), normalized)`.
- **Responsable:** csharp-wpf-developer

### QA2-007 🟡 Medio · Archivos · Si el `.bak` no se puede sustituir, no se puede volver a guardar
- **Dónde:** `InstrumentLibraryFileStore.cs:96`.
- **Qué pasa:** si `instrumentos.json.bak` es de solo lectura (por ejemplo, tras copiarlo desde un USB o un CD) o existe una carpeta con ese nombre, `File.Replace` lanza «Unable to remove the file to be replaced». El ViewModel muestra «inténtalo de nuevo», pero el reintento falla siempre. Además, el `.tmp` queda en la carpeta porque no hay limpieza en el `finally`.
- **Cómo reproducirlo:** pruebas `Save_WhenBakIsReadOnly_StillSaves` y `Save_WhenBakPathIsBlockedByADirectory_StillSavesAndLeavesNoTemporary` (omitidas).
- **Recomendación:** antes de `File.Replace`, quitar el atributo de solo lectura del `.bak` o borrarlo. Si sigue fallando, reintentar con `File.Replace(temporary, FilePath, null)` y registrarlo en el log. Borrar el `.tmp` en el `finally`.
- **Responsable:** csharp-wpf-developer

### QA2-008 🟡 Medio · UX · La ventana de configuración no cabe con el escalado de Windows (por confirmar)
- **Dónde:** `src/ElectronicaLab.Desktop/Views/Dialogs/InstrumentLibraryWindow.xaml:14` (`Width="1240" Height="860" MinWidth="1000" MinHeight="640"`).
- **Qué pasa:** en 1920×1080 al 125 % el área útil es de unas 1536×824 unidades, menor que los 860 de alto. En un portátil de 1366×768 al 100 % o al 125 %, `MinHeight=640` y `MinWidth=1000` superan la pantalla. La parte inferior de la ventana (botones Guardar/Descartar) puede quedar fuera de la pantalla.
- **Cómo confirmarlo:** abrir la ventana con el escalado al 125 % y al 150 % en una pantalla de 1366×768 o de 1920×1080.
- **Recomendación:** usar `SizeToContent` o limitar el tamaño a `SystemParameters.WorkArea`, reducir `MinHeight` y `MinWidth` (unas 900×560), poner el contenido en un `ScrollViewer` y dejar fija la barra de acciones.
- **Responsable:** csharp-wpf-ui-designer

### QA2-009 🔵 Bajo · UX · `FitErrorText` muestra «(Parameter 'x')» al usuario (sospecha confirmada)
- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/Instruments/StandardEditorViewModel.cs:243-245` (`FitErrorText = ex.Message`). El mensaje se crea en `PolynomialLeastSquares.cs:98` y `:105` con `nameof(x)`.
- **Qué pasa:** con solo 3 caudales distintos, el aviso termina en «…puntos del certificado. (Parameter 'x')».
- **Cómo reproducirlo:** prueba `FitPolynomial_WithThreeDistinctFlows_ShowsMessageWithoutTechnicalParameterName` (omitida).
- **Recomendación:** mostrar `ex is ArgumentException a ? a.Message.Replace($" (Parameter '{a.ParamName}')", "") : …`, o mejor, que `Fit` devuelva un resultado con un mensaje para el usuario en lugar de lanzar `ArgumentException`.
- **Responsable:** csharp-wpf-developer

### QA2-010 🔵 Bajo · Cálculo · Caudales casi repetidos no se rechazan
- **Dónde:** `src/ElectronicaLab.Application/InstrumentLibrary/PolynomialLeastSquares.cs:66` y `:199` (`RankTolerance = 1e-12` relativa).
- **Qué pasa:** cuatro caudales 1600, 1600 + 1e-9, 1600 + 2e-9 y 1600 + 3e-9 se cuentan como distintos y el ajuste devuelve coeficientes sin error.
- **Cómo reproducirlo:** prueba `Fit_AlmostRepeatedFlows_IsRejectedWithAClearMessage` (omitida).
- **Impacto:** poco probable, porque los certificados no traen caudales con 12 cifras. Si ocurriera, los coeficientes no tendrían sentido.
- **Recomendación:** exigir una separación mínima relativa entre caudales (por ejemplo, 1e-6 del rango) o una tolerancia de rango más estricta tras el centrado y escalado.
- **Responsable:** csharp-wpf-developer

### QA2-011 🔵 Bajo · Documentación · La documentación cita código borrado
- **Dónde:** `docs/arquitectura.md:31`, `:125`, `:145`, `:171` y `:197` (`MeasurementSession`, `IMeasurementSession`, `IMeasurementSource`), `docs/adr/0004-libreria-de-graficas.md` y `docs/adr/0005-fuente-de-medicion-enchufable.md`.
- **Qué pasa:** el código ya no tiene esos tipos ni ScottPlot, pero la arquitectura los sigue describiendo como vigentes.
- **Recomendación:** actualizar los §§ correspondientes y marcar los ADR 0004 y 0005 como «Sustituido» o «Retirado».
- **Responsable:** csharp-wpf-developer

### ⚪ Info

- **I-1. Sospecha descartada: F5/F6 fuera del paso 1.** Las `KeyBinding` (`MeasurementPanelWindow.xaml:24-25`) se aplican a toda la ventana, pero `CanStart` (`!IsMeasuring && !IsFinished`) y `StopCommand` (`IsMeasuring`) ya están deshabilitados en los pasos 2 y 3, porque solo se avanza con la serie cerrada y sin medición en curso. Lo demuestra la prueba `StartAndStop_OnStepsTwoAndThree_CannotExecute`, que pasa. Riesgo residual: un borrador antiguo con todas las filas completas e `IsFinished=false` permitiría F5 en el paso 2, pero sin filas pendientes la secuencia cierra la serie y no mide nada. Si se quiere blindar, se puede deshabilitar `StartCommand` cuando `CurrentStep != 1`.
- **I-2. Sospecha descartada: guardar la biblioteca durante una medición.** El aviso `LibraryChanged` llega mientras una fila se está midiendo, no interrumpe la medición y todas las filas terminan. Lo demuestra la prueba `LibraryChanged_WhileMeasuring_DoesNotInterruptTheMeasurement`, que pasa. En el paso 1 el asistente no recarga nada (`WizardLibraryReloadTests`).
- **I-3. Sospecha descartada: exactitud del ajuste.** Con puntos exactos del polinomio FL PR 02 entre 100 y 1600 L/min se recuperan b0..b3 con un error relativo < 1e-8 y residuos < 1e-14. En rangos estrechos (1500–1600 y 1590–1600 L/min, con ruido de ±1e-5) los valores ajustados coinciden con una referencia en `decimal` hasta < 1e-9, también después de copiar los coeficientes como texto `R` y volver a leerlos. También pasan:
  - una lista de 200 000 puntos se carga y se compara en menos de 10 s;
  - el detalle de auditoría de coeficientes con un código de 40 caracteres cabe en 256 caracteres.

## Pruebas añadidas

| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration2/PolynomialFitQaTests.cs` | 5 (exactitud 1600 L/min, rangos estrechos ×2, mensaje de 3 caudales, caudales casi repetidos) | 3 ✔, 2 omitidas (QA2-009, QA2-010) |
| `tests/ElectronicaLab.Tests/Qa/Iteration2/InstrumentLibraryRobustnessQaTests.cs` | 22 (auditoría, archivo manipulado, NaN/Infinity/1e400, archivo no válido, 200 000 puntos, `.bak`) | 12 ✔, 10 omitidas (QA2-001…QA2-007) |
| `tests/ElectronicaLab.Tests/Qa/Iteration2/WizardShortcutsQaTests.cs` | 2 (F5/F6 en los pasos 2 y 3, biblioteca cambiada durante la medición) | 2 ✔ |

Las pruebas omitidas llevan `Skip = "QA2-00X: …"`. Al corregir cada hallazgo hay que quitar el `Skip` y comprobar que la prueba pasa.

## Lo que está bien

- La escritura atómica (temporal + `File.Replace` en la misma carpeta con `WriteThrough`) y la ruta fija sin datos del usuario impiden el *path traversal* y los archivos a medio escribir.
- La auditoría por campo usa formato invariante y un detalle corto, y los guardados se serializan con `SemaphoreSlim`.
- El ajuste cúbico se hace en código con buen condicionamiento numérico, mínimo de 4 caudales y residuos visibles, como pidió el usuario.
- La limpieza (ScottPlot, `ChartWarmUp`, `MeasurementSession`, fuente simulada) se hizo sin dejar referencias en el código, con 0 advertencias y el TFM simplificado a `net8.0-windows`. La compatibilidad con `instrumentos.json` de FlujoCal sin `CaudalEvaluacion` y la densidad por serie tienen pruebas propias que pasan.

## Re-verificación 2026-11-23

**Alcance:** correcciones de QA2-001…011 y lo nuevo que trajeron: firma electrónica (`ElectronicSignatureService`, `CurrentUserReauthenticator`, `SignatureViewModel`/`SignatureDialog`), restauración de copias (`RestoreLibraryBackupViewModel`/diálogo, `InstrumentLibraryFileStore.LoadBackupAsync`) y el refactor `AccountService` → `CurrentUserReauthenticator`. Ejecución con `Storage__DataDirectory=%TEMP%\ElectronicaLab-qa3` y `Fca3100__Simulate=true`. No se tocó `%LOCALAPPDATA%\ElectronicaLab` ni `..\calculos\`.

### Veredicto

✅ **Apto.** Los 11 hallazgos de la iteración 2 están corregidos, con pruebas que ahora pasan sin `Skip`. Las pruebas adaptadas son igual de estrictas o más que las originales. La firma no filtra la contraseña, no se puede firmar como otro usuario y el login no se debilitó. La restauración rechaza rutas fuera de `respaldos\`. Quedan 4 hallazgos nuevos 🟡 en la firma y la reversión, y 3 🔵 de UX. Se recomienda corregirlos en la próxima iteración.

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 0 | 4 | 3 | 2 |

### Verificación ejecutada

- `dotnet build ElectronicaLab.sln -c Release -warnaserror`: ✔ 0 errores, 0 advertencias.
- `dotnet test -c Release`: ✔ **712 pasan / 4 omitidas / 716 en total**. Las 4 omitidas son QA2-012…015 (abajo). Ya no queda ningún `Skip` de QA2-001…011.
- `dotnet list package --vulnerable --include-transitive`: ninguno en los 6 proyectos.
- **No verificado en vivo:** el escalado al 125 % y al 150 % y el multimonitor. QA2-008 se cierra con el código (`FitToWorkArea`) y las capturas `docs/capturas/24-configuracion-patrones-1366x768.png` y `-1280x720.png` del desarrollador.

### Estado de QA2-001…011

| Hallazgo | Estado | Evidencia |
|---|---|---|
| QA2-001 Archivo no válido perdido | ✔ Corregido | Cuarentena `respaldos\instrumentos.invalido-AAAAMMDD-HHMMSS-hash.json` (`InstrumentLibraryFileStore.cs:18,39,267`), `UsedDefaultsBecauseInvalid` con aviso en la pantalla (`InstrumentLibraryViewModel.cs:112`) y en el paso 2 (`CalibrationWorkspace.cs:181`). Pasan `CorruptFile_IsNotLostAfterTwoSavesFromTheScreen` y `NonFiniteCoefficient_WizardStepTwoWarnsThatItUsesTheFactoryLibrary`. |
| QA2-002 Cambio sin auditar | ✔ Corregido (ver QA2-014) | `WriteRequiredAsync` (todo o nada) con reversión y `InstrumentLibraryAuditException` (`InstrumentLibraryService.cs:196-208`). `LibraryChanged` se lanza si el archivo quedó cambiado. La prueba ahora exige además que el archivo se deshaga, que aparezca un mensaje claro y que el reintento audite: pasa. |
| QA2-003 Archivo manipulado bloquea | ✔ Corregido | Validación al cargar (`InstrumentLibraryLoadCheck`) y `Normalize` descarta `null`. Pasan los 8 casos de la pantalla (incluidos `VigenciaAnios 100000`, `FechaCalibracion 9999-12-31` y un punto `null`), la entrada `null` y 4 casos del paso 2 (incluido `IncertidumbreMF -1`). |
| QA2-004 `1e400` → ∞ | ✔ Corregido | `1e400`, `"NaN"` e `"Infinity"` se tratan como archivo no válido y nunca se carga un número no finito; el paso 2 avisa. |
| QA2-005 Puntos comparados por posición | ✔ Corregido | Se comparan por abscisa (campo `Punto Q=250`). Pasan `Compare_PointInsertedBetweenExistingFlows_AuditsOnlyTheNewPoint` y `Compare_PointWithSameFlowAndOtherFactor_IsOneModification`. |
| QA2-006 Orden de puntos = cambio falso | ✔ Corregido | `CompareWithCurrent` normaliza los dos lados (`InstrumentLibraryService.cs:157-159`). Pasa `Save_FileWithSamePointsInOtherOrder_IsNotReportedAsChange`. |
| QA2-007 `.bak` bloqueado | ✔ Corregido | Copias rotadas en `respaldos\` (10, `IInstrumentLibraryStore.MaxBackups`) en lugar de un único `.bak`. Pasan las pruebas del `.bak` antiguo bloqueado por una carpeta (sin `.tmp` sobrante) y de las copias de solo lectura (guarda y rota a 10). |
| QA2-008 Ventana no cabe | ✔ Corregido (ver QA2-018) | `MinWidth=820 MinHeight=480` y `FitToWorkArea(SystemParameters.WorkArea)` (`InstrumentLibraryWindow.xaml.cs:22-36`). En la captura de 1366×768 la barra Guardar/Descartar es visible y el contenido se desplaza. |
| QA2-009 «(Parameter 'x')» | ✔ Corregido | `PolynomialFitException : ArgumentException` (`PolynomialLeastSquares.cs:41`) con un mensaje limpio. Pasa `FitPolynomial_WithThreeDistinctFlows_ShowsMessageWithoutTechnicalParameterName`. |
| QA2-010 Caudales casi repetidos | ✔ Corregido | Tolerancia de 1 ppm (`AbscissaTolerance.RelativeTolerance = 1e-6`), también en el validador (`InstrumentLibraryValidator.cs:198`). Pasa `Fit_AlmostRepeatedFlows_IsRejectedWithAClearMessage` («demasiado próximos»). |
| QA2-011 Documentación desfasada | ✔ Corregido | `docs/arquitectura.md` marca `MeasurementSession`, `IMeasurementSource` y `RealTimeChart` como retirados (§12.4). ADR 0004 y 0005: «Superado por el ADR 0010». |

### Hallazgos nuevos

#### QA2-012 🟡 Medio · Seguridad/UX · Una firma correcta no reinicia el contador de fallos
- **Dónde:** `src/ElectronicaLab.Application/Authentication/CurrentUserReauthenticator.cs:78-81`. Con `Verified` vuelve sin poner a cero `FailedLoginCount`, cosa que el login sí hace (`AuthenticationService.cs:151`).
- **Qué pasa:** en una sesión larga, cada error de tecleo al firmar suma al contador aunque entre medias haya firmas correctas. Al llegar a `MaxFailedLoginAttempts`, la cuenta se bloquea y se cierra la sesión.
- **Cómo reproducirlo:** prueba `Sign_OccasionalTyposBetweenSuccessfulSignatures_DoNotLockTheAccount` (omitida).
- **Impacto:** el usuario legítimo pierde la sesión (y el trabajo sin guardar) sin haber hecho fallos consecutivos. No debilita la seguridad (es más estricto de lo previsto), por eso es Medio y no Alto.
- **Recomendación:** al verificar bien, poner a cero `FailedLoginCount` (sin tocar `LockoutLevel`), igual que el login, mediante `AccountFailureRecorder.ResetAsync`.
- **Responsable:** csharp-wpf-developer

#### QA2-013 🟡 Medio · Seguridad · La firma no es de un solo uso ni está ligada a la operación
- **Dónde:** `InstrumentLibraryService.cs:225-232` (`RequireSignature`). Solo comprueba el usuario y la antigüedad (≤ 5 min, `ElectronicSignatureRules.MaxAge`). No comprueba `signature.Meaning` ni si la firma ya se usó.
- **Qué pasa:** el mismo objeto `ElectronicSignature` sirve para varios guardados en 5 minutos. Una firma emitida para «Guardar» también se acepta en `RestoreAsync`, y el `meaning` auditado lo pone el servicio, no la firma.
- **Cómo reproducirlo:** prueba `Save_SameSignatureUsedTwice_SecondUseIsDenied` (omitida).
- **Impacto:** se debilita la vinculación firma–registro (21 CFR 11.70). Hoy hace falta código dentro del proceso para reutilizarla, porque la UI pide una firma por operación, por eso es Medio.
- **Recomendación:** que el servicio de firma emita un identificador de un solo uso (nonce) que `SaveCoreAsync` consuma, y comprobar `signature.Meaning == meaning esperado`. Opcional: ligar un hash de los cambios mostrados en el resumen.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-294 / 21 CFR 11.70

#### QA2-014 🟡 Medio · Datos · Con 10 copias, una auditoría fallida cuesta la copia más antigua
- **Dónde:** `InstrumentLibraryService.cs:196-207`. `_store.SaveAsync` rota las copias (borra la más antigua) antes de la auditoría, y `TryRevertAsync` deshace el archivo y quita la copia nueva, pero no recupera la borrada.
- **Qué pasa:** tras 11 guardados quedan 10 copias. Un guardado cuya auditoría falla se revierte, pero ahora hay 9 copias.
- **Cómo reproducirlo:** prueba `Save_AuditFailsWithTenBackups_RevertKeepsTheTenBackups` (omitida).
- **Impacto:** se pierde en silencio la copia más antigua en un caso raro (auditoría caída). La biblioteca actual queda bien.
- **Recomendación:** rotar (podar) las copias solo después de que la auditoría se confirme, por ejemplo con un `CommitAsync(receipt)` en el store, o mover la copia más antigua a un temporal y devolverla al revertir.
- **Responsable:** csharp-wpf-developer

#### QA2-015 🟡 Medio · Robustez · `SignatureViewModel` no captura excepciones del servicio
- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/SignatureViewModel.cs:98-116`: `try/finally` sin `catch`.
- **Qué pasa:** si `SignAsync` lanza una excepción (SQLite «database is locked», un fallo de E/S o `AuditWriteException` desde `CurrentUserReauthenticator`), esta llega al manejador global, que muestra «Ocurrió un problema inesperado». El `finally` sí borra la contraseña y quita `IsBusy`.
- **Cómo reproducirlo:** prueba `SignatureDialog_ServiceThrows_ShowsAMessageAndStaysUsable` (omitida).
- **Impacto:** mensaje genérico y diálogo en un estado confuso. No se guarda nada, así que no hay riesgo para los datos.
- **Recomendación:** `catch (Exception ex) when (ex is not OperationCanceledException)` → registrar en el log y poner `ErrorMessage = "No se pudo comprobar la firma. No se guardó nada; inténtalo de nuevo."`.
- **Responsable:** csharp-wpf-developer

#### QA2-016 🔵 Bajo · UX · El texto del botón de firma se deduce comparando `Meaning` en XAML
- **Dónde:** `src/ElectronicaLab.Desktop/Views/Dialogs/SignatureDialog.xaml:60-67`: un `DataTrigger` sobre `RestoreMeaning`, y si no coincide dice «Firmar y guardar». `DeleteInstrumentAsync` (`InstrumentLibraryViewModel.cs:253`) firma con `SaveMeaning`.
- **Qué pasa:** al eliminar un instrumento el botón dice «Firmar y guardar». Cualquier operación nueva hereda ese texto.
- **Recomendación:** añadir `ActionText` a `Configure`/`ShowSignatureDialog` (por ejemplo «Firmar y eliminar») y, si se quiere, un `DeleteMeaning` propio para la auditoría.
- **Responsable:** csharp-wpf-ui-designer (texto) / csharp-wpf-developer (contrato)

#### QA2-017 🔵 Bajo · UX · El resumen de la firma muestra números con punto decimal
- **Dónde:** `InstrumentLibraryChanges.DescribeForUser`, que reutiliza los valores en formato invariante de la auditoría. Captura `docs/capturas/24-firma.png`: «U MF: 0.0007 → 0.0006955», mientras el editor muestra «0,0006955…».
- **Recomendación:** formatear con `CultureInfo.CurrentCulture` solo en `DescribeForUser` y mantener el formato invariante en la auditoría.
- **Responsable:** csharp-wpf-developer

#### QA2-018 🔵 Bajo · UX · El tamaño de las ventanas se ajusta al monitor principal
- **Dónde:** `InstrumentLibraryWindow.xaml.cs:22` y `RestoreLibraryBackupDialog.xaml.cs:15` usan `SystemParameters.WorkArea` (solo el monitor principal).
- **Qué pasa:** si la ventana principal está en un portátil de 1366×768 secundario, la ventana se dimensiona con el monitor principal y puede no caber.
- **Recomendación:** usar el área de trabajo del monitor de la ventana propietaria (`MonitorFromWindow`/`GetMonitorInfo`, o `Screen.FromHandle`) en `SourceInitialized`.
- **Responsable:** csharp-wpf-ui-designer

#### ⚪ Info
- **I-4. El login no se debilitó con el refactor.** `AuthenticationService` conserva `VerifyDummy` para usuarios desconocidos y vacíos (mismo tiempo PBKDF2, sin enumeración, líneas 80 y 114), `UnknownUserLockoutTracker` y el reinicio de contadores al entrar bien (línea 151). `CurrentUserReauthenticator` comparte `AccountFailureRecorder`, cierra la sesión al bloquear y audita `ReauthenticationFailed`/`AccountLocked` sin la contraseña. La contraseña solo vive en el `PasswordBox` (sin binding), se pasa con `RevealAt(0)` y se borra en el `finally`. El botón de mostrarla (`FieldAssist`) solo la muestra mientras está pulsado. Pasa `Sign_RightAndWrongPasswords_NeverAppearInLogs`. No se puede firmar como otro usuario: la firma se construye con `session.UserId` leído de la BD y `RequireSignature` exige `signature.UserId == session.UserId` (pasa `Save_SignatureOfAnotherUser_IsDenied`).
- **I-5. Restauración sin *path traversal*.** `LoadBackupAsync` rechaza con `FileNotFoundException` `..\`, rutas absolutas, `instrumentos.json`, la copia de cuarentena, `copia\..\..`, saltos de línea, ADS (`:ads`) y el identificador vacío (9 casos de `LoadBackup_IdentifierOutsideTheBackupFolder_IsRejected`). `RestoreAsync` con un `InstrumentLibraryBackupInfo` falsificado no escribe nada.

### Pruebas añadidas en la re-verificación

| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration2/SignatureAndRestoreQaTests.cs` | 15 (contraseña fuera de los logs, firma de otro usuario, *path traversal* ×9, `BackupInfo` falsificado, QA2-012…015) | 11 ✔, 4 omitidas (QA2-012…QA2-015) |
