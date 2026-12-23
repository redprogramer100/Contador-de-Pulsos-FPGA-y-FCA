using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Visa;

namespace ElectronicaLab.Tests.Instruments;

/// <summary>Humo del P/Invoke real: con VISA instalado la búsqueda no falla (sin equipo devuelve vacío); sin VISA, mensaje claro.</summary>
public sealed class VisaScpiTransportFactoryTests
{
    [Fact]
    public void FindResources_RealVisa_ReturnsListOrDriverMissing()
    {
        using var factory = new VisaScpiTransportFactory();
        try
        {
            IReadOnlyList<string> resources = factory.FindResources(Fca3100Scpi.UsbSearchExpression);
            Assert.All(resources, resource => Assert.StartsWith("USB", resource, StringComparison.OrdinalIgnoreCase));
        }
        catch (InstrumentException ex)
        {
            Assert.True(ex.Kind == InstrumentErrorKind.DriverMissing, ex.Message);
            Assert.Contains("VISA", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Open_NonexistentResource_IsNotFoundOrDriverMissing()
    {
        using var factory = new VisaScpiTransportFactory();

        var ex = Assert.Throws<InstrumentException>(() => factory.Open("USB0::0x0699::0x3001::NOEXISTE::INSTR", TimeSpan.FromSeconds(1)));

        Assert.True(ex.Kind is InstrumentErrorKind.NotFound or InstrumentErrorKind.DriverMissing, ex.Message);
    }
}
