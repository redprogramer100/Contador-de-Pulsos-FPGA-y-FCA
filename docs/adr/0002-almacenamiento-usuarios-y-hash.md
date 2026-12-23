# ADR 0002: Usuarios en SQLite local (EF Core) con hash PBKDF2-SHA256 versionado y bloqueo progresivo

- **Estado:** Aceptado
- **Fecha:** 2026-11-05

## Contexto
La app antigua guardaba usuario y contraseña en texto plano (`usuario.txt` / `contraseña.txt`). Se requiere: sin credenciales por defecto, contraseñas irrecuperables aunque roben el archivo, roles Administrador/Operador, bloqueo ante fuerza bruta y sin revelar qué usuarios existen. Funciona sin red. Supuesto: un único PC de laboratorio; pocos usuarios (< 20).

## Opciones consideradas
**Almacén**
1. Archivo JSON cifrado — simple, pero sin transacciones ni concurrencia; migraciones a mano.
2. **SQLite + EF Core 8** — transaccional, un solo archivo, migraciones, sirve también para histórico de mediciones futuro.
3. SQL Server Express/LocalDB — instalación pesada para un único puesto.

**Hash**
1. **PBKDF2-HMAC-SHA256** (`Rfc2898DeriveBytes.Pbkdf2`, incluido en .NET) — aprobado por NIST/OWASP, sin dependencias.
2. Argon2id — más resistente a GPU, pero requiere paquete de terceros (Konscious/Sodium) y nativos.
3. ASP.NET Core Identity `PasswordHasher` — arrastra dependencias de Identity a una app de escritorio.

**Ubicación**
1. **`%LOCALAPPDATA%\ElectronicaLab\`** — escribible sin permisos de admin, aislado por cuenta de Windows, coherente con DPAPI CurrentUser.
2. `%PROGRAMDATA%\ElectronicaLab\` — compartido entre cuentas Windows, pero requiere instalador que fije ACL y DPAPI LocalMachine (más débil: cualquier proceso local puede descifrar).

## Decisión
- SQLite + EF Core 8 en `%LOCALAPPDATA%\ElectronicaLab\electronicalab.db` (configurable con `Storage:DataDirectory`), modo WAL, migraciones aplicadas por `IDatabaseInitializer` antes del Login.
- Hash: `PBKDF2-SHA256$v1$<iteraciones>$<sal16B Base64>$<hash32B Base64>`, 600 000 iteraciones por defecto (`Security:Pbkdf2Iterations`, mínimo validado 600 000), comparación con `CryptographicOperations.FixedTimeEquals`. Si un hash usa parámetros antiguos se rehace tras un login correcto (`SuccessRehashNeeded`). Argon2id queda como posible `v2` gracias al prefijo de versión.
- Política (NIST SP 800-63B): 10–128 caracteres, no en lista de contraseñas comunes (archivo embebido de ~10 000 entradas, comparación sin mayúsculas), no contener usuario ni correo. Sin reglas de composición forzadas.
- Bloqueo progresivo: 5 fallos → 1 min, se duplica en cada bloqueo consecutivo hasta 30 min; se reinicia tras un login correcto. Para usuarios inexistentes se mantiene el mismo contador **en memoria** y se ejecuta `VerifyDummy` (mismo coste) → ni el mensaje, ni el bloqueo, ni el tiempo revelan si la cuenta existe. Mensaje único: "Usuario o contraseña incorrectos". Cuentas desactivadas responden igual.
- Primer arranque: si no hay administrador activo se abre el asistente para crearlo (usuario, correo, contraseña fuerte) y se generan las claves HMAC de la instalación y 8 códigos de recuperación.
- Roles: `Operator`, `Administrator` (el admin incluye permisos de operador). Comprobación en los servicios de Application, no solo ocultando botones.

## Consecuencias
- Se gana: cero dependencias criptográficas externas; formato migrable; pruebas unitarias del hasher y del bloqueo con `TimeProvider` falso.
- Coste: ~0,3–0,6 s por verificación (aceptable en login; ejecutar en `Task.Run` para no congelar la UI).
- Limitación consciente: cada cuenta de Windows tiene su propia BD. Si el laboratorio comparte el PC con varias cuentas de Windows, crear un ADR nuevo para mover a ProgramData con instalador.
- Sin "puerta trasera": si el único admin pierde contraseña, correo y códigos de recuperación, la única salida es borrar la carpeta de datos (se pierden los usuarios). Se documenta en el manual.
- Tareas: programador → `Pbkdf2PasswordHasher`, `PasswordPolicy`, `AuthenticationService`, `ElectronicaLabDbContext` + configuraciones + migración inicial, `DatabaseInitializer`. Pruebas → hasher, política, bloqueo, no enumeración.
