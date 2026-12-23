using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>
/// Dobles de prueba del asistente. Por defecto el FCA3100 está armado y cada fila devuelve 30 000 / 30 090 pulsos en 120 s;
/// el despachador de UI ejecuta en el acto y los diálogos de confirmación aceptan.
/// </summary>
internal sealed class WizardTestContext : IDisposable
{
    public WizardTestContext(IRowAcquirer? acquirer = null, IFca3100Client? client = null, ICalibrationService? calibration = null, ISessionService? session = null)
    {
        Client = client ?? Substitute.For<IFca3100Client>();
        if (client is null)
        {
            Client.State.Returns(InstrumentConnectionState.Armed);
            Client.Identity.Returns(new InstrumentIdentity("Tektronix", "FCA3100", "SIM00001", "1.30"));
            Client.IsSimulated.Returns(true);
        }

        Acquirer = acquirer ?? DefaultAcquirer();
        Calibration = calibration ?? Substitute.For<ICalibrationService>();
        Session = session ?? Substitute.For<ISessionService>();
        if (session is null)
        {
            Session.Current.Returns(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch));
        }

        Dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());

        // La página abre el borrador con OpenAsync; las pruebas configuran LoadAsync (se evalúa al llamar). Para dar otro
        // resultado a OpenAsync, reconfigurarlo con DraftStore.Configure().OpenAsync(...) (si no, NSubstitute ejecuta esta función).
        DraftStore.OpenAsync(default).ReturnsForAnyArgs(async _ => SeriesDraftOpenResult.FromDraft(await DraftStore.LoadAsync()));
        Dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        IFca3100SettingsStore settingsStore = Substitute.For<IFca3100SettingsStore>();
        settingsStore.LoadAsync(default).ReturnsForAnyArgs(Fca3100Settings.Default);
        var connection = new Fca3100ConnectionViewModel(Client, settingsStore, Dispatcher, NullLogger<Fca3100ConnectionViewModel>.Instance);
        Page = new AcquisitionPageViewModel(
            connection, Client, Acquirer, Calibration, PointAudit, DraftStore, Exporter, Files, Dialogs, Session, Dispatcher, Windows,
            new ExportHeaderSource(Session, Client, Clock), Clock, NullLogger<AcquisitionPageViewModel>.Instance);
    }

    public IFca3100Client Client { get; }

    public IRowAcquirer Acquirer { get; }

    public ICalibrationService Calibration { get; }

    public ISessionService Session { get; }

    public ICalibrationPointAudit PointAudit { get; } = Substitute.For<ICalibrationPointAudit>();

    public ISeriesDraftStore DraftStore { get; } = Substitute.For<ISeriesDraftStore>();

    public ICalibrationExporter Exporter { get; } = Substitute.For<ICalibrationExporter>();

    public IFileDialogService Files { get; } = Substitute.For<IFileDialogService>();

    public IDialogService Dialogs { get; } = Substitute.For<IDialogService>();

    public IUiDispatcher Dispatcher { get; } = Substitute.For<IUiDispatcher>();

    public IWindowService Windows { get; } = Substitute.For<IWindowService>();

    public ManualTimeProvider Clock { get; } = new();

    public AcquisitionPageViewModel Page { get; }

    public static IRowAcquirer DefaultAcquirer()
    {
        IRowAcquirer acquirer = Substitute.For<IRowAcquirer>();
        acquirer.AcquireAsync(default, default, default).ReturnsForAnyArgs(new RowAcquisition(30_000, 30_090, TimeSpan.FromSeconds(120), 250, 250.75));
        return acquirer;
    }

    /// <summary>Configuración válida: volumen–volumen, KF 100/100, T = 120 s y N filas.</summary>
    public void FillValidSettings(int rows = 3, CalibrationMethod method = CalibrationMethod.VolumeVolume)
    {
        Page.Method = method;
        Page.ReferenceKFactorText = "100";
        Page.UnderTestKFactorText = "100,0";
        Page.GateSecondsText = "120";
        Page.RowCountText = rows.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Escribe temperatura y presión válidas en todas las filas y la densidad del patrón de la serie.</summary>
    public void FillManualData()
    {
        Page.ReferenceDensityText = "998,2";
        foreach (SeriesRowViewModel row in Page.Rows)
        {
            row.ReferenceTemperatureText = "20,5";
            row.UnderTestTemperatureText = "20.6";
            row.ReferencePressureText = "250";
            row.UnderTestPressureText = "240";
        }
    }

    public CalibrationWizardViewModel CreateWizard() => new(
        Page,
        new CalibrationCalculator(),
        Library,
        Exporter,
        Files,
        Dialogs,
        new ExportHeaderSource(Session, Client, Clock),
        Dispatcher,
        Clock,
        NullLogger<CalibrationWizardViewModel>.Instance);

    /// <summary>Biblioteca de instrumentos: por defecto, la de la planilla (una copia nueva en cada carga).</summary>
    public IInstrumentLibraryService Library { get; } = LibraryService();

    public static IInstrumentLibraryService LibraryService()
    {
        IInstrumentLibraryService service = Substitute.For<IInstrumentLibraryService>();
        service.LoadAsync(default).ReturnsForAnyArgs(_ => new InstrumentLibraryLoadResult(BibliotecaInstrumentos.PorDefecto(), InstrumentLibraryOrigin.File, []));
        return service;
    }

    public void Dispose() => Page.Dispose();
}
