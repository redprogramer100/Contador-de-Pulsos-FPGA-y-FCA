using ElectronicaLab.Application.Security;

namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>Hasher trivial y rápido para probar casos de uso sin el coste de PBKDF2 (el hasher real tiene sus propias pruebas).</summary>
public sealed class FakePasswordHasher : IPasswordHasher
{
    private const string Prefix = "FAKE$";
    private int _dummyCalls;
    private int _verifyCalls;

    public int DummyCalls => Volatile.Read(ref _dummyCalls);

    public int VerifyCalls => Volatile.Read(ref _verifyCalls);

    public string Hash(string password) => Prefix + password;

    public PasswordVerificationResult Verify(string passwordHash, string password)
    {
        Interlocked.Increment(ref _verifyCalls);
        return string.Equals(passwordHash, Prefix + password, StringComparison.Ordinal)
            ? PasswordVerificationResult.Success
            : PasswordVerificationResult.Failed;
    }

    public void VerifyDummy(string password) => Interlocked.Increment(ref _dummyCalls);
}
