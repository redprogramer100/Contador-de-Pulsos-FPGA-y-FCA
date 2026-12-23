namespace ElectronicaLab.Desktop.Services;

/// <summary>Ejecuta acciones en el hilo de UI (para eventos que llegan desde hilos de fondo).</summary>
public interface IUiDispatcher
{
    /// <summary>Encola la acción en el hilo de UI.</summary>
    /// <param name="action">Acción.</param>
    void Post(Action action);
}

/// <summary>Temporizador del hilo de UI (abstracción de <c>DispatcherTimer</c> para probar ViewModels).</summary>
public interface IUiTimer : IDisposable
{
    /// <summary>Arranca el temporizador.</summary>
    void Start();

    /// <summary>Detiene el temporizador (se puede volver a arrancar con <see cref="Start"/>).</summary>
    void Pause();
}

/// <summary>Crea temporizadores de UI.</summary>
public interface IUiTimerFactory
{
    /// <summary>Crea un temporizador detenido.</summary>
    /// <param name="interval">Periodo.</param>
    /// <param name="tick">Acción en cada periodo (hilo de UI).</param>
    /// <returns>Temporizador.</returns>
    IUiTimer Create(TimeSpan interval, Action tick);
}

/// <summary>Portapapeles.</summary>
public interface IClipboardService
{
    /// <summary>Copia texto, excluido del historial y de la nube del portapapeles de Windows, con reintentos breves.</summary>
    /// <param name="text">Texto.</param>
    /// <returns><c>true</c> si se copió; <c>false</c> si el portapapeles estaba ocupado o no disponible.</returns>
    bool SetText(string text);

    /// <summary>Vacía el portapapeles si todavía contiene exactamente <paramref name="text"/> (no dejar códigos olvidados).</summary>
    /// <param name="text">Texto copiado antes.</param>
    void ClearIfContains(string text);
}

/// <summary>Diálogos de archivo.</summary>
public interface IFileDialogService
{
    /// <summary>Pide una ruta y guarda el texto (UTF-8).</summary>
    /// <param name="suggestedFileName">Nombre sugerido.</param>
    /// <param name="content">Contenido.</param>
    /// <returns><c>true</c> si se guardó.</returns>
    bool SaveTextFile(string suggestedFileName, string content);

    /// <summary>Pide al usuario dónde guardar un archivo, con uno o varios tipos para elegir.</summary>
    /// <param name="suggestedFileName">Nombre sugerido (sin extensión).</param>
    /// <param name="fileTypes">Tipos permitidos; el primero es el predeterminado.</param>
    /// <returns>Ruta completa elegida, o <c>null</c> si el usuario canceló.</returns>
    string? PickSavePath(string suggestedFileName, IReadOnlyList<FileTypeOption> fileTypes);
}

/// <summary>Tipo de archivo del diálogo de guardado.</summary>
/// <param name="Description">Descripción para el usuario (p. ej. "Libro de Excel").</param>
/// <param name="Extension">Extensión con punto (p. ej. ".xlsx").</param>
public sealed record FileTypeOption(string Description, string Extension);

/// <summary>Impresión sencilla de texto.</summary>
public interface IPrintService
{
    /// <summary>Muestra el diálogo de impresión e imprime el texto.</summary>
    /// <param name="title">Título del documento.</param>
    /// <param name="content">Texto.</param>
    /// <returns><c>true</c> si se envió a imprimir.</returns>
    bool PrintText(string title, string content);
}

/// <summary>Datos de la aplicación para mostrar (versión y copyright desde los metadatos del ensamblado).</summary>
public interface IAppInfo
{
    /// <summary>Aviso de copyright (ADR 0006).</summary>
    string CopyrightText { get; }

    /// <summary>Texto de versión, p. ej. "Versión 0.1.0".</summary>
    string VersionText { get; }
}
