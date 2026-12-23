using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Session;

/// <summary>Motivo de fin de sesión.</summary>
public enum SessionEndReason
{
    /// <summary>El usuario pulsó "Cerrar sesión".</summary>
    UserLogout,

    /// <summary>Superó el tiempo de inactividad configurado.</summary>
    IdleTimeout,

    /// <summary>La aplicación se está cerrando.</summary>
    ApplicationExit,

    /// <summary>Un cambio de seguridad (p. ej. contraseña) exige volver a autenticarse.</summary>
    SecurityChange,
}

/// <summary>Datos del evento de fin de sesión.</summary>
/// <param name="Session">Sesión que terminó.</param>
/// <param name="Reason">Motivo.</param>
public sealed class SessionEndedEventArgs(UserSession Session, SessionEndReason Reason) : EventArgs
{
    /// <summary>Sesión que terminó.</summary>
    public UserSession Session { get; } = Session;

    /// <summary>Motivo.</summary>
    public SessionEndReason Reason { get; } = Reason;
}

/// <summary>
/// Sesión del usuario actual (singleton) con cierre por inactividad usando <see cref="TimeProvider"/> (probable en pruebas).
/// La capa WPF llama a <see cref="RecordActivity"/> en eventos de teclado/ratón (con <c>InputManager.PreProcessInput</c>, limitado a 1 vez/s).
/// Mientras haya una medición en curso la UI puede llamar también a <see cref="RecordActivity"/> para no interrumpirla (decisión en ADR 0003).
/// </summary>
public interface ISessionService
{
    /// <summary>Sesión actual o <c>null</c> si nadie ha iniciado sesión.</summary>
    UserSession? Current { get; }

    /// <summary><c>true</c> si hay sesión.</summary>
    bool IsAuthenticated { get; }

    /// <summary>Comprueba el rol del usuario actual (el admin cumple también el rol de operador).</summary>
    /// <param name="role">Rol requerido.</param>
    bool IsInRole(UserRole role);

    /// <summary>Inicia la sesión. Solo lo llama <see cref="IAuthenticationService"/>.</summary>
    /// <param name="session">Datos de la sesión.</param>
    void BeginSession(UserSession session);

    /// <summary>Termina la sesión y dispara <see cref="SessionEnded"/>.</summary>
    /// <param name="reason">Motivo.</param>
    void EndSession(SessionEndReason reason);

    /// <summary>Reinicia el contador de inactividad.</summary>
    void RecordActivity();

    /// <summary>Se dispara al terminar la sesión (puede ser en un hilo de temporizador: la UI debe usar el Dispatcher).</summary>
    event EventHandler<SessionEndedEventArgs>? SessionEnded;
}
