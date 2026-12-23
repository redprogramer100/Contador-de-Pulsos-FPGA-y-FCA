---
name: industrial-hmi-scada
description: "Diseño e implementación de pantallas HMI/SCADA intuitivas en WPF, Avalonia o Blazor siguiendo ISA-101 (HMI de alto rendimiento) e ISA-18.2 (gestión de alarmas): jerarquía de pantallas, sinópticos de proceso, faceplates, indicadores tipo LabVIEW o Siemens WinCC (tanques, LEDs, gauges, botones de mando), alarmas, tendencias e histórico. Úsala al crear o revisar cualquier pantalla de supervisión o control de máquina o planta."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Principios resumidos de: ANSI/ISA-101.01 (HMI para automatización de procesos), ANSI/ISA-18.2 / IEC 62682
  (gestión de alarmas), EEMUA 191, y "The High Performance HMI Handbook" (Hollifield et al.).
  Las normas son documentos de pago: aquí solo se resumen ideas, no se reproduce su texto.
  Librerías de gráficas citadas: ScottPlot (MIT), LiveCharts2 (MIT), OxyPlot (MIT).
-->

# HMI / SCADA intuitivo

Un operador debe entender el estado de la planta **en 5 segundos** y saber **qué hacer** ante una anomalía. Lo bonito es secundario; lo claro salva producción y personas.

## Principios de HMI de alto rendimiento (ISA-101)

1. **Fondo neutro gris**, equipos en gris, sin 3D, sin degradados ni animaciones decorativas.
2. **El color significa algo anormal.** Rojo, naranja, amarillo, magenta se reservan para alarmas y estados anormales. Un proceso normal se ve casi monocromo.
3. **Nunca solo color**: cada alarma lleva forma/icono (triángulo, rombo, cuadrado) y texto con prioridad. Hay operadores daltónicos.
4. **Datos con contexto**: no solo "73.4"; muestra unidad, rango normal (barra analógica con zona normal sombreada) y tendencia corta.
5. **Mostrar información, no datos**: "Tanque 1: 73 % ↑ llenando" vale más que cinco números.
6. **Coherencia total**: el mismo símbolo, color y posición significan lo mismo en todas las pantallas.

### Paleta base orientativa

| Uso | Color | Ejemplo |
|---|---|---|
| Fondo | Gris claro `#D9D9D9` o gris oscuro en sala de control | — |
| Equipo/estático | Gris medio `#A6A6A6`, líneas `#808080` | Tuberías, tanques |
| Texto/valores | Negro / azul oscuro `#1F2A44` | Valores medidos |
| Alarma prioridad 1 (urgente) | Rojo `#E00000` + icono | — |
| Alarma prioridad 2 (alta) | Naranja/ámbar `#FF8C00` + icono | — |
| Alarma prioridad 3 (media) | Amarillo `#F2D600` + icono | — |
| Diagnóstico / sin comunicación | Magenta `#C000C0` o cian, con "?" | Calidad mala |
| En marcha / abierto | Relleno oscuro o blanco según convención de la planta | Bomba |

Defínela como tokens en un `ResourceDictionary` (lo hace el agente de interfaz) y **pregunta si la planta ya tiene su propio estándar** (muchas empresas lo tienen; manda el suyo).

## Jerarquía de pantallas (4 niveles)

| Nivel | Contenido | Ejemplo |
|---|---|---|
| 1. Vista general | Toda el área en una pantalla, KPIs y alarmas por zona | "Planta" |
| 2. Unidad / línea | Sinóptico de una línea con sus equipos principales | "Línea de envasado 2" |
| 3. Detalle | Un equipo con todos sus datos, enclavamientos y tendencias | "Bomba P-101" |
| 4. Diagnóstico | Información para mantenimiento, señales de I/O | "Diagnóstico variador" |

- Navegación siempre visible (barra superior con área, migas de pan, botón "Volver a vista general").
- Máximo 3 clics/toques para llegar a cualquier equipo. Clic en un equipo → abre su **faceplate**.
- Banner fijo de alarmas (las más prioritarias) en todas las pantallas.

## Elementos estándar (biblioteca de símbolos)

Crea **controles reutilizables** (UserControl/CustomControl en WPF, componentes en Blazor) con propiedades enlazables, no dibujos repetidos:

- `AnalogIndicator`: valor + unidad + barra con zona normal, límites de alarma, calidad.
- `DigitalIndicator` (LED estilo LabVIEW): encendido/apagado con texto, no solo color.
- `TankLevel`: nivel con relleno proporcional, valor numérico y límites.
- `ValveSymbol`, `PumpSymbol`, `MotorSymbol`: estado (parado, en marcha, falla, local/remoto, manual/auto) con forma + texto.
- `Faceplate`: ventana del equipo con modo (Auto/Manual), consigna, marcha/paro, permisivos, alarmas del equipo y mini tendencia.
- `CommandButton`: botón de mando con confirmación en dos pasos para acciones con efecto físico.
- `SparkTrend`: tendencia corta (últimos 15–60 min).

Cada control acepta un `TagValue` (valor + calidad + timestamp, ver `industrial-plc-communication`) y muestra mala calidad de forma uniforme (valor atenuado, borde magenta discontinuo, "?" y tooltip con la causa).

Esqueleto WPF de un indicador:

```xml
<!-- AnalogIndicator: valor con unidad y estado de calidad -->
<Border Style="{StaticResource HmiIndicatorBorder}"
        AutomationProperties.Name="{Binding Label}">
  <StackPanel>
    <TextBlock Text="{Binding Label}" Style="{StaticResource HmiLabel}"/>
    <TextBlock Style="{StaticResource HmiValue}">
      <Run Text="{Binding DisplayValue, Mode=OneWay}"/>
      <Run Text="{Binding Unit, Mode=OneWay}"/>
    </TextBlock>
  </StackPanel>
</Border>
<!-- El estilo HmiIndicatorBorder cambia borde/fondo con DataTriggers sobre Quality y AlarmState -->
```

## Estilo "LabVIEW" o "WinCC"

- **"Como LabVIEW"** suele significar panel frontal: gauges, termómetros, LEDs, interruptores, gráficos tipo waveform chart. Haz esos controles, pero mantén la paleta sobria: un gauge 3D brillante distrae.
- **"Como WinCC"** suele significar: barra superior de alarmas, navegación por áreas, faceplates y pantallas de tendencias. WinCC Unified usa estilo plano: encaja con ISA-101.
- Si el usuario quiere un estilo vistoso, hazlo **y** propón en una línea la versión de alto rendimiento.

## Alarmas (ISA-18.2)

Una alarma = una condición anormal que **requiere una acción del operador**. Si no requiere acción, es un evento o un aviso, no una alarma.

Modelo mínimo:

```csharp
/// <summary>Estado de una alarma según el ciclo ISA-18.2 simplificado.</summary>
public enum AlarmState
{
    Normal,                    // Sin condición
    ActiveUnacknowledged,      // Activa, sin reconocer (parpadea)
    ActiveAcknowledged,        // Activa, reconocida (fija)
    ReturnedUnacknowledged,    // Volvió a normal sin reconocer
    Shelved,                   // Suprimida temporalmente por el operador (con motivo y caducidad)
    OutOfService               // Fuera de servicio por mantenimiento (con autorización)
}

public sealed record AlarmDefinition(
    string Id, string TagName, AlarmCondition Condition, double Limit,
    double Hysteresis, TimeSpan OnDelay, AlarmPriority Priority,
    string Message,          // Qué pasa: "Nivel alto en tanque T-101"
    string OperatorAction);  // Qué hacer: "Reducir caudal de entrada o abrir válvula V-12"
```

- **Histéresis y retardo** para evitar alarmas que entran y salen (chattering).
- **3 o 4 prioridades**, no más; la mayoría deben ser de prioridad baja.
- Cada alarma tiene **mensaje claro + acción del operador** (el texto lo valida el usuario o el ingeniero de proceso).
- Lista de alarmas: ordenar por prioridad y hora, filtros por área, reconocer individual y por página, historial consultable.
- Todo cambio de estado (activación, reconocimiento, shelving) se guarda con usuario y hora.
- Indicadores de salud del sistema: tasa de alarmas por hora, alarmas permanentes, más frecuentes (objetivo orientativo de EEMUA/ISA: ~1 alarma cada 10 minutos por operador en régimen estable).

## Tendencias e histórico

- Gráficas en tiempo real: **ScottPlot** (WPF/Avalonia/WinForms, MIT, muy rápido con muchos puntos), **LiveCharts2** (WPF/Avalonia/Blazor, MIT), **OxyPlot** (MIT).
- Tendencia útil: varias plumas con colores distinguibles, eje de tiempo con zoom y desplazamiento, cursor que muestra valores, pausa/reanudar, rango de alarma dibujado.
- Histórico:
  - Pocos tags / una máquina: **SQLite** con tabla `(TagId, Timestamp, Value, Quality)` e índice por `(TagId, Timestamp)`.
  - Planta: **PostgreSQL + TimescaleDB** o **InfluxDB**; o el historiador existente (WinCC, PI, Ignition) por su API.
  - Graba por cambio con deadband o por periodo, compacta (min/max/promedio por minuto) para consultas largas, y define la retención.
- Exportación a CSV/Excel de una tendencia, porque el usuario siempre lo pide.

## Interacción segura y sencilla

- Pantallas táctiles: objetivos ≥ 44×44 px (más grandes si se usan guantes), separación entre botones peligrosos.
- **Mandos en dos pasos**: seleccionar equipo → pulsar acción → confirmar ("¿Arrancar bomba P-101?"). Nunca un arranque con un solo toque accidental.
- Introducción de consignas: muestra rango permitido, valor actual y unidad; rechaza fuera de rango con mensaje claro.
- Modo y usuario actuales siempre visibles (p. ej. "Operador: J. Pérez · Línea 2 · AUTO").
- Indicador permanente de comunicación con cada PLC y de "MODO SIMULACIÓN" si aplica.
- Idioma de la planta, unidades del país y formato de fecha/hora local.

## Lista de verificación

- [ ] ¿Fondo neutro y color reservado para anomalías, siempre con forma/texto?
- [ ] ¿Jerarquía de 4 niveles y navegación en ≤ 3 clics?
- [ ] ¿Controles reutilizables con calidad de dato visible?
- [ ] ¿Alarmas con prioridad, mensaje, acción, histéresis, retardo y registro?
- [ ] ¿Mandos con confirmación y consignas validadas?
- [ ] ¿Tendencias con zoom/cursor e histórico con retención definida?
- [ ] ¿Se preguntó por el estándar HMI propio de la planta?
