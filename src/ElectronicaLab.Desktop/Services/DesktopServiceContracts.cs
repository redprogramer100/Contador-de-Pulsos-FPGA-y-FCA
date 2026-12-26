using ElectronicaLab.Application.Signatures;

namespace ElectronicaLab.Desktop.Services;

/// <summary>
/// Navegación entre ventanas (flujo Login → Carga → Panel). La implementa el programador en <c>Services/WindowService.cs</c>
/// resolviendo ventanas y ViewModels desde DI. Los ViewModels NUNCA crean ventanas con <c>new</c>.
/// Se llama siempre en el hilo de UI.
/// </summary>
public interface IWindowService
{
    /// <summary>Muestra el asistente de primer arranque (crear administrador) y cierra la ventana actual.</summary>
    void ShowFirstRunSetup();

    /// <summary>Muestra el Login y cierra la ventana actual (también tras cerrar sesión o por inactividad).</summary>
    void ShowLogin();

    /// <summary>Muestra la pantalla de carga y cierra el Login.</summary>
    void ShowLoading();

    /// <summary>Muestra el panel de medición y cierra la pantalla de carga.</summary>
    void ShowMeasurementPanel();

    /// <summary>Abre el diálogo modal "¿Olvidaste tu contraseña?" sobre la ventana actual.</summary>
    void ShowPasswordResetDialog();

    /// <summary>Abre el diálogo modal de cambio obligatorio u opcional de contraseña. Devuelve <c>true</c> si se cambió.</summary>
    /// <param name="isMandatory">
    /// <c>true</c> si es el cambio obligatorio tras una contraseña temporal (iteración 1: parámetro opcional añadido para que
    /// la vista explique por qué se pide).
    /// </param>
    bool ShowChangePasswordDialog(bool isMandatory = false);

    /// <summary>Muestra, en diálogo modal, los códigos de recuperación (una sola vez) con opción de copiar/guardar/imprimir.</summary>
    /// <param name="codes">Códigos en claro.</param>
    void ShowRecoveryCodes(IReadOnlyList<string> codes);

    /// <summary>Abre el diálogo modal de configuración SMTP (solo administradores). Añadido en la iteración 1.</summary>
    void ShowSmtpSettingsDialog();

    /// <summary>Abre el panel "Conexión FCA3100" (buscar, conectar, configurar y armar el contador). Añadido para el FCA3100.</summary>
    void ShowFca3100ConnectionDialog();

    /// <summary>
    /// Abre el panel «Conexión contador FPGA» (puerto, modo, alarmas, filtro de ruido, factor ppm, lectura de prueba, «Probar
    /// filtro» y «Restaurar configuración de la placa»). Mientras corre «Probar filtro» la vista no se deja cerrar.
    /// </summary>
    /// <param name="isMeasurementInProgress">
    /// <c>true</c> si la página de adquisición está midiendo (igual que el FCA3100): el panel no deja cambiar los canales.
    /// </param>
    void ShowFpgaConnectionDialog(bool isMeasurementInProgress = false);

    /// <summary>
    /// Abre la ventana modal «Configuración de patrones» (biblioteca de patrones e instrumentos auxiliares). Si hay cambios
    /// sin guardar, al cerrarla se pide confirmación.
    /// </summary>
    void ShowInstrumentLibraryDialog();

    /// <summary>
    /// Abre el diálogo modal de firma electrónica: el usuario de la sesión escribe su contraseña y, si quiere, el motivo del
    /// cambio. Devuelve la firma, o <c>null</c> si canceló (con la contraseña incorrecta el diálogo no se cierra).
    /// </summary>
    /// <param name="meaning">Qué se firma (p. ej. «Guardar la biblioteca de instrumentos»).</param>
    /// <param name="description">Resumen de lo que se va a firmar (cambios), en lenguaje del usuario.</param>
    /// <param name="actionText">Texto del botón de firmar («Firmar y guardar», «Firmar y restaurar», «Firmar y eliminar»).</param>
    /// <returns>Firma o <c>null</c>.</returns>
    ElectronicSignature? ShowSignatureDialog(string meaning, string description, string actionText);

    /// <summary>
    /// Abre el diálogo modal «Restaurar copia anterior» de la biblioteca de instrumentos. Devuelve <c>true</c> si se
    /// restauró una copia.
    /// </summary>
    /// <returns><c>true</c> si se restauró.</returns>
    bool ShowRestoreLibraryBackupDialog();
}

/// <summary>Tipo de mensaje para elegir icono y color.</summary>
public enum DialogKind
{
    /// <summary>Información.</summary>
    Information,

    /// <summary>Advertencia.</summary>
    Warning,

    /// <summary>Error.</summary>
    Error,
}

/// <summary>Mensajes y confirmaciones con el estilo de la app (no <c>MessageBox</c> directo desde los ViewModels).</summary>
public interface IDialogService
{
    /// <summary>Muestra un mensaje.</summary>
    /// <param name="title">Título.</param>
    /// <param name="message">Texto claro en español.</param>
    /// <param name="kind">Tipo.</param>
    void ShowMessage(string title, string message, DialogKind kind = DialogKind.Information);

    /// <summary>Pide confirmación. Devuelve <c>true</c> si el usuario acepta.</summary>
    /// <param name="title">Título.</param>
    /// <param name="message">Pregunta.</param>
    /// <param name="acceptText">Texto del botón de aceptar (verbo concreto, p. ej. "Reiniciar").</param>
    /// <param name="cancelText">Texto del botón de cancelar.</param>
    /// <param name="isDestructive">
    /// <c>true</c> si aceptar es irreversible (detener, poner a cero, cerrar sin guardar): el botón de aceptar usa estilo de
    /// peligro y el botón seguro es el predeterminado y recibe el foco, para que Enter no ejecute la acción (QA-009).
    /// </param>
    bool Confirm(string title, string message, string acceptText = "Aceptar", string cancelText = "Cancelar", bool isDestructive = false);
}
