---
name: latex-technical-docs
description: "Recetas de LaTeX para documentar software .NET de escritorio, web e industrial con la plantilla del equipo (documentacion.sty, arc42, C4): compilar con latexmk, listados de C#/XAML/JSON, escapar identificadores, tablas de endpoints, listas de tags, de alarmas y de E/S, diagramas TikZ (C4, secuencia, máquina de estados, zonas de red) y solución de errores de compilación. Úsala al escribir o compilar documentación técnica en LaTeX, junto con el agente latex-docs-writer."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Complementa al agente latex-docs-writer y a su plantilla (agentes/plantilla-latex/), que define
  las macros \codigo, \ruta, \pendiente, los entornos archivos/miembros/nota/advertencia/seguridad,
  los lenguajes de listings CSharpModerno y XAML y los estilos TikZ c4* y seq*.
  Estructura de referencia: arc42 (CC BY-SA 4.0, https://arc42.org) y C4 (CC BY 4.0, https://c4model.com).
-->

# Documentación técnica en LaTeX

La plantilla y el flujo (documentación viva + un archivo por modificación) los define el agente `latex-docs-writer`. En el paquete de instalación la plantilla viaja dentro de esta skill, en `plantilla-latex/docs/latex/`. Esta skill añade **recetas** para casos de escritorio, web e industriales.

## Compilar

```bash
cd docs/latex
latexmk -pdf main.tex                                   # documento completo (salida en build/)
latexmk -pdf modificaciones/0002-2026-11-07-alarmas.tex # una modificación sola (subfiles)
latexmk -c                                              # limpia temporales
```

Sin LaTeX instalado: Windows → MiKTeX (instala paquetes al vuelo); Linux → `texlive-latex-extra`, `texlive-lang-spanish`, `latexmk`. Si no se puede compilar, se entregan los `.tex` y **se dice que no se compiló**.

## Escapar texto de código

| En el texto | Escribe |
|---|---|
| Identificador `_camelCase`, `List<T>`, `#region` | `\codigo{_camelCase}`, `\codigo{List<T>}` |
| Ruta de archivo | `\ruta{src/MiApp.Wpf/Views/MainView.xaml}` |
| `%`, `&`, `#`, `_`, `$` sueltos | `\%`, `\&`, `\#`, `\_`, `\$` |
| `{` `}` | `\{` `\}` |
| `~`, `^`, `\` | `\textasciitilde`, `\textasciicircum`, `\textbackslash` |

`\codigo` usa `\detokenize`: no admite llaves desbalanceadas; en ese caso usa `\lstinline|...|`.

## Listados

```latex
\begin{lstlisting}[language=CSharpModerno,caption={Escritura validada de consigna},label={lst:setpoint}]
public async Task<WriteResult> WriteAsync(double value, CancellationToken ct) { ... }
\end{lstlisting}

\lstinputlisting[language=XAML,firstline=10,lastline=40,caption={Vista de tanque}]{../../src/MiApp.Wpf/Views/TankView.xaml}
```

Para JSON (`appsettings.json`, lista de tags), define una vez en el preámbulo del capítulo o pide añadirlo a `documentacion.sty`:

```latex
\lstdefinelanguage{JSON}{morestring=[b]", morecomment=[l]{//}, literate={:}{{{\color{docAzul}:}}}1}
```

Cita fragmentos cortos (10–40 líneas) y explica **qué hacen**; la referencia completa está en el código.

## Tablas para aplicaciones web

```latex
\begin{longtable}{@{}l >{\raggedright\arraybackslash}p{0.32\linewidth} l >{\raggedright\arraybackslash}p{0.30\linewidth}@{}}
\toprule \textbf{Método} & \textbf{Ruta} & \textbf{Rol} & \textbf{Descripción} \\ \midrule \endhead
GET  & \codigo{/api/production-orders/{id}} & Operador   & Devuelve una orden. 404 si no existe. \\
POST & \codigo{/api/production-orders}      & Supervisor & Crea una orden. 400 con ProblemDetails si no es válida. \\
\bottomrule
\end{longtable}
```

## Tablas para aplicaciones industriales

Lista de tags (variables de proceso):

```latex
\begin{longtable}{@{}l l l l l c@{}}
\toprule \textbf{Tag} & \textbf{Dirección} & \textbf{Tipo} & \textbf{Unidad} & \textbf{Rango} & \textbf{Escr.} \\ \midrule \endhead
\codigo{Line1.Tank1.Level} & \codigo{DB10.DBD4} & Float32 & \% & 0--100 & No \\
\codigo{Line1.Pump1.Start} & \codigo{DB10.DBX0.0} & Bool & -- & -- & Sí \\
\bottomrule
\end{longtable}
```

Lista de alarmas (ISA-18.2): columnas `Id · Tag · Condición · Límite · Prioridad · Mensaje · Acción del operador`.
Lista de E/S y comunicaciones: `Equipo · IP/Puerto · Protocolo · Rack/Slot o Unit Id · Periodo de muestreo · Seguridad`.
Matriz de roles: `Acción × Rol` con ✓ (en LaTeX `$\checkmark$` con `amssymb`, o simplemente "Sí").

Si un dato no está en el código ni en la configuración (p. ej. la acción del operador), usa `\pendiente{validar con ingeniería de proceso}`.

## Diagramas TikZ con los estilos de la plantilla

Contenedores C4 de una solución industrial:

```latex
\begin{tikzpicture}[node distance=1.2cm and 1.6cm]
  \node[c4persona] (op) {Operador\\[2pt]\scriptsize Supervisa la línea};
  \node[c4contenedor, right=of op] (hmi) {HMI WPF\\[2pt]\scriptsize Pantallas y alarmas};
  \node[c4contenedor, right=of hmi] (acq) {Servicio de adquisición\\[2pt]\scriptsize Worker .NET};
  \node[c4externo, right=of acq] (plc) {PLC S7-1500};
  \node[c4bd, below=of acq] (db) {Histórico\\[2pt]\scriptsize PostgreSQL};
  \draw[c4rel] (op) -- node[c4etq, above] {usa} (hmi);
  \draw[c4rel] (hmi) -- node[c4etq, above] {gRPC/eventos} (acq);
  \draw[c4rel] (acq) -- node[c4etq, above] {S7 / OPC UA} (plc);
  \draw[c4rel] (acq) -- node[c4etq, right] {escribe} (db);
\end{tikzpicture}
\leyendac{Cada caja es un proceso desplegable; las flechas indican quién inicia la comunicación.}
```

Máquina de estados (ciclo de una alarma) con nodos simples:

```latex
\begin{tikzpicture}[estado/.style={rectangle,rounded corners=6pt,draw=docAzul,thick,fill=docAzul!8,
    font=\sffamily\footnotesize,align=center,minimum width=2.8cm,minimum height=8mm}, node distance=1.4cm and 2.2cm]
  \node[estado] (n) {Normal};
  \node[estado, right=of n] (au) {Activa\\sin reconocer};
  \node[estado, below=of au] (aa) {Activa\\reconocida};
  \node[estado, below=of n] (ru) {Normalizada\\sin reconocer};
  \draw[seqmsg] (n) -- node[c4etq, above] {condición} (au);
  \draw[seqmsg] (au) -- node[c4etq, right] {reconocer} (aa);
  \draw[seqmsg] (au) -- node[c4etq, above, sloped] {fin condición} (ru);
  \draw[seqmsg] (aa) -- node[c4etq, below, sloped] {fin condición} (n);
  \draw[seqmsg] (ru) -- node[c4etq, left] {reconocer} (n);
\end{tikzpicture}
```

Zonas de red (IEC 62443): usa `c4limite` con `fit` para encerrar cada zona y `c4rel` para los conductos, etiquetando protocolo y puerto.

## Capítulos según el tipo de aplicación

| Tipo | Añade en la documentación viva |
|---|---|
| Escritorio | Mapa de pantallas y navegación, atajos de teclado, instalación y actualización |
| Web | Tabla de endpoints, roles y políticas, hubs SignalR, despliegue y variables de entorno |
| Industrial | Lista de tags, alarmas, E/S y comunicaciones, jerarquía de pantallas HMI, zonas de red, procedimiento de modo simulación, límites de responsabilidad (qué hace el PLC y qué la app) |

## Errores de compilación frecuentes

| Mensaje | Causa y solución |
|---|---|
| `Missing $ inserted` | `_` o `^` sin escapar fuera de `\codigo` |
| `Undefined control sequence` | Macro mal escrita o paquete no cargado; mira la línea en `build/*.log` |
| `File 'subfiles.sty' not found` | Falta el paquete: MiKTeX lo instala, en TeX Live instala `texlive-latex-extra` |
| `Runaway argument` | Llave sin cerrar, a menudo dentro de `\codigo{...}` |
| Acentos raros en listados | Carácter no mapeado en `literate` de `documentacion.sty`; añádelo ahí |
| `Reference ... undefined` | Compila otra vez (latexmk lo hace solo) o revisa el `\label` |

## Lista de verificación

- [ ] ¿Compila `main.tex` y la modificación sola, o se dijo que no se pudo compilar?
- [ ] ¿Identificadores y rutas con `\codigo`/`\ruta`?
- [ ] ¿Tablas de tags/alarmas/endpoints sacadas de la configuración real, sin inventar?
- [ ] ¿Cada diagrama con leyenda?
- [ ] ¿Lo desconocido marcado con `\pendiente{...}`?
