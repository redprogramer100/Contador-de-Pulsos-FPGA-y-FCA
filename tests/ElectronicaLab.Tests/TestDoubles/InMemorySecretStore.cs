using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ElectronicaLab.Application.Security;

namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>Almacén de secretos en memoria para pruebas (sin DPAPI ni disco).</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, byte[]> _values = new(StringComparer.Ordinal);

    public Task SetAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        _values[name] = Encoding.UTF8.GetBytes(secret);
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.TryGetValue(name, out byte[]? value) ? Encoding.UTF8.GetString(value) : null);

    public Task<byte[]> GetOrCreateKeyAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.GetOrAdd(name, _ => RandomNumberGenerator.GetBytes(32)));

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        _values.TryRemove(name, out _);
        return Task.CompletedTask;
    }
}
