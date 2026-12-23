using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Tests.Wizard;

namespace ElectronicaLab.Tests.Qa;

/// <summary>QA iteración 1: cálculos de fila con valores extremos y edición de factores K con la cultura es-BO (en el asistente).</summary>
[Trait("Category", "QA")]
public sealed class MeasurementEdgeCaseTests
{
    /// <summary>
    /// Simula la vista: TextBox con Language es-BO (como en App.ConfigureCulture) enlazado al KF del patrón del asistente.
    /// El KF se enlaza como texto: la cultura de WPF no lo reinterpreta y la app acepta coma o punto (QA-002).
    /// </summary>
    private static double? TypeIntoReferenceKFactorBox(string typed)
    {
        double? result = null;
        QaSessions.RunOnSta(() =>
        {
            using var context = new WizardTestContext();
            var box = new TextBox { Language = XmlLanguage.GetLanguage("es-BO"), DataContext = context.Page };
            box.SetBinding(TextBox.TextProperty, new Binding(nameof(AcquisitionPageViewModel.ReferenceKFactorText)) { UpdateSourceTrigger = UpdateSourceTrigger.Explicit });
            box.Text = typed;
            box.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            result = DecimalText.ParseOrNull(context.Page.ReferenceKFactorText);
        });
        return result;
    }

    [Fact]
    public void KFactorBox_EsBoDecimalComma_UpdatesViewModel()
    {
        // Act
        double? value = TypeIntoReferenceKFactorBox("100,5");

        // Assert
        Assert.Equal(100.5, value);
    }

    [Fact]
    public void KFactorBox_EsBoDecimalPoint_IsNotSilentlyReadAsThousands()
    {
        // Act
        double? value = TypeIntoReferenceKFactorBox("100.5");

        // Assert: nunca 1005
        Assert.Equal(100.5, value);
    }

    [Fact]
    public void RowCalculator_MaximumPulsesAndTinyK_StayFinite()
    {
        // Act
        RowComputation row = RowCalculator.Compute(long.MaxValue, long.MaxValue, 0.5, 0.000001, 0.000001);

        // Assert
        Assert.True(double.IsFinite(row.ReferenceQuantity));
        Assert.True(double.IsFinite(row.UnderTestFlowLitersPerMinute));
    }
}
