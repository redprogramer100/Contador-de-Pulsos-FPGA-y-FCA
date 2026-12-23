# ADR 0003: Restablecimiento por código de correo (MailKit + DPAPI) con códigos de recuperación sin internet

- **Estado:** Aceptado
- **Fecha:** 2026-11-05

## Contexto
El usuario debe poder recuperar el acceso sin intervención del desarrollador y sin abrir agujeros: nada de preguntas secretas, ni contraseñas por defecto, ni enviar la contraseña por correo. El PC del laboratorio puede no tener internet. Es una app de escritorio: no hay servidor que reciba enlaces, así que el "enlace mágico" no aplica.

## Opciones consideradas
1. **Código numérico por correo (SMTP)** — familiar para el usuario; depende de internet y de una cuenta SMTP.
2. **Códigos de recuperación de un solo uso** — funcionan sin red; el usuario debe guardarlos.
3. **Restablecimiento por el administrador** — sirve para operadores; no resuelve el caso del único admin.
4. Preguntas de seguridad — descartado (respuestas adivinables, NIST las desaconseja).

## Decisión
Se combinan 1 + 2 + 3:

**Código por correo**
- 8 dígitos (`RandomNumberGenerator`, sin sesgo), guardado solo como HMAC-SHA256 con una clave por instalación cifrada con DPAPI ("pepper"), caduca en 15 min, un solo uso, 5 intentos y queda invalidado. Emitir uno nuevo invalida los anteriores.
- Límite: 60 s entre envíos y máx. 3 por hora por cuenta.
- `RequestEmailCodeAsync` responde igual y tarda lo mismo exista o no el correo; el envío real se hace en segundo plano. La UI siempre dice: "Si el correo está registrado, recibirás un código en unos minutos".
- Al completar: nuevo hash, desbloqueo, invalidar códigos, renovar `SecurityStamp`, auditar, y **correo de aviso** "Tu contraseña de Electrónica Lab cambió el <fecha> en el equipo <nombre>. Si no fuiste tú, avisa al administrador".
- SMTP con MailKit 4.18.2, TLS obligatorio (`SslOnConnect` en 465 o `StartTls` en 587; nunca `None`/`Auto`), validación de certificado activa. Host/puerto/usuario/remitente en `smtp.json` de la carpeta de datos (lo edita el admin desde la app); la **contraseña de aplicación** cifrada con DPAPI (`ProtectedData`, CurrentUser, con entropía adicional) mediante `ISecretStore`. Nunca en appsettings ni en el repositorio.
- DEBUG: `DevelopmentEmailSender` escribe el correo en `%LOCALAPPDATA%\ElectronicaLab\dev-mail\`. Su registro en DI va dentro de `#if DEBUG`; en Release solo existe `SmtpEmailSender`.

**Códigos de recuperación**
- 8 códigos `XXXX-XXXX-XXXX-XXXX` (Base32 Crockford, 80 bits) generados al crear la cuenta; se muestran **una sola vez** (copiar, guardar a .txt o imprimir) y se guardan como HMAC. Cada uno sirve una vez. El usuario puede regenerarlos con su contraseña actual. Se avisa cuando quedan ≤ 2.

**Restablecimiento por el administrador**
- El admin genera una contraseña temporal para otro usuario (se muestra una vez para entregarla en persona); el usuario debe cambiarla al entrar (`MustChangePassword`).

**Sesión**
- Cierre por inactividad a los 15 min (`Security:SessionIdleTimeoutMinutes`). Mientras una medición está en curso el panel registra actividad para no cortar una calibración; al detenerse vuelve a contar.

## Consecuencias
- Recuperación posible con y sin internet, sin puertas traseras.
- El HMAC de los códigos depende de la clave DPAPI: si se copia la BD a otro PC/usuario, los códigos vigentes dejan de servir (efecto deseado).
- Riesgo: cuentas Gmail exigen "contraseña de aplicación" con verificación en dos pasos; documentarlo en el manual.
- Tareas: programador → `PasswordResetService`, `AccountService`, `UserAdministrationService`, `HmacCodeHasher`, `SecretCodeGenerator`, `DpapiSecretStore`, `SmtpEmailSender`, `DevelopmentEmailSender`, `SmtpSettingsStore`; diseñador → `PasswordResetDialog`, `ChangePasswordDialog`, `RecoveryCodesDialog`, plantilla HTML del correo (sin imágenes remotas).
