---
name: intuitive-ux
description: "Guía para que cualquier aplicación (escritorio WPF/Avalonia, web Blazor o HMI industrial) sea intuitiva para usuarios no técnicos: heurísticas de usabilidad de Nielsen, flujo de tareas, textos claros en español, estados de carga/vacío/error, prevención de errores, accesibilidad WCAG 2.2 AA, primeros pasos (onboarding) y ayuda contextual. Úsala al diseñar o revisar cualquier pantalla, formulario, mensaje o flujo de usuario."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Basada en las 10 heurísticas de usabilidad de Jakob Nielsen (Nielsen Norman Group, https://www.nngroup.com),
  WCAG 2.2 (W3C, https://www.w3.org/TR/WCAG22/) y las guías de Fluent Design (Microsoft).
  Para pantallas de planta ver además industrial-hmi-scada.
-->

# Aplicaciones intuitivas

**Prueba de los 5 segundos:** al ver una pantalla, el usuario debe poder decir *dónde está*, *qué puede hacer* y *qué está pasando*. Si no, hay que simplificar.

## Antes de dibujar: la tarea

1. ¿Quién la usa? (operador con guantes, administrativo, técnico de mantenimiento, cliente externo).
2. ¿Qué intenta lograr en esta pantalla? Escríbelo en una frase: "Registrar un lote producido".
3. ¿Cuál es la acción principal? Debe ser **una**, visible y destacada (botón primario).
4. ¿Qué hace con más frecuencia? Eso va arriba y a un clic. Lo raro va en "Más opciones".

## Las 10 heurísticas, aplicadas

| # | Heurística | Cómo se ve en la app |
|---|---|---|
| 1 | Visibilidad del estado | Indicador de carga, "Guardado ✓", estado de conexión con PLC/servidor, barra de progreso con porcentaje |
| 2 | Lenguaje del usuario | "Cliente", "Lote", "Bomba 1", no "Entity", "Record", "DB10.DBX0.1" |
| 3 | Control y libertad | Cancelar siempre visible, Deshacer en acciones reversibles, Atrás sin perder datos |
| 4 | Consistencia | Mismo botón en el mismo lugar, mismos colores y palabras en todas las pantallas |
| 5 | Prevención de errores | Controles que impiden lo inválido (selector de fecha, rango en sliders), confirmación en acciones destructivas o físicas |
| 6 | Reconocer mejor que recordar | Listas desplegables con búsqueda, valores recientes, autocompletado |
| 7 | Flexibilidad | Atajos de teclado (Ctrl+S, Ctrl+F, Enter, Esc) para usuarios expertos |
| 8 | Diseño minimalista | Solo lo necesario para la tarea; agrupar con espacio en blanco, no con cajas y líneas |
| 9 | Ayudar con los errores | Mensaje junto al campo, qué pasó y cómo arreglarlo |
| 10 | Ayuda y documentación | Tooltips en iconos, "?" contextual, guía rápida de primeros pasos |

## Textos que se entienden

- Botones con **verbo + objeto**: "Guardar receta", "Arrancar línea", no "Aceptar" / "OK".
- Mensajes de error: **qué pasó + por qué + qué hacer**.
  - Mal: "Error 0x80004005".
  - Bien: "No se pudo conectar con el PLC de la Línea 2. Revisa el cable de red o avisa a mantenimiento. Reintentando en 5 s..."
- Confirmaciones con la consecuencia: "¿Eliminar el cliente Ana López? Se borrarán también sus 12 pedidos. Esta acción no se puede deshacer." Botones: "Eliminar cliente" / "Cancelar".
- Frases cortas, tuteo o usted de forma **consistente** (pregunta al usuario cuál prefiere), sin jerga técnica.
- Números con el formato local (1.234,56 en es-ES), fechas legibles ("hoy 14:32", "6 nov 2026").

## Estados de cada pantalla

Diseña siempre los cinco:

1. **Cargando**: skeleton o spinner con texto ("Cargando pedidos...").
2. **Vacío**: explica y ofrece la acción ("Aún no hay recetas. **Crear la primera receta**").
3. **Con datos**: el caso normal.
4. **Error**: qué pasó y botón "Reintentar".
5. **Sin permiso / desconectado**: por qué no puede y a quién acudir.

## Formularios

- Una columna, etiquetas encima o a la izquierda alineadas, orden lógico de tabulación.
- Marca lo opcional (menos frecuente) en lugar de lo obligatorio, o sé consistente.
- Valida al salir del campo, no mientras escribe; muestra el error junto al campo.
- Valores por defecto sensatos. Guarda borradores en formularios largos.
- Agrupa en pasos (asistente) si hay más de ~7–9 campos.

## Accesibilidad (WCAG 2.2 AA)

- Contraste ≥ 4.5:1 en texto normal, ≥ 3:1 en texto grande e iconos.
- Todo usable con teclado; foco visible; orden lógico.
- Objetivos clicables ≥ 24×24 px (WCAG 2.2) y ≥ 44×44 px en pantallas táctiles.
- Nombre accesible en controles sin texto (`AutomationProperties.Name` en WPF, `aria-label` en web).
- Respeta el tamaño de fuente y el modo de alto contraste del sistema.

## Primeros pasos

- Pantalla de bienvenida o tour corto (3–4 pasos, saltable) la primera vez.
- Datos de ejemplo o modo demo/simulación para explorar sin miedo.
- "¿Qué hay de nuevo?" breve tras una actualización.

## Validar con personas

- Pide a 3–5 usuarios reales que hagan 3 tareas sin ayuda y observa dónde dudan. Eso encuentra la mayoría de problemas graves.
- Mide: ¿completó la tarea?, ¿cuánto tardó?, ¿cuántos errores?

## Lista de verificación

- [ ] ¿Una acción principal clara por pantalla?
- [ ] ¿Textos en el lenguaje del usuario, botones con verbo?
- [ ] ¿Cinco estados diseñados (cargando, vacío, datos, error, sin permiso)?
- [ ] ¿Errores prevenidos y, si ocurren, explicados con solución?
- [ ] ¿Accesible con teclado y con contraste suficiente?
- [ ] ¿Se puede deshacer o cancelar?
