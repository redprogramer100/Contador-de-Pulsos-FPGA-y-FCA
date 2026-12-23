# Informe de QA: iteración 5, re-verificación de la ronda QA4 (v3, dos contadores)

**Fecha:** 2026-12-23 · **Alcance:** commit `7eb6012` (corrección QA4) sobre la rama `v3-contador-fpga`: lista blanca VISA
(QA4-001), bloqueo de diálogos al medir (QA4-002), textos y vistas (QA4-003…008), pendientes QA2-018 y QA3-007, y regresiones del
flujo de dos contadores. · **Commit:** `7eb6012` (no se hicieron commits).

No se abrió ningún puerto COM ni recurso VISA real. El cliente del FCA3100 se probó con una fábrica falsa. Con la fábrica VISA real
solo se pasaron nombres que la lista blanca rechaza y que, aunque llegaran a `viOpen`, no abrirían un puerto serie (GPIB/VXI/USB RAW
inexistentes). La prueba de arranque se hizo con `Fca3100__Simulate=true`, `Fpga__Simulate=true` y
`Storage__DataDirectory=%TEMP%\ElectronicaLab-qa5-smoke`. No se tocaron `%LOCALAPPDATA%\ElectronicaLab`, `publicado\`,
`..\calculos\` ni `..\codigo FPGA\`.

## Veredicto
⚠️ **Apto con reservas.** QA4-001 está corregido: ningún nombre de COM11/serie (ASRL, COM, alias, espacios, saltos, encadenados,
`::RAW`, `fca3100.json` manipulado) llega a `viOpen`, y la única llamada a `viOpen` está detrás de la lista blanca. Queda un 🔵 de
defensa en profundidad (QA5-001): la expresión acepta dígitos Unicode y caracteres de control en el nombre USB. No abre la CNC, pero
deja 6 pruebas nuevas en rojo a propósito. No hay 🔴 ni 🟠. La reserva es esa y que la UI no se pudo recorrer en vivo (solo
arranque y capturas).

| 🔴 Crítico | 🟠 Alto | 🟡 Medio | 🔵 Bajo | ⚪ Info |
|---|---|---|---|---|
| 0 | 0 | 0 | 3 | 3 |

## Verificación ejecutada
- `dotnet build ElectronicaLab.sln -c Release -warnaserror`: ✔ 0 errores, 0 advertencias.
- `dotnet test -c Release` **antes** de añadir las pruebas QA5: ✔ **1094 / 1094**, 0 omitidas (las 2 omitidas de QA4 ya están activas y pasan).
- `dotnet test -c Release` **con** las pruebas QA5: **1205 pasan / 6 fallan / 1211**. Las 6 que fallan son
  `Qa5VisaAdversarialTests.IsAllowed_NonAsciiOrControlCharacters_ReturnsFalse` (QA5-001), que se dejan activas a propósito.
  Las otras 111 pruebas QA5 pasan.
- `dotnet list package --vulnerable --include-transitive`: ninguno en los 6 proyectos.
- Arranque en simulación: ✔ la app abre «Iniciar sesión» y sigue viva a los 10 s. Se cerró por su PID.
- **No verificado:** recorrido de la UI en vivo (FlaUI), dos monitores con DPI distinto (QA2-018) y escalado al 125/150 %. Los
  cambios de vista se revisaron en XAML y en las capturas `docs/capturas/27-*.png`. Tampoco se probó NI-VISA real: el comportamiento
  de los alias con nombres no ASCII es **por confirmar** (QA5-001).

## Re-verificación de QA4 y pendientes anteriores

| Hallazgo | Estado | Evidencia |
|---|---|---|
| QA4-001 🔴 COM11 por VISA/FCA3100 | ✔ Corregido | Lista blanca `\AUSB\d*::0x[0-9A-F]{4}::0x[0-9A-F]{4}::[^:\s]+(::\d+)?::INSTR\z` (`VisaResourcePolicy.cs:39`) en 5 sitios: `Fca3100Client.ConnectAsync` (`:121`, sin `Trim`), `FindInstrumentsAsync` (`:98`), `VisaScpiTransportFactory.Open` (`:63`, antes de `viOpen`), `Fca3100SettingsFileStore.LoadAsync` (descarta solo el campo) y `Fca3100ConnectionViewModel` (`CanConnect`, `SelectResource`, `OfferResource`, búsqueda). La vista tiene un `ComboBox IsEditable="False"`. Hay más de 40 variantes adversariales rechazadas sin llegar a la fábrica (ver «Ataque a QA4-001»). La prueba de QA4 que estaba omitida pasa. |
| QA4-002 🟡 Diálogos durante la medición | ✔ Corregido | `CanOpenCounterSettings => !IsMeasuring` con comprobación también dentro del método (la barra lateral llama a `ExecuteAsync`). `MeasurementPanelViewModel` re-notifica con `Wizard.IsMeasuring`. La tarjeta del paso 1 usa `Connection.IsMeasurementInProgress` (Buscar/Conectar/Armar/Desconectar/Lectura/Restaurar desactivados). `ClearAsync` con la compuerta abierta → `InstrumentException(InvalidState, GateClearedMessage)` (`FpgaCounterClient.cs:293`). `CloseSession` → `Communication`. Los diálogos son modales (`WindowService.ShowDialog`), así que no se puede pulsar «Iniciar» con uno abierto. El ppm no se congela por punto, pero ya no se puede cambiar durante una secuencia: queda en ⚪ QA5-005. |
| QA4-003 🟡 Signo del ppm | ✔ Corregido (texto) | `FpgaConnectionDialog.xaml:331`: «Negativo si el FPGA mide frecuencias de menos (sus tiempos salen más largos): si mide 16 ppm de menos, pon −16». Es coherente con `f_corr = f/(1+ppm·10⁻⁶)`. Sigue el comentario XML ambiguo, ver 🔵 QA5-002. |
| QA4-004 🟡 Aviso de simulación | ✔ Corregido | `IsAnySimulated`/`SimulationWarningText` (`AcquisitionPageViewModel.cs:270-282`), enlazados al chip (`AcquisitionPageView.xaml:124-126`) y al aviso (`:337`). Las 6 combinaciones se prueban en `Qa4LogicFixesTests`. La captura 27 dice «FCA3100 y contador FPGA en MODO SIMULACIÓN…». |
| QA4-005 🔵 Veredicto por texto | ✔ Corregido | `CounterValidationVerdict` + `ValidationPasses`/`ValidationFails` (`UncertaintyPageView.xaml:570-592`) e `IsFpgaReady` (`AcquisitionPageView.xaml:216`). Ya no queda `TextContainsConverter` sobre el veredicto. Queda en `FpgaConnectionDialog.xaml:223,240` (`ModeText` contiene «MANUAL»): ver ⚪ QA5-006. `IsFca3100Ready` se expone pero ninguna vista lo usa. |
| QA4-006 🔵 Mensaje obsoleto FPGA | ✔ Corregido | `DescribeStateHint` + `OnStateChanged` (`FpgaConnectionViewModel.cs:443-465`). `SyncFromClient` va antes de quitar `IsBusy`. Lo cubren 3 pruebas QA4. |
| QA4-007 🔵 Paso 1 a 1366×768 | ⚠️ Parcial | Capturas `27-asistente-paso1-ambos*.png`: ya se ven 5 filas y las columnas T/P sin desplazamiento horizontal, y las cabeceras ya no parten palabras. «−0,0 ms» se resuelve con `NegativeZeroFreeConverter` (las pruebas QA5 de casos límite pasan). Sigue recortado el estado del FCA3100 («Armado · Conteo A+B (co…») y la línea de estado («…Cu…»). Ver 🔵 QA5-003. |
| QA4-008 🔵 *IDN? repetido | ✔ Corregido | `OpenSessionWithRetriesAsync` reintenta solo la apertura y `QueryIdentityOnceAsync` hace un único `*IDN?`. Prueba: `FpgaConnect_DeviceNeverAnswersIdn_OneAttemptOnly_OnlyIdnIsSent_ClearMessage`. |
| QA4-009 ⚪ Tolerancia solo con la media | — Sin cambio | Es una decisión de producto, documentada. |
| QA4-010 ⚪ `Simulate` en Release | ✘ Sigue | `InfrastructureServiceCollectionExtensions.cs:90,118` lo lee de la configuración sin `#if DEBUG`. Se mitiga con el aviso QA4-004. Ver ⚪ QA5-004. |
| QA4-011 ⚪ COM11 por número | ✘ Sigue | Sin cambios: es una recomendación de diseño y no bloquea. |
| QA2-018 Ventanas al monitor principal | ✔ Corregido (estático) | `Helpers/WindowSizing.FitToOwnerMonitorWhenShown` (`MonitorFromWindow` + `GetMonitorInfo` + `TransformFromDevice`) en `InstrumentLibraryWindow`, `RestoreLibraryBackupDialog` y `SignatureDialog`. Ya no se usa `SystemParameters.WorkArea` salvo como reserva. **Por confirmar** con dos monitores de DPI distinto. |
| QA3-007 1366×768 | ⚠️ Parcial | Igual que QA4-007: lo principal ya cabe. Quedan los dos textos recortados. |

## Ataque a QA4-001 (resultado)

| Vector | Variantes probadas | Resultado |
|---|---|---|
| Serie/alias | `ASRL11::INSTR\n`, `\tASRL11::INSTR`, `ASRL11::INSTR\r\n`, `ASRL11::INSTR\0`, `ASRL::11::INSTR`, `ASRL/dev/ttyS10::INSTR`, `ASRL11::SOCKET`, `COM11::INSTR`, `com11`, `COM11:`, `\\.\COM11`, `ＡＳＲＬ11` (ancho completo), `USB-COM11`, `CNC` | ✔ Rechazados en política, cliente (la fábrica no recibe nada) y VM |
| Espacios y saltos | USB + `\r\n`, `\t`, NBSP, U+2028, U+0085, tab y `\n` dentro de la serie | ✔ Rechazados (`\s` de .NET cubre los espacios Unicode y `\z` impide el salto final) |
| Encadenados | `USB…::INSTR::ASRL11::INSTR`, `USB…;ASRL11::INSTR`, `ASRL11::INSTR;USB…`, `USB…\nASRL11::INSTR`, `USB…::INSTR\0ASRL11::INSTR` | ✔ Rechazados |
| USB no INSTR | `::RAW`, `::0::RAW`, minúsculas, serie vacía, interfaz −1, VID de 5 cifras, `::INSTR::INSTR` | ✔ Rechazados |
| Cultura | `tr-TR` (la «i» turca); «ſ» (s larga) en `USB`/`INSTR` | ✔ Rechazados (`CultureInvariant`) |
| Tamaño | Serie de 1 MB | ✔ Sin timeout de la regex (sin retroceso catastrófico) |
| `fca3100.json` | `"ASRL11::INSTR\n"`, `"\u0041SRL11…"`, `"\u0009ASRL11…"`, `" COM11 "`, USB+`\u0000`, encadenado, clave `LastResource` duplicada (USB y luego ASRL11) y tipo incorrecto (array) | ✔ Descartado; el resto de la configuración se conserva (o los valores por defecto si el JSON no es válido). El panel no lo precarga ni deja conectar |
| VM forzado | `ResourceName = "ASRL11::INSTR"` y `ConnectCommand.ExecuteAsync` sin mirar `CanExecute`, con el cliente real | ✔ El cliente lo frena; la fábrica no recibe nada |
| Fábrica real | `GPIB7::99::INSTR`, `VXI9::99::INSTR`, USB `::RAW`, USB + `\r\n`, USB + `\0` | ✔ Lanza el mensaje de la lista blanca antes de cargar `visa32.dll` |
| Rutas de código | Implementaciones de `IScpiTransportFactory`, llamadas `_factory.Open(`, `EntryPoint="viOpen"` | ✔ Solo `VisaScpiTransport` y el simulador. `Open` solo desde `Fca3100Client` y `viOpen` solo en `VisaNative` (más la prueba de arquitectura de QA4) |
| **Unicode/controles dentro del nombre USB** | dígito arábigo/ancho completo como número de interfaz, ZWSP, NUL o ESC en la serie | ✘ **Aceptados** → QA5-001 |

## Hallazgos (de más a menos grave)

### QA5-001 🔵 Bajo · Seguridad OT (defensa en profundidad) · La lista blanca VISA acepta dígitos Unicode y caracteres de control
- **Dónde:** `src/ElectronicaLab.Application/Instruments/VisaResourcePolicy.cs:39`.
- **Qué pasa:** en .NET, `\d` acepta cualquier dígito Unicode (`٠`, `０`, `١`), y `[^:\s]+` acepta NUL, ESC, U+200B y cualquier carácter no ASCII. Así pasan `USB٠::0x0699::0x3001::C012345::INSTR` y `USB0::0x0699::0x3001::C012345\0::INSTR`. En este último, `viOpen` recibe el texto cortado en el NUL. Ninguno empieza por `ASRL` ni abre un puerto serie por sí mismo. Pero un nombre que VISA no puede analizar como canónico, NI-VISA lo busca como **alias**, y solo un alias configurado con ese nombre exacto (visaconf.ini / NI MAX) podría apuntar a ASRL11. Esto queda **por confirmar** con NI-VISA real. Para llegar a la app, el texto tendría que venir de `fca3100.json` (que se descarta solo si no pasa la regex) o de una VISA que lo devolviera en `viFindRsrc`.
- **Cómo reproducirlo:** `Qa/Iteration5/Qa5VisaAdversarialTests.IsAllowed_NonAsciiOrControlCharacters_ReturnsFalse` (6 casos, activos, fallan).
- **Impacto:** hoy ninguno conocido. Se necesita además manipular la configuración de VISA. Es Bajo porque es la última barrera ante COM11.
- **Recomendación:** restringir a ASCII imprimible: `[0-9]` en lugar de `\d` y `[!-9;-~]+` (o `[A-Za-z0-9_.\-]+`) para la serie, o añadir `RegexOptions.ECMAScript`, que obliga a quitar `IgnoreCase` o a usar `(?i)` con clases ASCII. Opcional, como segunda capa en `VisaScpiTransportFactory.Open`: `viParseRsrc` y rechazar si `intfType != VI_INTF_USB (7)`. Así un alias tampoco puede resolver a ASRL.
- **Responsable:** csharp-wpf-developer · **Referencia:** CWE-20, CWE-176 (Unicode), IEC 62443-3-3 SR 3.5.

### QA5-002 🔵 Bajo · Mantenibilidad · Comentario del ppm con la regla ambigua
- **Dónde:** `src/ElectronicaLab.Desktop/ViewModels/FpgaConnectionViewModel.cs:78`: «negativo si el FPGA mide de menos».
- **Qué pasa:** no dice *qué* mide de menos. El texto de la vista ya está bien (QA4-003), pero quien mantenga el código puede volver a invertir el signo.
- **Recomendación:** «negativo si el FPGA mide frecuencias de menos (tiempos de más), p. ej. −16».
- **Responsable:** csharp-wpf-developer.

### QA5-003 🔵 Bajo · UX · Textos recortados en el paso 1 a 1366×768
- **Dónde:** captura `docs/capturas/27-asistente-paso1-ambos-t120.png`: estado del FCA3100 «Armado · Conteo A+B (co…» y línea de estado «…ajusta la línea y pulsa «Siguiente caudal». Cu…».
- **Qué pasa:** la información que falta (modo completo, final de la instrucción) solo se ve en el tooltip, si lo hay. Los diseñadores lo reportaron como pendiente.
- **Recomendación:** `TextWrapping="Wrap"` en el estado del FCA3100 (como ya tiene el del FPGA) y en la línea de estado, con dos líneas como máximo, o acortar el texto («Armado · A+B»).
- **Responsable:** csharp-wpf-ui-designer.

### ⚪ Info
- **QA5-004. `Simulate` en Release** (sigue QA4-010). El aviso de QA4-004 lo hace visible, pero la recomendación sigue en pie: en Release, ignorar `Simulate` o exigir integridad del `appsettings.json`.
- **QA5-005. ppm no congelado por punto.** Con los diálogos bloqueados durante la medición, la única forma de mezclar factores es cambiar el ppm *entre* dos «Iniciar» del mismo punto, y eso lo detecta `DescribeCorrectionChange` al pulsar «Iniciar». Cada lectura guarda su ppm. Se acepta tal cual.
- **QA5-006. Restos de disparadores por texto.** `FpgaConnectionDialog.xaml:223,240` (`ModeText` contiene «MANUAL») sigue el mismo patrón que QA4-005. Hoy es inofensivo, porque «AUTOMÁTICO» no contiene «MANUAL». `IsFca3100Ready` existe pero ninguna vista lo usa: el punto del FCA3100 sigue el estado de `Connection`. Se puede sustituir por un `bool IsManualMode` cuando se toque el diálogo. En la captura, «Temp. IBP» muestra «20.6» con punto y «Temp. patrón» «20,5» con coma: es el texto tal como se escribió (se aceptan los dos). Normalizarlo al perder el foco sería un detalle de pulido.

## Regresiones del flujo de dos contadores
- El commit no toca el motor de cálculo, la exportación a Excel/CSV ni `SeriesDraftFileStore` (`git show --stat`). Los cambios de
  `CalibrationWorkspace`/`UncertaintyPageViewModel` solo añaden propiedades del veredicto.
- Siguen en verde las pruebas QA4 de punta a punta: el cálculo por contador coincide con el motor directo, la comparación excluye las
  filas no simultáneas, el ppm −16 se recupera, el Excel «Ambos» de 10 puntos y el de un contador validan con `OpenXmlValidator`, el
  CSV con fórmula queda neutralizado y se migran las 3 fixtures reales (v1/v2 → v3 con copia byte a byte). Total: 1094/1094 antes de QA5.
- `ClearAsync` ya no se puede lanzar durante una medición desde la UI. Si llegara a ocurrir, ahora invalida solo el FPGA (`InvalidState`) y no cancela la fila entera.

## Pruebas añadidas
| Archivo | Pruebas | Resultado |
|---|---|---|
| `tests/ElectronicaLab.Tests/Qa/Iteration5/Qa5VisaAdversarialTests.cs` | Política: 38 nombres peligrosos/mal formados, 8 no ASCII/control, `tr-TR`, serie de 1 MB. Cliente con fábrica falsa: 38 conexiones rechazadas y búsqueda filtrada. VM: conexión forzada con el cliente real, búsqueda que devuelve la CNC y JSON manipulado precargado. Fábrica VISA real: 5 nombres inofensivos rechazados. `fca3100.json`: 6 valores manipulados, clave duplicada y tipo incorrecto. Arquitectura: una sola puerta a VISA. `NegativeZeroFreeConverter`: 12 casos límite | 111 ✔, 6 ✘ (QA5-001, a propósito) |

## Lo que está bien
- QA4-001 está resuelto con defensa en profundidad real: vista no editable, VM, cliente, almacén y fábrica, y la prueba de arquitectura impide que aparezca otro `viOpen`. Además, los logs no copian el texto del recurso rechazado.
- El bloqueo de diálogos durante la medición está en el `CanExecute` **y** dentro del método, porque la barra lateral llama a `ExecuteAsync` directamente.
- El cliente FPGA ahora distingue bien «borrado del equipo» (`InvalidState`), «conexión perdida» (`Communication`) y «Parar» (cancelación).
- Todas las correcciones llegan con pruebas propias (`Qa4LogicFixesTests`, `VisaResourcePolicyTests`, `VisaOpenGuardTests`), y las pruebas que QA4 había omitido están activas y pasan.
