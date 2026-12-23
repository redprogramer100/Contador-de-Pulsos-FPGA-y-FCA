---
name: wpf-mvvm-patterns
description: "Patrones MVVM para escritorio WPF (y Avalonia) con CommunityToolkit.Mvvm: ViewModels con [ObservableProperty] y [RelayCommand], comandos asíncronos con cancelación, validación, navegación, diálogos, mensajería, hilos de UI y colecciones grandes. Úsala al crear o revisar ViewModels, vistas enlazadas, navegación entre pantallas o al actualizar la UI desde datos en tiempo real (p. ej. valores de PLC)."
---

<!--
  Skill escrita desde cero en español para este equipo de agentes.
  Se apoya en la documentación oficial de CommunityToolkit.Mvvm (MIT, .NET Foundation)
  https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/
  Complementa a los agentes csharp-wpf-developer y csharp-wpf-ui-designer.
-->

# Patrones MVVM en WPF

## Reglas de oro

1. La **vista** solo muestra y enlaza. Code-behind: `InitializeComponent()` y, como mucho, lógica puramente visual (foco, animación).
2. El **ViewModel** no referencia `System.Windows` (ni `MessageBox`, ni `Window`, ni `Dispatcher`). Así se prueba sin UI y se reutiliza en Avalonia.
3. El ViewModel recibe servicios por constructor (`IDialogService`, `INavigationService`, `IPlcClient`).
4. Todo lo que tarda (BD, red, PLC) es `async` y cancelable; la UI nunca se congela.

## ViewModel base con CommunityToolkit.Mvvm

```csharp
/// <summary>Pantalla de lista de clientes con búsqueda.</summary>
public sealed partial class CustomersViewModel : ObservableObject
{
    private readonly ICustomerService _customerService;
    private readonly IDialogService _dialogService;

    public CustomersViewModel(ICustomerService customerService, IDialogService dialogService)
    {
        _customerService = customerService;
        _dialogService = dialogService;
    }

    /// <summary>Texto de búsqueda que escribe el usuario.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private string _searchText = string.Empty;

    /// <summary>Resultados visibles en la lista.</summary>
    public ObservableCollection<CustomerItemViewModel> Customers { get; } = [];

    private bool CanSearch() => SearchText.Length >= 2;

    /// <summary>Busca clientes; se puede cancelar desde la vista con SearchCancelCommand.</summary>
    [RelayCommand(CanExecute = nameof(CanSearch), IncludeCancelCommand = true)]
    private async Task SearchAsync(CancellationToken cancellationToken)
    {
        var results = await _customerService.SearchAsync(SearchText, cancellationToken);
        Customers.Clear();
        foreach (var customer in results)
            Customers.Add(new CustomerItemViewModel(customer));
    }
}
```

- `[RelayCommand]` sobre `SearchAsync` genera `SearchCommand` (`IAsyncRelayCommand`) y, con `IncludeCancelCommand`, `SearchCancelCommand`.
- `SearchCommand.IsRunning` sirve para mostrar un indicador de carga en la vista.
- La clase debe ser `partial`. Los campos `[ObservableProperty]` generan la propiedad en PascalCase.

## Validación

Hereda de `ObservableValidator` y usa DataAnnotations:

```csharp
[ObservableProperty]
[NotifyDataErrorInfo]
[Required(ErrorMessage = "El nombre es obligatorio.")]
[MaxLength(100)]
private string _name = string.Empty;
```

Antes de guardar: `ValidateAllProperties(); if (HasErrors) return;`. La vista muestra errores con `Validation.ErrorTemplate` (lo diseña el agente de interfaz). Los mensajes se escriben para el usuario, no para el programador.

## Diálogos y navegación (sin tocar la vista desde el ViewModel)

```csharp
/// <summary>Muestra mensajes y confirmaciones al usuario.</summary>
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message);
    Task ShowErrorAsync(string title, string message);
}

/// <summary>Cambia la pantalla visible.</summary>
public interface INavigationService
{
    void NavigateTo<TViewModel>() where TViewModel : ObservableObject;
}
```

Navegación por ViewModel: `MainViewModel.CurrentPage` (un `ObservableObject`) + `ContentControl Content="{Binding CurrentPage}"` + `DataTemplate DataType="{x:Type vm:CustomersViewModel}"` en recursos. La implementación de los servicios vive en el proyecto WPF.

## Mensajería entre ViewModels

`WeakReferenceMessenger.Default.Send(new CustomerSavedMessage(id));` y en el receptor `ObservableRecipient` con `IsActive = true` o `Messenger.Register<...>`. Úsala para eventos sueltos (guardado, alarma nueva), no como sustituto de la DI.

## Hilos: datos en tiempo real (PLC, sensores, SignalR)

Los datos llegan en hilos de fondo. Nunca toques `ObservableCollection` desde otro hilo sin control.

- Abstrae el hilo de UI: `IUiDispatcher { void Post(Action action); }` implementado con `Application.Current.Dispatcher.BeginInvoke` en WPF y `Dispatcher.UIThread.Post` en Avalonia.
- **Limita la frecuencia de refresco**: aunque el PLC publique cada 10 ms, la pantalla se actualiza a 4–10 Hz. Agrupa cambios y aplica el último valor por tag con un `DispatcherTimer` o `PeriodicTimer`.
- Las propiedades escalares (`double`, `bool`) se pueden notificar desde otros hilos en WPF, pero las colecciones no: usa el dispatcher o `BindingOperations.EnableCollectionSynchronization`.

## Colecciones grandes

- `VirtualizingStackPanel.IsVirtualizing="True"` y `VirtualizationMode="Recycling"` en listas.
- Para miles de filas de histórico, pagina en la consulta, no en memoria.
- Reemplazar la colección completa (`Customers = new(...)`) evita miles de notificaciones; usa `[ObservableProperty]` para esa propiedad.

## Recursos y limpieza

- ViewModels que se suscriben a eventos o timers implementan `IDisposable` y se desuscriben.
- Usa `CancellationTokenSource` por pantalla y cancélalo al salir.

## Pruebas del ViewModel

```csharp
[Fact]
public async Task SearchCommand_WithResults_FillsCustomers()
{
    var service = Substitute.For<ICustomerService>();
    service.SearchAsync("an", Arg.Any<CancellationToken>()).Returns([new Customer("Ana")]);
    var sut = new CustomersViewModel(service, Substitute.For<IDialogService>()) { SearchText = "an" };

    await sut.SearchCommand.ExecuteAsync(null);

    Assert.Single(sut.Customers);
}
```

## Lista de verificación

- [ ] ¿El ViewModel compila sin referencia a WPF?
- [ ] ¿Comandos asíncronos con `CanExecute`, indicador de carga y cancelación?
- [ ] ¿Validación con mensajes comprensibles?
- [ ] ¿Actualizaciones en tiempo real limitadas en frecuencia y en el hilo correcto?
- [ ] ¿Suscripciones liberadas al cerrar la pantalla?
