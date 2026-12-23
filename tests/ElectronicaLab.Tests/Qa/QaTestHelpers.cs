using System.Collections.Concurrent;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Tests.Qa;

/// <summary>Logger de pruebas que guarda cada mensaje formateado (y la excepción) para buscar datos sensibles.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<string> _sink;

    public CapturingLogger(ConcurrentQueue<string> sink)
    {
        _sink = sink;
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        _sink.Enqueue($"{logLevel}: {formatter(state, exception)} | {state} | {exception}");
    }
}

/// <summary>Ayudas comunes de las pruebas de QA.</summary>
internal static class QaSessions
{
    public static UserSession Operator(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "operador", "operador@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch);

    public static UserSession Administrator(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "admin", "admin@lab.com", UserRole.Administrator, DateTimeOffset.UnixEpoch);

    /// <summary>Ejecuta una acción en un hilo STA (necesario para crear controles WPF) y relanza su excepción.</summary>
    public static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("Falló la acción en el hilo STA.", failure);
        }
    }
}
