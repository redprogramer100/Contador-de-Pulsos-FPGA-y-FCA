using System.ComponentModel;
using System.Windows;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Desktop.ViewModels.Instruments;
using ElectronicaLab.Desktop.Views;
using ElectronicaLab.Desktop.Views.Dialogs;
using Microsoft.Extensions.DependencyInjection;

namespace ElectronicaLab.Desktop.Services;

/// <summary>
/// Navegación entre ventanas. Crea la ventana, le asigna su ViewModel (resuelto por DI) y cierra la anterior.
/// Si el usuario cierra la ventana principal con la X, la aplicación termina.
/// </summary>
public sealed class WindowService : IWindowService
{
    private readonly IServiceProvider _services;
    private readonly IDialogService _dialogService;
    private Window? _mainWindow;

    /// <summary>Crea el servicio.</summary>
    /// <param name="services">Contenedor (para resolver ViewModels transitorios).</param>
    /// <param name="dialogService">Mensajes.</param>
    public WindowService(IServiceProvider services, IDialogService dialogService)
    {
        _services = services;
        _dialogService = dialogService;
    }

    /// <inheritdoc />
    public void ShowFirstRunSetup() => ShowMain(new FirstRunSetupWindow(), Resolve<FirstRunSetupViewModel>());

    /// <inheritdoc />
    public void ShowLogin() => ShowMain(new LoginWindow(), Resolve<LoginViewModel>());

    /// <inheritdoc />
    public void ShowLoading() => ShowMain(new LoadingWindow(), Resolve<LoadingViewModel>());

    /// <inheritdoc />
    public void ShowMeasurementPanel() => ShowMain(new MeasurementPanelWindow(), Resolve<MeasurementPanelViewModel>());

    /// <inheritdoc />
    public void ShowPasswordResetDialog() => ShowDialog(new PasswordResetDialog(), Resolve<PasswordResetViewModel>());

    /// <inheritdoc />
    public bool ShowChangePasswordDialog(bool isMandatory = false)
    {
        ChangePasswordViewModel viewModel = Resolve<ChangePasswordViewModel>();
        viewModel.IsMandatory = isMandatory;
        return ShowDialog(new ChangePasswordDialog(), viewModel);
    }

    /// <inheritdoc />
    public void ShowRecoveryCodes(IReadOnlyList<string> codes)
    {
        RecoveryCodesViewModel viewModel = Resolve<RecoveryCodesViewModel>();
        viewModel.Load(codes);
        var dialog = new RecoveryCodesDialog();
        dialog.Closing += (_, e) => ConfirmRecoveryCodesClosing(viewModel, e);
        ShowDialog(dialog, viewModel);
    }

    /// <inheritdoc />
    public void ShowSmtpSettingsDialog() => ShowDialog(new SmtpSettingsDialog(), Resolve<SmtpSettingsViewModel>());

    /// <inheritdoc />
    public void ShowFca3100ConnectionDialog() => ShowDialog(new Fca3100ConnectionDialog(), Resolve<Fca3100ConnectionViewModel>());

    /// <inheritdoc />
    public void ShowFpgaConnectionDialog(bool isMeasurementInProgress = false)
    {
        FpgaConnectionViewModel viewModel = Resolve<FpgaConnectionViewModel>();
        viewModel.IsMeasurementInProgress = isMeasurementInProgress;
        // Mientras corre «Probar filtro» la propia vista impide cerrar (CanClose, QA6-004).
        ShowDialog(new FpgaConnectionDialog(), viewModel);
    }

    /// <inheritdoc />
    public void ShowInstrumentLibraryDialog()
    {
        InstrumentLibraryViewModel viewModel = Resolve<InstrumentLibraryViewModel>();
        var dialog = new InstrumentLibraryWindow();
        dialog.Closing += (_, e) => e.Cancel = !viewModel.ConfirmClose();
        ShowDialog(dialog, viewModel);
    }

    /// <inheritdoc />
    public ElectronicSignature? ShowSignatureDialog(string meaning, string description, string actionText)
    {
        SignatureViewModel viewModel = Resolve<SignatureViewModel>();
        viewModel.Configure(meaning, description, actionText);
        return ShowDialog(new SignatureDialog(), viewModel) ? viewModel.Signature : null;
    }

    /// <inheritdoc />
    public bool ShowRestoreLibraryBackupDialog() => ShowDialog(new RestoreLibraryBackupDialog(), Resolve<RestoreLibraryBackupViewModel>());

    private T Resolve<T>()
        where T : notnull => _services.GetRequiredService<T>();

    private void ShowMain(Window window, object viewModel)
    {
        window.DataContext = viewModel;
        Window? previous = _mainWindow;
        _mainWindow = window;
        window.Closed += OnMainWindowClosed;
        System.Windows.Application.Current.MainWindow = window;
        window.Show();
        window.Activate();

        if (previous is not null)
        {
            // Se desengancha antes de cerrar: es navegación, no una salida de la app.
            previous.Closed -= OnMainWindowClosed;
            previous.Close();
            DisposeDataContext(previous);
        }
    }

    private bool ShowDialog(Window dialog, object viewModel)
    {
        dialog.DataContext = viewModel;
        // Un diálogo abierto desde otro diálogo (p. ej. la firma desde «Configuración de patrones») queda encima de este.
        Window? active = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && window != dialog);
        Window? owner = active ?? (_mainWindow is { IsVisible: true } ? _mainWindow : null);
        if (owner is not null)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        void OnCloseRequested(object? sender, DialogCloseRequestedEventArgs e)
        {
            // DialogResult cierra la ventana modal y devuelve el valor a ShowDialog.
            dialog.DialogResult = e.Result;
        }

        var closable = viewModel as IDialogViewModel;
        if (closable is not null)
        {
            closable.CloseRequested += OnCloseRequested;
        }

        try
        {
            return dialog.ShowDialog() == true;
        }
        finally
        {
            if (closable is not null)
            {
                closable.CloseRequested -= OnCloseRequested;
            }

            DisposeDataContext(dialog);
        }
    }

    private void ConfirmRecoveryCodesClosing(RecoveryCodesViewModel viewModel, CancelEventArgs e)
    {
        if (!viewModel.HasConfirmedSaved)
        {
            bool close = _dialogService.Confirm(
                "¿Cerrar sin guardar los códigos?",
                "No podrás volver a ver estos códigos. Sin ellos, si olvidas la contraseña y no hay correo, no podrás recuperar el acceso.",
                "Cerrar de todos modos",
                "Volver",
                isDestructive: true);
            e.Cancel = !close;
        }

        if (!e.Cancel)
        {
            viewModel.ClearCopiedCodes();
        }
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Closed -= OnMainWindowClosed;
            DisposeDataContext(window);
        }

        _mainWindow = null;
        System.Windows.Application.Current.Shutdown();
    }

    private static void DisposeDataContext(Window window)
    {
        if (window.DataContext is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
