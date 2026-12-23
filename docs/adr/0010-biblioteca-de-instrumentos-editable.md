# ADR 0010: Biblioteca de instrumentos editable (`instrumentos.json` ampliado)

- **Estado:** Aceptado (ampliado el 2026-11-23 con las correcciones de QA de la iteración 2, la firma electrónica y la
  restauración de copias; ver §«Ampliación 2026-11-23»; y el 2026-11-24 con la re-verificación, §«Ampliación 2026-11-24»). Supera a los ADR 0004 y 0005 y, en parte, al 0001 (TFM).
- **Fecha:** 2026-11-12

## Contexto
La pantalla «Configuración de patrones» permite editar la biblioteca de patrones e instrumentos auxiliares dentro de la
app. Para ajustar MFp(Q) desde el certificado del patrón y para evaluar el polinomio con el caudal correcto hacen falta dos
datos que el formato de FlujoCal (`BibliotecaInstrumentos`, ADR 0009) no tiene. Requisito del usuario: todo el cálculo
dentro de la aplicación, sin herramientas externas.

## Decisión
1. `PatronFlujo` (copia viva en `src/ElectronicaLab.Calibration`, marcado `Electrónica Lab (ADR 0010)`) gana dos campos
   con valor por defecto:
   - `CaudalEvaluacion`: `CaudalPatron` (por defecto) o `CaudalIbp`. Se guarda como texto (`JsonStringEnumConverter`).
     `CalibrationCalculator` pasa al motor como abscisa de MFp(Q) el caudal del patrón (unidades de su KF) o el del IBP (L/min).
     **Dato confirmado por el usuario (2026-11-23): la celda B26 de la planilla (caudal con que se evalúa MFp) es el
     CAUDAL DEL PATRÓN.** Por eso `CaudalPatron` es el valor por defecto en el código (`PatronFlujo`), está escrito
     explícitamente en cada patrón de la biblioteca de fábrica (`BibliotecaInstrumentos.PorDefecto`), es el que toma un
     archivo sin ese campo (p. ej. de FlujoCal) y el de un patrón nuevo creado en la pantalla. La opción `CaudalIbp`
     sigue disponible por patrón para certificados ajustados con el caudal del instrumento bajo prueba.
   - `PuntosCertificado`: lista de `PuntoCertificadoPatron { Caudal, FactorMedidor, Incertidumbre? }` (por defecto vacía).
   `BibliotecaInstrumentos` gana `ATexto()`, `DesdeTexto()` y `Clonar()` (mismo JSON que `Guardar`/`Cargar`).
2. **Compatibilidad:** `Version` sigue en 1. Un `instrumentos.json` de FlujoCal carga igual (los campos ausentes toman su
   valor por defecto) y FlujoCal ignora los campos nuevos al leer un archivo de Electrónica Lab. Un valor desconocido de
   `CaudalEvaluacion` (texto o número fuera del enum) invalida el archivo, que se trata como en el punto 7.
3. **Ajuste MFp(Q):** mínimos cuadrados ordinarios en `Application/InstrumentLibrary/PolynomialLeastSquares` (Q centrado
   y escalado a [−1, 1], QR de Householder, sin ecuaciones normales). Con menos de 4 caudales distintos: error claro, no
   se reduce el grado (la planilla define MFp cúbico). Caudales «casi repetidos» (a menos de 1 ppm del mayor caudal,
   `AbscissaTolerance`) cuentan como el mismo, tanto en el ajuste como en la validación. Los errores del ajuste son
   `PolynomialFitException` con un mensaje para el usuario. Los coeficientes solo se aplican si el usuario lo confirma.
4. **Guardado:** `IInstrumentLibraryService` normaliza (códigos sin espacios, sin entradas vacías, puntos ordenados),
   valida (`InstrumentLibraryValidator`), compara con lo guardado **también normalizado** (el orden de los puntos en el
   archivo no es un cambio) y, si hay cambios, `InstrumentLibraryFileStore` copia el archivo actual a
   `respaldos\instrumentos-AAAAMMDD-HHMMSS-mmm.json` (hora UTC, nombre único, con un `.info` que dice quién lo sustituyó),
   escribe un temporal con nombre único y lo reemplaza con `File.Replace`. Se conservan las 10 copias más recientes. Si no
   se puede hacer la copia, no se escribe nada (`InstrumentLibraryStorageException`, con mensaje para el usuario).
5. **Auditoría:** una entrada `InstrumentLibraryChanged` por campo cambiado (`patron FL PR 02: U MF 0.0006955… -> 0.0007`)
   más una `ElectronicSignatureApplied` con la firma (`firma: <operación>; cambios=N; motivo=…`), todas en una sola
   transacción de la cadena HMAC (`IAuditLog.WriteRequiredAsync`, que sí avisa si falla). Los puntos se emparejan por su
   abscisa (`Punto Q=250`, `Punto x=20.03`): insertar un punto es un alta, no N modificaciones. **Si la auditoría falla, el
   archivo vuelve a su estado anterior** (`IInstrumentLibraryStore.RevertAsync`) y el usuario ve que no se guardó; un
   reintento vuelve a auditar. Si además no se pudiera deshacer, se avisa al asistente (el archivo cambió) y las entradas
   pendientes se escriben antes de nada en el siguiente guardado.
6. **Aviso:** `IInstrumentLibraryService.LibraryChanged`; el asistente lo pasa al hilo de UI, recarga la biblioteca y
   recalcula los pasos 2 y 3 sin tocar las filas medidas.
7. **Carga validada** (`InstrumentLibraryLoadCheck`): se distingue entre
   - archivo **no utilizable** (JSON roto, enum desconocido, listas ausentes, ningún patrón, números no finitos como
     `1e400`, más de 4 MB, más de 200 instrumentos o de 500 puntos por instrumento): se copia una vez a
     `respaldos\instrumentos.invalido-AAAAMMDD-HHMMSS-<hash>.json` (cuarentena, no se rota), el original NO se toca, se usa
     la biblioteca de fábrica y se avisa de forma visible en «Configuración de patrones» (mensaje modal + cabecera) y en el
     paso 2 del asistente (mensaje modal + primer aviso del resultado). Antes de sustituir un archivo no válido se
     comprueba que tenga su copia de cuarentena; si no se puede hacer, no se sobrescribe;
   - datos **corregibles en memoria** (entradas o puntos `null`, textos `null`, coeficientes ausentes o en número
     distinto de 4, vigencia fuera de 0–50 años → 0 = vencido, fecha sin margen para la vigencia): se carga, se avisa y el
     archivo no se toca hasta que el usuario guarda. Un patrón sin polinomio válido, o cuyo MFp no es positivo y finito
     en los caudales medidos, no se usa para calcular: el paso 2 lo explica en lugar de lanzar una excepción.
8. **Firma electrónica:** guardar, borrar un instrumento o restaurar una copia exige la contraseña del usuario que tiene la
   sesión iniciada (`IElectronicSignatureService`, que reutiliza la verificación PBKDF2 y el bloqueo progresivo del inicio
   de sesión mediante `CurrentUserReauthenticator`; los fallos se auditan como `ReauthenticationFailed` y el bloqueo cierra
   la sesión) y admite un motivo opcional de hasta 160 caracteres que se guarda en la auditoría. La firma caduca a los
   5 minutos, debe ser del usuario de la sesión, es de un solo uso y solo vale para la operación firmada (2026-11-24). Diálogo `Views/Dialogs/SignatureDialog` (`PasswordBox` → `ISecretInput`,
   nunca una propiedad de texto).
9. **Restaurar copia anterior:** `Views/Dialogs/RestoreLibraryBackupDialog` lista las copias (fecha y hora, usuario cuyo
   guardado la sustituyó, tamaño), muestra qué cambiaría y restaura la elegida tras confirmar y firmar. La restauración
   pasa por el mismo camino que un guardado (validación, copia del archivo actual, auditoría con la copia restaurada y el
   motivo, aviso al asistente).

## Consecuencias
- Los archivos de las dos apps siguen siendo intercambiables; si FlujoCal reescribe el archivo, se pierden los campos nuevos.
- Una edición manual del JSON fuera de la app no queda auditada (igual que antes), pero ya no se pierde: si la deja no
  válida se pone en cuarentena, y cualquier guardado deja copia de la versión anterior (las 10 últimas).
- Un fallo de la base de auditoría impide guardar la biblioteca (es intencionado: no hay cambios sin auditar).
- No hay control de concurrencia entre dos instancias de la app que editen a la vez (app de un solo usuario por equipo, ADR 0007).
- La pantalla de configuración necesita una contraseña en cada guardado: es una fricción aceptada a cambio de la trazabilidad
  (firma con significado y motivo, estilo 21 CFR Part 11).

## Ampliación 2026-11-23
Correcciones de `docs/qa/informe-iteracion-2.md` (QA2-001…QA2-007, QA2-009…QA2-011) y sugerencias aprobadas «Restaurar
copia anterior» y «Firma electrónica al guardar». Cambios de contrato (no aditivos donde se indica):
- `IInstrumentLibraryStore.LoadAsync` e `IInstrumentLibraryService.LoadAsync` devuelven `InstrumentLibraryLoadResult`
  (biblioteca + origen + problemas + copia de cuarentena) en lugar de `BibliotecaInstrumentos`.
- `IInstrumentLibraryStore.SaveAsync(library, replacedBy)` devuelve `InstrumentLibraryWriteReceipt`; nuevos `RevertAsync`,
  `ListBackupsAsync` y `LoadBackupAsync`. Ya no existe `instrumentos.json.bak` (un `.bak` antiguo se deja donde está).
- `IInstrumentLibraryService.SaveAsync(library, signature)`; nuevos `ListBackupsAsync`, `PreviewRestoreAsync`, `RestoreAsync`.
- `IAuditLog.WriteRequiredAsync` (nuevo) y `AuditWriteException`; `AuditEventType.ElectronicSignatureApplied` (nuevo, al
  final del enum: se guarda como entero, sin migración).
- `IWindowService.ShowSignatureDialog` y `ShowRestoreLibraryBackupDialog`; `InstrumentLibraryViewModel` recibe
  `IWindowService` y gana `RestoreBackupCommand`, `LibraryWarningText`, `HasLibraryWarning` e `IsUsingDefaultsBecauseInvalid`.

## Ampliación 2026-11-24
Correcciones de la re-verificación de `docs/qa/informe-iteracion-2.md` (QA2-012…QA2-017). Cambios de contrato:
- `ElectronicSignature` gana `Id` (propiedad `init`, no posicional). Nuevo `ElectronicSignatureLedger` (singleton en
  `AddApplication`): `Issue` lo usa `ElectronicSignatureService` al emitir y `TryConsume(firma, significados)` lo usa
  `InstrumentLibraryService`. **No aditivo:** los constructores de `ElectronicSignatureService` e
  `InstrumentLibraryService` reciben el registro (la DI lo resuelve sola). Una firma vale una vez, solo si la emitió el
  servicio en este proceso, sin modificar, y solo para su operación (`SaveMeaning`/`DeleteMeaning` al guardar,
  `RestoreMeaning` al restaurar). Nuevo `InstrumentLibraryService.DeleteMeaning` («Eliminar un instrumento de la
  biblioteca»), que pasa a la auditoría (QA2-013).
- Una firma correcta pone a cero los fallos consecutivos de la cuenta (`CurrentUserReauthenticator.ResetFailedAttempts`;
  no toca el nivel de bloqueo), igual que el inicio de sesión (QA2-012).
- `IInstrumentLibraryStore.CommitAsync(receipt)` (nuevo) e `InstrumentLibraryWriteReceipt.HeldBackupIds` (parámetro
  opcional nuevo): `SaveAsync` aparta las copias sobrantes en `respaldos\por-borrar\`, `CommitAsync` las borra después
  de auditar y `RevertAsync` las devuelve. Con 10 copias, una auditoría fallida ya no cuesta la más antigua (QA2-014).
- **No aditivo:** `IWindowService.ShowSignatureDialog(meaning, description, actionText)` y
  `SignatureViewModel.Configure(meaning, description, actionText = "Firmar y guardar")` con la propiedad `ActionText`; el
  diálogo ya no deduce el verbo de `Meaning` (QA2-016). `SignatureViewModel` captura los fallos del servicio y muestra un
  mensaje claro (QA2-015).
- `InstrumentLibraryChanges.DescribeForUser(change, cultura)`: números con la cultura actual en lo que ve el usuario; la
  auditoría no cambia (QA2-017).
- Consecuencia: las firmas no sobreviven a reiniciar la app (el registro es en memoria), lo cual es coherente con su
  caducidad de 5 minutos.
