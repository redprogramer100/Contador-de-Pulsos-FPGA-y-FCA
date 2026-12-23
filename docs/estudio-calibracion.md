# Estudio: integración de la calibración de medidores de flujo en Electrónica Lab

> Solo lectura y análisis (2026-11-09). Fuentes consultadas sin modificarlas, en `..\calculos\`: `CLAUDE.md`,
> `INFORME-ECUACIONES.md`, `DMIC-LFL-PE-04 Procedimiento para calibracion de medidores de flujo V.4.pdf`,
> `informe\informe.tex`, `app\` (FlujoCal: README, `FlujoCal.Core` y pruebas). No hizo falta abrir la planilla `.xlsm`:
> `INFORME-ECUACIONES.md` ya transcribe sus fórmulas con referencias de celda.
> También se usó el manual del programador del FCA3000/FCA3100 (`manualFCA\`).

## 1. El procedimiento, paso a paso (DMIC-LFL-PE-04 V.04, método de comparación dinámica)

Alcance: medidores de líquido de 10 a 100 m³/h, DN 50–100, de tipo másico o volumétrico (Coriolis, electromagnético,
turbina, desplazamiento positivo). Fluido: agua cruda. Patrones: Coriolis DN 80 (F PR 03, CENAM), electromagnético DN 80
(F PR 02) y Coriolis DN 50 (F PT 19).

| # | Etapa | Qué se hace | Qué debería registrar o controlar la app |
|---|---|---|---|
| 1 | Requisitos previos (9.1) | Patrón calibrado con agua; IBP limpio, identificado (marca, serie, código) y con sus accesorios. El agua del tanque debe estar a menos de 30 °C y variar menos de 5 °C en toda la calibración. | Ficha del servicio y del IBP; aviso si el certificado del patrón está vencido (FlujoCal ya lo hace). |
| 2 | Instalación (9.2) | IBP entre tramos rectos (≥10 D limpios aguas arriba y abajo), sensores de T y P en el patrón y en el IBP, todo alineado y nivelado. | Lista de verificación (checklist) firmada antes de medir. |
| 3 | Operaciones previas (9.3) | Revisar fugas, abrir válvulas, recircular ≥30 min al caudal máximo del IBP (sin pasar el del patrón), conectar las salidas de pulsos y comprobarlas con osciloscopio, encender el contador y la PC (30 min de estabilización térmica), hacer el cero si el IBP es Coriolis (DMIC-LFL-IT-14) y fijar la presión de línea a ≈1 bar. | Temporizador de estabilización de 30 min; **verificación de pulsos con la "Lectura de prueba" del panel FCA3100**. |
| 4 | Puntos de calibración (9.4) | Los fija el cliente. Por defecto: 10, 30 y 60 m³/h y repetir 10 m³/h (volumétrico), o su equivalente másico. | Plan de puntos editable por servicio. |
| 5 | Condiciones (9.5–9.6) | Laboratorio a 16 ± 5 °C, 45 ± 20 %HR y 665 ± 5 hPa. Caudal estable ±5 %. Agua entre 0,1 y 30 °C, ≤1 °C entre puntos y ≤5 °C en total. Presión de línea entre 1 y 2 bar. | Validaciones automáticas con aviso (no bloqueo) sobre cada repetición. |
| 6 | Mediciones (9.7) | Empezar por el caudal más alto. Por repetición: pulsos del patrón y del IBP, T y P en ambos, densidad y caudal del patrón, y tiempo de prueba (**≥2 min**). **Al menos 4 repeticiones** por caudal. Condiciones ambientales al inicio y al final. Una repetición extra de aseguramiento de calidad (DMIC-LFL-IT-06). | Adquisición de una repetición = un ciclo de compuerta del FCA3100 (ver §2). |
| 7 | Mensurando (9.8) | MF y K corregido del IBP con correcciones CTL/CPL (Tanaka, compresibilidad). | Motor de cálculo (§3). |
| 8 | Incertidumbre (10) | GUM: tipo A (repetibilidad) y tipo B, combinada, k = 2 (95,45 %); el procedimiento menciona Welch-Satterthwaite. | Presupuesto por punto (FlujoCal). |
| 9 | Certificado | Datos del cliente e IBP, patrones y trazabilidad, ambiente, resultados por punto (Q, V, N, T, P, KF, MF, E %, U %), gráficas MF y E frente a Q, observaciones y firma. | PDF de 3–4 páginas (FlujoCal ya lo genera con QuestPDF). |

## 2. Qué debe adquirir la app del FCA3100 en cada repetición

**Datos por repetición y punto de caudal** (lo que pide 9.7 y usa el modelo de FlujoCal, `Repeticion`):

| Dato | Fuente | Comentario |
|---|---|---|
| `Np` pulsos del patrón | FCA3100 canal A (totalizado) | Entra directo en MF. Su incertidumbre en la planilla es ±2 pulsos (uniforme). |
| `Nm` pulsos del IBP | FCA3100 canal B (totalizado, **misma compuerta**) | Entra directo en MF. |
| `t` tiempo de prueba [s] | Duración de la compuerta | Solo entra en el caudal reportado `Q = (Nm/KFm)/t·60`, **no en MF**. |
| `f_A`, `f_B` [Hz] | Derivadas: `N/t` | Para mostrar el caudal en tiempo real y comprobar la estabilidad de ±5 %. |
| T y P del agua en el patrón y en el IBP; densidad del patrón | **No vienen del FCA3100** | Hoy la app no tiene esas entradas (ver preguntas). |
| Ambiente inicial y final | Termohigrómetro (hoy simulado) | Corregido con la recta del certificado de la estación. |

**¿Totalizar con compuerta o leer cada T segundos?** Recomendación: **totalizar A y B a la vez con una sola compuerta**
(`CONF:TOT:CONT (@1),(@2)`, `INIT:CONT ON`, `TOT:GATE ON` … `TOT:GATE OFF`, `FETC:ARR? -1`). Es el modo que ya deja
armado el panel de conexión.

- Con la misma compuerta para los dos canales, `Np` y `Nm` se cuentan en el mismo intervalo exacto. El error de
  sincronización entre canales es cero, y es lo que importa para MF.
- Durante la repetición, leer `FETC:ARR? -1` cada 200–500 ms **sin detener el conteo**, para la vista en vivo
  (pulsos, frecuencia instantánea por diferencias y estabilidad del caudal). Esas lecturas son solo informativas: el
  resultado es la lectura final después de `TOT:GATE OFF`.
- Leer la frecuencia aparte (`CONF:FREQ`) obligaría a cambiar de modo y reconfigurar el equipo. No sirve durante el
  totalizado. La frecuencia media sale de N/t.
- **Tiempo de prueba:** abrir y cerrar la compuerta por USB tiene una latencia de algunos ms. En 120 s eso es un error
  relativo de ≈10⁻⁵, y solo afecta al caudal reportado. Si se quiere un tiempo exacto, el FCA3100 tiene parada
  temporizada por hardware en totalizado (`ARM:STOP:SOURce TIMer` + `ARM:STOP:TIMer <s>`; manual, pág. 2-33). Conviene
  probarla con el equipo real antes de adoptarla. Como alternativa, el tiempo puede medirse con `TimeProvider`
  (`Stopwatch`) entre `GATE ON` y `GATE OFF`.
- Criterio de parada: por tiempo (≥120 s, el mínimo del procedimiento) o por número de pulsos del patrón (p. ej. que la
  resolución de ±1 pulso quede por debajo de 1/10 de la incertidumbre objetivo). Se configura por servicio.
- Calidad del dato: si `FETC` falla o el cable se desconecta durante una repetición, esa repetición se marca **inválida**
  (no se guarda como buena) y la UI lo muestra. Así lo pide el ADR 0005.

## 3. Ecuaciones clave y reutilización del motor de FlujoCal

**Modelo (ec. 3 del PE-04, implementado en la planilla y en `FlujoCal.Core/Calculo/ModeloMF.cs`):**

- Volumen del patrón: `Vp = (Np/KFp) · (1000/ρp)* · MFp(Q) · CTLp · CPLp`. El factor (*) solo aplica en la configuración
  masa–volumen.
- Volumen del IBP: `Vm = (Nm/KFm) · CTLm · CPLm`.
- `MF = Vp / Vm`, `KFx = KFm / MF`, `E[%] = (1 − MF)·100`, `Q = (Nm/KFm)/t · 60`.
- `CTL = ρw(t)/ρw(Tref)` con Tanaka completo (corrección por presión atmosférica y por aire disuelto, `a5 = 999,972`).
- `CPL = 1/(1 − P·F(t))`, con `F(t) = (50,74 − 0,326 t + 0,00416 t²)·10⁻¹¹ Pa⁻¹`.
- `MFp(Q)` es un polinomio cúbico por patrón, ajustado a su certificado. Los sensores se corrigen por interpolación
  lineal en su certificado y el ambiente con una recta de regresión.
- Incertidumbre: 23 fuentes (masa–volumen) o 20 (volumétrico); coeficientes por diferencias finitas, `uc` como raíz de
  la suma de cuadrados, `U = k·uc`, Welch-Satterthwaite opcional y pisos de CMC de 0,07 % / 0,08 %.

**Ojo:** el panel actual de Electrónica Lab calcula `E = (V_IBP − V_patrón)/V_patrón·100 = (1/MF − 1)·100` (ADR 0005),
mientras que la planilla y FlujoCal usan `(1 − MF)·100`. Con MF = 0,995 dan +0,503 % y −0,500 %, de **signo opuesto**.
Hay que unificar la definición antes de emitir certificados (pregunta P1).

**Qué se puede reutilizar de FlujoCal (`app\src\FlujoCal.Core`, net8.0, sin WPF, 81 pruebas):**

| Parte | Reutilizable | Cómo |
|---|---|---|
| `Calculo/` (Agua, ModeloMF, Presupuesto, MotorCalculo, Resultados, OpcionesCalculo) | Sí: es el núcleo validado contra la planilla, con `ModoExcel` | Ver opciones abajo |
| `Modelo/` (Servicio, PuntoCaudal, Repeticion, Instrumentos) | Sí, como DTO de entrada del motor | Mapear desde las repeticiones adquiridas |
| `Persistencia/` (JSON de servicios, biblioteca de instrumentos) | Parcial | Electrónica Lab guarda datos en SQLite/archivos firmados; conviene una persistencia propia con auditoría |
| `Reportes/` (certificado PDF QuestPDF, gráficas SVG) | Sí | Desde Infrastructure (no desde Application) |

Opciones de integración:

1. **Referencia de proyecto** a `..\calculos\app\src\FlujoCal.Core` desde Infrastructure. Es lo más rápido. Riesgos:
   arrastra QuestPDF y ClosedXML a toda la app; acopla dos carpetas sin control de versiones (no hay git); FlujoCal no
   compila con `TreatWarningsAsErrors` + analizadores `latest-recommended`, y no conviene tocarlo.
2. **Copia controlada** (recomendada a corto plazo): copiar `Calculo/` y `Modelo/` a un proyecto nuevo
   `ElectronicaLab.Calibration` (net8.0, sin dependencias) con sus pruebas. Se anota en un ADR la versión de origen y se
   verifica con las mismas pruebas y los `ejemplos/*.json` de FlujoCal. `Reportes/` se copia a Infrastructure. Riesgo:
   dos copias divergentes; se mitiga declarando a Electrónica Lab como la copia viva.
3. **Librería común** (a medio plazo): extraer `FlujoCal.Calculo` como paquete NuGet local o proyecto compartido que
   usen las dos apps. Es lo más limpio, pero requiere modificar `calculos\`, cosa que hoy no está permitida.

Riesgos generales:

- **Licencia de QuestPDF:** la licencia Community es gratuita solo para organizaciones con ingresos anuales menores
  de 1 M USD. Hay que verificarla para Electrónica Lab.
- El modelo depende de sensores de T y P en la línea y de la densidad del patrón, que hoy no existen en la app.
- Los datos de la biblioteca de instrumentos están desactualizados: el patrón `FL PR 03` tiene el certificado vencido
  desde el 2026-07-04.
- `ModoExcel` debe quedar solo para contrastar certificados antiguos, nunca por defecto.
- Los nombres del modelo están en español (`PulsosPatron`…) y Electrónica Lab usa identificadores en inglés. Se puede
  resolver con un adaptador, sin renombrar el motor.

## 4. Plan de iteraciones propuesto

| It. | Entregable | Criterio de terminado |
|---|---|---|
| 0 (hecho) | Panel "Conexión FCA3100": buscar, conectar, configurar A/B, armar (conteo/frecuencia), lectura de prueba, ADR 0008 | Build sin advertencias, pruebas en verde, mensaje claro sin VISA |
| 1 | `Fca3100MeasurementSource : IMeasurementSource` sobre `IFca3100Client`: Start = `TOT:GATE ON`, muestreo con `FETC:ARR? -1` y Stop = `GATE OFF` + lectura final; calidad `Faulted` ante fallos; seleccionable con `Measurement:Source = Fca3100` | El panel de medición funciona igual con el simulador SCPI y con el equipo real; pruebas de desconexión a mitad de una medición |
| 2 | Motor de cálculo dentro de la solución (opción 2 del §3) + pruebas de equivalencia con los `ejemplos/` de FlujoCal; definición de error unificada | MF, KF, E y U idénticos a FlujoCal en los 4 ejemplos |
| 3 | Servicio de calibración: alta del servicio e IBP, plan de puntos, ejecución guiada por repetición (estabilización, ≥120 s, ≥4 repeticiones, validación de condiciones), persistencia y auditoría de cada repetición | Un servicio completo simulado de 3 puntos × 4 repeticiones, guardado y reanudable |
| 4 | Entradas de T y P (patrón e IBP), densidad del patrón y ambiente real (termohigrómetro / RS-485 del proyecto de grado) | Repeticiones con todas las magnitudes del modelo y su calidad |
| 5 | Resultados, presupuesto de incertidumbre, gráficas y certificado PDF; biblioteca de instrumentos con vencimientos | Certificado equivalente al de FlujoCal y revisado por el laboratorio |
| 6 | QA/FAT: pruebas con el FCA3100 real (generador de funciones conocido en A y B), contraste con un certificado ya emitido | Diferencia en MF < 1/10 de U |

## 5. Preguntas abiertas para el usuario

**Definiciones y alcance**

- **P1.** ¿Qué definición de error se usará en el certificado: `(1 − MF)·100` (planilla y FlujoCal) o
  `(V_IBP − V_patrón)/V_patrón·100` (panel actual)? Tienen signo opuesto.
- **P2.** ¿El mensurando a entregar es el K corregido (`KFx`), el MF, o los dos? ¿Para IBP volumétricos, másicos o
  ambos (configuraciones masa–volumen y volumen–volumen)?
- **P3.** ¿La app debe emitir el certificado oficial (reemplazando a FlujoCal o a la planilla) o solo adquirir los datos
  y exportarlos a FlujoCal?
- **P4.** ¿Se calibrará en IBMETRO (patrones F PR 03 / F PR 02 / F PT 19, alcance de 10–100 m³/h) o en otro banco? ¿Qué
  patrón concreto usarás y cuál es su K y su polinomio MFp vigente?

**Equipos y señales**

- **P5.** ¿Confirmas el mapeo A = patrón y B = IBP? ¿Alguna vez se intercambian (p. ej. un patrón con salida de
  frecuencia muy alta)?
- **P6.** ¿Qué frecuencia máxima de pulsos esperas de cada medidor en el caudal máximo? Sirve para decidir el filtro
  digital y comprobar la resolución en 120 s.
- **P7.** ¿Tu acondicionador entrega 0–5 V con flancos limpios y siempre con la masa común al FCA3100? ¿Alguna salida
  es de 0–12 V o de colector abierto?
- **P8.** ¿Qué papel tiene el contador FPGA (puerto serie) respecto al FCA3100: respaldo, otra bancada, o contraste
  simultáneo?
- **P9.** ¿Quieres usar la parada temporizada por hardware del FCA3100 (`ARM:STOP:TIMer`) para el tiempo de prueba, o
  basta con abrir y cerrar la compuerta desde la PC?
- **P10.** ¿Cómo se obtendrán la temperatura y la presión del agua en el patrón y en el IBP, y la densidad del patrón:
  entrada manual por repetición, lectura del transmisor del Coriolis (Modbus/HART), o tus sensores RS-485?
- **P11.** ¿El termohigrómetro del proyecto de grado reemplazará al simulado? ¿Con qué protocolo y certificado (para
  la recta de corrección)?

**Ensayo**

- **P12.** ¿Qué puntos de caudal, cuántas repeticiones por punto (mínimo 4) y qué criterio de parada (tiempo ≥120 s o
  número de pulsos) usarás?
- **P13.** ¿La repetición de aseguramiento de calidad (DMIC-LFL-IT-06) debe estar en la app? ¿Con qué criterio de
  aceptación?
- **P14.** ¿La app debe bloquear o solo avisar cuando no se cumplen las condiciones (agua fuera de 0,1–30 °C, caudal
  fuera de ±5 %, presión fuera de 1–2 bar, ambiente fuera de rango)?
- **P15.** ¿Se debe guardar cada lectura intermedia (traza de pulsos en el tiempo) o solo el resultado de cada
  repetición?

**Gestión y licencias**

- **P16.** ¿Quién puede firmar o aprobar un certificado (roles)? ¿Hace falta doble firma, como en 21 CFR Part 11?
- **P17.** ¿Se acepta la dependencia de QuestPDF (licencia Community, ingresos menores de 1 M USD) o prefieres otra vía
  para el PDF?
- **P18.** ¿Puedo copiar `Calculo/` y `Modelo/` de FlujoCal a la solución de Electrónica Lab (opción 2), o prefieres
  mantener una única librería compartida aunque haya que tocar `calculos\`?
- **P19.** ¿Hay datos actualizados de la biblioteca de instrumentos? El `FL PR 03` figura con el certificado vencido
  desde el 2026-07-04.
