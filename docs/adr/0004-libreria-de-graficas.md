# ADR 0004: ScottPlot.WPF 5 para la gráfica en tiempo real

- **Estado:** Superado por el ADR 0010 (2026-11-23). La gráfica en tiempo real, `RealTimeChart` y el paquete `ScottPlot.WPF` (con SkiaSharp) se retiraron del código cuando el panel pasó a ser el asistente de calibración por pasos (ADR 0009) y la configuración de patrones (ADR 0010); ver `docs/arquitectura.md` §12.4. Se conserva como historia.
- **Fecha:** 2026-11-05

## Contexto
El panel necesita una gráfica de frecuencia/caudal en tiempo real (≈5–10 muestras/s, ventana de 2 min, horas de medición), con tema oscuro y licencia libre para uso comercial (Electrónica Lab es una empresa).

## Opciones consideradas
| Opción | Ventajas | Desventajas | Licencia |
|---|---|---|---|
| **ScottPlot.WPF 5.1.59** | Muy rápida con muchos puntos (`DataLogger`/`DataStreamer`), API simple, estable (5.x), buena documentación, colores y fondo totalmente configurables | Control dibujado (Skia), no plantillas XAML; estilos por código | MIT |
| LiveChartsCore.SkiaSharpView.WPF 2.0.5 | Enlace MVVM directo con `ObservableCollection`, animaciones | Más lenta con series largas en tiempo real; animaciones a desactivar | MIT |
| OxyPlot.Wpf | Madura | Desarrollo lento, rendimiento menor con miles de puntos | MIT |

## Decisión
ScottPlot.WPF 5.1.59 (MIT). Prima el rendimiento en tiempo real y la simplicidad; el enlace MVVM se resuelve con un adaptador pequeño en la vista.

Requisito técnico descubierto al restaurar: ScottPlot.WPF depende de SkiaSharp.Views.WPF 3.119, que solo trae binarios .NET para `net8.0-windows10.0.19041`. Por eso Desktop y Tests apuntan a `net8.0-windows10.0.19041.0` (Windows 10 versión 2004 o superior). Con `net8.0-windows` se obtiene NU1701 (error por advertencias como errores).

## Consecuencias
- La gráfica vive en `Views/Controls/RealTimeChart.xaml(.cs)`: el diseñador define colores/ejes (fondo oscuro, patrón en teal, IBP en azul); el programador expone una propiedad de dependencia o un método `Append(MeasurementSnapshot)` y refresca con un `DispatcherTimer` (~10 Hz), nunca por cada muestra.
- El ViewModel no conoce ScottPlot (sigue probando sin UI).
- Vigilar: no admitir Windows 7/8 ni Windows 10 anterior a 2004.
