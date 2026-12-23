# ADR 0011: Varios puntos de caudal en una calibración

- **Estado:** Aceptado (ampliado el mismo día con las correcciones de QA de la iteración 3; ver §«Ampliación»)
- **Fecha:** 2026-11-24

## Contexto
El asistente medía una sola serie (un caudal). La planilla DMIC-LFL-PE-01/F01 tiene 10 bloques idénticos, uno por caudal,
con hasta 10 repeticiones cada uno (INFORME-ECUACIONES §1 y §13). El usuario ajusta el caudal a mano en su línea y quiere
medir varios caudales en la misma calibración pulsando «Iniciar» en cada uno. Hay un usuario midiendo con el formato de
borrador anterior.

## Decisión
1. Modelo `CalibrationDocument` = configuración común + lista de `FlowPointDocument` (máx. 10). Se comprobó en el libro qué
   es por bloque: filas, **densidad del patrón** (`'Protocol RP'!G21`, `G38`…; `Uncertainty!L76` usa `$G$38`) y **ambiente
   inicial/final** (`C20:E21`, `C37:E38`…; `Uncertainty!B70 = 'Protocol RP'!C37`). Comunes: método, KF del patrón y del
   IBP, T. de referencia y patrón (`G11:G16`, iguales en todos los bloques), T, N, sensores, k y piso de CMC.
2. Cálculo: el motor se ejecuta una vez por punto con el adaptador existente (`CalibrationCalculator.Calculate`), sin
   modificar la copia de FlujoCal, cuyo `Servicio` solo admite una densidad del patrón. Cada punto usa exactamente las
   fórmulas de una serie.
3. Borrador versionado (`Version` = 2) en el mismo `serie-borrador.json`; el formato 1 se migra a «Punto 1» al leer y se
   conserva intacto en `serie-borrador.v1.json` la primera vez que se guarda encima. Pruebas con borradores reales del
   formato 1 generados con el código anterior (`tests/ElectronicaLab.Tests/Series/Fixtures`).
4. Página 1: «Siguiente caudal» solo con todos los puntos terminados; «Restablecer» actúa sobre el punto seleccionado;
   «Eliminar punto» y «Restablecer todo» con confirmación. La configuración común queda bloqueada mientras exista alguna
   fila medida. Páginas 2 y 3: tabla resumen por punto y detalle del punto elegido (selección compartida). El ambiente se
   sigue escribiendo en la página 3, ahora para el punto elegido, y se autoguarda en el borrador.
5. Exportación: «Resumen» + hojas por punto; CSV con columna «Punto». Auditoría: `CalibrationPointAdded` y
   `CalibrationPointRemoved` (se guardan como texto en la BD: sin migración).

## Consecuencias
- Con un solo punto la app mide y valida como antes (mismos mensajes, sin prefijo), pero los archivos exportados cambian de
  forma: las hojas pasan a «Resumen»/«Punto 1»/«MF y error P1»/«Incertidumbre P1» y el CSV gana la columna «Punto».
- Una versión anterior de la app no carga un borrador del formato 2 (lo ignora y lo sobrescribiría al medir): la copia
  `serie-borrador.v1.json` (o `serie-borrador.v1-AAAAMMDD-HHMMSS.json` si ya había otra) y las copias automáticas de
  `respaldos\` permiten volver atrás. Si se usa una versión anterior con la misma base de datos, las entradas
  de auditoría nuevas son de un tipo que esa versión no conoce.
- Se mantiene `SeriesSettingsValidator.MaxRowCount` = 30 (no se redujo a 10 como la planilla para no invalidar borradores
  en uso); pendiente de decisión del usuario.

## Ampliación (correcciones de `docs/qa/informe-iteracion-3.md` y respaldo automático del borrador)
- **Contrato `ISeriesDraftStore` (no aditivo para implementaciones):** nuevos `OpenAsync` (lo usa la página 1 al cargar:
  copia automática y cuarentena, devuelve `SeriesDraftOpenResult` con `SeriesDraftOpenStatus` None/Loaded/Unreadable/
  NewerVersion y el nombre de la copia), `BackUpAsync` y la constante `MaxBackups` = 20. `LoadAsync` sigue siendo de solo
  lectura. `SaveAsync` documenta que lanza `IOException` si no puede hacer la copia obligatoria.
- **Copia automática** (aprobada por el usuario): `respaldos\serie-borrador-AAAAMMDD-HHMMSS-mmm.json` al abrir la app si
  hay borrador (antes de migrar o guardar encima) y al pulsar «Siguiente caudal»; sin duplicar la última; rotación de 20.
- **Formato 1** (QA3-001, QA3-010): `Version` ≤ 1 también es formato 1; si `serie-borrador.v1.json` ya existe con otro
  contenido se crea `serie-borrador.v1-AAAAMMDD-HHMMSS.json`.
- **Borrador ilegible o más nuevo** (QA3-002, QA3-010): copia de cuarentena en `respaldos\` antes de escribir encima (si
  no se puede, no se escribe) y aviso al usuario al abrir. Escritura con `WriteThrough` + `Flush(true)` del temporal.
- **Restablecer** (QA3-003, QA3-004): borra también la densidad y el ambiente del punto; con filas medidas se audita como
  `CalibrationPointRemoved` con `accion=restablecer-punto`/`restablecer-todo` (`ICalibrationPointAudit.PointResetAsync`,
  nuevo).
- **Estado del punto** (QA3-005, QA3-006, QA3-008): `FlowPointViewModel.HasMissingManualData`/`MissingDataText` y
  `StatusText` «Completo · n filas»/«Faltan T/P (k)»; `AcquisitionPageViewModel.ResetLabel`; en la página 3 el ambiente a
  medio escribir se conserva por punto y se avisa (`UncertaintyPageViewModel.IncompleteAmbientText`).
- **CSV** (QA3-009): la neutralización de fórmulas incluye tabulador y retorno de carro; columnas y formato sin cambios.
