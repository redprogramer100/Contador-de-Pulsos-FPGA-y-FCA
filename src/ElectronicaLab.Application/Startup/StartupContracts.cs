namespace ElectronicaLab.Application.Startup;

/// <summary>Progreso de la pantalla de carga.</summary>
/// <param name="Percent">Porcentaje 0–100 (monótono creciente).</param>
/// <param name="Message">Texto corto en español para el usuario (p. ej. "Verificando integridad de datos…").</param>
public readonly record struct LoadingProgress(double Percent, string Message);

/// <summary>
/// Un paso de la carga posterior al Login. Se registran varios en DI (<c>services.AddSingleton&lt;IStartupTask, ...&gt;()</c>)
/// y <see cref="IStartupLoader"/> los ejecuta en orden de <see cref="Order"/>.
/// Ejemplos: verificar integridad BD, verificar cadena de auditoría, cargar factores K, conectar la fuente de medición,
/// precalentar la gráfica.
/// </summary>
public interface IStartupTask
{
    /// <summary>Orden de ejecución (menor primero).</summary>
    int Order { get; }

    /// <summary>Peso relativo en la barra de progreso (p. ej. 1–5).</summary>
    double Weight { get; }

    /// <summary>Texto que se muestra mientras corre.</summary>
    string Description { get; }

    /// <summary>Si es <c>true</c>, un fallo detiene el arranque y se muestra un error; si es <c>false</c>, se registra y se continúa.</summary>
    bool IsCritical { get; }

    /// <summary>Ejecuta el paso.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task ExecuteAsync(CancellationToken cancellationToken);
}

/// <summary>Resultado de la carga.</summary>
/// <param name="Succeeded"><c>false</c> si falló un paso crítico.</param>
/// <param name="FailedStep">Descripción del paso que falló.</param>
/// <param name="Warnings">Pasos no críticos que fallaron (se muestran como aviso en el panel).</param>
public sealed record StartupResult(bool Succeeded, string? FailedStep, IReadOnlyList<string> Warnings);

/// <summary>
/// Orquestador de la pantalla de carga. Ejecuta los <see cref="IStartupTask"/> fuera del hilo de UI, informa progreso
/// ponderado y garantiza una duración mínima <see cref="Options.StartupOptions.MinimumLoadingSeconds"/> (usando
/// <see cref="TimeProvider"/>), animando el progreso restante hasta 100 % sin falsear trabajo real.
/// </summary>
public interface IStartupLoader
{
    /// <summary>Ejecuta la carga.</summary>
    /// <param name="progress">Receptor de progreso (en WPF, <c>Progress&lt;T&gt;</c> creado en el hilo de UI).</param>
    /// <param name="cancellationToken">Cancelación (p. ej. el usuario cierra la ventana).</param>
    Task<StartupResult> LoadAsync(IProgress<LoadingProgress> progress, CancellationToken cancellationToken = default);
}
