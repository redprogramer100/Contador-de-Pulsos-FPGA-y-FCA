using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.ViewModels;

/// <summary>Diálogo de firma electrónica: firma correcta, contraseña incorrecta, bloqueo y cancelación.</summary>
public sealed class SignatureViewModelTests
{
    private const string Meaning = "Guardar la biblioteca de instrumentos";

    private readonly IElectronicSignatureService _service = Substitute.For<IElectronicSignatureService>();
    private readonly ISessionService _session = Substitute.For<ISessionService>();
    private readonly UserSession _user = new(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch);
    private readonly SignatureViewModel _sut;
    private bool? _closedWith;

    public SignatureViewModelTests()
    {
        _session.Current.Returns(_user);
        _sut = new SignatureViewModel(_service, _session);
        _sut.Configure(Meaning, "Se guardará 1 cambio.");
        _sut.CloseRequested += (_, e) => _closedWith = e.Result;
    }

    [Theory]
    [InlineData(SignatureViewModel.SaveActionText)]
    [InlineData(SignatureViewModel.RestoreActionText)]
    [InlineData(SignatureViewModel.DeleteActionText)]
    public void Configure_ActionText_IsWhatTheButtonSays(string actionText)
    {
        // Act (QA2-016: el texto del botón lo da quien abre el diálogo, no un DataTrigger sobre Meaning)
        _sut.Configure("Eliminar un instrumento de la biblioteca", "Se quitará «FL PT 01».", actionText);

        // Assert
        Assert.Equal(actionText, _sut.ActionText);
    }

    [Fact]
    public void Configure_WithoutActionText_SaysSignAndSave()
    {
        Assert.Equal("Firmar y guardar", _sut.ActionText);
    }

    [Fact]
    public async Task Sign_CorrectPassword_ClosesWithTheSignatureAndClearsTheField()
    {
        // Arrange
        var signature = new ElectronicSignature(_user.UserId, "ana", DateTimeOffset.UnixEpoch, Meaning, "renovación del certificado");
        _service.SignAsync("contraseña correcta", Meaning, "renovación del certificado", Arg.Any<CancellationToken>())
            .Returns(new ElectronicSignatureResult(ElectronicSignatureStatus.Accepted, signature, null));
        var password = new FakeSecretInput("contraseña correcta");
        _sut.Reason = "renovación del certificado";

        // Act
        await _sut.SignCommand.ExecuteAsync(FakeSecretInput.Many(password));

        // Assert
        Assert.True(_closedWith);
        Assert.Same(signature, _sut.Signature);
        Assert.True(password.WasCleared);
        Assert.Equal("ana", _sut.UserName);
    }

    [Fact]
    public async Task Sign_WrongPassword_StaysOpenWithTheErrorAndClearsTheField()
    {
        // Arrange
        _service.SignAsync(default!, default!, default).ReturnsForAnyArgs(
            new ElectronicSignatureResult(ElectronicSignatureStatus.WrongPassword, null, ElectronicSignatureService.WrongPasswordMessage));
        var password = new FakeSecretInput("incorrecta");

        // Act
        await _sut.SignCommand.ExecuteAsync(FakeSecretInput.Many(password));

        // Assert
        Assert.Null(_closedWith);
        Assert.Null(_sut.Signature);
        Assert.Equal(ElectronicSignatureService.WrongPasswordMessage, _sut.ErrorMessage);
        Assert.True(password.WasCleared);
        Assert.True(_sut.SignCommand.CanExecute(FakeSecretInput.Many(new FakeSecretInput("otra"))));
    }

    [Theory]
    [InlineData(ElectronicSignatureStatus.LockedOut)]
    [InlineData(ElectronicSignatureStatus.SessionEnded)]
    public async Task Sign_LockedOutOrSessionEnded_DisablesSigningAndOnlyAllowsCancel(ElectronicSignatureStatus status)
    {
        // Arrange
        _service.SignAsync(default!, default!, default).ReturnsForAnyArgs(new ElectronicSignatureResult(status, null, "Bloqueada."));

        // Act
        await _sut.SignCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("x")));

        // Assert
        Assert.True(_sut.IsLockedOut);
        Assert.False(_sut.SignCommand.CanExecute(FakeSecretInput.Many(new FakeSecretInput("x"))));
        Assert.Equal("Bloqueada.", _sut.ErrorMessage);
        Assert.Null(_closedWith);
        _sut.CancelCommand.Execute(null);
        Assert.False(_closedWith);
    }

    [Fact]
    public async Task Cancel_ClosesWithoutSignatureAndWithoutCheckingThePassword()
    {
        _sut.CancelCommand.Execute(null);

        Assert.False(_closedWith);
        Assert.Null(_sut.Signature);
        await _service.DidNotReceiveWithAnyArgs().SignAsync(default!, default!, default);
    }

    [Fact]
    public void Reason_ShowsItsLengthAgainstTheMaximum()
    {
        _sut.Reason = "renovación";

        Assert.Equal($"10/{ElectronicSignatureRules.MaxReasonLength}", _sut.ReasonLengthText);
        Assert.False(_sut.IsReasonTooLong);
    }
}
