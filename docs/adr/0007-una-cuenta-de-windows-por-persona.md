# ADR 0007: Una cuenta de Windows por persona; integridad local con HMAC y bloqueo ante manipulación

- **Estado:** Aceptado (sustituye el supuesto S1 de `docs/arquitectura.md` §7)
- **Fecha:** 2026-11-06
- **Origen:** hallazgo QA-001 (`docs/qa/informe-iteracion-1.md`)

## Contexto
El supuesto S1 decía "un PC y una cuenta de Windows por laboratorio". Con una sola cuenta compartida, DPAPI `CurrentUser` y los
permisos de `%LOCALAPPDATA%` no separan a los usuarios de la app entre sí: cualquiera puede editar `electronicalab.db` (subirse a
Administrador, desactivar al admin para reabrir el asistente) o `smtp.json` (desviar los códigos y la contraseña SMTP a su
servidor).

## Decisión
1. **Decisión del usuario:** el PC se usa con **una cuenta de Windows por persona**. Se mantiene el aislamiento en
   `%LOCALAPPDATA%\ElectronicaLab` con DPAPI `CurrentUser` (ADR 0002). No se mueve a `ProgramData`.
2. Defensa en profundidad que no depende de esa decisión:
   - Clave `integrity-hmac-key` (DPAPI). HMAC sobre las columnas de seguridad de cada usuario
     (`Id`, usuario y correo normalizados, `PasswordHash`, `Role`, `IsActive`, `MustChangePassword`, `SecurityStamp`) en
     `Users.IntegrityMac`, recalculado en cada guardado. Una fila que no verifica se trata como inexistente (respuesta genérica).
   - `smtp.json` y `calibration.json` se guardan firmados (`{ Payload, Mac }`); si no verifican, se ignoran y se audita.
   - **Verificación al arrancar** (`IInstallationIntegrityChecker`): usuarios alterados, ningún administrador activo, claves sin
     usuarios, o archivos firmados alterados → se audita `IntegrityCheckFailed`, se muestra un mensaje que explica qué pasó y cómo
     recuperarse, y **la app se cierra**.
   - El asistente de primer arranque solo se abre si **no hay ningún usuario y no existe la clave de códigos**.
   - Ancla firmada de la cadena de auditoría fuera de la BD (`secrets\audit-anchor.bin`, QA-003).
   - La carpeta de datos se crea con ACL solo para el usuario actual y SYSTEM (QA-018).
   - En Release no se aceptan argumentos ni variables de entorno de configuración (QA-006).

## Consecuencias
- **Cada cuenta de Windows tiene su propia instalación:** usuarios, roles, factores K, configuración SMTP y auditoría separados.
  El administrador de la app solo controla a los usuarios de la app que comparten su cuenta de Windows; la separación entre
  personas la da Windows (contraseña de la cuenta, bloqueo de sesión). Si el laboratorio necesita una base de usuarios común,
  hará falta un ADR nuevo (ProgramData + instalador con ACL, o un servicio).
- Límite honesto: quien tenga la sesión de Windows del administrador puede usar DPAPI y las fuentes de la app para recalcular
  los HMAC. Estas defensas detectan la manipulación casual o con herramientas genéricas (editor de SQLite, bloc de notas),
  no a un atacante decidido con la sesión del dueño.
- Recuperación ante un bloqueo por integridad: restaurar una copia de la carpeta de datos o borrarla y volver a configurar
  (se pierden usuarios y configuración). No hay puerta trasera.
- Bases de datos creadas antes de esta versión (sin `IntegrityMac`) se detectan como alteradas: en desarrollo hay que borrar
  la carpeta de datos de prueba.
- En DEBUG, `dev-mail\*.eml` contiene códigos en claro: borrar esa carpeta antes de compartir capturas o la carpeta de datos.
