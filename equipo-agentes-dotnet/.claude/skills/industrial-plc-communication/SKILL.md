---
name: industrial-plc-communication
description: "Comunicación de aplicaciones .NET con PLC y equipos industriales: OPC UA, Modbus TCP/RTU, Siemens S7 (S7-1200/1500/300), Allen-Bradley EtherNet/IP, Beckhoff ADS, MQTT/Sparkplug e integración con LabVIEW y Siemens WinCC. Úsala al diseñar el modelo de tags, leer o escribir variables de PLC, suscribirse a cambios, manejar reconexión y calidad de datos, o probar sin hardware con simuladores."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Referencias: OPC Foundation UA-.NETStandard (https://github.com/OPCFoundation/UA-.NETStandard),
  NModbus (MIT, https://github.com/NModbus/NModbus), S7netplus (MIT, https://github.com/S7NetPlus/s7netplus),
  libplctag (https://github.com/libplctag), MQTTnet (MIT, https://github.com/dotnet/MQTTnet),
  Microsoft OPC PLC simulator (MIT, https://github.com/Azure-Samples/iot-edge-opc-plc).
  Licencias citadas según los repositorios a la fecha de escritura: verifícalas antes de distribuir.
-->

# Comunicación con PLC y equipos industriales

## Regla número uno: la UI nunca habla directo con el PLC

```
PLC / variador / sensor
      │  (OPC UA, Modbus, S7, ADS...)
Infrastructure: driver concreto (S7PlcClient, ModbusPlcClient, OpcUaPlcClient)
      │  implementa IPlcClient / ITagSource
Application: TagService (escala, calidad, caché del último valor, alarmas, histórico)
      │  eventos / IObservable / Channel<T>
Presentación: ViewModels (WPF/Avalonia) o SignalR (web), a frecuencia limitada
```

Así se cambia de marca de PLC sin tocar pantallas, y se prueba todo con un simulador.

## Modelo de tags (independiente del protocolo)

```csharp
/// <summary>Definición de una variable de proceso, leída desde configuración.</summary>
public sealed record TagDefinition(
    string Name,            // "Line1.Tank1.Level"
    string Address,         // "DB10.DBD4", "ns=3;s=Tank1.Level", "40001"
    TagDataType DataType,   // Bool, Int16, Int32, Float32, String...
    string Unit,            // "%", "°C", "bar"
    double? Min, double? Max,
    bool IsWritable,
    double Deadband = 0);   // Cambio mínimo para notificar

/// <summary>Valor con calidad y marca de tiempo; nunca un número "suelto".</summary>
public readonly record struct TagValue(string Name, object? Value, TagQuality Quality, DateTimeOffset Timestamp);

public enum TagQuality { Good, Uncertain, Bad, CommFailure }

/// <summary>Contrato común para cualquier fuente de datos de planta.</summary>
public interface IPlcClient : IAsyncDisposable
{
    bool IsConnected { get; }
    event EventHandler<bool>? ConnectionChanged;
    Task ConnectAsync(CancellationToken ct);
    Task<IReadOnlyList<TagValue>> ReadAsync(IReadOnlyList<TagDefinition> tags, CancellationToken ct);
    Task WriteAsync(TagDefinition tag, object value, CancellationToken ct);
}
```

- Los tags se definen en JSON/CSV/BD, no en código. Permite importar listas exportadas de TIA Portal o del SCADA.
- **Calidad visible siempre**: si la calidad no es `Good`, la pantalla lo muestra (valor gris, "--", icono). Un valor viejo que parece bueno es peligroso.

## Protocolos y librerías

| Protocolo | Equipos típicos | Librería .NET | Licencia (verificar) |
|---|---|---|---|
| **OPC UA** | Cualquier PLC moderno, WinCC Unified/OA, Kepware, LabVIEW, Ignition | `OPCFoundation.NetStandard.Opc.Ua` | Doble: GPL-2.0 o RCL para miembros de la OPC Foundation. Alternativas comerciales: Unified Automation, Softing, Traeger. |
| **Modbus TCP/RTU** | Variadores, medidores, PLC genéricos | `NModbus` o `FluentModbus` | MIT |
| **Siemens S7** (ISO-on-TCP) | S7-300/400/1200/1500 | `S7netplus` (`S7.Net`) | MIT. Alternativa: Sharp7 (LGPL-3). |
| **EtherNet/IP (CIP)** | Allen-Bradley ControlLogix/CompactLogix | `libplctag` (.NET wrapper) | MPL-2.0 / LGPL-2.1 |
| **ADS** | Beckhoff TwinCAT | `Beckhoff.TwinCAT.Ads` | Propietaria de Beckhoff |
| **MQTT / Sparkplug B** | IIoT, gateways, nube | `MQTTnet` | MIT |

Si la licencia es GPL/LGPL y el producto es comercial, **avisa al usuario** antes de añadir el paquete.
Preferencia: **OPC UA** cuando el equipo lo soporte (seguridad, modelo de información, suscripciones). Modbus/S7 directo cuando no haya servidor OPC UA.

### Siemens S7 con S7netplus

```csharp
// Requisitos en TIA Portal: permitir acceso PUT/GET y, para direcciones absolutas (DB1.DBD0),
// desactivar "acceso optimizado al bloque" en ese DB. Rack 0, slot 1 para S7-1200/1500.
using var plc = new Plc(CpuType.S71500, options.IpAddress, rack: 0, slot: 1);
await plc.OpenAsync(ct);
var raw = (uint)await plc.ReadAsync("DB10.DBD4", ct);   // DBD = 32 bits
float level = raw.ConvertToFloat();                       // extensión de S7.Net.Types
await plc.WriteAsync("DB10.DBX0.0", true, ct);           // bit
```

Lee en bloque (`ReadMultipleVarsAsync` o leyendo un DB completo como bytes) en lugar de cientos de lecturas sueltas.

### Modbus TCP con NModbus

```csharp
using var tcp = new TcpClient();
await tcp.ConnectAsync(options.IpAddress, 502, ct);
var master = new ModbusFactory().CreateMaster(tcp);
ushort[] regs = await master.ReadHoldingRegistersAsync(slaveAddress: 1, startAddress: 0, numberOfPoints: 2);
float value = ModbusConvert.ToFloat(regs[0], regs[1], WordOrder.HighFirst); // helper propio
```

- Direcciones: "40001" en documentación = registro de retención 0 en el protocolo (base 0). Documenta cuál usas.
- Un `float` ocupa 2 registros y el **orden de palabras varía por fabricante** (ABCD, CDAB, BADC, DCBA). Hazlo configurable por equipo y pruébalo contra un valor conocido.
- Modbus no tiene seguridad: solo en redes de control aisladas.

### OPC UA

- Usa **suscripciones** (MonitoredItems con `SamplingInterval` y `PublishingInterval`) en vez de leer en bucle.
- Seguridad: modo `SignAndEncrypt`, política `Basic256Sha256` o superior, gestión de certificados (aceptar el certificado del servidor de forma explícita, nunca "aceptar todo" en producción), usuario/contraseña o certificado de usuario.
- Navega el espacio de direcciones (Browse) para generar la lista de tags en lugar de escribir NodeIds a mano.
- Toma el código de conexión de los ejemplos oficiales del repositorio de la OPC Foundation para la versión exacta del paquete: la API cambia entre versiones. **No inventes firmas de métodos.**

### LabVIEW y Siemens WinCC

- **LabVIEW**: la vía más limpia es que LabVIEW publique por **OPC UA** (módulo NI OPC UA) o por TCP/MQTT; para hardware NI (DAQ) usa la API .NET de NI-DAQmx. Evita depender de archivos compartidos.
- **WinCC Unified / WinCC OA / WinCC V7-V8**: integra por su **servidor OPC UA**, o por la API/BD que la versión ofrezca. La app .NET complementa (informes, MES, analítica, pantallas especiales); no sustituye al sistema de control certificado.
- Si el usuario pide un estilo "como LabVIEW" o "como WinCC", eso es diseño de interfaz: ver skill `industrial-hmi-scada`.

## Adquisición robusta

- Un `BackgroundService` por conexión. Lectura periódica con `PeriodicTimer` (p. ej. 100–1000 ms según el proceso) o suscripción.
- **Reconexión** con espera exponencial y límite (Polly / `Microsoft.Extensions.Resilience`): 1 s, 2 s, 5 s, 10 s... Al perder conexión, todos los tags pasan a `CommFailure` y la UI lo muestra.
- Timeouts explícitos en conexión y lectura. Nunca un `await` sin `CancellationToken`.
- Publica valores con `Channel<TagValue>` (acotado, `BoundedChannelFullMode.DropOldest`) hacia el `TagService`.
- Aplica **deadband** y notifica solo cambios para no saturar UI ni histórico.
- Registra (log) cada desconexión y reconexión con la causa.

## Escritura segura en el PLC

La escritura mueve máquinas. Toda escritura:

1. Comprueba que el tag es `IsWritable` y que el usuario tiene el rol (ver `industrial-ot-security`).
2. Valida rango `Min`/`Max` y tipo **antes** de enviar.
3. Pide confirmación en la UI para acciones con efecto físico (arranque, cambio de consigna fuera de lo habitual).
4. Escribe, **relee** el valor para confirmar y muestra el resultado.
5. Queda en el **registro de auditoría** (quién, cuándo, tag, valor anterior, valor nuevo, resultado).

La lógica de seguridad de la máquina (paradas de emergencia, enclavamientos) **vive en el PLC de seguridad**, nunca en la app .NET.

## Probar sin hardware

| Protocolo | Simulador |
|---|---|
| OPC UA | Microsoft OPC PLC (contenedor `mcr.microsoft.com/iotedge/opc-plc`, MIT), Prosys OPC UA Simulation Server (gratuito) |
| Modbus | Esclavo creado con NModbus/FluentModbus en la propia prueba, o diagslave |
| S7 | Servidor Snap7 (LGPL), PLCSIM Advanced (licencia Siemens) |
| Todos | Implementación `SimulatedPlcClient : IPlcClient` con señales senoidales, rampas y fallos inyectados |

Incluye siempre `SimulatedPlcClient` en el proyecto y un modo "Simulación" seleccionable en configuración, claramente indicado en la pantalla (banner "MODO SIMULACIÓN").

## Lista de verificación

- [ ] ¿La UI depende solo de `IPlcClient`/`TagService`, no de un driver concreto?
- [ ] ¿Cada valor lleva calidad y marca de tiempo, y la UI muestra la mala calidad?
- [ ] ¿Reconexión automática con espera creciente y timeouts?
- [ ] ¿Escrituras validadas, confirmadas, releídas y auditadas?
- [ ] ¿Licencias de las librerías revisadas y comunicadas?
- [ ] ¿Existe un simulador para desarrollar y probar sin PLC?
