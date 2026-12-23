using System.IO;
using ElectronicaLab.Application.InstrumentLibrary;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Mensajes para el usuario cuando guardar o restaurar la biblioteca falla. Solo se tratan los fallos esperados (disco,
/// permisos, sesión o firma, auditoría); un error de programación no se captura y llega al manejador global.
/// </summary>
internal static class InstrumentLibraryErrors
{
    /// <summary>Mensaje genérico de disco (el de la excepción puede llevar rutas completas).</summary>
    public const string DiskMessage = "No se pudo guardar el archivo de instrumentos. Los datos anteriores siguen intactos; inténtalo de nuevo.";

    /// <summary><c>true</c> si es un fallo esperado al guardar o restaurar.</summary>
    /// <param name="exception">Excepción.</param>
    /// <returns><c>true</c> si se puede explicar al usuario.</returns>
    public static bool IsExpected(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InstrumentLibraryAuditException;

    /// <summary>Mensaje para el usuario.</summary>
    /// <param name="exception">Fallo esperado (<see cref="IsExpected"/>).</param>
    /// <returns>Texto sin detalles técnicos.</returns>
    public static string MessageFor(Exception exception) => exception switch
    {
        // Mensajes escritos para el usuario en Application/Infrastructure (sin rutas).
        InstrumentLibraryAuditException or InstrumentLibraryStorageException => exception.Message,
        FileNotFoundException => "La copia de respaldo ya no existe (puede que se haya borrado al rotar las copias). Cierra y vuelve a abrir la lista.",
        UnauthorizedAccessException when exception.Message is InstrumentLibraryService.SessionEndedMessage or InstrumentLibraryService.InvalidSignatureMessage => exception.Message,
        _ => DiskMessage,
    };
}
