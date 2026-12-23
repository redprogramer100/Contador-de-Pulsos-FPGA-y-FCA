namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Datos de la petición de cierre de un diálogo.</summary>
/// <param name="Result">Resultado del diálogo (<c>true</c> = aceptado).</param>
public sealed class DialogCloseRequestedEventArgs(bool? Result) : EventArgs
{
    /// <summary>Resultado del diálogo.</summary>
    public bool? Result { get; } = Result;
}

/// <summary>ViewModel de un diálogo modal que pide cerrarse sin conocer la ventana (la cierra <c>WindowService</c>).</summary>
public interface IDialogViewModel
{
    /// <summary>Se dispara cuando el ViewModel quiere cerrar su diálogo.</summary>
    event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;
}
