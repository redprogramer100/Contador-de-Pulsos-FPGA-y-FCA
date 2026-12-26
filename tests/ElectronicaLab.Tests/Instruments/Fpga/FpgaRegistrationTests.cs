using ElectronicaLab.Application.DependencyInjection;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Infrastructure.DependencyInjection;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Serial;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>Registro en DI de los dos contadores y del orquestador. Resolver servicios no abre ningún puerto.</summary>
public sealed class FpgaRegistrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLab-fpga", "di-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Simulated_BothCountersRegistered_SharedFcaClient_AndOrchestratorKnowsBoth()
    {
        using ServiceProvider provider = Build(simulate: true);

        IPulseCounter[] counters = provider.GetServices<IPulseCounter>().ToArray();
        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], counters.Select(counter => counter.Kind));
        Assert.All(counters, counter => Assert.True(counter.IsSimulated));
        Assert.Same(provider.GetRequiredService<IFca3100Client>(), provider.GetRequiredService<IFca3100GateControl>());
        Assert.IsType<SimulatedFpgaTransportFactory>(provider.GetRequiredService<ISerialLineTransportFactory>());
        Assert.IsType<FpgaCounterSettingsFileStore>(provider.GetRequiredService<IFpgaCounterSettingsStore>());
        var acquirer = Assert.IsType<MultiCounterRowAcquirer>(provider.GetRequiredService<IMultiCounterRowAcquirer>());
        Assert.Equal(2, acquirer.RegisteredCounters.Count);
    }

    [Fact]
    public void FilterTestHistory_IsASingletonForTheWholeSession()
    {
        using ServiceProvider provider = Build(simulate: true);

        Assert.Same(provider.GetRequiredService<FpgaFilterTestHistory>(), provider.GetRequiredService<FpgaFilterTestHistory>());
        Assert.Null(provider.GetRequiredService<FpgaFilterTestHistory>().Last);
    }

    [Fact]
    public void ByDefault_RealSerialFactory_NoPortOpenedOnResolve()
    {
        using ServiceProvider provider = Build(simulate: false);

        Assert.IsType<SerialPortLineTransportFactory>(provider.GetRequiredService<ISerialLineTransportFactory>());
        IFpgaCounterClient client = provider.GetRequiredService<IFpgaCounterClient>();
        Assert.False(client.IsSimulated);
        Assert.Equal(InstrumentConnectionState.Disconnected, client.State);
        Assert.Null(client.PortName);
    }

    private ServiceProvider Build(bool simulate)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:DataDirectory"] = _directory,
                ["Fca3100:Simulate"] = simulate ? "true" : "false",
                ["Fpga:Simulate"] = simulate ? "true" : "false",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<MeasurementOptions>();
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.AddSingleton(Substitute.For<ISessionService>());
        return services.BuildServiceProvider();
    }
}
