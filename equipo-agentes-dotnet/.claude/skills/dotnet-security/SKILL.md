---
name: dotnet-security
description: "Seguridad de aplicaciones .NET de escritorio y web: OWASP Top 10 y ASVS aplicados a C#, validación de entradas, SQL parametrizado, gestión de secretos (user-secrets, DPAPI, Key Vault), hashing de contraseñas, criptografía correcta, deserialización segura, rutas de archivo, logging sin datos sensibles y auditoría de dependencias NuGet. Úsala al escribir código que toque datos del usuario, red, archivos, BD o credenciales, y al revisar seguridad."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Basada en OWASP Top 10, OWASP ASVS y OWASP Cheat Sheet Series (CC BY-SA 4.0, https://owasp.org)
  y en la documentación de seguridad de .NET (https://learn.microsoft.com/dotnet/standard/security/).
  Para entornos industriales ver también la skill industrial-ot-security.
-->

# Seguridad en .NET

## 1. Entradas: no confíes en nada

- Valida **en el servidor/servicio** tipo, longitud, rango y formato (DataAnnotations, validadores propios o FluentValidation). La validación de la UI es solo comodidad.
- Listas blancas (valores permitidos) mejor que listas negras.
- Rutas de archivo: combina con una carpeta base y comprueba que el resultado sigue dentro.

```csharp
/// <summary>Resuelve un nombre de archivo dentro de la carpeta permitida o lanza excepción.</summary>
public static string ResolveSafePath(string baseDirectory, string fileName)
{
    var fullBase = Path.GetFullPath(baseDirectory);
    var fullPath = Path.GetFullPath(Path.Combine(fullBase, fileName));
    if (!fullPath.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new UnauthorizedAccessException("Ruta fuera de la carpeta permitida.");
    return fullPath;
}
```

## 2. Inyección

- SQL: EF Core/LINQ o parámetros (`SqlParameter`, Dapper con objetos anónimos). `FromSqlInterpolated` / `FromSql($"...")` parametrizan; **nunca** `FromSqlRaw` con concatenación.
- Procesos: `ProcessStartInfo` con `ArgumentList`, nunca una cadena armada con datos del usuario y `UseShellExecute = true`.
- HTML: Razor/Blazor codifica por defecto; `MarkupString` o `@Html.Raw` solo con contenido saneado.
- XML: `XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }` (evita XXE).

## 3. Secretos

| Entorno | Dónde |
|---|---|
| Desarrollo | `dotnet user-secrets` |
| Servidor / contenedor | Variables de entorno o gestor (Azure Key Vault, HashiCorp Vault) |
| Escritorio Windows | `System.Security.Cryptography.ProtectedData` (DPAPI, paquete `System.Security.Cryptography.ProtectedData`) o Credential Manager |
| Web (claves de cookies/tokens) | ASP.NET Core Data Protection con almacenamiento persistente protegido |

Nunca en el repositorio, en `appsettings.json` versionado, en logs ni en mensajes de error. Si un secreto llegó al historial de git, **se rota**: borrarlo no basta.

## 4. Contraseñas y criptografía

- Contraseñas: `PasswordHasher<TUser>` de ASP.NET Core Identity, o `Rfc2898DeriveBytes.Pbkdf2` (SHA-256, ≥ 600 000 iteraciones según OWASP actual, sal aleatoria de 16 bytes), o Argon2id con librería reconocida. Compara con `CryptographicOperations.FixedTimeEquals`.
- Cifrado simétrico: `AesGcm` (nonce único por mensaje). Nada de ECB, DES, MD5 ni SHA-1 para seguridad.
- Aleatorio para seguridad: `RandomNumberGenerator`, nunca `Random`.
- No inventes criptografía propia.

## 5. Deserialización

- `System.Text.Json` por defecto. **Prohibido** `BinaryFormatter` (eliminado en .NET 9).
- Newtonsoft.Json: nunca `TypeNameHandling` distinto de `None` con datos externos.
- Limita tamaño de entrada (`MaxDepth`, límites de cuerpo en Kestrel).

## 6. Errores y logs

- Al usuario: mensaje comprensible y sin detalles internos ("No se pudo guardar. Inténtalo de nuevo o avisa a soporte. Código: 7F3A").
- Al log: excepción completa con un identificador de correlación.
- Nunca registrar contraseñas, tokens, datos personales completos ni números de tarjeta.

## 7. Autenticación y autorización

- Usa lo existente: ASP.NET Core Identity, OpenID Connect, Windows Authentication en intranet.
- Autorización por políticas, comprobada en el servidor en cada operación (también en SignalR y servicios de fondo).
- Principio de mínimo privilegio en cuentas de BD, servicios y usuarios de Windows.

## 8. Dependencias

```bash
dotnet list package --vulnerable --include-transitive
dotnet list package --outdated
```

- Activa NuGet Audit (por defecto en .NET 8+: `<NuGetAudit>true</NuGetAudit>`) y trata las advertencias de vulnerabilidad como errores en CI.
- Revisa la **licencia** de cada paquete nuevo (GPL/LGPL/comercial) y avisa al usuario.

## 9. Escritorio

- Instaladores y ejecutables firmados (Authenticode).
- Datos locales en `%LocalAppData%\<Empresa>\<App>`, no junto al ejecutable en Program Files.
- Actualizaciones descargadas solo por HTTPS y verificadas por firma o hash.
- No ejecutes la app como administrador salvo que sea imprescindible.

## 10. Herramientas de análisis

- Analizadores de .NET (`<AnalysisLevel>latest-recommended</AnalysisLevel>`), reglas de seguridad CA2100, CA3075, CA5350, CA5351...
- Escaneo de secretos (p. ej. gitleaks) y CodeQL en CI si el repositorio lo permite.

## Lista de verificación

- [ ] ¿Todas las entradas externas validadas en el servidor/servicio?
- [ ] ¿Sin SQL ni comandos armados por concatenación?
- [ ] ¿Sin secretos en código, configuración versionada ni logs?
- [ ] ¿Contraseñas con hash lento y sal; criptografía moderna?
- [ ] ¿Sin BinaryFormatter ni TypeNameHandling inseguro?
- [ ] ¿Dependencias sin vulnerabilidades conocidas y licencias revisadas?
