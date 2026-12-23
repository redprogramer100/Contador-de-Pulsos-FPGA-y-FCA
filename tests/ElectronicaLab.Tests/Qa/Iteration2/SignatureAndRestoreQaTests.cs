using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Qa.Iteration2;

/// <summary>
/// QA re-verificación iteración 2: seguridad de la firma electrónica (contraseña fuera de los logs, bloqueo, firma de otro
/// usuario o reutilizada) y restauración de copias (path traversal, rotación tras una reversión).
/// </summary>
[Trait("Category", "Integration")]
public sealed class SignatureAndRestoreQaTests : IAsyncLifetime
{
    private const string Meaning = "Guardar la biblioteca de instrumentos";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLab-qa3", "tests", Guid.NewGuid().ToString("N"));
    private readonly RecordingLoggerProvider _logs = new();
    private IdentityTestContext _context = null!;
    private ElectronicSignatureLedger _ledger = null!;
    private ElectronicSignatureService _signatures = null!;

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        _ledger = new ElectronicSignatureLedger(_context.Clock);
        _signatures = new ElectronicSignatureService(
            _context.UnitOfWorkFactory,
            _context.Hasher,
            _context.Session,
            _context.AuditLog,
            _context.Clock,
            Options.Create(_context.SecurityOptions),
            _ledger,
            _logs.CreateLogger<ElectronicSignatureService>());
        await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Sign_RightAndWrongPasswords_NeverAppearInLogs()
    {
        // Arrange
        const string wrong = "contraseña-equivocada-QA";

        // Act
        await _signatures.SignAsync(wrong, Meaning, null);
        await _signatures.SignAsync(IdentityTestContext.StrongPassword, Meaning, "motivo");

        // Assert
        Assert.NotEmpty(_logs.Messages);
        Assert.DoesNotContain(_logs.Messages, message => message.Contains(wrong, StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Messages, message => message.Contains(IdentityTestContext.StrongPassword, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sign_OccasionalTyposBetweenSuccessfulSignatures_DoNotLockTheAccount()
    {
        // Arrange: un error de tecleo antes de cada firma correcta, durante una sesión larga.
        int signatures = _context.SecurityOptions.MaxFailedLoginAttempts + 1;

        // Act
        for (int i = 0; i < signatures; i++)
        {
            await _signatures.SignAsync("tecleo-" + i, Meaning, null);
            await _signatures.SignAsync(IdentityTestContext.StrongPassword, Meaning, null);
        }

        // Assert: "fallos consecutivos desde el último acceso correcto" (LockoutState) no deberían bloquear.
        User user = await _context.GetUserAsync();
        Assert.Null(user.LockoutEndUtc);
        Assert.NotNull(_context.Session.Current);
    }

    [Fact]
    public async Task Save_SignatureOfAnotherUser_IsDenied()
    {
        // Arrange
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        UserSession session = _context.Session.Current!;
        var forged = new ElectronicSignature(Guid.NewGuid(), session.UserName, _context.Clock.GetUtcNow(), Meaning, null);

        // Act + Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.SaveAsync(Changed(), forged));
        Assert.False(File.Exists(fixture.Store.FilePath));
    }

    [Fact]
    public async Task Save_SameSignatureUsedTwice_SecondUseIsDenied()
    {
        // Arrange
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        ElectronicSignature signature = (await _signatures.SignAsync(IdentityTestContext.StrongPassword, Meaning, null)).Signature!;
        await fixture.Service.SaveAsync(Changed(), signature);

        // Act + Assert: reutilizar la firma para otra operación no debería aceptarse.
        BibliotecaInstrumentos other = Changed();
        other.Patrones[0].Descripcion = "Otro cambio";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.SaveAsync(other, signature));
    }

    [Fact]
    public async Task Restore_WithASignatureMadeForSaving_IsDeniedAndNothingIsWritten()
    {
        // Arrange: firma válida, pero para «Guardar»; no debe servir para restaurar (firma ligada a la operación).
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        Directory.CreateDirectory(fixture.Store.BackupDirectory);
        await File.WriteAllTextAsync(fixture.Store.FilePath, BibliotecaInstrumentos.PorDefecto().ATexto());
        string before = await File.ReadAllTextAsync(fixture.Store.FilePath);
        var backup = new InstrumentLibraryBackupInfo("instrumentos-20261101-080000-000.json", DateTimeOffset.UtcNow, "ana", 1);
        ElectronicSignature signature = (await _signatures.SignAsync(IdentityTestContext.StrongPassword, Meaning, null)).Signature!;

        // Act + Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.RestoreAsync(backup, signature));
        Assert.Equal(before, await File.ReadAllTextAsync(fixture.Store.FilePath));
    }

    [Fact]
    public async Task Save_SignatureNotIssuedByTheSignatureService_IsDenied()
    {
        // Arrange: firma «construida a mano» con los datos correctos del usuario de la sesión, pero sin pasar por el servicio.
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        UserSession session = _context.Session.Current!;
        var handMade = new ElectronicSignature(session.UserId, session.UserName, _context.Clock.GetUtcNow(), Meaning, null) { Id = Guid.NewGuid() };

        // Act + Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Service.SaveAsync(Changed(), handMade));
        Assert.False(File.Exists(fixture.Store.FilePath));
    }

    [Theory]
    [InlineData("..\\instrumentos.json")]
    [InlineData("..\\..\\..\\Windows\\win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("instrumentos.json")]
    [InlineData("instrumentos.invalido-20261101-080000-abcdef12.json")]
    [InlineData("instrumentos-20261101-080000-000.json\\..\\..\\instrumentos.json")]
    [InlineData("instrumentos-20261101-080000-000.json\n")]
    [InlineData("instrumentos-20261101-080000-000.json:ads")]
    [InlineData("")]
    public async Task LoadBackup_IdentifierOutsideTheBackupFolder_IsRejected(string backupId)
    {
        // Arrange
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        Directory.CreateDirectory(fixture.Store.BackupDirectory);
        await File.WriteAllTextAsync(fixture.Store.FilePath, BibliotecaInstrumentos.PorDefecto().ATexto());

        // Act + Assert
        await Assert.ThrowsAsync<FileNotFoundException>(() => fixture.Store.LoadBackupAsync(backupId));
    }

    [Fact]
    public async Task Restore_ForgedBackupInfoWithTraversalId_IsRejectedAndNothingIsWritten()
    {
        // Arrange (la firma es para restaurar: desde QA2-013 una firma de «Guardar» se rechazaría antes de leer la copia)
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        Directory.CreateDirectory(fixture.Store.BackupDirectory);
        await File.WriteAllTextAsync(fixture.Store.FilePath, BibliotecaInstrumentos.PorDefecto().ATexto());
        string before = await File.ReadAllTextAsync(fixture.Store.FilePath);
        var forged = new InstrumentLibraryBackupInfo("..\\instrumentos.json", DateTimeOffset.UtcNow, "x", 1);
        ElectronicSignature signature = (await _signatures.SignAsync(IdentityTestContext.StrongPassword, InstrumentLibraryService.RestoreMeaning, null)).Signature!;

        // Act + Assert
        await Assert.ThrowsAsync<FileNotFoundException>(() => fixture.Service.RestoreAsync(forged, signature));
        Assert.Equal(before, await File.ReadAllTextAsync(fixture.Store.FilePath));
    }

    [Fact]
    public async Task Save_AuditFailsWithTenBackups_RevertKeepsTheTenBackups()
    {
        // Arrange: 11 guardados correctos dejan 10 copias.
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        for (int i = 0; i < IInstrumentLibraryStore.MaxBackups + 1; i++)
        {
            BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
            library.Patrones[0].Descripcion = "versión " + i;
            await fixture.Store.SaveAsync(library, "ana");
            _context.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        IReadOnlyList<InstrumentLibraryBackupInfo> before = await fixture.Store.ListBackupsAsync();
        IAuditLog failingAudit = Substitute.For<IAuditLog>();
        failingAudit.WriteRequiredAsync(default!, default).ReturnsForAnyArgs(Task.FromException(new AuditWriteException("database is locked")));
        using var service = new InstrumentLibraryService(fixture.Store, _context.Session, failingAudit, _ledger, _context.Clock, NullLogger<InstrumentLibraryService>.Instance);
        ElectronicSignature signature = (await _signatures.SignAsync(IdentityTestContext.StrongPassword, Meaning, null)).Signature!;

        // Act
        await Assert.ThrowsAsync<InstrumentLibraryAuditException>(() => service.SaveAsync(Changed(), signature));

        // Assert: deshacer el guardado no debería costar la copia más antigua.
        IReadOnlyList<InstrumentLibraryBackupInfo> after = await fixture.Store.ListBackupsAsync();
        Assert.Equal(before.Select(b => b.Id), after.Select(b => b.Id));
    }

    [Fact]
    public async Task Save_AuditSucceedsWithTenBackups_TheOldestIsDeletedOnlyAfterTheAudit()
    {
        // Arrange: 11 guardados correctos dejan 10 copias.
        using var fixture = StoreFixture.Create(_directory, _context, _ledger);
        for (int i = 0; i < IInstrumentLibraryStore.MaxBackups + 1; i++)
        {
            BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
            library.Patrones[0].Descripcion = "versión " + i;
            await fixture.Store.SaveAsync(library, "ana");
            _context.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        string oldest = (await fixture.Store.ListBackupsAsync())[^1].Id;
        ElectronicSignature signature = (await _signatures.SignAsync(IdentityTestContext.StrongPassword, Meaning, null)).Signature!;

        // Act
        InstrumentLibrarySaveResult result = await fixture.Service.SaveAsync(Changed(), signature);

        // Assert: se mantiene el máximo, la más antigua se borró de verdad y no queda nada apartado.
        IReadOnlyList<InstrumentLibraryBackupInfo> after = await fixture.Store.ListBackupsAsync();
        Assert.Equal(InstrumentLibrarySaveStatus.Saved, result.Status);
        Assert.Equal(IInstrumentLibraryStore.MaxBackups, after.Count);
        Assert.DoesNotContain(after, backup => backup.Id == oldest);
        string held = Path.Combine(fixture.Store.BackupDirectory, InstrumentLibraryFileStore.HeldFolderName);
        Assert.True(!Directory.Exists(held) || Directory.GetFiles(held).Length == 0, "Quedaron copias apartadas sin borrar.");
    }

    [Fact]
    public async Task SignatureDialog_ServiceThrows_ShowsAMessageAndStaysUsable()
    {
        // Arrange
        IElectronicSignatureService service = Substitute.For<IElectronicSignatureService>();
        service.SignAsync(default!, default!, default).ReturnsForAnyArgs<Task<ElectronicSignatureResult>>(_ => throw new IOException("database is locked"));
        var viewModel = new ElectronicaLab.Desktop.ViewModels.SignatureViewModel(service, _context.Session);
        viewModel.Configure(Meaning, "Se guardará 1 cambio.");
        var password = new FakeSecretInput("x");

        // Act
        Exception? error = await Record.ExceptionAsync(() => viewModel.SignCommand.ExecuteAsync(FakeSecretInput.Many(password)));

        // Assert
        Assert.Null(error);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.ErrorMessage));
        Assert.False(viewModel.IsBusy);
        Assert.True(password.WasCleared);
    }

    private static BibliotecaInstrumentos Changed()
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[0].Descripcion = "Cambio de QA";
        return library;
    }

    private sealed class StoreFixture : IDisposable
    {
        private StoreFixture(InstrumentLibraryFileStore store, InstrumentLibraryService service)
        {
            Store = store;
            Service = service;
        }

        public InstrumentLibraryFileStore Store { get; }

        public InstrumentLibraryService Service { get; }

        public static StoreFixture Create(string directory, IdentityTestContext context, ElectronicSignatureLedger ledger)
        {
            var store = new InstrumentLibraryFileStore(
                new StoragePaths(Options.Create(new StorageOptions { DataDirectory = directory })),
                NullLogger<InstrumentLibraryFileStore>.Instance,
                context.Clock);
            var service = new InstrumentLibraryService(store, context.Session, context.AuditLog, ledger, context.Clock, NullLogger<InstrumentLibraryService>.Instance);
            return new StoreFixture(store, service);
        }

        public void Dispose()
        {
            Service.Dispose();
            Store.Dispose();
        }
    }

    private sealed class RecordingLoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger<T> CreateLogger<T>() => new Recorder<T>(Messages);

        private sealed class Recorder<T>(List<string> messages) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (messages)
                {
                    messages.Add(formatter(state, exception) + " " + exception);
                    if (state is IEnumerable<KeyValuePair<string, object?>> values)
                    {
                        messages.AddRange(values.Select(pair => pair.Key + "=" + pair.Value));
                    }
                }
            }
        }
    }
}
