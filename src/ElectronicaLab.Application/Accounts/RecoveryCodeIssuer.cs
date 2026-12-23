using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Accounts;

/// <summary>
/// Genera códigos de recuperación, guarda solo su HMAC en la unidad de trabajo y devuelve los códigos en claro
/// (para mostrarlos una única vez).
/// </summary>
public sealed class RecoveryCodeIssuer
{
    private readonly ISecretCodeGenerator _codeGenerator;
    private readonly ICodeHasher _codeHasher;
    private readonly TimeProvider _timeProvider;
    private readonly PasswordResetOptions _options;

    /// <summary>Crea el emisor.</summary>
    /// <param name="codeGenerator">Generador criptográfico.</param>
    /// <param name="codeHasher">HMAC de códigos.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="options">Opciones (cantidad de códigos).</param>
    public RecoveryCodeIssuer(ISecretCodeGenerator codeGenerator, ICodeHasher codeHasher, TimeProvider timeProvider, IOptions<PasswordResetOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _codeGenerator = codeGenerator;
        _codeHasher = codeHasher;
        _timeProvider = timeProvider;
        _options = options.Value;
    }

    /// <summary>Crea códigos nuevos para el usuario y los añade a la unidad de trabajo (no guarda).</summary>
    /// <param name="unitOfWork">Unidad de trabajo abierta.</param>
    /// <param name="userId">Usuario.</param>
    /// <returns>Códigos en claro.</returns>
    public IReadOnlyList<string> Issue(IIdentityUnitOfWork unitOfWork, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        IReadOnlyList<string> codes = _codeGenerator.GenerateRecoveryCodes(_options.RecoveryCodeCount);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        unitOfWork.RecoveryCodes.AddRange(codes.Select(code => new RecoveryCode
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CodeHash = _codeHasher.Hash(code),
            CreatedUtc = now,
        }));
        return codes;
    }
}
