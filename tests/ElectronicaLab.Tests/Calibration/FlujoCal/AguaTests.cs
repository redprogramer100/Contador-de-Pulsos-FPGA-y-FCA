using ElectronicaLab.Calibration.Calculo;

namespace ElectronicaLab.Tests.Calibration.FlujoCal;

public class AguaTests
{
    [Fact]
    public void Densidad_a_20_grados_y_presion_normal_coincide_con_Tanaka()
    {
        // Valor de referencia de la tabla de Tanaka para agua saturada de aire
        // a 20 °C y 101325 Pa: 998.2071 kg/m³ aproximadamente.
        double rho = Agua.Densidad(20.0, 1013.25);
        Assert.InRange(rho, 998.15, 998.25);
    }

    [Fact]
    public void Densidad_maxima_cerca_de_4_grados()
    {
        double r4 = Agua.Densidad(3.98, 1013.25);
        double r0 = Agua.Densidad(0.0, 1013.25);
        double r10 = Agua.Densidad(10.0, 1013.25);

        Assert.True(r4 > r0);
        Assert.True(r4 > r10);
    }

    [Fact]
    public void Densidad_disminuye_con_la_temperatura_por_encima_de_4_grados()
    {
        double anterior = double.MaxValue;
        for (double t = 5; t <= 40; t += 5)
        {
            double rho = Agua.Densidad(t, 1013.25);
            Assert.True(rho < anterior, $"La densidad no decrece en t = {t} °C.");
            anterior = rho;
        }
    }

    [Fact]
    public void Presion_atmosferica_reducida_baja_ligeramente_la_densidad()
    {
        double nivelMar = Agua.Densidad(20.0, 1013.25);
        double laPaz = Agua.Densidad(20.0, 654.0);

        Assert.True(laPaz < nivelMar);
        // El efecto es del orden de 1.6e-5 relativo.
        double relativo = (nivelMar - laPaz) / nivelMar;
        Assert.InRange(relativo, 1e-5, 3e-5);
    }

    [Fact]
    public void Factor_de_compresibilidad_tiene_el_orden_esperado()
    {
        double f = Agua.FactorCompresibilidad(20.0);
        Assert.InRange(f, 4.0e-10, 4.6e-10);
    }

    [Fact]
    public void Correccion_por_aire_disuelto_es_negativa_a_baja_temperatura()
    {
        Assert.True(Agua.CorreccionAireDisuelto(0.0) < 0);
        Assert.True(Agua.CorreccionAireDisuelto(50.0) > 0);
    }

    [Fact]
    public void Cpl_es_mayor_que_uno_para_presion_positiva()
    {
        double cpl = Agua.Cpl(200_000, 20.0);
        Assert.True(cpl > 1.0);
        Assert.InRange(cpl, 1.00005, 1.0002);
    }

    [Fact]
    public void Ctl_vale_uno_a_la_temperatura_de_referencia()
    {
        double rho = Agua.Densidad(20.0, 1013.25);
        Assert.Equal(1.0, Agua.Ctl(rho, rho), 12);
    }

    [Fact]
    public void Forma_R9_difiere_de_la_forma_S34_solo_fuera_de_la_presion_normal()
    {
        // A presión normal ambas formas coinciden porque el término de presión se anula.
        double a = Agua.Densidad(20.0, 1013.25);
        double b = Agua.DensidadFormaR9(20.0, 1013.25);
        Assert.Equal(a, b, 9);

        // A 654 hPa aparece la discrepancia descrita en el informe, del orden de 0.016 kg/m³.
        double c = Agua.Densidad(20.0, 654.0);
        double d = Agua.DensidadFormaR9(20.0, 654.0);
        Assert.InRange(Math.Abs(c - d), 0.005, 0.05);
    }
}
