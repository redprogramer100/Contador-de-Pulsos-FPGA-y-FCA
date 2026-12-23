using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Editor con tabla de puntos del certificado: comandos «Agregar punto», «Duplicar punto» y «Eliminar punto» y aviso de
/// cambios cuando se edita cualquier fila.
/// </summary>
/// <typeparam name="TPoint">Tipo de fila.</typeparam>
public abstract partial class CertificateEditorViewModel<TPoint> : InstrumentEditorViewModel
    where TPoint : CertificatePointViewModel
{
    /// <summary>Punto seleccionado en la tabla.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DuplicatePointCommand), nameof(DeletePointCommand))]
    private TPoint? _selectedPoint;

    /// <summary>Crea el editor.</summary>
    /// <param name="originalCode">Código guardado (vacío si es nuevo).</param>
    /// <param name="isNew"><c>true</c> si es nuevo.</param>
    /// <param name="timeProvider">Fecha de hoy.</param>
    protected CertificateEditorViewModel(string originalCode, bool isNew, TimeProvider timeProvider)
        : base(originalCode, isNew, timeProvider)
    {
        Points.CollectionChanged += OnPointsCollectionChanged;
    }

    /// <summary>Puntos del certificado (en el orden en que se escriben; al guardar se ordenan).</summary>
    public ObservableCollection<TPoint> Points { get; } = [];

    /// <summary>Resumen «8 puntos».</summary>
    public string PointsSummary => Points.Count == 1 ? "1 punto" : string.Create(CultureInfo.CurrentCulture, $"{Points.Count} puntos");

    /// <summary>Crea una fila vacía.</summary>
    /// <returns>Fila.</returns>
    protected abstract TPoint CreatePoint();

    /// <summary>Copia una fila.</summary>
    /// <param name="point">Fila.</param>
    /// <returns>Copia.</returns>
    protected abstract TPoint ClonePoint(TPoint point);

    /// <summary>Se llama cuando cambia cualquier punto (para recalcular datos derivados).</summary>
    protected virtual void OnPointsChanged()
    {
    }

    /// <summary>Problemas de lectura de todas las filas.</summary>
    /// <param name="problems">Lista donde se añaden.</param>
    protected void AddPointProblems(List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        for (int index = 0; index < Points.Count; index++)
        {
            problems.AddRange(Points[index].Describe(string.Create(CultureInfo.CurrentCulture, $"Punto {index + 1}")));
        }
    }

    [RelayCommand]
    private void AddPoint()
    {
        TPoint point = CreatePoint();
        Points.Add(point);
        SelectedPoint = point;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedPoint))]
    private void DuplicatePoint()
    {
        if (SelectedPoint is not { } selected)
        {
            return;
        }

        TPoint copy = ClonePoint(selected);
        Points.Insert(Points.IndexOf(selected) + 1, copy);
        SelectedPoint = copy;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedPoint))]
    private void DeletePoint()
    {
        if (SelectedPoint is not { } selected)
        {
            return;
        }

        int index = Points.IndexOf(selected);
        Points.Remove(selected);
        SelectedPoint = Points.Count == 0 ? null : Points[Math.Min(index, Points.Count - 1)];
    }

    private bool HasSelectedPoint() => SelectedPoint is not null;

    private void OnPointsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (TPoint point in e.OldItems?.OfType<TPoint>() ?? [])
        {
            point.PropertyChanged -= OnPointPropertyChanged;
        }

        foreach (TPoint point in e.NewItems?.OfType<TPoint>() ?? [])
        {
            point.PropertyChanged += OnPointPropertyChanged;
        }

        OnPropertyChanged(nameof(PointsSummary));
        MarkDirty();
        OnPointsChanged();
    }

    private void OnPointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MarkDirty();
        OnPointsChanged();
    }
}
