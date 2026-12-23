# Arquitectura de Electrónica Lab (Login → Carga → Panel con asistente de calibración y configuración de patrones)

> Documento vivo. Las decisiones están en `docs/adr/` (0001–0012; los ADR 0004 y 0005 están superados por el 0010 y el 0001
> lo está en parte, en el TFM). Si algo de aquí cambia una decisión, se escribe un ADR nuevo. Las secciones 1–10 describen
> la iteración 1 con las notas de lo que se retiró después (§12.4).

## 1. Contexto (C4 nivel 1)

```
 [Operador / Administrador] ──usa──> [Electrónica Lab (WPF, PC del laboratorio)]
                                         │            │              │
                              SMTP TLS   │   USB/VISA │    Serie     │ (futuro)
                                         v            v              v
                            [Servidor de correo]  [Tektronix FCA3100] [Contador FPGA]   [Termohigrómetro]
```
El contador Tektronix FCA3100 se usa por VISA (ADR 0008) o con su simulador (`Fca3100:Simulate`, solo DEBUG). La fuente
simulada de la iteración 1 (`SimulatedMeasurementSource`) se retiró (§12.4); el contador FPGA se integra según el ADR 0012 (§14) y el
termohigrómetro sigue siendo futuro.

## 2. Capas (C4 nivel 2/3)

```
┌──────────────────────────────────────────────────────────────────────────┐
│ ElectronicaLab.Desktop  (WPF, net8.0-windows)                            │
│  Views (XAML) · ViewModels (CommunityToolkit.Mvvm) · Themes · Assets     │
│  Services: WindowService, DialogService · App.xaml.cs = composition root │
└───────────────┬──────────────────────────────────────┬───────────────────┘
                │ usa interfaces                        │ solo para registrar DI
                v                                       v
┌───────────────────────────────────┐   ┌──────────────────────────────────────────┐
│ ElectronicaLab.Application (net8) │<──│ ElectronicaLab.Infrastructure            │
│  Contratos (interfaces, DTOs),    │   │ (net8.0-windows)                         │
│  casos de uso: Authentication,    │   │  EF Core SQLite (DbContext, repos, UoW)  │
│  Accounts, PasswordReset, Session,│   │  Pbkdf2PasswordHasher, HmacCodeHasher    │
│  Startup, Series, InstrumentLib., │   │  DpapiSecretStore, SmtpEmailSender       │
│  Signatures, Options              │   │  HmacAuditLog, Fca3100Client, archivos   │
└────────────────┬──────────────────┘   └──────────────────────────────────────────┘
                 v
┌───────────────────────────────────┐
│ ElectronicaLab.Domain (net8)      │  Entidades (User, PasswordResetCode, RecoveryCode,
│  sin dependencias                 │  AuditEntry), enums, records de medición
└───────────────────────────────────┘
ElectronicaLab.Calibration (net8.0, sin dependencias): copia controlada del motor de FlujoCal (ADR 0009), usada por Application.
tests/ElectronicaLab.Tests → todas (xUnit + NSubstitute). Incluye pruebas de arquitectura.
```

Reglas:
- Domain no referencia nada. Application no referencia EF Core, MailKit, WPF ni drivers (lo comprueba `LayerDependencyTests`).
- Los ViewModels solo usan interfaces de Application y de `Desktop/Services`. Nunca `DbContext`, `MessageBox` ni `new Window()`.
- Las implementaciones de los casos de uso (servicios de Application) van en Application; las que tocan disco, red, cripto de plataforma o hardware van en Infrastructure. Pbkdf2/HMAC pueden ir en Infrastructure (usan `System.Security.Cryptography`) para mantener Application sin detalles técnicos.

### Datos en disco (`%LOCALAPPDATA%\ElectronicaLab\`)
| Archivo | Contenido |
|---|---|
| `electronicalab.db` (+ `-wal`, `-shm`) | Users, PasswordResetCodes, RecoveryCodes, AuditEntries |
| `secrets\*.bin` | Secretos DPAPI: `smtp-password`, `code-hmac-key`, `audit-hmac-key` |
| `smtp.json` | Host, puerto, TLS, usuario, remitente (sin contraseña) |
| `logs\electronicalab-AAAAMMDD.log` | Serilog, 30 días |
| `calibration.json` | Factores K en uso (firmado) |
| `fca3100.json` | Configuración del contador FCA3100 |
| `fpga.json` | Configuración del contador FPGA: puerto, canales, filtro, ventana de frecuencia, corrección ppm, tolerancia de validación (§14, ADR 0012) |
| `serie-borrador.json` | Borrador de la serie del asistente (§11) |
| `instrumentos.json` | Biblioteca de patrones e instrumentos auxiliares (§12, ADR 0010) |
| `respaldos\instrumentos-*.json` (+ `.info`) | Copias de respaldo de la biblioteca (las 10 últimas; §12.5) |
| `respaldos\instrumentos.invalido-*.json` | Copias de cuarentena de archivos de biblioteca no válidos (no se rotan) |
| `dev-mail\` | Solo DEBUG: correos simulados |

## 3. Flujo de ventanas

```
            ┌───────────── App.OnStartup ─────────────┐
            │ Host.Start → IDatabaseInitializer        │
            │ IFirstRunSetupService.IsSetupRequired?   │
            └───────┬───────────────────────┬──────────┘
                 sí │                       │ no
                    v                       v
        ┌──────────────────────┐   ┌──────────────────────┐   "¿Olvidaste tu contraseña?"
        │ FirstRunSetupWindow   │──>│ LoginWindow           │──────────────┐
        │ (crear admin)         │   │                       │<─────┐       v
        └──────────┬───────────┘   └───┬───────────┬───────┘      │ ┌────────────────────────┐
                   v                    │ Success   │ PasswordChange│ │ PasswordResetDialog     │
        ┌──────────────────────┐        │           │ Required      │ │ paso 1: correo          │
        │ RecoveryCodesDialog   │        │           v               │ │ paso 2: código+nueva    │
        │ (mostrar 1 vez)       │        │  ┌──────────────────────┐ │ │ alternativa: código de  │
        └──────────────────────┘        │  │ ChangePasswordDialog  │─┘ │ recuperación            │
          → vuelve a LoginWindow         │  └──────────────────────┘   └────────────────────────┘
                                         v
                              ┌──────────────────────┐
                              │ LoadingWindow         │  IStartupLoader + IProgress<LoadingProgress>
                              │ (mín. 3 s, barra real)│  integridad BD → cadena auditoría → factores K
                              └──────────┬───────────┘  → configuración de correo
                                         v
                              ┌──────────────────────┐
                              │ MeasurementPanelWindow│── Cerrar sesión / inactividad ──> LoginWindow
                              └──────────────────────┘   (si hay medición en curso: confirmar y detener)
```

Si un paso crítico de la carga falla: mensaje claro con `IDialogService` y volver al Login (detalles técnicos solo en el log).

## 4. Vistas y ViewModels a crear

Convención: `Views/<Nombre>Window.xaml` o `Views/Dialogs/<Nombre>Dialog.xaml` ↔ `ViewModels/<Nombre>ViewModel.cs`. Nombres de propiedades y comandos (`[ObservableProperty]` / `[RelayCommand]`) acordados abajo: **son el contrato entre diseñador y programador**.

| Vista (diseñador) | ViewModel (programador) | Propiedades enlazables | Comandos |
|---|---|---|---|
| `FirstRunSetupWindow` | `FirstRunSetupViewModel` | `UserName`, `Email`, `ErrorMessages` (lista), `IsBusy`, `PasswordStrengthText` | `CreateAdministratorCommand` |
| `LoginWindow` | `LoginViewModel` | `UserName`, `ErrorMessage`, `IsBusy`, `CopyrightText` | `LoginCommand`, `ForgotPasswordCommand` |
| `LoadingWindow` | `LoadingViewModel` | `ProgressPercent` (0–100), `StatusMessage`, `CopyrightText`, `VersionText` | `StartCommand` (la vista lo ejecuta en `Loaded`) |
| `MeasurementPanelWindow` (iteración 1; hoy es el asistente de §11) | `MeasurementPanelViewModel` | `ReferencePulses`, `ReferenceFrequencyHz`, `ReferenceFlowLpm`, `ReferenceVolumeL`, `UnderTestPulses`, `UnderTestFrequencyHz`, `UnderTestFlowLpm`, `UnderTestVolumeL`, `ErrorPercent`, `ElapsedText`, `State`, `StateText`, `IsRunning`, `ReferenceKFactor`, `UnderTestKFactor`, `SourceName`, `CurrentUserName`, `IsAdministrator`, `ChartSeriesSelection` (Frecuencia/Caudal) | `StartCommand`, `StopCommand`, `ResetCommand`, `ApplyKFactorsCommand`, `LogoutCommand` |
| `Dialogs/PasswordResetDialog` | `PasswordResetViewModel` | `Step` (RequestEmail / EnterCode / RecoveryCode / Done), `Email`, `Code`, `UserName`, `RecoveryCode`, `InfoMessage`, `ErrorMessages`, `IsEmailAvailable`, `IsBusy` | `SendCodeCommand`, `ConfirmCodeCommand`, `UseRecoveryCodeCommand`, `ConfirmRecoveryCodeCommand`, `CancelCommand` |
| `Dialogs/ChangePasswordDialog` | `ChangePasswordViewModel` | `ErrorMessages`, `IsBusy`, `IsMandatory` | `ChangeCommand`, `CancelCommand` |
| `Dialogs/RecoveryCodesDialog` | `RecoveryCodesViewModel` | `Codes`, `HasConfirmedSaved` | `CopyCommand`, `SaveToFileCommand`, `PrintCommand`, `CloseCommand` (habilitado solo si `HasConfirmedSaved`) |
| `Controls/RealTimeChart` (UserControl; retirado, §12.4) | — | — | — |
| `Dialogs/MessageDialog` | — (lo usa `DialogService`) | `Title`, `Message`, `Kind` | Aceptar/Cancelar |

Notas:
- Las contraseñas **no** se enlazan como propiedad de texto: `PasswordBox` + comando con `CommandParameter` = el `PasswordBox` (o behavior `PasswordBoxHelper` del programador). El ViewModel lee `.Password`, lo pasa al servicio y no lo guarda.
- Fuera de esta iteración (ventanas ya previstas en los contratos): `UserManagementWindow`, `SmtpSettingsDialog`, `AuditLogWindow` (solo admin). Se crearán en la iteración 2.
- Formato numérico: cultura `es-BO` para mostrar (coma decimal); caudal y volumen con 3 decimales, error con 2, frecuencia con 2.

## 5. División de trabajo (para no pisarse)

### Diseñador (`wpf-ui-designer` / diseñador)
Solo archivos visuales; **no toca .cs salvo `InitializeComponent()`**.
- `src/ElectronicaLab.Desktop/Themes/Colors.xaml`, `Brushes.xaml`, `Typography.xaml`, `Controls.xaml` (estilos de Button, TextBox, PasswordBox, ProgressBar, cards), `Theme.Dark.xaml` (fusiona los anteriores) y su inclusión en `App.xaml` (`Application.Resources`).
- `src/ElectronicaLab.Desktop/Views/**/*.xaml` (todas las ventanas y diálogos de la tabla, con los `{Binding}` a los nombres acordados).
- ~~`src/ElectronicaLab.Desktop/Views/Controls/RealTimeChart.xaml`~~ (retirado con ScottPlot, §12.4).
- `src/ElectronicaLab.Desktop/Assets/**` (logo, iconos, imágenes; ya existe `Assets/app.ico` copiado de `recursos-referencia/img.ico`).
- Plantilla HTML de correos: `src/ElectronicaLab.Infrastructure/Email/Templates/*.html` (sin imágenes remotas).
- Claves de recursos obligatorias (el programador las referencia por nombre): `Brush.Background`, `Brush.Surface`, `Brush.SurfaceAlt`, `Brush.Primary` (azul), `Brush.Accent` (teal/verde), `Brush.Text`, `Brush.TextMuted`, `Brush.Success`, `Brush.Warning`, `Brush.Danger`, `Brush.Chart.Reference`, `Brush.Chart.UnderTest`, `Style.Button.Primary`, `Style.Button.Secondary`, `Style.Button.Danger`, `Style.Text.Title`, `Style.Text.Value`, `Style.Text.Unit`, `Style.Card`.
- Propuesta de paleta oscura (el diseñador la afina con contraste WCAG AA): fondo `#0F1A24`, superficie `#16263A`, primario azul `#1E88E5`, acento teal `#14B8A6`, texto `#E6EEF5`, texto secundario `#9FB3C8`, éxito `#22C55E`, advertencia `#F59E0B`, peligro `#EF4444`.

### Programador (`csharp-wpf-developer`)
Toda la lógica, sin modificar XAML visual (solo puede añadir `xmlns` o un `x:Name` acordado con el diseñador).
- `src/ElectronicaLab.Desktop/App.xaml.cs` (host, Serilog, DI, arranque, `DispatcherUnhandledException`), quitar `StartupUri` y la `MainWindow` provisional.
- `src/ElectronicaLab.Desktop/ViewModels/*.cs`, `Services/WindowService.cs`, `Services/DialogService.cs`, `Behaviors/*.cs`, `Converters/*.cs`, code-behind de `RealTimeChart.xaml.cs`, `ServiceCollectionExtensions.cs` (`AddDesktop()`).
- `src/ElectronicaLab.Application/**` implementaciones: `AuthenticationService`, `FirstRunSetupService`, `AccountService`, `UserAdministrationService`, `PasswordResetService`, `SessionService`, `StartupLoader`, `MeasurementSession` (retirado, §12.4), `PasswordPolicy` (+ recurso `common-passwords.txt`), pasos `IStartupTask`, `AddApplication()`.
- `src/ElectronicaLab.Infrastructure/**`: `Persistence/ElectronicaLabDbContext.cs`, `Persistence/Configurations/*.cs`, `Persistence/Migrations/*`, `IdentityUnitOfWork*`, `DatabaseInitializer`, `Security/Pbkdf2PasswordHasher.cs`, `Security/HmacCodeHasher.cs`, `Security/SecretCodeGenerator.cs`, `Security/DpapiSecretStore.cs`, `Email/SmtpEmailSender.cs`, `Email/DevelopmentEmailSender.cs` (`#if DEBUG`), `Email/SmtpSettingsStore.cs`, `Auditing/HmacAuditLog.cs`, `Measurement/SimulatedMeasurementSource.cs` (retirado, §12.4), `AddInfrastructure(config)`.
- `tests/ElectronicaLab.Tests/**` (prioridad: hasher, política, bloqueo y no enumeración, reset por correo — caducidad/intentos/un solo uso/limitación —, códigos de recuperación, cálculos de medición, `StartupLoader` duración mínima, ViewModels de Login y Panel).

### Archivos compartidos (avisar antes de tocar)
`App.xaml` (el diseñador fusiona diccionarios; el programador quita `StartupUri`), `ElectronicaLab.Desktop.csproj`, `appsettings.json`, `Directory.Packages.props` (solo el arquitecto/DevOps cambia versiones).

## 6. Contratos (resumen; código con comentarios XML en `src/`)

| Área | Tipos | Archivo |
|---|---|---|
| Hashing / secretos | `IPasswordHasher`, `PasswordVerificationResult`, `IPasswordPolicy`, `PasswordPolicyResult`, `ISecretCodeGenerator`, `ICodeHasher`, `ISecretStore`, `SecretNames` | `Application/Security/SecurityContracts.cs` |
| Persistencia | `IUserRepository`, `IPasswordResetCodeRepository`, `IRecoveryCodeRepository`, `IIdentityUnitOfWork(Factory)`, `IDatabaseInitializer`, `ConcurrencyConflictException` | `Application/Persistence/IdentityPersistence.cs` |
| Autenticación | `IAuthenticationService`, `LoginRequest`, `LoginResult`, `LoginStatus`, `UserSession` | `Application/Authentication/AuthenticationContracts.cs` |
| Sesión | `ISessionService`, `SessionEndReason`, `SessionEndedEventArgs` | `Application/Session/SessionContracts.cs` |
| Cuentas / primer admin | `IFirstRunSetupService`, `IAccountService`, `IUserAdministrationService`, `CreateAccountRequest`, `AccountCreationResult`, `ChangePasswordRequest`, `PasswordOperationResult`, `UserSummary` | `Application/Accounts/AccountContracts.cs` |
| Restablecimiento | `IPasswordResetService`, `EmailCodeResetRequest`, `RecoveryCodeResetRequest`, `PasswordResetResult`, `PasswordResetStatus` | `Application/PasswordReset/PasswordResetContracts.cs` |
| Correo | `IEmailSender`, `EmailMessage`, `EmailDeliveryException`, `SmtpSettings`, `ISmtpSettingsStore` | `Application/Email/EmailContracts.cs` |
| Auditoría | `IAuditLog` (+ `WriteRequiredAsync`, §12.5), `AuditEvent`, `AuditQuery`, `AuditRecord`, `AuditChainVerification`, `AuditWriteException` | `Application/Auditing/AuditContracts.cs` |
| Carga | `IStartupLoader`, `IStartupTask`, `LoadingProgress`, `StartupResult` | `Application/Startup/StartupContracts.cs` |
| Medición (retirado, §12.4) | ~~`IMeasurementSource`, `IMeasurementSession`~~ → `ICalibrationService` (K en uso), `IRowAcquirer`, `ICalibrationCalculator` | `Application/Measurement/`, `Application/Series/` |
| Biblioteca de instrumentos | `IInstrumentLibraryService`, `IInstrumentLibraryStore`, `InstrumentLibraryLoadResult`, `InstrumentLibraryLoadCheck`, `InstrumentLibraryBackupInfo` | `Application/InstrumentLibrary/` (§12) |
| Firma electrónica | `IElectronicSignatureService`, `ElectronicSignature`, `ElectronicSignatureRules`, `CurrentUserReauthenticator` | `Application/Signatures/`, `Application/Authentication/` (§12.6) |
| Opciones | `StartupOptions`, `SecurityOptions`, `PasswordResetOptions`, `MeasurementOptions` | `Application/Options/ApplicationOptions.cs` |
| Opciones infra | `StorageOptions` (`SimulatedSourceOptions` retirado, §12.4) | `Infrastructure/Options/InfrastructureOptions.cs` |
| Dominio | `User`, `UserRole`, `PasswordResetCode`, `RecoveryCode`, `LoginThrottle`, `AuditEntry`, `AuditEventType`, `CalibrationFactors` (los tipos de la medición en tiempo real se retiraron, §12.4) | `Domain/**` |
| UI | `IWindowService`, `IDialogService`, `DialogKind` | `Desktop/Services/DesktopServiceContracts.cs` |

Tiempos de vida DI sugeridos: singletons para todos los servicios (app de un solo usuario), `IDbContextFactory<ElectronicaLabDbContext>` para EF; ViewModels y ventanas `Transient`. `TimeProvider.System` registrado como singleton.

## 7. Supuestos y preguntas abiertas
| # | Supuesto | Impacto si es falso |
|---|---|---|
| S1 | Un PC y una cuenta de Windows por laboratorio | Si hay varias cuentas Windows: ADR para ProgramData + instalador |
| S2 | Ambiental: °C, %HR, hPa (como en la app antigua) | Cambiar unidades en `AmbientConditions` |
| S3 | Factores K por defecto 100 pulsos/L (marcador) | El usuario debe indicar los K reales de su patrón e IBP |
| S4 | Muestreo 200 ms es suficiente para la UI | Ajustable en `Measurement:SampleIntervalMilliseconds` |
| S5 | Proveedor SMTP con contraseña de aplicación (p. ej. Gmail con 2FA) | Otros proveedores pueden exigir OAuth2 (MailKit lo soporta; ADR nuevo) |

Preguntas para el usuario (no bloquean esta iteración): ¿qué K reales y rangos de caudal usa el banco? ¿Se guardarán reportes de calibración (PDF) en la iteración 2? ¿Se necesitará más de un PC?

## 8. Notas de implementación de la iteración 1 (programador)

Cambios mínimos de contrato (todos aditivos; ningún miembro existente cambió de firma):

| Contrato | Cambio | Motivo |
|---|---|---|
| `IEmailSender` | + `IsConfiguredAsync()` | `IsEmailResetAvailableAsync` no debe saber si se envía por SMTP o, en DEBUG, a archivo. |
| `IMeasurementSession` (retirado, §12.4) | + `SourceName` | El panel muestra el equipo sin depender de `IMeasurementSource`. |
| `IAmbientConditionsProvider` (nuevo, `Application/Measurement`; retirado, §12.4) | `Current` | Datos ambientales (simulados) dentro de `MeasurementSnapshot.Ambient`. |
| `IWindowService` | `ShowChangePasswordDialog(bool isMandatory = false)`, + `ShowSmtpSettingsDialog()` | Explicar el cambio obligatorio; la configuración SMTP se adelantó a esta iteración. |

Otras decisiones:
- Contraseñas en la UI: `PasswordBox` → `Converters/SecretInputsConverter` → `ISecretInput`/`SecretInputs` (parámetro del comando, orden documentado en cada comando). El ViewModel lee el valor solo al ejecutar y limpia los campos. No se usa `SecureString` porque los servicios necesitan el texto para PBKDF2 (está desaconsejado por Microsoft para código nuevo).
- `Behaviors/ViewEvents.LoadedCommand` ejecuta `StartCommand`/`InitializeCommand`/`LoadCommand` al cargar la vista (sin code-behind). `Behaviors/PasswordBoxAssist.PasswordChangedCommand` alimenta el indicador de fortaleza.
- Fechas en SQLite como ticks UTC (`UtcTicksDateTimeOffsetConverter`) para poder comparar y ordenar en consultas.
- Migraciones con `dotnet-ef` 8.0.33 (herramienta local en `.config/dotnet-tools.json`): `dotnet tool restore` y `dotnet ef migrations add <Nombre> -p src/ElectronicaLab.Infrastructure -s src/ElectronicaLab.Infrastructure -o Persistence/Migrations`.
- Serilog: el sink de archivo se configura en `App.xaml.cs` (respeta `Storage:DataDirectory`); `appsettings.json` solo fija niveles. En DEBUG los errores de *binding* de WPF también van al log (`Diagnostics/BindingErrorTraceListener`).
- DEBUG: `DevelopmentFileEmailSender` guarda cada correo como `.eml` en `dev-mail\` y, si hay SMTP configurado, además lo envía. No existe en Release.
- `ResetAttemptLimiter`: además del límite por código, máx. 10 confirmaciones fallidas por equipo cada 15 min (`TooManyAttempts`).
- Logs del flujo: nunca contraseñas, códigos, hashes ni cuerpos de correo; los usuarios se identifican por su `Id`.

## 9. Correcciones de QA de la iteración 1 (programador)

Ver `docs/qa/informe-iteracion-1.md` y ADR 0007. Cambios de contrato, todos aditivos salvo donde se indica:

| Contrato | Cambio |
|---|---|
| `IUserRepository` | + `AnyAsync()` (regla del asistente: sin usuarios y sin claves). |
| `IIdentityUnitOfWork` | + `LoginThrottles` (`ILoginThrottleRepository`, nuevo): bloqueo persistente de nombres inexistentes (QA-012). |
| `SecretNames` | + `IntegrityHmacKey`, `AuditAnchor`. |
| `IInstallationIntegrityChecker` (nuevo, `Application/Security`) | Verificación al arrancar; si falla la app se cierra (ADR 0007). |
| `ICalibrationService`, `ICalibrationStore`, `CalibrationRecord` (nuevos) | K auditados (`CalibrationFactorsChanged`) y persistidos en `calibration.json` firmado. Cualquier usuario puede cambiarlos (decisión del usuario, QA-005). |
| `IEmailTemplateRenderer` (nuevo) | Plantillas HTML del diseñador como recurso incrustado (QA-014). |
| `IAmbientConditionsProvider` / `IMeasurementSession` (retirados, §12.4) | + `IsSimulated` / `IsAmbientSimulated` (rótulo "(simulado)"). |
| `IDialogService.Confirm` | + `bool isDestructive = false` (QA-009). |
| `IClipboardService.SetText` | **Devuelve `bool`** (antes `void`): `false` si el portapapeles estaba ocupado (QA-008). |
| `User` (Domain) | + `IntegrityMac`. Nueva entidad `LoginThrottle`. `AuditEventType` + `CalibrationFactorsChanged`, `ReauthenticationFailed`. |
| `SimulatedSourceOptions` (retirado, §12.4) | + `BasePressureHectopascal` (650 hPa). |

Otras notas: migración `QaHardeningIteration1`; mínimos de seguridad en `SecurityBaseline` (PostConfigure); en Release el host
se crea con `DisableDefaults` y solo lee `appsettings*.json` (en DEBUG además variables de entorno y argumentos, p. ej.
`Storage__DataDirectory`); `KFactorValue` + `KFactorValueConverter` analizan los K con coma o punto y sin separador de miles.
Los conversores `PasswordStrengthLevelConverter` y `TextContainsConverter` del diseñador quedan sin uso (las vistas se enlazan
a `PasswordStrengthLevel` e `IsLockedOut`).

## 10. Conexión al contador Tektronix FCA3100 (ADR 0008)

Panel "Conexión FCA3100" (`Views/Dialogs/Fca3100ConnectionDialog` ↔ `Fca3100ConnectionViewModel`), abierto desde la barra
lateral del panel de medición (sección EQUIPOS). Lo usa el asistente de calibración (§11) mediante `Fca3100RowAcquirer`;
la fuente simulada y `IMeasurementSource` se retiraron (§12.4). Plan completo en `docs/estudio-calibracion.md`.

| Capa | Tipos |
|---|---|
| Application `Instruments/` | `IFca3100Client`, `IFca3100SettingsStore`, `Fca3100Settings`/`ChannelInputSettings` (por defecto: A = Patrón, B = IBP, 1 MΩ, DC, 1x, 2,5 V, flanco +, filtros apagados, conteo, apertura 0,1 s), `Fca3100SettingsValidator`, `InstrumentIdentity`, `InstrumentException` |
| Infrastructure `Instruments/Visa/` | `IScpiTransport`, `IScpiTransportFactory`, `VisaScpiTransportFactory` (P/Invoke a `visa64.dll`), `VisaNative` |
| Infrastructure `Instruments/Fca3100/` | `Fca3100Client` (serializa las operaciones, reintenta la conexión con espera creciente, pasa a Error y cierra la sesión ante fallos de bus, audita la conexión y la desconexión), `Fca3100Scpi` (comandos y respuestas, funciones puras), `SimulatedFca3100Transport(Factory)`, `Fca3100SettingsFileStore` (`fca3100.json`) |
| Desktop | `IWindowService.ShowFca3100ConnectionDialog()`, `MeasurementPanelViewModel.OpenFca3100ConnectionCommand`, `ChannelSettingsViewModel` |
| Domain | `AuditEventType.InstrumentConnected` / `InstrumentDisconnected` |

Configuración `Fca3100` en appsettings: `Simulate` (false; en DEBUG se puede activar con `Fca3100__Simulate=true`),
`TimeoutMilliseconds` (3000), `ConnectAttempts` (3), `TestGateMilliseconds` (1000). Al cerrar la app, `App.ShutdownAsync`
desconecta el equipo antes de cerrar la sesión y el host libera la sesión VISA.

## 11. Asistente de calibración por pasos (ADR 0009)

> **Actualizado por §13 (ADR 0011, 2026-11-24):** la calibración tiene ahora varios puntos de caudal. Lo que esta sección
> describe como «la serie» (filas, densidad del patrón, terminado, borrador y exportación) es ahora de cada punto; el
> ambiente inicial/final también es por punto. Método, KF, T, N, patrón, sensores, k y piso siguen siendo comunes.

El contenido central de `MeasurementPanelWindow` es ahora un asistente de 3 pasos; la barra lateral, el tema, la sesión
y la seguridad no cambian. `MeasurementPanelViewModel` quedó como "shell" (cuenta, equipos, cierre de sesión) y expone
`Wizard`. Cada página es una vista (`Views/Wizard/*PageView.xaml`, sin lógica en el code-behind) elegida por el tipo de
su ViewModel con `DataTemplate`. La fuente simulada antigua, su error `(V_IBP − V_patrón)/V_patrón` y la gráfica en
tiempo real se eliminaron del código (ver §12.4).

| Paso | ViewModel | Qué hace |
|---|---|---|
| 1. Conexión y adquisición | `AcquisitionPageViewModel` (+ `Fca3100ConnectionViewModel`, `SeriesRowViewModel`) | Método (por defecto volumen–volumen), KF (se guardan y auditan con `ICalibrationService` al iniciar), densidad del patrón (un valor por serie, solo masa–volumen), T y N; Iniciar/Parar/Terminar/Restablecer/Exportar; tabla de N filas (T y P por fila); autoguardado del borrador |
| 2. MF y error | `ResultsPageViewModel` | Patrón de la biblioteca; por fila CTL, CPL, volúmenes corregidos, MF, KF corregido y E = (1 − MF)·100; media y desviación |
| 3. Incertidumbre | `UncertaintyPageViewModel` | Sensores, ambiente inicial/final, T. de referencia, k, piso de CMC; presupuesto (fuente, u, ci, contribución), uc, k, U; MF ± U y E ± U; avisos; Excel |

`CalibrationWizardViewModel` controla el paso actual y valida «Siguiente»; las páginas 2 y 3 comparten
`CalibrationWorkspace` (serie, biblioteca, datos y resultado; recalcula en cada cambio). Cuando se guarda la biblioteca
en «Configuración de patrones» (§12), el asistente recibe `IInstrumentLibraryService.LibraryChanged`, recarga la
biblioteca y recalcula los pasos 2 y 3 con las mismas filas.

Cambios aprobados el 2026-11-12:
- **Método por defecto = volumen–volumen** (`AcquisitionPageViewModel.DefaultMethod`); un borrador recuperado conserva el suyo.
- **Densidad del patrón = un único dato de la serie** (`SeriesDocument.ReferenceDensity`, planilla `'Protocol RP'!G21`),
  sin promediar filas. Obligatoria (500–1500 kg/m³) solo en masa–volumen; va en la cabecera del CSV/Excel, no como columna.
  Un borrador antiguo con densidad por fila toma la primera densidad válida (`SeriesDraftFileStore`).
- **Caudal de MFp(Q)** elegido por patrón (`PatronFlujo.CaudalEvaluacion`): caudal del patrón (por defecto) o del IBP
  (`CalibrationCalculator.MeterFactorFlow`). Confirmado por el usuario (2026-11-23): la celda B26 de la planilla es el
  **caudal del patrón**; es el valor por defecto en el código, en la biblioteca de fábrica, al cargar archivos sin el
  campo y en los patrones nuevos (ADR 0010, punto 1). La opción del IBP sigue disponible por patrón.
- **Biblioteca no válida o corregida al cargar** (§12.5): al pasar al paso 2 el asistente lo dice con un mensaje modal y
  pone el aviso el primero de la lista de avisos del resultado (`CalibrationWorkspace.LibraryWarning`). Un patrón sin
  polinomio válido no se usa: el paso 2 lo explica (`ErrorMessage`) en lugar de lanzar una excepción.
- La hoja «MF y error» del Excel rotula el caudal del punto como «Caudal IBP [L/min]» (el motor lo calcula con Nm/KFm).

| Capa | Tipos |
|---|---|
| Calibration (nuevo, net8.0 sin dependencias) | Copia del motor de FlujoCal: `MotorCalculo`, `ModeloMF`, `Presupuesto`, `Agua`, `Servicio`, `BibliotecaInstrumentos` (ADR 0009) |
| Application `Series/` | `SeriesModels` (serie, filas, unidades), `SeriesRules` (`DecimalText`, `RowCalculator`, validadores de inicio y de «Siguiente»), `IRowAcquirer`/`Fca3100RowAcquirer` (secuencia de una fila), `ICalibrationCalculator`/`CalibrationCalculator` (adaptador al motor), puertos `ICalibrationExporter`, `ISeriesDraftStore` (la biblioteca pasó a `InstrumentLibrary/`, §12) |
| Application `Instruments/` | `IFca3100Client` + `OpenGateAsync`, `ReadCountsAsync` (`FETC:ARR? -1`), `CloseGateAsync`, `MeasureFrequencyAsync` |
| Infrastructure `Series/` | `CalibrationFileExporter` (ClosedXML `.xlsx`; `.csv` UTF-8 con BOM, `;`, decimales de la cultura), `SeriesTableLayout`, `SeriesDraftFileStore` (`serie-borrador.json`), `InstrumentLibraryFileStore` (§12) |
| Desktop | `IFileDialogService.PickSavePath`, `IExportHeaderSource`, `BindingProxy`, `BooleanToBrushConverter`, estilos `DataGrid`/`ComboBox` en `Themes/Controls.xaml`, `Diagnostics/DebugWindowCapture` (solo Debug) |

Secuencia de una fila (`Fca3100RowAcquirer`): conteo A+B con registros a cero y `TOT:GATE ON`; `FETC:ARR? -1` cada
0,5 s con la fila en vivo; al cumplirse T, `TOT:GATE OFF` y lectura final (tiempo real con `TimeProvider`); después
frecuencia de A y de B y vuelta a conteo. Fila: cantidad = N/KF, Q = (N/KF)/t·60 (celdas `Q48`, `R48`, `Q53` de la
planilla) y N/t interno (se exporta). Datos en disco nuevos: `serie-borrador.json`, `instrumentos.json` (opcional).

Capturas del recorrido con el simulador: `docs/capturas/13-…` a `21-…` (generadas en Debug con
`ELECTRONICALAB_CAPTURE_DIR`, que renderiza la ventana activa con `RenderTargetBitmap` cuando aparece un `*.request`).

## 12. Configuración de patrones (ADR 0010)

Ventana modal `Views/Dialogs/InstrumentLibraryWindow` ↔ `ViewModels/Instruments/InstrumentLibraryViewModel`, abierta desde
la barra lateral del panel (EQUIPOS → «Configuración de patrones», `MeasurementPanelViewModel.OpenInstrumentLibraryCommand`,
`IWindowService.ShowInstrumentLibraryDialog`). La vista actual es funcional mínima; el contrato para el diseñador está en
`docs/plan/configuracion-patrones.md`. Capturas `docs/capturas/22-configuracion-patrones*.png` (renderizadas fuera de la app
con la biblioteca por defecto y 6 puntos de ejemplo; la lista y el `DatePicker` aún no tienen estilo del tema oscuro).

### 12.1 Flujo
1. Lista de patrones y auxiliares con su vigencia (vigente / vence en < 30 días / vencido; `CertificateValidity`).
2. Al elegir uno se crea una **copia de trabajo** (`StandardEditorViewModel` o `AuxiliaryEditorViewModel`); nada toca la
   biblioteca hasta «Guardar». Cambiar de instrumento, «Descartar» o cerrar con cambios pendientes pide confirmación.
3. Patrón: datos del certificado, b0..b3 (notación científica admitida, sin perder cifras), MFp(Q) con caudal del patrón o
   del IBP, U del MF y de la densidad, puntos del certificado (caudal, MF, U opcional) con Agregar/Duplicar/Eliminar.
   «Ajustar polinomio desde puntos» calcula la cúbica (`PolynomialLeastSquares`) y muestra coeficientes, residuales, s y R²;
   solo se copian a b0..b3 si el usuario confirma «Aplicar coeficientes».
4. Auxiliar: datos del certificado y puntos (indicación, corrección, incertidumbre); se muestran las rectas de corrección
   e incertidumbre que usa el motor.
5. «Guardar» → comprueba en local que haya cambios reales y sean válidos → pide la **firma electrónica** (§12.6) →
   `IInstrumentLibraryService.SaveAsync`: normaliza, valida, compara con lo guardado normalizado, hace copia de respaldo,
   escribe de forma atómica, audita cada campo cambiado (`InstrumentLibraryChanged`) y la firma
   (`ElectronicSignatureApplied`) en una sola transacción (si falla, deshace el guardado) y lanza `LibraryChanged`.
   «Eliminar instrumento» sigue el mismo camino.
6. «Restaurar copia anterior» (barra inferior) → diálogo de copias con vista previa, confirmación y firma (§12.7).

### 12.2 Tipos
| Capa | Tipos |
|---|---|
| Calibration | `PatronFlujo.CaudalEvaluacion` (`CaudalEvaluacionMF`), `PatronFlujo.PuntosCertificado` (`PuntoCertificadoPatron`), `BibliotecaInstrumentos.ATexto/DesdeTexto/Clonar` |
| Application `InstrumentLibrary/` | `IInstrumentLibraryStore` (puerto), `IInstrumentLibraryService`/`InstrumentLibraryService`, `InstrumentLibraryValidator`, `InstrumentLibraryChanges` (diferencias para auditoría), `PolynomialLeastSquares` (+ `PolynomialFitResult`), `CertificateValidity` |
| Application `Signatures/`, `Authentication/` | `IElectronicSignatureService`/`ElectronicSignatureService`, `ElectronicSignature` (con `Id` de un solo uso), `ElectronicSignatureLedger` (singleton: firmas emitidas y no usadas), `ElectronicSignatureRules`, `CurrentUserReauthenticator` (compartido con `AccountService`; `ResetFailedAttempts`) |
| Application `InstrumentLibrary/` (QA2) | `InstrumentLibraryLoadResult`/`InstrumentLibraryOrigin`, `InstrumentLibraryLoadCheck` (+ `InstrumentLibraryParseResult`), `AbscissaTolerance`, `PolynomialFitException`, `InstrumentLibraryBackupInfo`, `InstrumentLibraryWriteReceipt`, `InstrumentLibraryRestorePreview`, `InstrumentLibraryStorageException`, `InstrumentLibraryAuditException` |
| Infrastructure `Series/` | `InstrumentLibraryFileStore` (`instrumentos.json`, temporal con nombre único + `File.Replace`, copias en `respaldos\` con rotación diferida a `CommitAsync`, cuarentena, deshacer) |
| Domain | `AuditEventType.InstrumentLibraryChanged`, `AuditEventType.ElectronicSignatureApplied` |
| Desktop (firma y copias) | `SignatureViewModel` (`ActionText`, captura los fallos del servicio) + `Views/Dialogs/SignatureDialog`, `RestoreLibraryBackupViewModel` + `LibraryBackupItemViewModel` + `Views/Dialogs/RestoreLibraryBackupDialog`, `InstrumentLibraryErrors`, `IWindowService.ShowSignatureDialog(meaning, description, actionText)`/`ShowRestoreLibraryBackupDialog` |
| Desktop | `InstrumentLibraryViewModel`, `InstrumentEditorViewModel` → `CertificateEditorViewModel<TPoint>` → `StandardEditorViewModel`/`AuxiliaryEditorViewModel`, `StandardPointViewModel`, `AuxiliaryPointViewModel`, `PolynomialFitPreview`, `InstrumentListItemViewModel`, `EditorNumber` |

### 12.3 Reglas de validación (mensajes en español con instrumento y campo)
Al menos un patrón; códigos no vacíos, ≤ 40 caracteres y únicos (sin distinguir mayúsculas ni espacios) entre patrones y
entre auxiliares; fecha de calibración desde 1990 y no futura; vigencia 1–10 años; resolución ≥ 0; exactamente 4
coeficientes finitos; U del MF y de la densidad ≥ 0; puntos con caudal > 0, MF > 0, U ≥ 0 o vacía, sin caudales (o
indicaciones) repetidos ni separados menos de 1 ppm del mayor valor (`AbscissaTolerance`, QA2-010); los 7 sensores
predeterminados de la biblioteca deben existir (el cálculo los usa).

### 12.4 Código retirado
Se borró la fuente simulada del panel antiguo (`IMeasurementSource`, `SimulatedMeasurementSource`,
`SimulatedAmbientConditionsProvider`, `IMeasurementSession`/`MeasurementSession`, `MeasurementCalculator`,
`ConnectMeasurementSourceStartupTask`, `SimulatedSourceOptions` y las claves `Measurement:Source`,
`SampleIntervalMilliseconds`, `ChartWindowSeconds` y `SimulatedSource` de appsettings), la gráfica ScottPlot
(`RealTimeChart`, `ChartSeries`, `ChartWarmUpStartupTask`, pinceles y colores `Chart.*`, icono `Icon.ChartLine`) y el
paquete `ScottPlot.WPF` (con él, SkiaSharp). Sin SkiaSharp, Desktop y Tests vuelven a `net8.0-windows` (el TFM
`net8.0-windows10.0.19041.0` del ADR 0004 ya no hace falta). `ICalibrationService` guarda ahora los KF en uso
(`Current`) sin sesión de medición. Las secciones 1–10 se actualizaron con notas «(retirado, §12.4)»; los ADR 0004 y
0005 están marcados como «Superado por el ADR 0010» y el ADR 0001 como superado en parte (TFM) (QA2-011).

### 12.5 Robustez de la biblioteca (QA de la iteración 2)
- **Carga validada** (`InstrumentLibraryLoadCheck`, QA2-001/003/004): archivo no utilizable → cuarentena en
  `respaldos\instrumentos.invalido-AAAAMMDD-HHMMSS-<hash>.json` (una vez por contenido), biblioteca de fábrica y aviso
  visible (modal + cabecera de «Configuración de patrones»; modal + primer aviso del paso 2). Datos corregibles (entradas
  `null`, coeficientes ausentes, vigencias imposibles → 0 años = vencido, fechas sin margen) → se corrigen en memoria y se
  avisa. Límites: 4 MB, 200 instrumentos por lista, 500 puntos por instrumento, vigencia de 0 a 50 años.
- **Copias de respaldo** (QA2-001/007): antes de cada guardado, `respaldos\instrumentos-AAAAMMDD-HHMMSS-mmm.json` (UTC,
  nombre único, `.info` con el usuario); se conservan 10 (las de solo lectura se rotan quitando el atributo). Temporal
  con nombre único que se borra siempre (y los que dejó un cierre a mitad). Sin copia no se escribe.
- **Rotación después de auditar** (QA2-014): `SaveAsync` solo *aparta* las copias que sobran (las mueve a
  `respaldos\por-borrar\` y las anota en `InstrumentLibraryWriteReceipt.HeldBackupIds`). El servicio llama a
  `IInstrumentLibraryStore.CommitAsync(receipt)` cuando la auditoría se confirmó (se borran); si la auditoría falla,
  `RevertAsync` las devuelve a su sitio y siguen las 10. Los restos de un cierre a mitad se borran al empezar el siguiente
  guardado.
- **Auditoría coherente** (QA2-002): `IAuditLog.WriteRequiredAsync` escribe cambios + firma en una transacción y lanza
  `AuditWriteException`; el servicio deshace el guardado (`RevertAsync`) y lanza `InstrumentLibraryAuditException`
  (mensaje para el usuario). El ViewModel solo captura `IOException`, `UnauthorizedAccessException` e
  `InstrumentLibraryAuditException` (`InstrumentLibraryErrors`), y lo registra en el log sin datos sensibles.
- **Comparación** (QA2-005/006): puntos emparejados por su abscisa (`Punto Q=…`/`Punto x=…`) y lo guardado se normaliza
  antes de comparar. El ViewModel no pide firma si no hay cambios reales («No había cambios que guardar»).
- **Ajuste** (QA2-009/010): `PolynomialFitException` con mensajes propios (sin «(Parameter 'x')»); caudales a menos de
  1 ppm del mayor se rechazan como «demasiado próximos».

### 12.6 Firma electrónica al guardar
`SignatureDialog` ↔ `SignatureViewModel` (contrato en `docs/plan/configuracion-patrones.md` §8). El usuario de la sesión
escribe su contraseña (`PasswordBox` → `SecretInputsConverter` → `ISecretInput`; nunca una propiedad de texto; se borra
tras cada intento) y un motivo opcional (≤ 160 caracteres). `ElectronicSignatureService` verifica con PBKDF2 mediante
`CurrentUserReauthenticator` (el mismo bloqueo progresivo que el inicio de sesión y el cambio de contraseña: cada fallo
cuenta, se audita como `ReauthenticationFailed` y el bloqueo cierra la sesión). Con la contraseña incorrecta no se guarda
nada. La firma (usuario, hora UTC, significado, motivo) caduca a los 5 minutos y el servicio de la biblioteca comprueba que
sea del usuario de la sesión. La contraseña nunca se registra.

Correcciones de la re-verificación de QA2 (2026-11-24):
- **Un solo uso y ligada a la operación** (QA2-013): el servicio de firma anota cada firma en `ElectronicSignatureLedger`
  con un `Id` nuevo; `InstrumentLibraryService` la **consume** al usarla (`TryConsume`) y exige que sea exactamente la
  emitida y que su `Meaning` sea el de la operación: `SaveMeaning` o `DeleteMeaning` para `SaveAsync`, `RestoreMeaning`
  para `RestoreAsync`. Una firma reutilizada, modificada con `with`, hecha para otra operación o construida a mano se
  rechaza con `UnauthorizedAccessException` (`InvalidSignatureMessage`). La auditoría usa el significado firmado
  («Eliminar un instrumento de la biblioteca» al borrar).
- **Contador de fallos** (QA2-012): una firma correcta pone a cero `FailedLoginCount` (no `LockoutLevel`), igual que el
  inicio de sesión; también al reautenticarse para cambiar la contraseña o regenerar códigos. Se guarda con la unidad de
  trabajo que cargó al usuario (el contador es token de concurrencia).
- **Errores del servicio** (QA2-015): `SignatureViewModel` captura cualquier excepción (salvo cancelación), la registra y
  muestra «No se pudo comprobar la firma por un problema técnico. No se guardó nada; inténtalo de nuevo…»; el diálogo
  sigue usable y la contraseña se borra.
- **Texto del botón** (QA2-016): `SignatureViewModel.ActionText` («Firmar y guardar», «Firmar y restaurar», «Firmar y
  eliminar»), que pasa quien abre el diálogo; se quitó el `DataTrigger` sobre `Meaning` de `SignatureDialog.xaml`.
- **Números del resumen** (QA2-017): `InstrumentLibraryChanges.DescribeForUser(change, cultura)` muestra los campos
  numéricos con la cultura actual (coma decimal); `Describe` (auditoría) sigue en formato invariante.

### 12.7 Restaurar copia anterior
`RestoreLibraryBackupDialog` ↔ `RestoreLibraryBackupViewModel` (contrato en `docs/plan/configuracion-patrones.md` §9),
abierto con `InstrumentLibraryViewModel.RestoreBackupCommand` (botón en la barra de acciones inferior). Lista las copias
(fecha y hora local, usuario cuyo guardado sustituyó esa versión, tamaño), calcula la vista previa
(`IInstrumentLibraryService.PreviewRestoreAsync`: cambios respecto a la biblioteca actual y por qué no se puede restaurar)
y restaura tras confirmar y firmar (`RestoreAsync`: mismo camino que un guardado, con la copia restaurada y el motivo en la
auditoría, y aviso al asistente para recalcular).

## 13. Varios puntos de caudal en una calibración (ADR 0011)

Una calibración es ahora una **lista de puntos de caudal** (máximo 10, como los 10 bloques de la hoja `Uncertainty` de la
planilla), cada uno con sus N filas. El usuario ajusta a mano el caudal de su línea, pulsa «Iniciar» (N filas de T s,
exactamente como antes), pulsa «Siguiente caudal» y repite. Contrato para el diseñador: `docs/plan/varios-caudales.md`.

### 13.1 Qué es común y qué es de cada punto (comprobado en la planilla, hojas `Protocol RP` y `Uncertainty`)
| Dato | Dónde está en la planilla | En la app |
|---|---|---|
| Método (configuración) | `'Protocol RP'!G16`, una vez | Común (`SeriesSettings.Method`) |
| KF del patrón, KF del IBP | `G11`, `G12`, una vez (`$G$11`/`$G$12` en todos los bloques) | Común; se auditan al iniciar, como antes |
| T. de referencia, patrón | `G14`, `G15`, una vez (`Uncertainty!K71 = $G$14` en el bloque 2) | Común (`CalibrationInputs`) |
| T y N | — (procedimiento de la app) | Común (`SeriesSettings`) |
| Filas (pulsos, tiempo, T y P del agua) | Filas 24–33, 41–50, 58–67… | Por punto (`FlowPointDocument.Rows`) |
| **Densidad del patrón** | `G21`, `G38`, `G55`… (`Uncertainty!L76` usa `$G$38`) | **Por punto** (`FlowPointDocument.ReferenceDensity`) |
| **Ambiente inicial y final** | `C20:E21`, `C37:E38`, `C54:E55`… (`Uncertainty!B70 = 'Protocol RP'!C37`) | **Por punto** (`AmbientInitial`/`AmbientFinal`) |
| Sensores, k, piso de CMC | `Calibration resume`, únicos | Comunes (`CalibrationInputs`) |

El caudal no se escribe: es el medido. Etiqueta automática «Punto k · Q = … L/min» (caudal medio del IBP, celda `Q53`).

### 13.2 Tipos
| Capa | Tipos |
|---|---|
| Application `Series/` | `CalibrationDocument` (configuración común + `Points`, `Version` = 2, `MaxPoints` = 10, `PointSeries(i)`, `FromSeries`, `PointLabel`), `FlowPointDocument` (filas, terminado, densidad, ambiente), `CalibrationCompletionValidator` (prefija «Punto k · »), `MultiPointCalculation.CalculateAll` (+ `PointCalculation`), `ICalibrationPointAudit`/`CalibrationPointAudit` (`PointResetAsync`); `ISeriesDraftStore` (`OpenAsync`, `BackUpAsync`, `MaxBackups` = 20; `SeriesDraftOpenResult`/`SeriesDraftOpenStatus`) e `ICalibrationExporter` trabajan con `CalibrationDocument` |
| Domain | `AuditEventType.CalibrationPointAdded`, `AuditEventType.CalibrationPointRemoved` (se guardan como texto: sin migración de BD) |
| Infrastructure `Series/` | `SeriesDraftFileStore` (formato 2 con migración del 1, escritura volcada a disco, copias automáticas y cuarentena en `respaldos\`), `CalibrationFileExporter` y `SeriesTableLayout` (hoja «Resumen» + hojas por punto; CSV con columna «Punto») |
| Desktop | `FlowPointViewModel` (`StatusText`, `HasMissingManualData`, `MissingDataText`, `MissingManualRowCount`, `RequiresDensity`); `AcquisitionPageViewModel` (`Points`, `SelectedPoint`, `AddPointCommand`, `RemovePointCommand`, `ResetAllCommand`, `ResetLabel`); `UncertaintyPageViewModel.IncompleteAmbientText`; `CalibrationWorkspace` (`Calibration`, `Points`, `PointSummaries`, `SelectedPointIndex`, `SelectPoint`, `UpdateInputsAndSelectedAmbient`, evento `PointAmbientChanged`), `PointSummaryRow`; páginas 2 y 3 con `PointSummaries`/`SelectedPointIndex` |

### 13.3 Cálculo
`MultiPointCalculation.CalculateAll` ejecuta `CalibrationCalculator.Calculate` (sin cambios) **una vez por punto**, con la
serie del punto (filas y densidad) y los datos comunes más el ambiente del punto. Así cada punto se calcula exactamente con
las fórmulas de una serie (MF, E = (1 − MF)·100, KF corregido, presupuesto y U) y la densidad por punto no exige tocar el
motor copiado de FlujoCal (`Servicio.DensidadPatron` es una sola por servicio). Un punto que no se puede calcular no impide
calcular los demás; «Siguiente» (paso 2 → 3) y la exportación de resultados exigen que todos estén calculados.

### 13.4 Borrador (`serie-borrador.json`)
- Formato 2: `{ "Settings": …, "Points": [ { "Rows": […], "IsFinished": …, "ReferenceDensity": …, "AmbientInitial": …,
  "AmbientFinal": … } ], "Version": 2 }`. El ambiente ahora también se autoguarda (antes se perdía al cerrar la app).
- Sin `Version` (o con `Version` ≤ 1, QA3-010) = formato 1 (una serie): se convierte en «Punto 1» sin perder filas, T/P,
  densidad (también la antigua por fila) ni estado; las filas «midiendo» o inválidas vuelven a pendientes, como antes.
  Antes de **guardar encima** de un formato 1 se copia el archivo intacto a `serie-borrador.v1.json`; si esa copia ya
  existe con otro contenido (de una migración anterior), a `serie-borrador.v1-AAAAMMDD-HHMMSS.json` (UTC). Si ya hay una
  copia idéntica no se repite (QA3-001). Con versión mayor que 2 no se carga.
- **Escritura** (QA3-002): temporal `serie-borrador.json.tmp` abierto con `WriteThrough` y `Flush(true)` antes de
  renombrarlo encima del borrador.
- **Nunca se escribe encima sin copia** (QA3-002, QA3-010): si el borrador que hay en disco está dañado (no es JSON, está
  truncado o sus datos no son válidos) o es de una versión más nueva, antes de guardar se copia a
  `respaldos\serie-borrador.danado-AAAAMMDD-HHMMSS-<hash>.json` o `respaldos\serie-borrador.version-nueva-…` (una vez
  por contenido; no se rota). Si la copia no se puede hacer, `SaveAsync` lanza `IOException` y no escribe (la página lo
  registra y sigue midiendo). El almacén recuerda la huella (tamaño y hora) de lo último que escribió para no volver a
  leer el archivo en cada autoguardado.
- **Copias automáticas** (sugerencia aprobada por el usuario): `respaldos\serie-borrador-AAAAMMDD-HHMMSS-mmm.json` (UTC,
  nombre único) al **abrir la app** (`ISeriesDraftStore.OpenAsync`, antes de migrar o guardar encima) y al **empezar un
  punto nuevo** («Siguiente caudal», `BackUpAsync`, antes de guardar el punto nuevo). No se repite una copia idéntica a la
  última; se conservan las 20 más recientes (`ISeriesDraftStore.MaxBackups`; las de solo lectura también se rotan). Un
  fallo de la copia se registra y no impide medir. Las copias y cuarentenas del borrador comparten la carpeta
  `respaldos\` con las de la biblioteca de instrumentos, con prefijos distintos (la restauración de la biblioteca solo
  lista `instrumentos-*`).
- **Aviso al abrir** (QA3-002): si el borrador no se pudo abrir (dañado, bloqueado o de una versión más nueva), la página 1
  muestra un aviso modal y en la tarjeta de información con el nombre de la copia («No se ha borrado: se conservó una copia
  como … en la carpeta «respaldos»…») y empieza una calibración nueva.
- Pruebas con borradores reales del formato 1 generados con el código anterior: `tests/ElectronicaLab.Tests/Series/Fixtures/`.

### 13.5 Exportación
- Mediciones (paso 1): Excel con «Resumen» (cabecera común y un renglón por punto) y «Punto k» (cabecera del punto con
  densidad y ambiente + las mismas columnas de siempre); CSV con las líneas `Punto k · …` y la columna «Punto».
- Resultados (paso 3): «Resumen» (datos comunes y, por punto, caudal, MF ± U, E ± U, KF ± U, U %) y, por punto,
  «Punto k», «MF y error Pk» e «Incertidumbre Pk». La protección contra inyección de fórmulas del CSV cubre ahora también
  los textos que empiezan por tabulador o retorno de carro (QA3-009; solo se antepone `'` a esos textos, las columnas y el
  formato no cambian).

### 13.6 Auditoría
Los KF se siguen auditando al fijar la configuración (`CalibrationFactorsChanged`). Nuevo: `CalibrationPointAdded`
(«punto=2; puntos=2») y `CalibrationPointRemoved` («punto=2; filas-medidas=5; puntos=1») con el usuario de la sesión,
por `IAuditLog.WriteAsync` (un fallo se registra y no interrumpe la medición). Desde QA3-004, «Restablecer» (del punto) y
«Restablecer todo» con filas medidas se auditan también como `CalibrationPointRemoved`, una entrada por punto con filas:
«punto=2; filas-medidas=5; accion=restablecer-punto» o «…; accion=restablecer-todo» (`ICalibrationPointAudit.PointResetAsync`).

### 13.7 Estado de cada punto y restablecer (QA3-003, QA3-005, QA3-006, QA3-008)
- «Restablecer» borra las filas del punto **y** sus datos escritos a mano: densidad del patrón y ambiente inicial y final
  (`FlowPointViewModel.ClearManualData`), como dice la confirmación (que ahora los enumera). Se guarda o se borra el
  borrador una sola vez al final.
- `FlowPointViewModel`: con la adquisición terminada, `StatusText` = «Completo · n filas» o lo que falta («Faltan T/P (k)»,
  «Falta la densidad», «Faltan T/P (k) y densidad»); `HasMissingManualData` (filas medidas sin T/P válidos o, en
  masa–volumen, sin densidad válida) y `MissingDataText` («Faltan T/P en 3 filas y la densidad del patrón»). La pestaña
  muestra el icono de aviso ámbar en lugar del ✓ mientras `HasMissingManualData` (un `MultiDataTrigger` en
  `AcquisitionPageView.xaml`). Se actualiza al escribir en la tabla.
- `AcquisitionPageViewModel.ResetLabel`: «Restablecer punto» con varios puntos, «Restablecer» con uno (enlazado al botón).
- Página 3: si se elige otro punto con el ambiente a medio escribir, lo escrito se conserva para ese punto (no se usa en el
  cálculo) y `IncompleteAmbientText` avisa («El ambiente del punto 2 está a medio escribir…»); al volver al punto
  reaparece lo escrito con su error. Si en la página 1 cambia el número de puntos, lo pendiente se descarta.
- Pendiente de diseño (no tocado): tira de puntos cortada a 1366×768 y contador de la barra de estado del paso 3
  (QA3-007), y tamaño de las ventanas según el monitor de la ventana propietaria (QA2-018).

## 14. Dos contadores de pulsos: FCA3100 y contador FPGA (ADR 0012)

> Estado: **comunicación con el FPGA, simuladores, adaptadores `IPulseCounter` y orquestador implementados y probados**
> (plan §14); ViewModels, borrador v3, cálculo por contador y exportación pendientes. Plan, contratos detallados y tareas por agente:
> `docs/plan/dos-contadores.md`. Las secciones 10, 11 y 13 siguen valiendo para el FCA3100 y para «un contador».

En el paso 1 se elige «FCA3100», «Contador FPGA» o «Ambos» (`CounterSelection`, común y fija al medir la primera fila).
Con «Ambos» las mismas señales del patrón y del IBP llegan a los dos equipos; cada fila se mide con los dos a la vez y cada
contador da su propio resultado (MF ± U) con el motor de siempre. Debajo se muestra la tabla de diferencias y, al final y
como información secundaria, la validación del FPGA frente al FCA3100. No hay gráficas en pantalla: van en el Excel.

### 14.1 Contexto (C4 nivel 1, ampliado)
```
 [Operador] ──> [Electrónica Lab (WPF)] ──USB/VISA──> [Tektronix FCA3100]   A = patrón, B = IBP
                         │
                         └──Serie FT232RL 115200 8N1──> [Contador FPGA IBMETRO]   C1 = patrón (BNC1 5 V), C2 = IBP (BNC2 5 V)
 [Señal patrón] ──┬──> FCA3100 A      [Señal IBP] ──┬──> FCA3100 B
                  └──> FPGA C1                       └──> FPGA C2
 COM11 = CNC del laboratorio: la app nunca lo abre (ForbiddenSerialPorts, fijo en el código).
```

### 14.2 Componentes (C4 nivel 3)
```mermaid
flowchart LR
  VM[AcquisitionPageViewModel] --> MRA[IMultiCounterRowAcquirer]
  MRA --> PC1[Fca3100PulseCounter : IPulseCounter]
  MRA --> PC2[FpgaPulseCounter : IPulseCounter]
  PC1 --> FC[IFca3100Client + IFca3100GateControl]
  PC2 --> FP[IFpgaCounterClient]
  FC --> VISA[VisaScpiTransport / SimulatedFca3100Transport]
  FP --> SER[SerialPortLineTransport / SimulatedFpgaTransport]
  WS[CalibrationWorkspace] --> CALC[ICalibrationCalculator sin cambios]
  WS --> CMP[CounterComparison]
  EXP[CalibrationFileExporter] --> CH[ExcelScatterChartWriter - OpenXML]
```

### 14.3 Tipos
| Capa | Tipos |
|---|---|
| Application `Instruments/Counters/` (creado) | `CounterKind`, `CounterSelection`, `IPulseCounter` (preparar → abrir con un comando → en vivo → terminar → frecuencias → abortar), `CounterGateStart`, `CounterLiveCounts`, `CounterGateResult`, `CounterFrequencies`, `IFca3100GateControl` |
| Application `Instruments/Fpga/` (creado) | `ForbiddenSerialPorts`, `IFpgaCounterClient`, `IFpgaCounterSettingsStore`, `FpgaCounterSettings`/`FpgaChannelSettings`, `FpgaCounts`, `FpgaFrequency`, `FpgaStatus`, `FpgaAlarms`, `FpgaMode`, `FpgaEdge`, `FpgaErrorCode`, `SerialPortCandidate` |
| Application `Series/` (creado) | `PointRow`, `CounterReading`, `IMultiCounterRowAcquirer`, `MultiCounterRowAcquisition`, `CounterRowOutcome`, `CounterRowProgress`, `CounterCalculation`, `CounterComparisonReport`, `CounterPointComparison`, `CounterRowDifference`, `CounterValidationSummary`, `ValidationStatistic`, `CounterExportInfo`, `CalibrationResultsExport` |
| Application (a crear) | `Fca3100PulseCounter`, `FpgaPulseCounter`, `MultiCounterRowAcquirer`, `CounterComparison`, `FpgaCounterSettingsValidator`, `MultiPointCalculation.CalculateAllCounters`; cambios en `CalibrationDocument` (v3) |
| Infrastructure (a crear) | `Instruments/Serial/` (`ISerialLineTransport`, `SerialPortLineTransportFactory`, `SerialPortDiscovery`), `Instruments/Fpga/` (`FpgaProtocol`, `FpgaCounterClient`, `SimulatedFpgaTransport`, `FpgaCounterSettingsFileStore`), `Options/FpgaOptions`, `Series/Charts/ExcelScatterChartWriter` |
| Desktop (a crear) | `FpgaConnectionViewModel` + `Views/Dialogs/FpgaConnectionDialog`, selector de contador y columnas por contador (paso 1), resumen por contador, comparación y validación (pasos 2 y 3) |

### 14.4 Reglas
- Una fila = un instante: T y P del agua se escriben **una vez**; cada contador aporta su `CounterReading` (pulsos,
  tiempo crudo, tiempo corregido, ppm usado, frecuencias, nota). Para el motor y la exportación se proyecta a `SeriesRow`
  por contador (`CalibrationDocument.PointSeries(i, contador)`): `CalibrationCalculator` y `SeriesTableLayout` no cambian.
- «Ambos»: apertura de las dos compuertas en paralelo con un único comando por equipo; diferencia de arranque guardada en
  la fila; un fallo de un equipo invalida solo su lectura; «Parar» descarta la fila de los dos; al continuar solo se repite
  lo que falta (fila «no simultánea», fuera de la tabla de diferencias).
- FPGA: hilo lector único (respuestas / mensajes `!`), un comando a la vez, `*IDN?` antes de configurar, `CH:SRC 1 1` y
  `CH:SRC 2 3` al conectar, corrección ppm en el tiempo (×(1 + ppm·10⁻⁶)) y en la frecuencia; un punto no mezcla ppm.
- COM11: comprobado en la búsqueda de puertos, en el cliente y en la fábrica del transporte; no configurable.
- Borrador **versión 3** con migración 1 → 2 → 3 y copia `serie-borrador.v2.json`; la versión anterior lo pone en
  cuarentena sin perderlo.
- Exportación: con un contador el Excel no cambia (salvo la hoja «Gráficas» al final) y el CSV gana «Contador» al final;
  con «Ambos», hojas « FCA»/« FPGA», «Comparación contadores», «Gráficas» (nativas: Error vs Q [L/min], MF vs Q [L/min],
  Error vs Qn [m³/h]) y «Validación FPGA».
- Configuración: sección `Fpga` de appsettings (`Simulate`, `TimeoutMilliseconds` 2000, `ConnectAttempts` 3,
  `GateEndMarginMilliseconds` 3000) y `fpga.json` en la carpeta de datos.
