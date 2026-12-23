# Informe de QA: Iteración 1 (primer arranque → Login → Carga → Panel de medición)

**Fecha:** 2026-11-06 · **Alcance:** solución completa `ElectronicaLab.sln` (Domain, Application, Infrastructure, Desktop, Tests), con foco en autenticación, restablecimiento, secretos, auditoría, logging y panel de medición · **Commit:** sin git (la carpeta no es un repositorio)

## Veredicto

⚠️ **Apto con reservas.** No hay hallazgos críticos y la base de seguridad es sólida: PBKDF2 600 000, comparaciones en tiempo constante, mensajes sin enumeración, códigos HMAC de un solo uso, nada sensible en los logs y el remitente DEBUG excluido de Release. Hay dos problemas altos que conviene corregir antes de usar la app en calibraciones reales:
- un factor K escrito con punto (`100.5`) se guarda como `1005` sin ningún aviso;
- en el PC compartido (supuesto S1), un Operador puede hacerse Administrador editando la BD o `smtp.json`.

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 2 | 7 | 9 | 4 |

## Verificación ejecutada

- `dotnet build -c Debug` y `-c Release`: ✔ 0 advertencias, 0 errores (`TreatWarningsAsErrors` + `AnalysisLevel latest-recommended` + `Nullable` activos).
- `dotnet test` (Debug y Release): ✔ **259 pasan / 8 omitidas / 267 en total**. Antes de esta revisión había 167 pruebas; se añaden 100 (92 pasan y 8 quedan omitidas con `Skip = "BUG-xx"` porque prueban fallos reales). Se ejecutó 3 veces sin resultados intermitentes.
- Cobertura (coverlet, Debug):

  | Proyecto | Líneas | Ramas |
  |---|---|---|
  | Domain | 98,0 % | 100 % |
  | Application | 78,8 % | 74,4 % |
  | Infrastructure | 62,9 % | 61,2 % |
  | Desktop | 16,4 % | 12,8 % |

  Application queda justo por debajo del objetivo del 80 %.
- `dotnet list package --vulnerable --include-transitive`: **ninguno**. `--deprecated`: solo `xunit 2.9.3` (Legacy, alternativa `xunit.v3`).
- Remitente DEBUG: el `ElectronicaLab.Infrastructure.dll` de Release no contiene el texto `DevelopmentFileEmailSender` (búsqueda en el binario: 0 coincidencias; en Debug, 2). La prueba `EmailSender_RegisteredImplementation_MatchesBuildConfiguration` lo comprueba en ambas configuraciones.
- Enumeración por tiempo, medida con los servicios reales, PBKDF2 600 000 y 15 muestras alternas:
  - usuario existente con contraseña mala: mediana **315 ms**;
  - usuario inexistente: mediana **325 ms**;
  - no hay diferencia aprovechable (el ruido es mayor que la diferencia).
- **Ejecución real en Debug** con `Storage__DataDirectory=%TEMP%\ElectronicaLab-QA-677e5b89` (nunca en `%LOCALAPPDATA%\ElectronicaLab`) y UI Automation (UIA3 desde PowerShell). Flujo recorrido:
  1. Primer arranque: validaciones con campos vacíos y con contraseña común, y creación del administrador.
  2. Códigos de recuperación.
  3. Login: fallos, bloqueo de un nombre inexistente y acceso con mayúsculas y espacios.
  4. Carga.
  5. Panel: factores K, Iniciar/Parar, y cerrar sesión durante la medición con su confirmación.
  6. Restablecimiento por correo con el `.eml` de `dev-mail`.
  7. Cierre ordenado.

  En el log no aparece ni la contraseña ni el código de 8 dígitos. Hubo un único `[ERR]` (ver QA-008). La app se cerró y la carpeta temporal se borró.
- **No verificado:**
  - La sesión de Windows estaba bloqueada durante la prueba de UI. Por eso `SendKeys` y el portapapeles dieron "Access is denied", y no se pudo comprobar visualmente el foco, el orden de tabulación ni el escalado al 125/150 %. Esa parte se revisó en XAML y en las capturas.
  - El cierre por inactividad de 15 min no se esperó en vivo; está cubierto por pruebas con reloj falso.
  - No se probó SMTP real.

---

## Hallazgos (de más a menos grave)

### QA-001 🟠 Alto · Seguridad · Un Operador con la misma cuenta de Windows puede hacerse Administrador manipulando los archivos locales

- **Dónde:**
  - `src/ElectronicaLab.Application/Accounts/FirstRunSetupService.cs:61` (el asistente se reabre si no hay ningún admin **activo**);
  - `src/ElectronicaLab.Infrastructure/Email/SmtpSettingsStore.cs:60` (`smtp.json` se lee sin comprobar su integridad);
  - tabla `Users` sin protección (columnas `Role`, `IsActive`, `PasswordHash`);
  - `docs/arquitectura.md` §7, supuesto S1 ("una cuenta de Windows por laboratorio").
- **Qué pasa:** según S1, operadores y administradores usan **la misma cuenta de Windows**. DPAPI `CurrentUser` y los permisos de `%LOCALAPPDATA%` no separan a los usuarios de la app entre sí. Cualquiera que use el PC puede:
  1. abrir `electronicalab.db` con un editor de SQLite y cambiar su `Role` a `1` (Administrador), o poner `IsActive=0` al admin para que en el siguiente arranque aparezca el asistente y crear un admin propio;
  2. editar `smtp.json` para que `Host` apunte a un servidor suyo con certificado válido (p. ej. Let's Encrypt). El siguiente "¿Olvidaste tu contraseña?" del admin envía allí el código de 8 dígitos **y** la contraseña de aplicación SMTP durante `AUTH`, y con ese código se restablece la contraseña del admin;
  3. borrar la carpeta de datos y empezar de cero.
- **Cómo reproducirlo:**
  - Pruebas `IsSetupRequired_AdministratorDisabledDirectlyInDatabase_DoesNotReopenSetup` (BUG-05) y `SmtpSettingsStore_HostEditedOutsideTheApp_IsRejected` (BUG-06) en `tests/ElectronicaLab.Tests/Qa/StorageAndIntegrityTests.cs`. Ambas fallan si se les quita el `Skip`.
  - Manualmente: cerrar la app, ejecutar `UPDATE Users SET IsActive=0` y volver a abrirla.
- **Impacto:** el control de roles (ADR 0002: "comprobación en los servicios") se salta desde fuera de la app; cae la cuenta de administrador y se puede robar el secreto SMTP. ADR 0006 ya reconoce el límite ("no protege contra alguien con la misma sesión de Windows"), pero no lo relaciona con S1, donde **todos** los usuarios comparten esa sesión.
- **Recomendación:**
  - (a) Decisión de producto: una cuenta de Windows por persona, o mover los datos a `ProgramData` con ACL e instalador (ADR nuevo, como prevé S1).
  - (b) Defensa en profundidad:
    - HMAC con la clave de instalación sobre `smtp.json` y sobre las columnas de seguridad de `Users` (`Role|IsActive|PasswordHash|MustChangePassword|SecurityStamp`); si no coincide, rechazar el dato y auditar `IntegrityCheckFailed`;
    - `IsSetupRequiredAsync` solo debe devolver `true` si **no existe ningún usuario** y no hay claves en `secrets\`. Si hay claves pero no hay admin, mostrar "instalación dañada" en lugar del asistente.
  - Deben quedar documentadas las limitaciones que siguen después: con DPAPI y las fuentes de la app, alguien decidido aún puede recalcular el HMAC.
- **Responsable:** csharp-wpf-developer (+ decisión del usuario sobre S1) · **Referencia:** CWE-284, CWE-345, OWASP ASVS V1.4 / V4.1.

### QA-002 🟠 Alto · Funcional/Metrología · Escribir el factor K con punto (`100.5`) guarda K = 1005 sin avisar

- **Dónde:** `src/ElectronicaLab.Desktop/Views/MeasurementPanelWindow.xaml:401` y `:407` (`Text="{Binding ReferenceKFactor, UpdateSourceTrigger=LostFocus}"` sobre `double`, con cultura `es-BO`); `src/ElectronicaLab.Desktop/ViewModels/MeasurementPanelViewModel.cs:295` muestra "Factores K aplicados".
- **Qué pasa:** en `es-BO` el punto es separador de miles. El conversor de WPF interpreta `100.5` como `1005` **sin error de validación**, y "Aplicar factores K" lo aplica. Medido en la app real: K patrón `100` → escribir `100.5` → al salir del campo muestra `1005` → mensaje "Factores K aplicados". El log registra `Factores K actualizados: patrón 1005 pulsos/L`.
- **Cómo reproducirlo:**
  - Prueba `KFactorBox_EsBoDecimalPoint_IsNotSilentlyReadAsThousands` (BUG-04) en `Qa/MeasurementEdgeCaseTests.cs`. Sin `Skip` falla con `Actual: 1005`.
  - Comprobación aparte con el mismo conversor: `1.000,5` → 1000,5 y `1e3` → 1000. Todo eso se acepta.
- **Impacto:** el volumen y el caudal del patrón quedan 10 veces más bajos y el error del IBP se dispara. Es justo la cifra que se certifica. Mucha gente escribe el decimal con punto (teclado numérico, costumbre de LabVIEW).
- **Recomendación:**
  - Usar en el ViewModel una propiedad de texto `ReferenceKFactorText` y analizarla con `NumberStyles.Float` (sin `AllowThousands`), aceptando tanto `,` como `.` como decimal y rechazando separadores de grupo;
  - mostrar el error junto al campo (`INotifyDataErrorInfo`) y deshabilitar "Aplicar" mientras haya error;
  - en la confirmación, mostrar los valores aplicados ("K patrón = 100,500 pulsos/L").
- **Responsable:** csharp-wpf-developer (análisis y validación) · csharp-wpf-ui-designer (mensaje de error y formato del campo).

### QA-003 🟡 Medio · Seguridad · Borrar las últimas entradas de la auditoría no se detecta

- **Dónde:** `src/ElectronicaLab.Infrastructure/Auditing/HmacAuditLog.cs:159`: cuando no quedan entradas devuelve `IsIntact = true`, y no se compara con ningún ancla externa.
- **Qué pasa:** la cadena HMAC detecta ediciones y borrados intermedios, pero no el **truncado** (borrar las N últimas filas, o todas). El resultado sigue siendo una cadena válida.
- **Cómo reproducirlo:** prueba `VerifyChain_LastEntriesDeleted_DetectsTampering` (BUG-02) en `Qa/StorageAndIntegrityTests.cs`.
- **Impacto:** quien quiera ocultar lo que hizo (un `PasswordResetCompleted`, varios `LoginFailed`) borra el final del registro sin dejar rastro. ADR 0006 promete "detecta borrado/edición".
- **Recomendación:** guardar fuera de la BD un ancla `(últimoId, últimoHash, contador)` firmada (archivo DPAPI en `secrets\audit-anchor.bin`) y actualizarla en cada `WriteAsync`. `VerifyChainAsync` debe exigir que la última entrada coincida con el ancla.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-117/CWE-345, ASVS V7.3.

### QA-004 🟡 Medio · Seguridad · Cambiar la contraseña y regenerar códigos permite probar contraseñas sin límite y sin auditoría

- **Dónde:** `src/ElectronicaLab.Application/Accounts/AccountService.cs:76-80` (`ChangePasswordAsync`) y `:121-125` (`RegenerateRecoveryCodesAsync`).
- **Qué pasa:** con una sesión abierta (un PC desatendido; la sesión dura 15 min y no se cierra mientras se mide), se puede probar "contraseña actual" una y otra vez. No cuenta para el bloqueo, no se audita y no hay espera entre intentos.
- **Cómo reproducirlo:** prueba `ChangePassword_ManyWrongCurrentPasswords_IsThrottledLikeLogin` (BUG-01) en `Qa/AuthenticationHardeningTests.cs`. Tras 10 fallos, el acierto funciona.
- **Impacto:** quien encuentre la sesión abierta puede averiguar la contraseña (y reutilizarla en otros sistemas) o regenerar los códigos de recuperación de la víctima.
- **Recomendación:** reutilizar `LockoutPolicy` sobre la cuenta (los mismos `FailedLoginCount`/`LockoutEndUtc`). Al bloquear, cerrar la sesión con `SessionEndReason.SecurityChange`. Auditar `LoginFailed` con `Detail: "motivo=reautenticacion"`.
- **Responsable:** csharp-wpf-developer · **Referencia:** ASVS 2.2.1, CWE-307.

### QA-005 🟡 Medio · Seguridad/Integridad · Cualquier Operador cambia los factores K, sin auditoría

- **Dónde:**
  - `src/ElectronicaLab.Desktop/ViewModels/MeasurementPanelViewModel.cs:351` (`CanApplyKFactors` solo mira si está midiendo);
  - `src/ElectronicaLab.Application/Measurement/MeasurementSession.cs:109` (`SetFactors` sin comprobar el rol);
  - `MeasurementPanelWindow.xaml:401-415` (los campos no dependen de `IsAdministrator`);
  - no existe `AuditEventType` para cambios de calibración.
- **Qué pasa:** un Operador puede cambiar la constante del patrón o del IBP y el único registro es una línea `[INF]` del log técnico, que se borra a los 30 días.
- **Cómo reproducirlo:** prueba `ApplyKFactors_AsOperator_IsNotAllowed` (BUG-03) en `Qa/AuthorizationTests.cs`. En la ejecución real, el cambio a 1005 no aparece en `AuditEntries` (entradas 1 a 14 revisadas).
- **Impacto:** se pueden alterar resultados de calibración sin trazabilidad (ISO/IEC 17025 exige registro de cambios).
- **Recomendación:** decidir quién puede cambiar K (sugerencia: solo el Administrador, o el Operador con confirmación y motivo). Comprobar el rol en el servicio (un `ICalibrationService` en Application que llame a `MeasurementSession`), auditar `CalibrationFactorsChanged` con los valores anterior y nuevo, y en la vista deshabilitar los campos según la regla.
- **Responsable:** csharp-wpf-developer (servicio y auditoría) · csharp-wpf-ui-designer (estado de los campos) · decisión del usuario sobre la regla.

### QA-006 🟡 Medio · Seguridad · Los parámetros de seguridad se pueden sobrescribir con argumentos o variables de entorno en Release

- **Dónde:** `src/ElectronicaLab.Desktop/App.xaml.cs:127` (`Args = args` en `Host.CreateApplicationBuilder`, que además añade variables de entorno sin prefijo); `src/ElectronicaLab.Application/Options/ApplicationOptions.cs:43` (`SessionIdleTimeoutMinutes` admite `0`), `:31` y `:39`.
- **Qué pasa:** en Release, quien lance la app así la debilita para esa ejecución:
  - `ElectronicaLab.exe --Security:SessionIdleTimeoutMinutes=0` desactiva el cierre por inactividad;
  - `--Security:MaxFailedLoginAttempts=20 --Security:LockoutMaxMinutes=1` relaja el bloqueo;
  - `Storage__DataDirectory=C:\vacia` arranca una instalación nueva con su propio administrador (útil, por ejemplo, para cambiar K o "medir" como admin).
- **Cómo reproducirlo:** el propio encargo de QA usó `$env:Storage__DataDirectory`. Cualquier clave de `appsettings.json` se puede sobrescribir igual.
- **Impacto:** las protecciones del ADR 0002/0003 dependen de cómo se lanza el ejecutable.
- **Recomendación:** en Release, no pasar `args` y quitar el proveedor de variables de entorno, o limitarlo a un prefijo `ELECTRONICALAB_` solo para `Storage`. Fijar mínimos en el código: `SessionIdleTimeoutMinutes` ≥ 1 en Release, `MaxFailedLoginAttempts` ≤ 10 y `LockoutMaxMinutes` ≥ 15. Registrar en el log un aviso cuando la carpeta de datos no sea la predeterminada.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-15.

### QA-007 🟡 Medio · Metrología · Factores K de 100 provisionales y no persistidos (pendiente conocido)

- **Dónde:** `src/ElectronicaLab.Desktop/appsettings.json:28-29`; `ApplicationOptions.cs:94` y `:98`; `src/ElectronicaLab.Application/Startup/Tasks/LoadMeasurementSettingsStartupTask.cs:19` (`_applied` solo vive en memoria).
- **Qué pasa:** el valor 100 pulsos/L es un marcador (supuesto S3). Los K aplicados en el panel se conservan al cerrar y abrir sesión, pero **se pierden al reiniciar la app**, que vuelve a 100 sin aviso.
- **Impacto:** si alguien olvida volver a aplicarlos tras reiniciar, mide con un K incorrecto.
- **Recomendación:** pedir al usuario los K reales del patrón y del IBP. Guardarlos en la BD (con auditoría, ver QA-005) o en un archivo protegido, mostrar en el panel cuándo y quién los cambió, y avisar si siguen en el valor de fábrica.
- **Responsable:** csharp-wpf-developer · usuario (valores reales).

### QA-008 🟡 Medio · Robustez/UX · Copiar los códigos de recuperación falla con un error genérico y la promesa de borrar el portapapeles no siempre se cumple

- **Dónde:** `src/ElectronicaLab.Desktop/Services/WpfUiServices.cs:59` (`Clipboard.SetText` sin `try/catch`); `src/ElectronicaLab.Desktop/ViewModels/RecoveryCodesViewModel.cs:80` y `:108`; `src/ElectronicaLab.Desktop/Services/WindowService.cs:126`.
- **Qué pasa:**
  1. Si el portapapeles está ocupado o no disponible, `Clipboard.SetText` lanza `COMException 0x800401D0`. Ocurrió en la ejecución real (`[ERR] Error no controlado en la interfaz. Código F2E0A534`) y el usuario solo ve "Ocurrió un problema inesperado", sin saber que los códigos **no** se copiaron. En RDP o con gestores de portapapeles es frecuente.
  2. El mensaje dice "al cerrar se borrarán del portapapeles", pero solo se borran con el botón "Cerrar". Si se cierra con la X (con o sin "Cerrar de todos modos"), siguen allí.
  3. El historial de Windows (Win+V) y la sincronización en la nube guardan una copia igualmente.
- **Impacto:** el primer administrador puede quedarse sin códigos creyendo que los tiene, y los códigos pueden quedar en el portapapeles o en la nube.
- **Recomendación:**
  - envolver `SetText` (y `ClearIfContains`) con reintentos breves y un mensaje claro ("No se pudo copiar. Usa Guardar o Imprimir.");
  - limpiar el portapapeles también en `Closing`;
  - excluir los datos del historial (formato `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory = 0`);
  - cambiar el texto a "intentaremos borrarlos del portapapeles al cerrar".
- **Responsable:** csharp-wpf-developer.

### QA-009 🟡 Medio · UX · Las confirmaciones destructivas se ejecutan con Enter y no usan estilo de peligro (pendiente conocido, ampliado)

- **Dónde:** `src/ElectronicaLab.Desktop/Views/Dialogs/MessageDialog.xaml:61` (el botón de aceptar es siempre `Style.Button.Primary` + `IsDefault="True"`); se usa en `WindowService.cs:134` ("Cerrar de todos modos"), `MeasurementPanelViewModel.cs:313` ("Detener y cerrar sesión") y `:273` ("Reiniciar").
- **Qué pasa:** la acción irreversible aparece con el estilo principal (azul y verde) y es la acción **por defecto**. Pulsar Enter por reflejo cierra sin guardar los códigos, detiene una medición o pone los contadores a cero. El `MessageDialog` tampoco define qué control recibe el foco al abrirse.
- **Impacto:** errores que no se pueden deshacer, justo en los pasos más delicados (heurística de Nielsen: prevención de errores).
- **Recomendación:** añadir a `IDialogService.Confirm` un parámetro `isDestructive`. En ese caso, el botón de aceptar usa `Style.Button.Danger` y el botón por defecto y con el foco inicial es "Volver"/"Seguir midiendo" (`IsDefault` en cancelar). Añadir `FocusManager.FocusedElement` al diálogo.
- **Responsable:** csharp-wpf-ui-designer (estilo y foco) · csharp-wpf-developer (parámetro en `IDialogService`).

### QA-010 🔵 Bajo · Datos · Presión ambiental simulada de 1013 hPa en un laboratorio en altura (pendiente conocido)

- **Dónde:** `src/ElectronicaLab.Infrastructure/Measurement/SimulatedAmbientConditionsProvider.cs:19` (`BasePressureHectopascal = 1013.25`).
- **Qué pasa:** el panel muestra "Presión atmosférica 1.013,2 hPa" con el rótulo "Laboratorio de flujo" y sin indicar que es simulada. En La Paz y El Alto la presión real ronda 650 hPa.
- **Impacto:** hoy es solo un dato simulado, pero confunde en demostraciones y capturas, y daría lecturas absurdas si algún cálculo futuro (densidad, corrección) lo usa.
- **Recomendación:** llevar los valores base a opciones (`SimulatedSource:BasePressureHectopascal = 650`). Mostrar "(simulado)" en la tarjeta ambiental mientras la fuente sea el simulador.
- **Responsable:** csharp-wpf-developer · csharp-wpf-ui-designer (rótulo "simulado").

### QA-011 🔵 Bajo · MVVM · `LoginViewModel` sin `VersionText` ni `IsLockedOut`; el XAML detecta el bloqueo buscando "Espera" (pendiente conocido)

- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/LoginViewModel.cs:54` (solo `CopyrightText`); `src/ElectronicaLab.Desktop/Views/LoginWindow.xaml:101` (`TextContainsConverter`, `ConverterParameter=Espera`).
- **Qué pasa:** el estilo ámbar con candado depende de que el mensaje contenga la palabra "Espera". Si alguien cambia el texto, la vista deja de distinguir un bloqueo de un error. Tampoco se muestra la versión en el Login (`LoadingViewModel` sí la tiene).
- **Recomendación:** añadir `IsLockedOut` (bool, se activa con `LoginStatus.TemporarilyLocked`) y `VersionText` desde `IAppInfo`. La vista debe usar `DataTrigger Binding="{Binding IsLockedOut}"`.
- **Responsable:** csharp-wpf-developer (propiedades) · csharp-wpf-ui-designer (trigger y versión visible).

### QA-012 🔵 Bajo · Seguridad · Tras reiniciar la app, el bloqueo distingue cuentas reales de nombres inexistentes

- **Dónde:** `src/ElectronicaLab.Application/Authentication/UnknownUserLockoutTracker.cs:15` (diccionario en memoria; el bloqueo de cuentas reales se guarda en la BD).
- **Qué pasa:** se bloquean "ana" (existe) y "fantasma" (no existe), se reinicia la app y se prueba de nuevo: "ana" responde "Espera N minutos" y "fantasma" responde "Usuario o contraseña incorrectos". Así se enumeran cuentas a costa de reiniciar la app.
- **Cómo reproducirlo:** prueba `Login_AfterAppRestart_LockedRealAndUnknownUsersAnswerTheSame` (BUG-07).
- **Impacto:** bajo (hay que estar en el PC y reiniciar la app; hay menos de 20 usuarios).
- **Recomendación:** guardar en la BD los intentos de nombres inexistentes como HMAC del nombre normalizado, con un límite y una caducidad. Otra opción es aceptar el riesgo y documentarlo en el ADR 0002.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-204.

### QA-013 🔵 Bajo · MVVM/UX · El primer arranque no expone un nivel numérico de fortaleza (pendiente conocido)

- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/FirstRunSetupViewModel.cs` (solo `PasswordStrengthText`); `src/ElectronicaLab.Desktop/Views/FirstRunSetupWindow.xaml:26`, `:34` y `:41` (las barras salen de `PasswordStrengthLevelConverter` aplicado **al texto**).
- **Qué pasa:** las 4 barras se deducen del texto en español. Cambiar la frase rompe el medidor. En la ejecución real, una frase de 29 caracteres mostró "Fortaleza: muy buena" (coherente).
- **Recomendación:** añadir `PasswordStrengthLevel` (0 = no válida … 3 = muy buena) al ViewModel y enlazar las barras a ese valor.
- **Responsable:** csharp-wpf-developer · csharp-wpf-ui-designer.

### QA-014 🔵 Bajo · Correo · Las plantillas HTML de `Infrastructure/Email/Templates/` no se usan (pendiente conocido)

- **Dónde:** `src/ElectronicaLab.Application/Email/SecurityEmailNotifier.cs:13`, `:49` y `:70` (HTML escrito en el código); `src/ElectronicaLab.Infrastructure/Email/Templates/codigo-restablecimiento.html` y `aviso-cambio-contrasena.html` no se incluyen como recurso ni se cargan.
- **Impacto:** los correos reales no tienen el diseño acordado y el trabajo del diseñador queda sin uso.
- **Recomendación:** añadir un puerto `IEmailTemplateRenderer` en Application e implementarlo en Infrastructure. Incluir las plantillas como `EmbeddedResource`, reemplazar los marcadores con `WebUtility.HtmlEncode` y mantener el texto plano como alternativa. Probar que no queda ningún marcador sin reemplazar ni ninguna URL remota.
- **Responsable:** csharp-wpf-developer.

### QA-015 🔵 Bajo · Robustez · Si `smtp.json` está bloqueado por otro proceso se lanza `IOException`

- **Dónde:** `src/ElectronicaLab.Infrastructure/Email/SmtpSettingsStore.cs:60` (`File.OpenRead`) y `:64` (solo captura `JsonException`).
- **Qué pasa:** si un antivirus, una copia de seguridad o un editor abierto bloquean el archivo, la excepción llega a `SmtpSettingsViewModel.LoadAsync` (`SmtpSettingsViewModel.cs:81`, sin `try/catch`) y termina en el mensaje genérico global.
- **Cómo reproducirlo:** prueba `SmtpSettingsStore_FileLockedByAnotherProcess_ReturnsNull` (BUG-08).
- **Recomendación:** capturar también `IOException` y `UnauthorizedAccessException`, registrarlas y devolver `null`. Añadir un `try/catch` con mensaje claro en `LoadAsync`.
- **Responsable:** csharp-wpf-developer.

### QA-016 🔵 Bajo · Accesibilidad · Campos sin nombre accesible y controles fuera del teclado

- **Dónde:**
  - `MeasurementPanelWindow.xaml:401` y `:407`: los campos K no tienen `AutomationProperties.Name`. En UI Automation aparecen con `Name=''` (verificado en la ejecución). El `Label Target` ayuda, pero hay lectores que no lo usan.
  - `Themes/Controls.xaml:295-296`: el botón "Mostrar la contraseña" tiene `Focusable=False` y `IsTabStop=False`, así que no se puede usar con el teclado.
  - `Views/Dialogs/MessageDialog.xaml`: el icono de tipo (información, advertencia, error) no tiene nombre accesible, y el diálogo no tiene foco inicial.
- **Recomendación:**
  - añadir `AutomationProperties.Name="Factor K del patrón (pulsos por litro)"` y su equivalente para el IBP;
  - ofrecer un atajo para mostrar la contraseña (p. ej. Alt+F8, como en Windows) o permitir el foco en el botón;
  - añadir `AutomationProperties.Name` en el icono del diálogo y `FocusManager.FocusedElement`.
- **Responsable:** csharp-wpf-ui-designer.

### QA-017 🔵 Bajo · Concurrencia · Por confirmar · Contadores de intentos sin control de concurrencia

- **Dónde:** `src/ElectronicaLab.Infrastructure/Persistence/Configurations/PasswordResetCodeConfiguration.cs:18` (sin token de concurrencia); `PasswordResetService.cs:124` (`active.FailedAttempts++`); `User.FailedLoginCount` (el `SecurityStamp` no cambia al fallar).
- **Qué pasa:** dos intentos simultáneos leen el mismo contador y ambos escriben `+1`, de modo que se podría superar el límite de 5 intentos por código o de 5 por cuenta. El "un solo uso" sí está protegido, porque completar el cambio renueva `SecurityStamp`, que es token de concurrencia.
- **Por confirmar:** la UI deshabilita el botón mientras trabaja (`IsBusy`) y no hay API externa, así que hoy no parece explotable. Se confirmaría con una prueba de integración sobre SQLite en archivo con 10 tareas en paralelo. No se hizo porque la BD en memoria de las pruebas comparte una sola conexión.
- **Recomendación:** incrementar con `ExecuteUpdateAsync(c => c.SetProperty(x => x.FailedAttempts, x => x.FailedAttempts + 1))`, o marcar `FailedAttempts`/`ConsumedUtc` como `IsConcurrencyToken()`.
- **Responsable:** csharp-wpf-developer.

### QA-018 🔵 Bajo · Seguridad · Permisos de la carpeta de datos y correos de desarrollo

- **Dónde:** `src/ElectronicaLab.Infrastructure/Storage/StoragePaths.cs:70` (cualquier ruta configurada se acepta tal cual) y `DevelopmentFileEmailSender` (solo DEBUG).
- **Qué pasa:** la app no fija ACL. En `%LOCALAPPDATA%` se heredan permisos privados (correcto), pero con `Storage:DataDirectory` en una carpeta compartida (p. ej. `C:\Datos`) otros usuarios de Windows podrían leer o escribir la BD y `smtp.json`. En DEBUG, `dev-mail\*.eml` guarda los códigos en claro (verificado; es lo esperado en desarrollo).
- **Recomendación:** al crear la carpeta, aplicar `DirectorySecurity` solo para el usuario actual y SYSTEM, o avisar si la ruta es accesible a "Usuarios". Para DEBUG, documentar que se debe borrar `dev-mail` antes de entregar capturas o carpetas.
- **Responsable:** csharp-wpf-developer.

### QA-019 ⚪ Info · Calidad · Cobertura y paquete de pruebas

- La cobertura de Application (78,8 %) está justo por debajo del 80 % y Desktop solo tiene un 16 %: faltan pruebas de `SmtpSettingsViewModel`, `RecoveryCodesViewModel`, `FirstRunSetupViewModel`, `ChangePasswordViewModel`, `SessionCoordinator` y `WindowService`.
- `xunit 2.9.3` está marcado como Legacy; conviene planificar la migración a `xunit.v3`.
- **Responsable:** csharp-wpf-developer.

### QA-020 ⚪ Info · Logging · `LoginRequest.ToString()` incluye el nombre de usuario

- `src/ElectronicaLab.Application/Authentication/AuthenticationContracts.cs:12`. El propio servicio advierte que el campo usuario puede contener una contraseña tecleada por error. Hoy no se registra en ningún sitio (verificado con un logger que capturó todo el flujo), pero conviene ocultarlo también (`UserName = ***`) por si alguien lo registra en el futuro.
- **Responsable:** csharp-wpf-developer.

### QA-021 ⚪ Info · Documentación · Capturas desactualizadas

- `docs/capturas/11-mensaje-confirmacion.png` muestra "¿Cerrar sesión durante la medición? … los contadores no se guardarán", pero el código muestra "Medición en curso … ¿Quieres detenerla y salir?" (`MeasurementPanelViewModel.cs:310-314`). Hay que volver a capturar tras QA-009.
- **Responsable:** csharp-wpf-ui-designer.

### QA-022 ⚪ Info · Arquitectura · Llamada síncrona sobre código asíncrono en `HmacCodeHasher`

- `src/ElectronicaLab.Infrastructure/Security/HmacCodeHasher.cs`: `GetKey()` usa `Task.Run(...).GetAwaiter().GetResult()` dentro de un `lock`. Hoy solo se llama desde el pool de hilos, después de `ConfigureAwait(false)`, así que no se bloquea. Aun así, conviene precargar la clave en la pantalla de carga o hacer `ICodeHasher` asíncrono.
- **Responsable:** csharp-wpf-developer.

---

## Revisión de arquitectura y UI (resumen)

- **Capas y DI:**
  - las capas son correctas y `LayerDependencyTests` protege las dependencias;
  - Application no referencia EF, MailKit ni WPF;
  - los servicios son singletons, los ViewModels transitorios y se libera el `DataContext` al navegar (`WindowService.DisposeDataContext`).
- **Hilos de UI:**
  - el temporizador de inactividad corre en el pool y `SessionCoordinator` vuelve a la UI con `IUiDispatcher.Post`;
  - `Progress<T>` se usa en la carga;
  - el único `async void` es `App.OnStartup`, con `try/catch` (aceptable);
  - existen `DispatcherUnhandledException`, `UnobservedTaskException` y `AppDomain.UnhandledException`.
- **MVVM:**
  - no hay `MessageBox` en los ViewModels (solo en el composition root);
  - las contraseñas van por `ISecretInput` y se limpian al terminar;
  - en el panel, `StopAsync`/`ResetAsync` no capturan excepciones de la fuente y acaban en el manejador global. Es aceptable hoy con el simulador, pero conviene revisarlo cuando llegue el FCA3100.
- **UI (capturas y XAML):**
  - estilo oscuro coherente y paleta con contraste AA documentado (`Colors.xaml`);
  - textos en español claros y sin jerga;
  - foco inicial en el usuario del Login;
  - `Label` con teclas de acceso y `LiveSetting` en los mensajes de error;
  - atajos F5/F6 visibles en la barra de estado.
  - Puntos pendientes: QA-009, QA-010, QA-011, QA-013 y QA-016.

## Pruebas añadidas

| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/QaTestHelpers.cs` | `CapturingLogger<T>`, sesiones de prueba, ejecución en hilo STA | — |
| `tests/ElectronicaLab.Tests/Qa/AuthenticationHardeningTests.cs` | 12 (contraseña de más de 512 caracteres, mayúsculas y espacios en el usuario, sin PBKDF2 durante el bloqueo, nada sensible en auditoría ni logs, `ToString` sin secretos, límites de `LockoutPolicy`, tamaño acotado del contador de nombres inexistentes) | 10 ✔ · 2 omitidas (BUG-01, BUG-07) |
| `tests/ElectronicaLab.Tests/Qa/PasswordResetHardeningTests.cs` | 19 (código con espacios o guion, correo con mayúsculas, cuenta desactivada, entradas vacías o enormes, cambio de contraseña que invalida el código, sello renovado, caducidad exacta y 1 s antes, 4 fallos + acierto, regenerar códigos con contraseña mala, código de recuperación en minúsculas) | 19 ✔ |
| `tests/ElectronicaLab.Tests/Qa/AuthorizationTests.cs` | 15 (4 operaciones de admin denegadas a Operador y sin sesión, sin escritura en la BD, último admin, desactivarse a sí mismo, contraseña temporal, SMTP denegado a Operador y sin sesión) | 14 ✔ · 1 omitida (BUG-03) |
| `tests/ElectronicaLab.Tests/Qa/StorageAndIntegrityTests.cs` | 42 (rutas con `..`, lista blanca de secretos, clave DPAPI dañada sin regeneración, contraseña SMTP dañada, 6 variantes de `smtp.json` inválido, `smtp.json` borrado, asistente concurrente, nombres Unicode, cirílicos y con SQL, auditoría con la clave rota, remitente DEBUG frente a Release, PBKDF2 manipulado y Unicode, HMAC mal formado, distribución de los códigos) | 38 ✔ · 4 omitidas (BUG-02, BUG-05, BUG-06, BUG-08) |
| `tests/ElectronicaLab.Tests/Qa/MeasurementEdgeCaseTests.cs` | 12 (K con coma en es-BO mediante binding WPF real, K con punto, extremos numéricos, NaN e infinito, K no válidos, cronómetro de más de 99 h) | 11 ✔ · 1 omitida (BUG-04) |

Correspondencia entre pruebas omitidas y hallazgos: BUG-01 → QA-004 · BUG-02 → QA-003 · BUG-03 → QA-005 · BUG-04 → QA-002 · BUG-05 y BUG-06 → QA-001 · BUG-07 → QA-012 · BUG-08 → QA-015. Al corregir cada hallazgo, quitar el `Skip` correspondiente: la prueba debe pasar sin más cambios.

## Lo que está bien

- **Criptografía correcta y sin inventos:**
  - PBKDF2-SHA256 600 000 con formato versionado, rechazo de hashes manipulados (iteraciones absurdas, sal corta) y `FixedTimeEquals`;
  - `RandomNumberGenerator.GetInt32` sin sesgo para los códigos;
  - HMAC con clave por instalación en DPAPI con entropía, escritura atómica y sin regeneración silenciosa de claves dañadas.
- **Sin enumeración en las respuestas:**
  - mensaje único, bloqueo idéntico para nombres inexistentes, `VerifyDummy` y tiempos medidos iguales (315 frente a 325 ms);
  - la solicitud de código tiene una duración mínima;
  - la política de contraseñas solo se evalúa después de validar el código.
- **Logs y auditoría limpios:** ni contraseñas, ni códigos, ni correos en el log (verificado con un logger que captura todo y en la ejecución real), y los `record` sensibles ocultan sus datos en `ToString()`.
- **Separación DEBUG/Release real:** `#if DEBUG` tanto en el tipo como en el registro de DI, comprobado en el binario de Release.
