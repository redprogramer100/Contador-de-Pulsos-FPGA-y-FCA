using ElectronicaLab.Calibration.Calculo;
using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Tests.Calibration.FlujoCal;

public class ModeloMFTests
{
    private static ParametrosModelo Parametros(bool masaVolumen = false) => new()
    {
        FactorKPatron = 1000,
        FactorKIbp = 1000,
        DensidadReferencia = Agua.Densidad(20.0, 1013.25),
        AplicarFactorDensidad = masaVolumen
    };

    private static VectorEntrada Simetrico() => new()
    {
        PulsosPatron = 100_000,
        PulsosIbp = 100_000,
        FactorMedidorPatron = 1.0,
        DensidadPatronLectura = 1000.0,
        TempPatronLectura = 20.0,
        TempIbpLectura = 20.0,
        PresionAtmLectura = 1013.25,
        PresionPatronLectura = 200_000,
        PresionIbpLectura = 200_000
    };

    [Fact]
    public void Condiciones_identicas_dan_factor_unitario()
    {
        double mf = ModeloMF.Evaluar(Simetrico(), Parametros());
        Assert.Equal(1.0, mf, 12);
    }

    [Fact]
    public void Mas_pulsos_en_el_patron_aumenta_el_factor()
    {
        var v = Simetrico();
        v.PulsosPatron *= 1.01;
        double mf = ModeloMF.Evaluar(v, Parametros());
        Assert.Equal(1.01, mf, 6);
    }

    [Fact]
    public void El_factor_del_patron_se_traslada_proporcionalmente()
    {
        var v = Simetrico();
        v.FactorMedidorPatron = 0.999;
        double mf = ModeloMF.Evaluar(v, Parametros());
        Assert.Equal(0.999, mf, 9);
    }

    [Fact]
    public void La_repetibilidad_se_suma_al_resultado()
    {
        var v = Simetrico();
        v.Repetibilidad = 0.0005;
        double mf = ModeloMF.Evaluar(v, Parametros());
        Assert.Equal(1.0005, mf, 9);
    }

    [Fact]
    public void La_densidad_de_referencia_se_cancela_en_el_cociente()
    {
        var v = Simetrico();
        v.TempPatronLectura = 22.0;
        v.TempIbpLectura = 18.0;

        var p1 = Parametros();
        var p2 = new ParametrosModelo
        {
            FactorKPatron = p1.FactorKPatron,
            FactorKIbp = p1.FactorKIbp,
            DensidadReferencia = p1.DensidadReferencia * 1.05, // valor deliberadamente distinto
            AplicarFactorDensidad = false
        };

        Assert.Equal(ModeloMF.Evaluar(v, p1), ModeloMF.Evaluar(v, p2), 12);
    }

    [Fact]
    public void El_aporte_de_la_ecuacion_de_Tanaka_casi_se_cancela()
    {
        var v = Simetrico();
        double baseMf = ModeloMF.Evaluar(v, Parametros());

        v.DensidadEcuacion = 0.00045;
        double conAporte = ModeloMF.Evaluar(v, Parametros());

        // Al sumarse a ambas ramas del cociente el efecto es despreciable.
        Assert.InRange(Math.Abs(conAporte - baseMf), 0, 1e-9);
    }

    [Fact]
    public void En_masa_volumen_interviene_el_factor_mil_sobre_la_densidad()
    {
        var v = Simetrico();
        v.DensidadPatronLectura = 998.2;

        double mf = ModeloMF.Evaluar(v, Parametros(masaVolumen: true));
        Assert.Equal(1000.0 / 998.2, mf, 6);
    }

    [Fact]
    public void Temperaturas_distintas_producen_correccion_por_CTL()
    {
        var v = Simetrico();
        v.TempPatronLectura = 25.0;   // agua más caliente y menos densa en el patrón
        v.TempIbpLectura = 20.0;

        double mf = ModeloMF.Evaluar(v, Parametros());
        Assert.True(mf < 1.0);
    }
}

public class PatronFlujoTests
{
    [Fact]
    public void El_polinomio_se_evalua_con_el_esquema_de_Horner()
    {
        var patron = new PatronFlujo { Coeficientes = new[] { 1.0, 2.0, 3.0, 4.0 } };
        // 1 + 2·2 + 3·4 + 4·8 = 1 + 4 + 12 + 32 = 49
        Assert.Equal(49.0, patron.FactorMedidor(2.0), 12);
    }

    [Fact]
    public void El_patron_Coriolis_devuelve_un_factor_cercano_a_uno()
    {
        var b = global::ElectronicaLab.Calibration.Persistencia.BibliotecaInstrumentos.PorDefecto();
        var patron = b.BuscarPatron("FL PR 03");

        Assert.NotNull(patron);
        double mf = patron!.FactorMedidor(1000);
        Assert.InRange(mf, 0.995, 1.005);
    }

    [Fact]
    public void El_certificado_del_patron_Coriolis_esta_vencido_en_2026()
    {
        var b = global::ElectronicaLab.Calibration.Persistencia.BibliotecaInstrumentos.PorDefecto();
        var patron = b.BuscarPatron("FL PR 03")!;

        Assert.Equal(new DateTime(2026, 7, 4), patron.ProximaCalibracion);
        Assert.False(patron.EstaVigente(new DateTime(2026, 7, 29)));
        Assert.True(patron.EstaVigente(new DateTime(2026, 6, 1)));
    }
}

public class InterpolacionTests
{
    private static InstrumentoAuxiliar Sensor() => new()
    {
        Codigo = "T",
        Resolucion = 0.01,
        Puntos =
        {
            new(10.0, 0.10, 0.04),
            new(20.0, 0.00, 0.04),
            new(30.0, -0.20, 0.06)
        }
    };

    [Fact]
    public void Interpola_linealmente_entre_dos_puntos()
    {
        // A mitad de camino entre 20 (0.00) y 30 (−0.20) debe dar −0.10.
        Assert.Equal(-0.10, Sensor().CorreccionInterpolada(25.0), 12);
    }

    [Fact]
    public void Devuelve_el_valor_exacto_en_un_punto_del_certificado()
    {
        Assert.Equal(0.00, Sensor().CorreccionInterpolada(20.0), 12);
    }

    [Fact]
    public void Extrapola_con_el_segmento_extremo_cuando_se_permite()
    {
        // Por encima de 30 continúa la pendiente del último tramo.
        double v = Sensor().CorreccionInterpolada(35.0, extrapolar: true);
        Assert.Equal(-0.30, v, 12);
    }

    [Fact]
    public void Sin_extrapolar_devuelve_NaN_fuera_de_rango()
    {
        Assert.True(double.IsNaN(Sensor().CorreccionInterpolada(35.0, extrapolar: false)));
        Assert.True(double.IsNaN(Sensor().CorreccionInterpolada(5.0, extrapolar: false)));
    }

    [Fact]
    public void La_recta_de_correccion_reproduce_los_valores_del_termohigrometro()
    {
        var b = global::ElectronicaLab.Calibration.Persistencia.BibliotecaInstrumentos.PorDefecto();
        var recta = b.Auxiliar("GV EA 08 T").RectaCorreccionMedicion();

        // Coeficientes que figuran en 'Calibration Certificate'!B172 y C172.
        Assert.Equal(1.0232586758552793, recta.Pendiente, 10);
        Assert.Equal(-0.5264172614652516, recta.Interseccion, 10);
    }

    [Fact]
    public void La_recta_de_presion_atmosferica_reproduce_la_planilla()
    {
        var b = global::ElectronicaLab.Calibration.Persistencia.BibliotecaInstrumentos.PorDefecto();
        var recta = b.Auxiliar("GV EA 08 P").RectaCorreccionMedicion();

        Assert.Equal(0.9988634321541133, recta.Pendiente, 10);
        Assert.Equal(0.19865043546587913, recta.Interseccion, 10);
    }

    [Fact]
    public void La_recta_de_humedad_reproduce_la_planilla()
    {
        var b = global::ElectronicaLab.Calibration.Persistencia.BibliotecaInstrumentos.PorDefecto();
        var recta = b.Auxiliar("GV EA 08 HR").RectaCorreccionMedicion();

        Assert.Equal(1.0178284172368548, recta.Pendiente, 10);
        Assert.Equal(-4.28307634713893, recta.Interseccion, 10);
    }
}
