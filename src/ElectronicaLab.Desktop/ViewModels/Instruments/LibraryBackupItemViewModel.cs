using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Fila de la lista de copias de respaldo (solo lectura).</summary>
public sealed class LibraryBackupItemViewModel
{
    private const double BytesPerKilobyte = 1024;

    /// <summary>Crea la fila.</summary>
    /// <param name="backup">Copia.</param>
    public LibraryBackupItemViewModel(InstrumentLibraryBackupInfo backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        Backup = backup;
    }

    /// <summary>Copia (para el servicio).</summary>
    public InstrumentLibraryBackupInfo Backup { get; }

    /// <summary>Fecha y hora local de la copia («23/11/2026 10:15:02»).</summary>
    public string CreatedText => Backup.CreatedAt == DateTimeOffset.MinValue
        ? "Fecha desconocida"
        : Backup.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>Quién la sustituyó («Sustituida al guardar «ana»» o «Usuario desconocido»).</summary>
    public string ReplacedByText => Backup.ReplacedBy is { } user ? $"Sustituida al guardar «{user}»" : "Usuario desconocido";

    /// <summary>Tamaño («12,4 KB»).</summary>
    public string SizeText => string.Create(CultureInfo.CurrentCulture, $"{Backup.SizeBytes / BytesPerKilobyte:N1} KB");

    /// <summary>Texto para lectores de pantalla y listas sin plantilla.</summary>
    /// <returns>Fecha, usuario y tamaño.</returns>
    public override string ToString() => $"Copia del {CreatedText} · {ReplacedByText} · {SizeText}";
}
