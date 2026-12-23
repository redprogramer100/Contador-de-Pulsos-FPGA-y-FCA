using System.Security.AccessControl;
using System.Security.Principal;
using ElectronicaLab.Infrastructure.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Infrastructure.Storage;

/// <summary>
/// Rutas de la carpeta de datos (<c>%LOCALAPPDATA%\ElectronicaLab</c> por defecto, ADR 0002). Un único sitio para que
/// BD, secretos, configuración SMTP, logs y correos de desarrollo compartan la misma raíz configurable.
/// </summary>
public sealed class StoragePaths
{
    /// <summary>Nombre de la carpeta de la app dentro de LocalApplicationData.</summary>
    public const string ApplicationFolderName = "ElectronicaLab";

    /// <summary>Crea las rutas a partir de las opciones.</summary>
    /// <param name="options">Opciones de almacenamiento.</param>
    public StoragePaths(IOptions<StorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        StorageOptions value = options.Value;
        DataDirectory = ResolveDataDirectory(value.DataDirectory);
        IsDefaultLocation = string.Equals(DataDirectory, ResolveDataDirectory(null), StringComparison.OrdinalIgnoreCase);

        // El nombre del archivo no puede contener rutas: se descarta cualquier carpeta para evitar salir de la raíz.
        string databaseFileName = Path.GetFileName(value.DatabaseFileName);
        if (string.IsNullOrWhiteSpace(databaseFileName))
        {
            throw new InvalidOperationException("Storage:DatabaseFileName no es un nombre de archivo válido.");
        }

        DatabasePath = Path.Combine(DataDirectory, databaseFileName);
    }

    /// <summary>Carpeta raíz de datos (ruta absoluta).</summary>
    public string DataDirectory { get; }

    /// <summary><c>true</c> si se usa la carpeta predeterminada (<c>%LOCALAPPDATA%\ElectronicaLab</c>).</summary>
    public bool IsDefaultLocation { get; }

    /// <summary>Archivo de factores K guardados (firmado).</summary>
    public string CalibrationPath => Path.Combine(DataDirectory, "calibration.json");

    /// <summary>Archivo SQLite.</summary>
    public string DatabasePath { get; }

    /// <summary>Carpeta de secretos DPAPI.</summary>
    public string SecretsDirectory => Path.Combine(DataDirectory, "secrets");

    /// <summary>Archivo de configuración SMTP (sin contraseña).</summary>
    public string SmtpSettingsPath => Path.Combine(DataDirectory, "smtp.json");

    /// <summary>Carpeta de logs de Serilog.</summary>
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Carpeta de correos simulados (solo DEBUG).</summary>
    public string DevelopmentMailDirectory => Path.Combine(DataDirectory, "dev-mail");

    /// <summary>Cadena de conexión SQLite con claves foráneas activas.</summary>
    public string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = DatabasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        ForeignKeys = true,
    }.ToString();

    /// <summary>Resuelve la carpeta de datos: vacía = LocalApplicationData\ElectronicaLab; admite variables de entorno.</summary>
    /// <param name="configured">Valor configurado.</param>
    /// <returns>Ruta absoluta.</returns>
    public static string ResolveDataDirectory(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ApplicationFolderName);
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Trim()));
    }

    /// <summary>
    /// Crea la carpeta raíz si no existe con permisos solo para el usuario actual y SYSTEM (sin herencia), de modo que,
    /// aunque se configure una ruta compartida, otras cuentas de Windows no lean ni modifiquen los datos (QA-018).
    /// </summary>
    public void EnsureDataDirectory()
    {
        if (Directory.Exists(DataDirectory))
        {
            return;
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        using (WindowsIdentity current = WindowsIdentity.GetCurrent())
        {
            security.AddAccessRule(new FileSystemAccessRule(current.User!, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.CreateDirectory(Path.GetDirectoryName(DataDirectory) ?? DataDirectory);
        new DirectoryInfo(DataDirectory).Create(security);
    }
}
