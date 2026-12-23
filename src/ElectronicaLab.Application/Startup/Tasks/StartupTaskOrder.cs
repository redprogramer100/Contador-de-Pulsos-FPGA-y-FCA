using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Domain.Measurement;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Startup.Tasks;

/// <summary>Orden de los pasos de arranque (separados de 10 en 10 para poder intercalar pasos nuevos).</summary>
public static class StartupTaskOrder
{
    /// <summary>Integridad de la base de datos.</summary>
    public const int DatabaseIntegrity = 10;

    /// <summary>Cadena de auditoría.</summary>
    public const int AuditChain = 20;

    /// <summary>Configuración de medición.</summary>
    public const int MeasurementSettings = 30;

    /// <summary>Configuración de correo.</summary>
    public const int EmailConfiguration = 40;
}
