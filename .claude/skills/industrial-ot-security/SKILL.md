---
name: industrial-ot-security
description: "Ciberseguridad y seguridad funcional en aplicaciones industriales (OT) hechas en .NET: IEC 62443 (zonas y conductos, niveles de seguridad), roles de operador, firma electrónica y registro de auditoría (estilo FDA 21 CFR Part 11), protección de escrituras al PLC, certificados OPC UA, actualizaciones y límites de responsabilidad frente al PLC de seguridad. Úsala al diseñar, revisar o probar cualquier HMI, SCADA, servicio de adquisición o integración con PLC."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Ideas resumidas de: IEC 62443 (serie), NIST SP 800-82 Rev. 3 (Guide to OT Security, dominio público),
  guías de seguridad de la OPC Foundation, y FDA 21 CFR Part 11 (registros electrónicos).
  Las normas IEC/ISA son de pago: aquí solo se resumen ideas, no se reproduce su texto.
-->

# Seguridad en aplicaciones industriales (OT)

En OT el orden de prioridades es distinto al de TI: **1) seguridad de las personas y la máquina, 2) disponibilidad, 3) integridad, 4) confidencialidad.** Una actualización que reinicia la HMI a mitad de turno es un incidente.

## Límite de responsabilidad (no negociable)

- La app .NET **no es un sistema de seguridad** (SIS). Paradas de emergencia, enclavamientos de seguridad, cortinas de luz y similares viven en el **PLC de seguridad / relés certificados** (IEC 61508/62061/ISO 13849).
- La HMI puede **mostrar** el estado de la seguridad y **solicitar** acciones, pero el PLC decide si las permite (permisivos).
- Si el usuario pide que la app haga una función de seguridad, explícalo con claridad y propone hacerlo en el PLC.

## Arquitectura de red (IEC 62443: zonas y conductos)

- Separa en zonas: red de control (PLC), red de supervisión (HMI/SCADA), DMZ industrial, red corporativa.
- La web corporativa o la nube **no** acceden directo al PLC: pasan por un servicio en la DMZ que expone solo lo necesario (preferible OPC UA con seguridad o MQTT con TLS, solo lectura si se puede).
- Protocolos sin seguridad (Modbus TCP, S7 clásico, EtherNet/IP sin CIP Security) solo dentro de la zona de control.
- Documenta en la arquitectura qué zona habla con cuál, por qué puerto y protocolo.

## Identidad, roles y sesión

Roles típicos (configurables):

| Rol | Puede |
|---|---|
| Visor | Ver pantallas, tendencias y alarmas |
| Operador | Reconocer alarmas, mandos y consignas de su área |
| Supervisor | Cambiar recetas, límites operativos, shelving de alarmas |
| Mantenimiento | Pantallas de diagnóstico, poner fuera de servicio, forzar (si el PLC lo permite) |
| Administrador | Usuarios, configuración del sistema. **No** opera la planta por defecto. |

- Autenticación contra el directorio de la empresa (Active Directory/Entra ID) o usuarios locales con contraseña hasheada (PBKDF2/Argon2, nunca texto plano).
- Cambio rápido de usuario en turnos (tarjeta/RFID/PIN corto + contraseña para acciones críticas) sin cerrar la aplicación.
- Cierre de sesión por inactividad a nivel "Visor" (la HMI sigue mostrando la planta, pero no permite mandos).
- Comprueba permisos **en el servicio**, no solo ocultando botones.

## Registro de auditoría

Cada acción relevante genera un registro **inmutable** (solo inserción):

`Timestamp (UTC) · Usuario · Rol · Equipo/Estación · Acción · Tag/Objeto · Valor anterior · Valor nuevo · Motivo · Resultado`

- Acciones: login/logout, mandos, cambios de consigna, recetas, reconocimiento y shelving de alarmas, cambios de configuración y de usuarios.
- Protege la tabla (usuario de BD sin UPDATE/DELETE) y, si hace falta, encadena hashes por fila para detectar manipulación.
- En industrias reguladas (farma, alimentos) añade **firma electrónica**: reautenticación + motivo para cambios críticos, y doble firma (operador + supervisor) cuando se pida.

## Escrituras al PLC

Resumen (detalle en `industrial-plc-communication`): lista blanca de tags escribibles, validación de rango y tipo, confirmación, relectura, auditoría, y **limitación de frecuencia** de escrituras para que un error de programa no inunde al PLC.

## OPC UA seguro

- `SignAndEncrypt` con políticas actuales; desactiva `None` en producción.
- Almacén de certificados propio de la app; certificados de confianza añadidos explícitamente; renovación planificada antes de la caducidad.
- Cuenta de usuario OPC UA con permisos mínimos (solo lectura para pantallas que solo muestran).

## Secretos y configuración

- Contraseñas de PLC/BD/servicios fuera del código: en Windows, `ProtectedData` (DPAPI) con `DataProtectionScope.LocalMachine` o el almacén de certificados; en servicios, variables de entorno o un gestor de secretos.
- Archivo de configuración firmado o con permisos NTFS restringidos para que un usuario no cambie la IP del PLC.

## Disponibilidad y actualizaciones

- La app arranca sola tras un corte de energía (servicio de Windows o tarea programada) y recupera la conexión con los PLC.
- Modo quiosco en paneles de operador (cuenta Windows limitada, sin escritorio, Shell Launcher / Assigned Access).
- Actualizaciones planificadas con el cliente, con instalador firmado (Authenticode) y vuelta atrás posible.
- Dependencias revisadas (`dotnet list package --vulnerable --include-transitive`) y versión de .NET con soporte.
- Logs locales con rotación para no llenar el disco del panel.

## Qué revisa el tester (QA) en una app industrial

- [ ] ¿Ninguna función de seguridad de personas depende de la app?
- [ ] ¿Toda escritura al PLC está autorizada, validada, confirmada y auditada?
- [ ] ¿Pérdida de comunicación visible en < 2 periodos de muestreo y reconexión automática?
- [ ] ¿Valores con mala calidad nunca se muestran como buenos?
- [ ] ¿Sin credenciales en código o configuración en claro?
- [ ] ¿OPC UA sin modo `None` y con certificados gestionados?
- [ ] ¿Roles comprobados en el servicio, no solo en la UI?
- [ ] ¿La app se recupera sola tras reinicio del equipo o del PLC?
