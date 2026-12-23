using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>
/// Caso de uso «Configuración de patrones»: validar, firmar, guardar, auditar campo por campo (todo o nada, con
/// reversión si la auditoría falla), restaurar copias y avisar al asistente.
/// </summary>
public sealed class InstrumentLibraryServiceTests : IDisposable
{
    private static readonly InstrumentLibraryWriteReceipt _receipt = new(PreviousExisted: true, BackupId: "instrumentos-20261112-150000-000.json");
    private static readonly InstrumentLibraryBackupInfo _backup = new("instrumentos-20261101-080000-000.json", new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), "ana", 1234);

    private readonly IInstrumentLibraryStore _store = Substitute.For<IInstrumentLibraryStore>();
    private readonly ISessionService _session = Substitute.For<ISessionService>();
    private readonly IAuditLog _audit = Substitute.For<IAuditLog>();
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero));
    private readonly UserSession _user = new(Guid.NewGuid(), "operador", "op@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch);
    private readonly ElectronicSignatureLedger _ledger;
    private readonly InstrumentLibraryService _service;

    public InstrumentLibraryServiceTests()
    {
        _store.LoadAsync(default).ReturnsForAnyArgs(_ => Loaded(BibliotecaInstrumentos.PorDefecto()));
        _store.SaveAsync(default!, default!, default).ReturnsForAnyArgs(_receipt);
        _session.Current.Returns(_user);
        _ledger = new ElectronicSignatureLedger(_clock);
        _service = new InstrumentLibraryService(_store, _session, _audit, _ledger, _clock, NullLogger<InstrumentLibraryService>.Instance);
    }

    private ElectronicSignature Signature => TestSignatures.For(_user, _clock, "renovación del certificado N.º 123", _ledger);

    private ElectronicSignature RestoreSignature =>
        TestSignatures.For(_user, _clock, "renovación del certificado N.º 123", _ledger, InstrumentLibraryService.RestoreMeaning);

    public void Dispose() => _service.Dispose();

    [Fact]
    public async Task Save_WithoutSession_IsDeniedAndNothingIsWritten()
    {
        // Arrange
        ElectronicSignature signature = Signature;
        _session.Current.Returns((UserSession?)null);

        // Act / Assert
        UnauthorizedAccessException error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.SaveAsync(BibliotecaInstrumentos.PorDefecto(), signature));
        Assert.Equal(InstrumentLibraryService.SessionEndedMessage, error.Message);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
    }

    [Theory]
    [InlineData("otro usuario", 0)]
    [InlineData("caducada", 6)]
    [InlineData("futura", -1)]
    public async Task Save_SignatureFromAnotherUserOrStale_IsDeniedAndNothingIsWritten(string scenario, int minutesAgo)
    {
        // Arrange
        ElectronicSignature signature = Signature with { SignedUtc = _clock.GetUtcNow().AddMinutes(-minutesAgo) };
        if (scenario == "otro usuario")
        {
            signature = signature with { UserId = Guid.NewGuid() };
        }

        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].IncertidumbreMF = 0.0007;

        // Act
        UnauthorizedAccessException error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.SaveAsync(library, signature));

        // Assert
        Assert.Equal(InstrumentLibraryService.InvalidSignatureMessage, error.Message);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
    }

    [Fact]
    public async Task Save_InvalidLibrary_IsRejectedWithoutWritingOrAuditing()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[0].IncertidumbreMF = -1;

        // Act
        InstrumentLibrarySaveResult result = await _service.SaveAsync(library, Signature);

        // Assert
        Assert.Equal(InstrumentLibrarySaveStatus.Rejected, result.Status);
        Assert.NotEmpty(result.Problems);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
        await _audit.DidNotReceiveWithAnyArgs().WriteRequiredAsync(default!, default);
    }

    [Fact]
    public async Task Save_SameAsStored_DoesNotWrite()
    {
        InstrumentLibrarySaveResult result = await _service.SaveAsync(BibliotecaInstrumentos.PorDefecto(), Signature);

        Assert.Equal(InstrumentLibrarySaveStatus.NoChanges, result.Status);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
    }

    [Fact]
    public async Task Save_StoredFileWasInvalid_ReplacingItIsAuditedEvenWithFactoryData()
    {
        // Arrange: el archivo no era válido y se muestra la biblioteca de fábrica; guardarla tal cual sustituye el archivo.
        _store.LoadAsync(default).ReturnsForAnyArgs(_ => new InstrumentLibraryLoadResult(
            BibliotecaInstrumentos.PorDefecto(), InstrumentLibraryOrigin.DefaultsBecauseInvalid, ["roto"], "instrumentos.invalido-x.json"));

        // Act
        InstrumentLibrarySaveResult result = await _service.SaveAsync(BibliotecaInstrumentos.PorDefecto(), Signature);

        // Assert
        Assert.Equal(InstrumentLibrarySaveStatus.Saved, result.Status);
        InstrumentLibraryChange change = Assert.Single(result.Changes);
        Assert.Equal(InstrumentLibraryService.InvalidFileField, change.Field);
    }

    [Fact]
    public async Task Save_Changes_WritesNormalizedLibraryAuditsEachFieldAndTheSignatureAtOnceAndNotifies()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        PatronFlujo standard = library.Patrones[2];
        standard.Codigo = " FL PR 02 ";
        standard.IncertidumbreMF = 0.0007;
        standard.PuntosCertificado = [new(3000, 0.995), new(500, 0.996)];
        InstrumentLibraryChangedEventArgs? notified = null;
        _service.LibraryChanged += (_, e) => notified = e;
        IReadOnlyList<AuditEvent>? audited = null;
        await _audit.WriteRequiredAsync(Arg.Do<IReadOnlyList<AuditEvent>>(events => audited = events), Arg.Any<CancellationToken>());

        // Act
        InstrumentLibrarySaveResult result = await _service.SaveAsync(library, Signature);

        // Assert
        Assert.Equal(InstrumentLibrarySaveStatus.Saved, result.Status);
        await _store.Received(1).SaveAsync(
            Arg.Is<BibliotecaInstrumentos>(saved => saved.Patrones[2].Codigo == "FL PR 02"
                && saved.Patrones[2].PuntosCertificado[0].Caudal == 500
                && saved.Patrones[2].PuntosCertificado[1].Caudal == 3000),
            "operador",
            Arg.Any<CancellationToken>());
        Assert.Equal(3, result.Changes.Count);
        Assert.NotNull(audited);
        Assert.Equal(4, audited!.Count);
        Assert.All(audited.Take(3), entry => Assert.True(entry.EventType == AuditEventType.InstrumentLibraryChanged && entry.UserName == "operador"
            && entry.Detail!.StartsWith("patron FL PR 02: ", StringComparison.Ordinal)));
        Assert.Contains(audited, entry => entry.Detail == "patron FL PR 02: U MF 0.0006955231197403591 -> 0.0007");
        AuditEvent signed = audited[^1];
        Assert.Equal(AuditEventType.ElectronicSignatureApplied, signed.EventType);
        Assert.Contains("motivo=renovación del certificado N.º 123", signed.Detail, StringComparison.Ordinal);
        Assert.Contains("cambios=3", signed.Detail, StringComparison.Ordinal);
        Assert.NotNull(notified);
        Assert.Equal(result.Changes, notified!.Changes);
    }

    [Fact]
    public async Task Save_DoesNotModifyTheCallersLibrary()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].PuntosCertificado = [new(3000, 0.995), new(500, 0.996)];

        await _service.SaveAsync(library, Signature);

        Assert.Equal(3000, library.Patrones[2].PuntosCertificado[0].Caudal);
    }

    [Fact]
    public async Task Save_StoreFails_PropagatesIOExceptionWithoutAuditingOrNotifying()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].IncertidumbreMF = 0.0007;
        _store.SaveAsync(default!, default!, default).ReturnsForAnyArgs(Task.FromException<InstrumentLibraryWriteReceipt>(new IOException("disco lleno")));
        bool notified = false;
        _service.LibraryChanged += (_, _) => notified = true;

        // Act / Assert
        await Assert.ThrowsAsync<IOException>(() => _service.SaveAsync(library, Signature));
        await _audit.DidNotReceiveWithAnyArgs().WriteRequiredAsync(default!, default);
        Assert.False(notified);
    }

    [Fact]
    public async Task Save_AuditFails_RevertsTheFileDoesNotNotifyAndThrowsAClearError()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].IncertidumbreMF = 0.0007;
        _audit.WriteRequiredAsync(default!, default).ReturnsForAnyArgs(Task.FromException(new AuditWriteException("database is locked")));
        bool notified = false;
        _service.LibraryChanged += (_, _) => notified = true;

        // Act
        InstrumentLibraryAuditException error = await Assert.ThrowsAsync<InstrumentLibraryAuditException>(() => _service.SaveAsync(library, Signature));

        // Assert
        Assert.True(error.Reverted);
        Assert.Equal(InstrumentLibraryAuditException.RevertedMessage, error.Message);
        await _store.Received(1).RevertAsync(_receipt, Arg.Any<CancellationToken>());
        Assert.False(notified);
    }

    [Fact]
    public async Task Save_AuditAndRevertFail_NotifiesBecauseTheFileChangedAndAuditsThePendingEntriesOnTheNextSave()
    {
        // Arrange: falla la auditoría y también deshacer; el archivo quedó cambiado.
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].IncertidumbreMF = 0.0007;
        _audit.WriteRequiredAsync(default!, default).ReturnsForAnyArgs(Task.FromException(new AuditWriteException("database is locked")), Task.CompletedTask);
        _store.RevertAsync(default!, default).ReturnsForAnyArgs(Task.FromException(new IOException("bloqueado")));
        bool notified = false;
        _service.LibraryChanged += (_, _) => notified = true;

        // Act
        InstrumentLibraryAuditException error = await Assert.ThrowsAsync<InstrumentLibraryAuditException>(() => _service.SaveAsync(library, Signature));
        await _service.SaveAsync(BibliotecaInstrumentos.PorDefecto(), Signature);

        // Assert: aviso al asistente y las mismas entradas (intento fallido + reintento pendiente) se vuelven a escribir
        // antes de nada en el siguiente guardado.
        Assert.False(error.Reverted);
        Assert.True(notified);
        await _audit.Received(2).WriteRequiredAsync(
            Arg.Is<IReadOnlyList<AuditEvent>>(events => events.Any(entry => entry.Detail == "patron FL PR 02: U MF 0.0006955231197403591 -> 0.0007")
                && events[events.Count - 1].EventType == AuditEventType.ElectronicSignatureApplied),
            Arg.Any<CancellationToken>());
        await _audit.ReceivedWithAnyArgs(2).WriteRequiredAsync(default!, default);
    }

    [Fact]
    public async Task Save_AfterAnAuditFailure_RetryAuditsAgain()
    {
        // Arrange: el primer intento falla y se deshace (el almacén vuelve a tener la biblioteca de fábrica).
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].IncertidumbreMF = 0.0007;
        _audit.WriteRequiredAsync(default!, default).ReturnsForAnyArgs(Task.FromException(new AuditWriteException("database is locked")), Task.CompletedTask);
        await Assert.ThrowsAsync<InstrumentLibraryAuditException>(() => _service.SaveAsync(library, Signature));

        // Act
        InstrumentLibrarySaveResult retry = await _service.SaveAsync(library, Signature);

        // Assert: el reintento no responde «sin cambios»: vuelve a guardar y a auditar.
        Assert.Equal(InstrumentLibrarySaveStatus.Saved, retry.Status);
        await _audit.ReceivedWithAnyArgs(2).WriteRequiredAsync(default!, default);
        await _store.ReceivedWithAnyArgs(2).SaveAsync(default!, default!, default);
    }

    [Fact]
    public async Task PreviewRestore_ListsTheChangesFromTheCurrentLibraryToTheBackup()
    {
        // Arrange
        BibliotecaInstrumentos old = BibliotecaInstrumentos.PorDefecto();
        old.Patrones[2].IncertidumbreMF = 0.0009;
        _store.LoadBackupAsync(_backup.Id, Arg.Any<CancellationToken>()).Returns(new InstrumentLibraryParseResult(old, [], []));

        // Act
        InstrumentLibraryRestorePreview preview = await _service.PreviewRestoreAsync(_backup);

        // Assert
        Assert.True(preview.CanRestore);
        InstrumentLibraryChange change = Assert.Single(preview.Changes);
        Assert.Equal("U MF", change.Field);
        Assert.Equal("0.0009", change.After);
    }

    [Fact]
    public async Task PreviewRestore_InvalidBackup_CannotBeRestored()
    {
        _store.LoadBackupAsync(_backup.Id, Arg.Any<CancellationToken>()).Returns(new InstrumentLibraryParseResult(null, ["JSON roto"], []));

        InstrumentLibraryRestorePreview preview = await _service.PreviewRestoreAsync(_backup);

        Assert.False(preview.CanRestore);
        Assert.Contains(preview.Problems, problem => problem.Contains("JSON roto", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Restore_ValidBackup_IsSavedAuditedWithTheBackupAndReasonAndNotifies()
    {
        // Arrange
        BibliotecaInstrumentos old = BibliotecaInstrumentos.PorDefecto();
        old.Patrones[2].IncertidumbreMF = 0.0009;
        _store.LoadBackupAsync(_backup.Id, Arg.Any<CancellationToken>()).Returns(new InstrumentLibraryParseResult(old, [], []));
        bool notified = false;
        _service.LibraryChanged += (_, _) => notified = true;

        // Act
        InstrumentLibrarySaveResult result = await _service.RestoreAsync(_backup, RestoreSignature);

        // Assert
        Assert.Equal(InstrumentLibrarySaveStatus.Saved, result.Status);
        await _store.Received(1).SaveAsync(Arg.Is<BibliotecaInstrumentos>(saved => saved.Patrones[2].IncertidumbreMF == 0.0009), "operador", Arg.Any<CancellationToken>());
        await _audit.Received(1).WriteRequiredAsync(
            Arg.Is<IReadOnlyList<AuditEvent>>(events => events[events.Count - 1].Detail!.Contains(_backup.Id, StringComparison.Ordinal)
                && events[events.Count - 1].Detail!.Contains("Restaurar", StringComparison.Ordinal)
                && events[events.Count - 1].Detail!.Contains("motivo=renovación", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
        Assert.True(notified);
    }

    [Fact]
    public async Task Restore_InvalidBackup_IsRejectedWithoutWriting()
    {
        _store.LoadBackupAsync(_backup.Id, Arg.Any<CancellationToken>()).Returns(new InstrumentLibraryParseResult(null, ["JSON roto"], []));

        InstrumentLibrarySaveResult result = await _service.RestoreAsync(_backup, RestoreSignature);

        Assert.Equal(InstrumentLibrarySaveStatus.Rejected, result.Status);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default!, default);
    }

    [Fact]
    public void Validate_UsesTodayFromTheClock()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Auxiliares[0].FechaCalibracion = new DateTime(2026, 11, 13);

        Assert.Contains(_service.Validate(library), problem => problem.Contains("posterior a hoy", StringComparison.Ordinal));
    }

    private static InstrumentLibraryLoadResult Loaded(BibliotecaInstrumentos library) => new(library, InstrumentLibraryOrigin.File, []);
}
