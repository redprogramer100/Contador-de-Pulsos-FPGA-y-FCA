# Contrato de la pantalla «Configuración de patrones»

> Para el diseñador de interfaz. La lógica está hecha y probada (`tests/ElectronicaLab.Tests/InstrumentLibrary`). La vista
> actual (`src/ElectronicaLab.Desktop/Views/Dialogs/InstrumentLibraryWindow.xaml`) es funcional mínima: se puede rehacer
> entera respetando estos enlaces. Arquitectura: `docs/arquitectura.md` §12; formato del archivo: ADR 0010.
> Sin lógica en el code-behind: todo lo que haga falta se pide como propiedad o comando del ViewModel.
>
> **Actualización 2026-11-23** (correcciones de QA de la iteración 2, ADR 0010 ampliado): firma electrónica al guardar
> (§8, diálogo nuevo), «Restaurar copia anterior» (§9, diálogo nuevo y botón en la barra inferior) y aviso de biblioteca
> no válida (§2). QA2-008 (tamaño de `InstrumentLibraryWindow` con escalado de Windows) sigue pendiente del diseñador: el
> programador NO tocó la geometría; solo añadió el botón «Restaurar copia anterior» en la barra de acciones inferior.

## 1. Ventana

- Clase: `ElectronicaLab.Desktop.Views.Dialogs.InstrumentLibraryWindow` (modal, `Style.Window.Dialog`).
- `DataContext`: `ElectronicaLab.Desktop.ViewModels.Instruments.InstrumentLibraryViewModel` (lo asigna `WindowService`).
- Al cargar: `behaviors:ViewEvents.LoadedCommand="{Binding LoadCommand}"`.
- Cerrar: el botón «Cerrar» usa `CloseCommand`; la X de la ventana también funciona. En ambos casos `WindowService` llama a
  `ConfirmClose()` y, si hay cambios sin guardar, aparece la confirmación (no hace falta nada en la vista).
- Se abre desde la barra lateral del panel: botón `SidebarInstrumentLibraryButton` → `OpenInstrumentLibraryCommand`.

## 2. `InstrumentLibraryViewModel`

### Propiedades
| Propiedad | Tipo | Uso |
|---|---|---|
| `Instruments` | `ObservableCollection<InstrumentListItemViewModel>` | Lista de la izquierda. Patrones primero y luego auxiliares; agrupar por `Group` («Patrones», «Instrumentos auxiliares»). En `ListBox` con `CollectionViewSource` usar `IsSynchronizedWithCurrentItem="False"`. |
| `SelectedInstrument` | `InstrumentListItemViewModel?` (TwoWay) | Selección. Si hay cambios sin guardar, el ViewModel pregunta; si el usuario sigue editando, la selección vuelve sola a la anterior. Es `null` mientras se crea un instrumento nuevo. |
| `Editor` | `InstrumentEditorViewModel?` | Copia de trabajo. Mostrar con `ContentControl` + `DataTemplate` por tipo: `StandardEditorViewModel` (patrón) o `AuxiliaryEditorViewModel` (auxiliar). `null` = nada elegido. |
| `HasEditor` | `bool` | Mostrar el editor o el estado vacío («Elige un instrumento de la lista o crea uno nuevo.»). |
| `HasUnsavedChanges` | `bool` | Indicador de «cambios sin guardar» (p. ej. punto junto al título o texto en la barra inferior). |
| `IsBusy` | `bool` | Cargando o guardando: barra de progreso indeterminada; los comandos se desactivan solos. |
| `StatusText` | `string?` | Resultado de la última acción («Guardado. Se registraron 3 cambios en la auditoría…», «Cambios descartados.»). `AutomationProperties.LiveSetting="Polite"`. |
| `ValidationProblems` | `ObservableCollection<string>` | Por qué no se guardó (mensajes completos, con instrumento y campo). Lista con `Style.ErrorList`. |
| `HasValidationProblems` | `bool` | Mostrar u ocultar la lista anterior. |
| `ValidityWarningText` | `string?` | Avisos de la cabecera en una línea: primero el aviso corto de archivo no válido o corregido («instrumentos.json no es válido: se usa la biblioteca de fábrica.») y después «Certificados vencidos: 1. Vencen en menos de 30 días: 0.»; `null` si no hay nada que avisar. |
| `LibraryWarningText` | `string?` | Aviso completo si `instrumentos.json` no era válido (se usa la biblioteca de fábrica; nombre de la copia de cuarentena) o se corrigieron datos dañados al leerlo; `null` si no. Al cargar ya se muestra en un mensaje modal (una vez por aviso); el diseñador puede además mostrarlo en un `Style.Callout.Warning`/`Danger` persistente. |
| `HasLibraryWarning` | `bool` | Mostrar u ocultar el aviso anterior. |
| `IsUsingDefaultsBecauseInvalid` | `bool` | `true` si lo que se ve es la biblioteca de fábrica porque el archivo no era válido (sugerencia: aviso en rojo, ISA-101). |

### Comandos
| Comando | Activo cuando | Qué hace |
|---|---|---|
| `LoadCommand` (async) | siempre | Lee la biblioteca y selecciona el primero (o el que estaba elegido). |
| `SaveCommand` (async) | hay cambios y no está ocupado | Valida la copia; si no hay cambios reales dice «No había cambios que guardar» sin pedir nada; si los hay, abre la **firma electrónica** (§8) con un resumen de los cambios y, firmada, guarda toda la biblioteca (con copia de respaldo), audita, avisa al asistente y recarga. Si no es válida, rellena `ValidationProblems` y muestra un aviso. Si se cancela la firma, no guarda y lo dice en `StatusText`. |
| `DiscardCommand` | hay cambios y no está ocupado | Pide confirmación (botón peligroso) y vuelve a los valores guardados; si el instrumento era nuevo, lo quita. |
| `AddStandardCommand` / `AddAuxiliaryCommand` | biblioteca cargada y no ocupado | Editor nuevo vacío (fecha = hoy, vigencia 1 año; patrón con b0..b3 = 1, 0, 0, 0). Pregunta antes si hay cambios pendientes. |
| `DeleteInstrumentCommand` (async) | hay editor y no está ocupado | Pide confirmación y firma, y guarda la biblioteca sin ese instrumento (se audita). Si el cálculo lo necesita (sensor predeterminado) el guardado se rechaza con el motivo. |
| `RestoreBackupCommand` (async) | no está ocupado | «Restaurar copia anterior»: si hay cambios sin guardar pregunta antes; abre el diálogo de copias (§9) y, si se restauró una, recarga y lo dice en `StatusText`. Botón en la barra de acciones inferior (`RestoreBackupButton`). |
| `CloseCommand` | siempre | Cierra la ventana (con la confirmación de cambios sin guardar). |

### `InstrumentListItemViewModel` (fila de la lista, solo lectura)
`Kind` (`Standard`/`Auxiliary`), `Code`, `Description`, `Group`, `ValidityStatus` (`Valid`, `ExpiresSoon`, `Expired`),
`ValidityText` («Vigente hasta 20/04/2027», «Vence en 12 días (24/11/2026)», «Vencido desde 04/07/2026»).
Color sugerido del indicador: verde / ámbar / rojo (ISA-101: color solo para el estado).

## 3. Editor común (`InstrumentEditorViewModel`)

| Propiedad | Tipo | Control sugerido |
|---|---|---|
| `Title` | `string` | Título del panel («Patrón FL PR 02», «Nuevo patrón»). |
| `KindText` | `string` | «Patrón» / «Instrumento auxiliar». |
| `IsNew` | `bool` | Etiqueta «sin guardar». |
| `Code`, `Description`, `Brand`, `Model`, `SerialNumber`, `Certificate`, `Origin`, `Unit` | `string` | `TextBox` (`UpdateSourceTrigger=PropertyChanged`). |
| `CalibrationDate` | `DateTime?` | `DatePicker`. |
| `ValidityYearsText` | `string` | `TextBox`; borde rojo con `ValidityYearsInvalid`. |
| `ResolutionText` | `string` | `TextBox`; borde rojo con `ResolutionInvalid`. |
| `Validity`, `ValidityStatus`, `ValidityText` | vigencia calculada al vuelo | Indicador de color + texto. Si falta la fecha: «Escribe la fecha de calibración y la vigencia.». |
| `IsDirty` | `bool` | Cambios sin guardar de este instrumento. |

Números: se aceptan coma o punto decimal, signo y notación científica (`-4,85E-07`), sin separador de miles. Se muestran
con todas sus cifras («R»), así que los cuadros de coeficientes deben ser anchos o permitir desplazamiento horizontal.

### Puntos (común a patrón y auxiliar, `CertificateEditorViewModel<TPoint>`)
| Miembro | Uso |
|---|---|
| `Points` | `ObservableCollection` de filas editables (DataGrid con `TextBox` por celda, `UpdateSourceTrigger=LostFocus`, `CanUserAddRows=False`). |
| `SelectedPoint` | Fila elegida (TwoWay con `DataGrid.SelectedItem`). |
| `PointsSummary` | «8 puntos». |
| `AddPointCommand` | Añade una fila vacía al final y la selecciona. |
| `DuplicatePointCommand` | Copia la fila elegida justo debajo (activo con fila elegida). |
| `DeletePointCommand` | Quita la fila elegida y selecciona la vecina (activo con fila elegida). |

Al guardar, los puntos se ordenan por caudal (patrones) o por indicación (auxiliares).

## 4. Patrón (`StandardEditorViewModel`)

| Miembro | Uso |
|---|---|
| `IsMass` | `CheckBox` «Patrón másico (masa–volumen: aplica 1000/ρ)». |
| `FlowSourceOptions` + `SelectedFlowSource` | `ComboBox` «MFp(Q) se evalúa con»: caudal del patrón (por defecto) o del IBP. |
| `FlowUnitHint` | Texto bajo la tabla de puntos: en qué unidades escribir el caudal. |
| `B0Text`..`B3Text` | Coeficientes de MFp(Q) = b0 + b1·Q + b2·Q² + b3·Q³; borde rojo con `B0Invalid`..`B3Invalid`. |
| `MeterFactorUncertaintyText` | U (k = 2) del MF del patrón. |
| `DensityUncertaintyText` | U (k = 2) de la densidad [kg/m³] (0 si es volumétrico). |
| `Points` (`StandardPointViewModel`) | Columnas `FlowText` (caudal), `MeterFactorText` (MF), `UncertaintyText` (U, opcional); bordes rojos con `FlowInvalid`, `MeterFactorInvalid`, `UncertaintyInvalid`. |
| `FitPolynomialCommand` | «Ajustar polinomio desde puntos». Si hay errores o menos de 4 caudales distintos, lo explica en `FitErrorText`. |
| `FitErrorText` | Texto en rojo junto a la tabla (o `null`). |
| `FitPreview` (`PolynomialFitPreview?`) / `HasFitPreview` | Tarjeta «Ajuste calculado (sin aplicar)». Se borra sola si cambian los puntos. |
| `ApplyFitCommand` | «Aplicar coeficientes»: pide confirmación y copia b0..b3 (no guarda; luego «Guardar»). |
| `DiscardFitCommand` | «Descartar ajuste». |

`PolynomialFitPreview`: `Coefficients` (lista de `FitCoefficient { Name, Value, Text }` → b0..b3), `Residuals` (lista de
`PolynomialFitResidual { X, Y, Fitted, Residual }`: caudal, MF del certificado, MF del polinomio, diferencia),
`RSquaredText`, `ResidualStandardDeviationText` (con 4 puntos explica que no hay grados de libertad),
`MaxAbsoluteResidual`, `Summary` (una línea). Idea para el diseñador: gráfica de residuales frente a Q (sin paquetes
nuevos: `Polyline`/`ItemsControl`), y resaltar el residual máximo.

## 5. Auxiliar (`AuxiliaryEditorViewModel`)

| Miembro | Uso |
|---|---|
| `Points` (`AuxiliaryPointViewModel`) | Columnas `IndicationText`, `CorrectionText`, `UncertaintyText`; bordes rojos con `IndicationInvalid`, `CorrectionInvalid`, `UncertaintyInvalid`. |
| `CorrectionLineText` | «Lectura corregida = 0,99876·x + 0,0123» (recta que usa el motor; se recalcula al editar) o qué falta. |
| `UncertaintyLineText` | Recta de la incertidumbre frente a la lectura (vacío si faltan puntos). |

## 6. Mensajes que puede ver el usuario

| Situación | Título | Botones |
|---|---|---|
| Cambiar de instrumento / nuevo con cambios pendientes | «Cambios sin guardar» | «Descartar cambios» (peligro) / «Seguir editando» |
| Cerrar con cambios pendientes | «Cambios sin guardar» | «Cerrar sin guardar» (peligro) / «Seguir editando» |
| Descartar | «Descartar cambios» | «Descartar» (peligro) / «Seguir editando» |
| Eliminar instrumento | «Eliminar instrumento» | «Eliminar» (peligro) / «Cancelar» |
| Aplicar ajuste | «Aplicar el polinomio ajustado» (muestra b0..b3, R², s) | «Aplicar coeficientes» / «Cancelar» |
| Datos no válidos | «Revisa los datos» (lista de problemas) | Aceptar |
| Error de disco | «No se pudo guardar» («Los datos anteriores siguen intactos…»; si no se pudo hacer la copia de respaldo, lo dice) | Aceptar |
| Fallo de la auditoría | «No se pudo guardar» («No se pudo registrar el cambio en la auditoría, así que no se guardó…») | Aceptar |
| Archivo no válido al abrir | «La biblioteca de instrumentos no es válida» (texto de `LibraryWarningText`) | Aceptar |
| Datos corregidos al abrir | «Se corrigieron datos de la biblioteca» (texto de `LibraryWarningText`) | Aceptar |
| Firma electrónica | diálogo propio, §8 | «Firmar y guardar» / «Cancelar» |
| Restaurar copia | «Restaurar copia anterior» (fecha de la copia y número de cambios) | «Restaurar» (peligro) / «Cancelar» |
| Sesión terminada | «No se pudo guardar» («Tu sesión ha terminado…») | Aceptar |

Ejemplos de problemas de validación: «Patrón «FL PR 02»: la fecha de calibración no puede ser posterior a hoy.»,
«El código «FL PR 03» está repetido: cada patrón debe tener un código distinto.», «Punto 3: escribe el MF (un número mayor
que cero, p. ej. 0,9995).», «El instrumento «FL EA 01» (temperatura del patrón) lo usa el cálculo y no está en la
biblioteca: no lo borres ni le cambies el código.».

## 7. AutomationId usados en la vista mínima (mantenerlos)
`InstrumentList`, `InstrumentCode`, `FitPolynomialButton`, `ApplyFitButton`, `SaveInstrumentButton`,
`SidebarInstrumentLibraryButton` (panel), `RestoreBackupButton` (nuevo, barra inferior).

## 8. Diálogo «Firma electrónica» (`Views/Dialogs/SignatureDialog.xaml`)

> Vista funcional mínima del programador; el diseñador la puede rehacer entera respetando estos enlaces. Sin lógica en el
> code-behind. Se abre con `IWindowService.ShowSignatureDialog(meaning, description)` desde «Guardar», «Eliminar
> instrumento» y «Restaurar copia» (modal sobre la ventana activa).

- Clase: `ElectronicaLab.Desktop.Views.Dialogs.SignatureDialog` (`Style.Window.Dialog`, `SizeToContent="Height"`, ancho 520).
- `DataContext`: `ElectronicaLab.Desktop.ViewModels.SignatureViewModel` (lo asigna `WindowService`).
- Foco inicial en el `PasswordBox` (`SignaturePasswordBox`). Enter = firmar (`IsDefault`), Esc = cancelar (`IsCancel`).
- **La contraseña NO se enlaza a ninguna propiedad**: el `PasswordBox` llega a `SignCommand` como `CommandParameter`
  mediante `SecretInputsConverter` (`MultiBinding` con un solo `Binding ElementName=SignaturePasswordBox`). El ViewModel la
  lee al ejecutar y borra el campo después de cada intento.

| Miembro | Tipo | Uso |
|---|---|---|
| `Meaning` | `string` | Qué se firma («Guardar la biblioteca de instrumentos», «Restaurar una copia de la biblioteca de instrumentos»). Subtítulo. |
| `Description` | `string?` | Resumen de lo que se firma, varias líneas («Se guardarán 3 cambios:» + hasta 3 viñetas + «… y N más»). |
| `UserName` | `string` | Usuario de la sesión, que es quien firma («Firma como **ana**»). |
| `Reason` | `string` (TwoWay, `PropertyChanged`) | «Motivo del cambio (opcional)», p. ej. «renovación del certificado N.º LP-CI-FL-0008-2026». Queda en la auditoría. |
| `ReasonMaxLength` | `int` (estático) | Para `TextBox.MaxLength`: `{x:Static vm:SignatureViewModel.ReasonMaxLength}` (160). |
| `ReasonLengthText` | `string` | Contador «12/160». |
| `IsReasonTooLong` | `bool` | Borde rojo del motivo (no debería ocurrir con `MaxLength`). |
| `ErrorMessage` | `string?` | Por qué no se firmó (contraseña incorrecta, cuenta bloqueada, sesión terminada). `Style.Callout.Danger`, `LiveSetting="Assertive"`. |
| `IsBusy` | `bool` | Comprobando la contraseña (PBKDF2 tarda): barra indeterminada. |
| `IsLockedOut` | `bool` | La cuenta quedó bloqueada o la sesión terminó: desactivar el `PasswordBox`; solo queda «Cancelar». |
| `SignCommand` (async, parámetro `[contraseña]`) | activo si no ocupado ni bloqueado | Comprueba la contraseña; si es correcta cierra el diálogo con la firma; si no, muestra `ErrorMessage` y deja el diálogo abierto. |
| `CancelCommand` | siempre | Cierra sin firmar (no se guarda nada). |

Mensajes que puede ver el usuario: «La contraseña no es correcta. No se guardó nada; vuelve a escribirla.», «Escribe tu
contraseña para firmar.», «Demasiados intentos con una contraseña incorrecta. Por seguridad se cerró la sesión y no se
guardó nada; espera unos minutos y vuelve a entrar.», «Tu sesión ha terminado. Vuelve a iniciar sesión; no se guardó
nada.», «El motivo admite como máximo 160 caracteres; acórtalo.».

AutomationId: `SignaturePasswordBox`, `SignatureReason`, `SignatureSignButton`, `SignatureCancelButton`, `SignatureError`,
`SignatureMeaning`, `SignatureDescription`. Ideas para el diseñador: icono de escudo/firma, texto legal breve («Tu firma
equivale a tu firma manuscrita para este cambio»), el botón primario con el verbo concreto («Firmar y guardar» /
«Firmar y restaurar» según `Meaning`).

## 9. Diálogo «Restaurar copia anterior» (`Views/Dialogs/RestoreLibraryBackupDialog.xaml`)

> Vista funcional mínima del programador; se puede rehacer entera respetando estos enlaces. Se abre con
> `IWindowService.ShowRestoreLibraryBackupDialog()` desde `InstrumentLibraryViewModel.RestoreBackupCommand`.

- Clase: `ElectronicaLab.Desktop.Views.Dialogs.RestoreLibraryBackupDialog` (`Style.Window.Dialog`, 820×560, mínimo 640×420).
- `DataContext`: `ElectronicaLab.Desktop.ViewModels.Instruments.RestoreLibraryBackupViewModel`.
- Al cargar: `behaviors:ViewEvents.LoadedCommand="{Binding LoadCommand}"` (lee la lista y elige la más reciente).

| Miembro | Tipo | Uso |
|---|---|---|
| `Backups` | `ObservableCollection<LibraryBackupItemViewModel>` | Copias, de la más reciente a la más antigua (máx. 10). |
| `SelectedBackup` | `LibraryBackupItemViewModel?` (TwoWay) | Copia elegida; al cambiar se calcula su vista previa. |
| `IsEmpty` | `bool` | Estado vacío: «Todavía no hay copias de respaldo: se crean al guardar la biblioteca.» |
| `PreviewSummary` | `string?` | «Restaurar esta copia supone 5 cambios:», «Esta copia es igual a la biblioteca actual…» o «Esta copia no se puede restaurar.». `LiveSetting="Polite"`. |
| `PreviewChanges` | `ObservableCollection<string>` | Cambios resumidos, uno por línea (máx. 40 + «… y N cambio(s) más»), p. ej. «Patrón «FL PR 02» · U MF: 0.0007 → 0.0006955», «Patrón «FL PT 09»: se añade (…)», «Instrumento «FL EA 01» · Punto x=13.96: c=0.04; U=0.04 → (se quita)». Valores en formato invariante (punto decimal), como en la auditoría. |
| `PreviewProblems` / `HasPreviewProblems` | `ObservableCollection<string>` / `bool` | Por qué no se puede restaurar (copia dañada, datos que hoy no son válidos). `Style.ErrorList`. |
| `HasPreview` | `bool` | Hay vista previa calculada. |
| `IsBusy` | `bool` | Leyendo, comparando o restaurando. |
| `StatusText` | `string?` | «Restauración cancelada: no se firmó.», «La biblioteca ya es igual a esta copia…». |
| `RestoreCommand` (async) | hay copia con vista previa restaurable y no ocupado | Pide confirmación (botón peligroso «Restaurar»), después la firma (§8) y restaura. Si sale bien cierra el diálogo con `true`. |
| `CloseCommand` | siempre | Cierra sin restaurar. |
| `LoadPreviewCommand` | (interno) | Lo ejecuta el ViewModel al cambiar `SelectedBackup`; no hace falta enlazarlo. |

`LibraryBackupItemViewModel` (fila, solo lectura): `CreatedText` («23/11/2026 10:15:02», hora local), `ReplacedByText`
(«Sustituida al guardar «ana»» o «Usuario desconocido»), `SizeText` («20,0 KB»), `ToString()` (texto completo para
lectores de pantalla), `Backup` (dato para el servicio).

AutomationId: `BackupList`, `RestorePreviewSummary`, `RestorePreviewChanges`, `RestoreBackupConfirmButton`, `RestoreStatus`.
Ideas para el diseñador: lista tipo línea de tiempo (la más reciente arriba, con «hace 2 h»), resaltar en ámbar las
líneas que cambian coeficientes o incertidumbres (afectan al resultado de la calibración), y explicar en una línea que
restaurar también guarda una copia de la biblioteca actual (se puede volver atrás).
