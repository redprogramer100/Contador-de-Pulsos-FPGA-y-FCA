# Contrato del asistente con varios puntos de caudal

> Para el diseñador de interfaz. La lógica está hecha y probada (`tests/ElectronicaLab.Tests/Wizard/MultiPointCalibrationTests.cs`,
> `tests/ElectronicaLab.Tests/Series/MultiPointSeriesTests.cs` y `SeriesDraftMigrationTests.cs`). Las vistas actuales
> (`src/ElectronicaLab.Desktop/Views/Wizard/*PageView.xaml`) son funcionales mínimas: la tira de puntos de la página 1 y las
> tablas resumen de las páginas 2 y 3 se pueden rehacer enteras respetando estos enlaces. Arquitectura: `docs/arquitectura.md`
> §13; decisión: ADR 0011. Sin lógica en el code-behind: lo que haga falta se pide como propiedad o comando del ViewModel.

## 1. Cómo trabaja el usuario

1. Configura una vez lo común (método, KF del patrón, KF del IBP, T, N) y arma el FCA3100.
2. Ajusta a mano el caudal de su línea de flujo y pulsa **Iniciar**: se miden las N filas de T segundos del **punto
   seleccionado** (igual que antes).
3. Al terminar el punto («Medición finalizada»), ajusta la línea a otro caudal, pulsa **Siguiente caudal** (crea el punto
   k+1 vacío y lo selecciona) y vuelve a pulsar **Iniciar**. Así hasta 10 puntos (los 10 bloques de la planilla).
4. Puede volver a cualquier punto para ver su tabla y completar T/P (y la densidad del patrón del punto en masa–volumen).
5. **Siguiente** (paso 2) solo avanza si todos los puntos tienen sus filas y datos manuales; si no, dice punto y fila.
6. Pasos 2 y 3: tabla resumen (un renglón por punto); al elegir un renglón se muestra el detalle de ese punto (filas,
   presupuesto de incertidumbre y su ambiente inicial y final).

No se escribe ningún caudal nominal: la etiqueta de cada punto es automática, «Punto k · Q = 150,45 L/min» (caudal medio
medido del IBP), o «Punto k» si aún no tiene filas.

## 2. Página 1 · `AcquisitionPageViewModel`

Todo lo que ya existía sigue igual (conexión, KF, T, N, `Rows`, `StatusText`, `InfoText`, `ProcedureNotesText`,
`StartCommand`, `StopCommand`, `FinishCommand`, `ExportCommand`…). Lo que antes era «de la serie» ahora es **del punto
seleccionado** (`Rows`, `ReferenceDensityText`, `IsFinished`, `CompletedCount`, `CompletedSummary`).

### Propiedades nuevas o con significado nuevo
| Propiedad | Tipo | Uso |
|---|---|---|
| `Points` | `ObservableCollection<FlowPointViewModel>` | Puntos de caudal en orden (máx. 10). Tira de pestañas / lista horizontal encima de la tabla. |
| `SelectedPoint` | `FlowPointViewModel?` (TwoWay) | Punto cuya tabla se ve y que mide «Iniciar». Mientras se mide, el cambio se rechaza (la vista vuelve sola al punto en curso). `null` se ignora. |
| `SelectedPointIndex` | `int` | Índice del punto seleccionado (solo lectura). |
| `CanChangePoint` | `bool` | `false` mientras se mide: deshabilitar la lista de puntos. |
| `HasMultiplePoints` | `bool` | Hay más de un punto (p. ej. destacar la tira o mostrar «Punto 2 de 3»). |
| `PointsSummary` | `string` | «Punto 2 de 3». |
| `MaxPoints` | `int` (estático) | 10. En XAML: `{x:Static wizard:AcquisitionPageViewModel.MaxPoints}`. |
| `Rows` | `ObservableCollection<SeriesRowViewModel>` | Filas **del punto seleccionado** (cambia de instancia al cambiar de punto; se notifica). |
| `ReferenceDensityText` | `string` (TwoWay, `LostFocus`) | Densidad del patrón **del punto seleccionado** (solo masa–volumen; planilla `G21`, `G38`… una por bloque). Rótulo sugerido: «Densidad patrón del punto k [kg/m³]». |
| `ReferenceDensityError` | `string?` | Error de la densidad del punto seleccionado. |
| `IsFinished` | `bool` | El punto seleccionado está cerrado. |
| `CompletedCount` / `CompletedSummary` | `int` / `string` | Del punto seleccionado. |
| `CanEditSettings` | `bool` | Igual que antes, pero bloquea método/KF/T/N en cuanto **algún punto** tiene una fila medida. |

### Comandos
| Comando | Activo cuando | Qué hace | AutomationId sugerido |
|---|---|---|---|
| `StartCommand` | no se mide y el punto seleccionado no está terminado | Mide las filas pendientes del punto seleccionado. | `StartButton` |
| `FinishCommand` | el punto seleccionado tiene filas completas y no está terminado | Cierra el punto (confirmación). | `FinishButton` |
| `AddPointCommand` (async) | no se mide, la configuración está fijada, hay menos de 10 puntos y **todos** están terminados | «Siguiente caudal»: crea el punto k+1 con N filas vacías, lo selecciona, lo autoguarda y lo audita. | `AddPointButton` |
| `RemovePointCommand` (async) | no se mide y hay más de un punto | «Eliminar punto»: confirmación peligrosa; quita el punto seleccionado, renumera, autoguarda y audita. Si ya no queda ninguna fila medida, desbloquea la configuración. | `RemovePointButton` |
| `ResetCommand` (async) | no se mide | «Restablecer»: con un punto, igual que antes («Restablecer la tabla»); con varios, «Restablecer el punto»: borra solo las filas del punto seleccionado (confirmación peligrosa). | `ResetButton` |
| `ResetAllCommand` (async) | no se mide y hay más de un punto o alguna fila medida | «Restablecer todo»: confirmación peligrosa; deja un único punto vacío, desbloquea la configuración y borra el borrador. | `ResetAllButton` |
| `ExportCommand` | igual que antes | Exporta **todos** los puntos (Excel: «Resumen» + una hoja por punto; CSV: columna «Punto»). | `ExportButton` |

Sugerencias: «Siguiente caudal» junto a «Iniciar» cuando el punto actual está terminado (es la acción siguiente natural);
«Eliminar punto» y «Restablecer todo» como acciones secundarias peligrosas (`Style.Button.GhostDanger`).

### `FlowPointViewModel` (un punto; elemento de `Points`)
| Propiedad | Tipo | Uso |
|---|---|---|
| `Number` | `int` | 1..10 (se renumera al eliminar). |
| `Label` | `string` | «Punto 2 · Q = 300,45 L/min» o «Punto 2». Texto principal de la pestaña. |
| `StatusText` | `string` | «Sin medir», «1 de 5 filas», «Terminado · 5 fila(s)». Texto secundario de la pestaña. |
| `IsFinished` | `bool` | Para un indicador (✓) en la pestaña. |
| `CompletedCount` | `int` | Filas completas. |
| `HasMeasuredRows` | `bool` | Tiene alguna fila medida. |
| `MeanUnderTestFlow` | `double?` | Caudal medio del IBP [L/min]. |
| `Rows` | `ObservableCollection<SeriesRowViewModel>` | Filas del punto (las mismas que `Rows` de la página cuando está seleccionado). |
| `ReferenceDensityText` / `ReferenceDensityError` | `string` / `string?` | Densidad del punto. |
| `AmbientInitial` / `AmbientFinal` | `AmbientReading?` | Ambiente del punto (se escribe en la página 3; solo lectura aquí). |

AutomationId sugeridos: la lista `PointsList`; cada elemento `Point{Number}` (`Point1`, `Point2`…), con
`AutomationProperties.Name = Label`.

## 3. Página 2 · `ResultsPageViewModel`

| Propiedad | Tipo | Uso | AutomationId sugerido |
|---|---|---|---|
| `PointSummaries` | `IReadOnlyList<PointSummaryRow>` | Tabla resumen, un renglón por punto (se sustituye la lista entera en cada recálculo). | `PointSummaryGrid` |
| `SelectedPointIndex` | `int` (TwoWay) | Renglón elegido = punto cuyo detalle se muestra. Compartido con la página 3. Valores fuera de rango (p. ej. −1 al sustituir la lista) se ignoran y el ViewModel vuelve a notificar el índice correcto. | — |
| `SelectedPointTitle` | `string` | «Punto 2 · Q = 300,45 L/min» (título del detalle). | `SelectedPointTitle` |
| `HasMultiplePoints` | `bool` | Mostrar u ocultar la tabla resumen con un solo punto, si se prefiere. | — |
| `Outcome`, `RowResults`, `Warnings`, `HasWarnings`, `ErrorMessage`, `ReferenceFlowHeader`, `MethodText` | (como antes) | Ahora son **del punto seleccionado**. | (como antes) |
| `Standards`, `SelectedStandard`, `IsStandardExpired` | (como antes) | El patrón es común a todos los puntos. | `StandardSelector` |

`PointSummaryRow`: `Index`, `Number`, `Label`, `RowCount`, `Flow` (caudal IBP [L/min] que informa el motor),
`MeterFactor`, `MeterFactorUncertainty`, `ErrorPercent`, `ErrorUncertaintyPercentPoints`, `CorrectedKFactor`,
`UncertaintyPercent` (U relativa informada, con el piso de CMC si se aplicó), `StatusText` («Calculado» o el motivo por el
que el punto no se pudo calcular), `IsValid` (para resaltar en rojo los no calculados). Los valores numéricos son `null`
cuando `IsValid` es `false`.

«Siguiente» (barra inferior) solo pasa al paso 3 si **todos** los puntos se calcularon; si no, un mensaje dice qué punto
falla y por qué.

## 4. Página 3 · `UncertaintyPageViewModel`

| Propiedad | Tipo | Uso | AutomationId sugerido |
|---|---|---|---|
| `PointSummaries`, `SelectedPointIndex`, `SelectedPointTitle`, `HasMultiplePoints` | (como en la página 2) | La misma selección que la página 2. | `UncertaintyPointSummaryGrid` |
| `InitialTemperatureText`, `InitialHumidityText`, `InitialPressureText`, `FinalTemperatureText`, `FinalHumidityText`, `FinalPressureText` | `string` (TwoWay, `LostFocus`) | Ambiente inicial y final **del punto seleccionado** (la planilla los toma por bloque, `'Protocol RP'!C20:E21`, `C37:E38`…). Al cambiar de punto, los campos muestran el ambiente de ese punto. Se guardan en el borrador. | `InitialTemperature`… (como antes); título del grupo `AmbientPointTitle` |
| Sensores, `ReferenceTemperatureText`, `CoverageFactorText`, `ApplyUncertaintyFloor` | (como antes) | **Comunes** a todos los puntos. | (como antes) |
| `Budget`, `Totals`, `MeterFactorResultText`, `ErrorResultText`, `CoverageText`, `Warnings`, `ErrorMessage` | (como antes) | Del punto seleccionado. | (como antes) |
| `ExportCommand` | — | Exporta a Excel: «Resumen» (datos comunes y un renglón por punto: caudal, MF ± U, E ± U, KF corregido ± U, U %) y, por punto, «Punto k», «MF y error Pk», «Incertidumbre Pk». Solo si todos los puntos se calcularon. | `ExportResultsButton` |

## 5. Textos que el usuario verá (para revisar tono)

- Punto nuevo: «Punto 2 listo: ajusta la línea de flujo al nuevo caudal y, cuando esté estable, pulsa «Iniciar».»
- Fin de punto: «Punto 2 terminado. Escribe la temperatura y la presión de cada fila. Para medir otro caudal, ajusta la
  línea y pulsa «Siguiente caudal». Cuando termines todos los puntos, pulsa «Siguiente».»
- «Siguiente» con datos pendientes: «Punto 2 · Fila 1: falta o no es válido → Presión IBP.»; punto vacío: «Punto 3:
  todavía no tiene filas medidas. Selecciónalo y pulsa «Iniciar», o quítalo con «Eliminar punto».»
- Confirmaciones: «Restablecer el punto», «Eliminar el punto», «Restablecer toda la calibración» (botón peligroso).

## 6. Pendiente del diseñador

- Estilo de la tira de puntos (pestañas con indicador de terminado, foco de teclado, contraste del texto secundario).
- Tablas resumen de las páginas 2 y 3 (resaltado del renglón elegido y de los puntos no calculados; ancho de columnas).
- Decidir si «Siguiente caudal» se muestra destacado cuando `IsFinished` es `true` en la tarjeta MEDICIÓN.
- Capturas nuevas en `docs/capturas/` (no se generaron en esta iteración).
