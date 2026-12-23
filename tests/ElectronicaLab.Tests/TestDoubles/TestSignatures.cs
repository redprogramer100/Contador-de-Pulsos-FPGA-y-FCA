using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Signatures;

namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>
/// Firmas electrónicas de prueba. Con <c>ledger</c> se anotan como emitidas (igual que hace
/// <c>ElectronicSignatureService</c>), así que las acepta un <c>InstrumentLibraryService</c> que use el mismo registro;
/// sin él solo sirven para dobles de prueba.
/// </summary>
internal static class TestSignatures
{
    /// <summary>Significado por defecto: guardar la biblioteca.</summary>
    public const string SaveMeaning = "Guardar la biblioteca de instrumentos";

    /// <summary>Firma del usuario de <paramref name="session"/> hecha «ahora» según <paramref name="clock"/>.</summary>
    /// <param name="session">Sesión.</param>
    /// <param name="clock">Reloj.</param>
    /// <param name="reason">Motivo.</param>
    /// <param name="ledger">Registro donde se anota como emitida, o <c>null</c>.</param>
    /// <param name="meaning">Qué se firma.</param>
    /// <returns>Firma.</returns>
    public static ElectronicSignature For(UserSession session, TimeProvider clock, string? reason = "Prueba", ElectronicSignatureLedger? ledger = null, string meaning = SaveMeaning)
    {
        var signature = new ElectronicSignature(session.UserId, session.UserName, clock.GetUtcNow(), meaning, reason);
        return ledger is null ? signature : ledger.Issue(signature);
    }
}
