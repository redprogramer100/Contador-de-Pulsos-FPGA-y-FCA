namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Paso visible del diálogo de restablecimiento de contraseña.</summary>
public enum PasswordResetStep
{
    /// <summary>Paso 1: escribir el correo para recibir el código.</summary>
    RequestEmail,

    /// <summary>Paso 2: escribir el código recibido y la nueva contraseña.</summary>
    EnterCode,

    /// <summary>Alternativa sin internet: usuario + código de recuperación + nueva contraseña.</summary>
    RecoveryCode,

    /// <summary>Contraseña cambiada.</summary>
    Done,
}
