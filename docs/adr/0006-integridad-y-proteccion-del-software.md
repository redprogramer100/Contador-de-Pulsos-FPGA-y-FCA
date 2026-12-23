# ADR 0006: Integridad de datos, auditoría encadenada y protección de la propiedad del software

- **Estado:** Aceptado
- **Fecha:** 2026-11-05

## Contexto
El fundador quiere proteger el proyecto (autoría, copia) y la privacidad de los usuarios. Es una app local: quien tenga la sesión de Windows del usuario puede leer sus archivos, así que hay que ser honestos sobre lo que se puede garantizar.

## Opciones consideradas
| Tema | Opción | Valoración |
|---|---|---|
| Integridad BD | `PRAGMA integrity_check` al cargar | Detecta corrupción; gratis. **Sí** |
| | Cifrado completo con SQLCipher | Protege si roban el archivo; añade nativos y gestión de claves. **Futuro** |
| Auditoría | Tabla simple | Se puede borrar sin rastro |
| | **Cadena HMAC (cada entrada firma la anterior) con clave DPAPI** | Detecta borrado/edición por quien no tenga la clave. **Sí** |
| Propiedad | Metadatos + aviso © | Mínimo legal y visible. **Sí** |
| | Firma de código Authenticode | Evita alertas de SmartScreen y prueba origen; certificado de pago. **Futuro** |
| | Ofuscación (p. ej. Obfuscar, MIT) | Dificulta descompilar; complica depuración. **Futuro opcional** |

## Decisión
- `Company`, `Product`, `Authors` = Electrónica Lab y `Copyright` = "© 2026 Electrónica Lab. Todos los derechos reservados." en `Directory.Build.props`. El aviso © aparece en Login y en la pantalla de carga.
- Auditoría solo inserción con cadena HMAC-SHA256 (clave `audit-hmac-key` en DPAPI) y verificación en la pantalla de carga; si falla se audita `IntegrityCheckFailed` y se avisa al admin (no se bloquea la medición).
- `PRAGMA integrity_check` en la pantalla de carga (paso crítico).
- Logs Serilog en `%LOCALAPPDATA%\ElectronicaLab\logs`, 30 días, sin contraseñas, códigos, hashes ni cuerpos de correo (los `record` sensibles sobrescriben `ToString()`).
- Datos personales mínimos: usuario, correo, fechas. Nada más.

## Consecuencias
- Se detecta manipulación casual del registro; no protege contra alguien con la misma sesión de Windows (puede usar DPAPI). Documentado como límite.
- Trabajo futuro: firma Authenticode del ejecutable e instalador, ofuscación opcional, SQLCipher, licencia (EULA) en el instalador, copia de seguridad de la BD.
- Tareas: programador → `HmacAuditLog`, pasos de carga de integridad; diseñador → aviso © en Login/Carga y "Acerca de".
