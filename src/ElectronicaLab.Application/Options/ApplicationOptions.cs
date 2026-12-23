using System.ComponentModel.DataAnnotations;

namespace ElectronicaLab.Application.Options;

/// <summary>Sección <c>Startup</c> de appsettings.json.</summary>
public sealed class StartupOptions
{
    /// <summary>Nombre de la sección.</summary>
    public const string SectionName = "Startup";

    /// <summary>Duración mínima de la pantalla de carga [s] (la carga real puede tardar más).</summary>
    [Range(0, 30)]
    public double MinimumLoadingSeconds { get; set; } = 3;
}

/// <summary>Sección <c>Security</c>: hashing, bloqueo, política y sesión.</summary>
public sealed class SecurityOptions
{
    /// <summary>Nombre de la sección.</summary>
    public const string SectionName = "Security";

    /// <summary>Iteraciones PBKDF2-HMAC-SHA256 para hashes nuevos (OWASP 2023: ≥ 600 000).</summary>
    [Range(600_000, 10_000_000)]
    public int Pbkdf2Iterations { get; set; } = 600_000;

    /// <summary>Longitud mínima de contraseña.</summary>
    [Range(10, 128)]
    public int MinPasswordLength { get; set; } = 10;

    /// <summary>Intentos fallidos consecutivos antes de bloquear.</summary>
    [Range(3, 20)]
    public int MaxFailedLoginAttempts { get; set; } = 5;

    /// <summary>Duración del primer bloqueo [min]; cada bloqueo consecutivo la duplica.</summary>
    [Range(1, 60)]
    public int LockoutBaseMinutes { get; set; } = 1;

    /// <summary>Duración máxima de un bloqueo [min].</summary>
    [Range(1, 1440)]
    public int LockoutMaxMinutes { get; set; } = 30;

    /// <summary>Minutos de inactividad antes de cerrar la sesión (0 = desactivado; no recomendado).</summary>
    [Range(0, 480)]
    public int SessionIdleTimeoutMinutes { get; set; } = 15;
}

/// <summary>Sección <c>PasswordReset</c>.</summary>
public sealed class PasswordResetOptions
{
    /// <summary>Nombre de la sección.</summary>
    public const string SectionName = "PasswordReset";

    /// <summary>Dígitos del código por correo.</summary>
    [Range(6, 8)]
    public int CodeDigits { get; set; } = 8;

    /// <summary>Vigencia del código [min].</summary>
    [Range(5, 15)]
    public int CodeLifetimeMinutes { get; set; } = 15;

    /// <summary>Intentos de verificación por código antes de invalidarlo.</summary>
    [Range(1, 10)]
    public int MaxCodeAttempts { get; set; } = 5;

    /// <summary>Espera mínima entre envíos a la misma cuenta [s].</summary>
    [Range(30, 600)]
    public int ResendCooldownSeconds { get; set; } = 60;

    /// <summary>Máximo de códigos emitidos por cuenta y hora.</summary>
    [Range(1, 10)]
    public int MaxRequestsPerHour { get; set; } = 3;

    /// <summary>Cantidad de códigos de recuperación por cuenta.</summary>
    [Range(5, 16)]
    public int RecoveryCodeCount { get; set; } = 8;
}

/// <summary>Sección <c>Measurement</c>: factores K de fábrica (se usan hasta que alguien guarda los de una serie).</summary>
public sealed class MeasurementOptions
{
    /// <summary>Nombre de la sección.</summary>
    public const string SectionName = "Measurement";

    /// <summary>K del patrón [pulsos/L] por defecto.</summary>
    [Range(0.000001, double.MaxValue)]
    public double ReferencePulsesPerLiter { get; set; } = 100;

    /// <summary>K del IBP [pulsos/L] por defecto.</summary>
    [Range(0.000001, double.MaxValue)]
    public double UnderTestPulsesPerLiter { get; set; } = 100;
}
