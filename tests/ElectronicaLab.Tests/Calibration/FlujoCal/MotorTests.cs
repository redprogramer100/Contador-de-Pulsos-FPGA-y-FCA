using ElectronicaLab.Calibration.Calculo;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Tests.Calibration.FlujoCal;

public class PresupuestoTests
{
    private static (VectorEntrada, ParametrosModelo, DatosIncertidumbre) Escenario(bool masaVolumen)
    {
        var v = new VectorEntrada
        {
            PulsosPatron = 100_000,
            PulsosIbp = 100_000,
            FactorMedidorPatron = 1.0,
            DensidadPatronLectura = masaVolumen ? 998.2 : 1.0,
            TempPatronLectura = 20.0,
            TempIbpLectura = 20.0,
            PresionAtmLectura = 654.0,
            PresionPatronLectura = 200_000,
            PresionIbpLectura = 200_000
        };

        var p = new ParametrosModelo
        {
            FactorKPatron = 1000,
            FactorKIbp = masaVolumen ? 1000 * 1000.0 / 998.2 : 1000,
            DensidadReferencia = Agua.Densidad(20.0, 654.0),
            AplicarFactorDensidad = masaVolumen
        };

        var d = new DatosIncertidumbre
        {
            IncertidumbreMFPatron = 0.0003197248,
            IncertidumbreTempPatron = 0.04,
            IncertidumbreTempIbp = 0.04,
            IncertidumbrePresionPatron = 57.7,
            IncertidumbrePresionIbp = 57.7,
            IncertidumbrePresionAtm = 0.1,
            DesviacionRepetibilidad = 0.0002,
            NumeroRepeticiones = 5
        };

        return (v, p, d);
    }

    [Fact]
    public void El_modo_correcto_incluye_todas_las_fuentes()
    {
        var (v, p, d) = Escenario(masaVolumen: true);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo { ModoExcel = false });

        Assert.Equal(23, pres.Fuentes.Count);
        Assert.All(pres.Fuentes, f => Assert.True(f.IncluidaEnSuma));
    }

    [Fact]
    public void El_modo_Excel_omite_cuatro_fuentes_en_masa_volumen()
    {
        var (v, p, d) = Escenario(masaVolumen: true);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo { ModoExcel = true });

        Assert.Equal(23, pres.Fuentes.Count);
        Assert.Equal(4, pres.Fuentes.Count(f => !f.IncluidaEnSuma));

        var omitidas = pres.Fuentes.Where(f => !f.IncluidaEnSuma).Select(f => f.Nombre).ToList();
        Assert.Contains("NPp", omitidas);
        Assert.Contains("rho_p lectura", omitidas);
        Assert.Contains("C_rho_p calibración", omitidas);
        Assert.Contains("C_rho_p gradiente", omitidas);
    }

    [Fact]
    public void El_presupuesto_volumetrico_tiene_veinte_fuentes()
    {
        var (v, p, d) = Escenario(masaVolumen: false);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo());

        Assert.Equal(20, pres.Fuentes.Count);
        Assert.DoesNotContain(pres.Fuentes, f => f.Nombre.Contains("rho_p"));
    }

    [Fact]
    public void El_modo_Excel_omite_solo_NPp_en_el_volumetrico()
    {
        var (v, p, d) = Escenario(masaVolumen: false);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo { ModoExcel = true });

        Assert.Single(pres.Fuentes, f => !f.IncluidaEnSuma);
        Assert.Equal("NPp", pres.Fuentes.First(f => !f.IncluidaEnSuma).Nombre);
    }

    [Fact]
    public void El_modo_Excel_subestima_la_repetibilidad_del_volumetrico()
    {
        var (v, p, d) = Escenario(masaVolumen: false);

        var correcto = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo { ModoExcel = false });
        var excel = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo { ModoExcel = true });

        var uCorrecta = correcto.Fuentes.First(f => f.Nombre == "CFMrep").IncertidumbreTipica;
        var uExcel = excel.Fuentes.First(f => f.Nombre == "CFMrep").IncertidumbreTipica;

        // s/raiz(5) frente a s/raiz(12): la relación es raiz(12/5) = 1.549
        Assert.Equal(Math.Sqrt(12.0 / 5.0), uCorrecta / uExcel, 9);
    }

    [Fact]
    public void Los_divisores_corresponden_a_la_distribucion_declarada()
    {
        var (v, p, d) = Escenario(masaVolumen: true);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo());

        var uniforme = pres.Fuentes.First(f => f.Nombre == "tp lectura");
        Assert.Equal(uniforme.IncertidumbreOriginal / Math.Sqrt(12), uniforme.IncertidumbreTipica, 12);

        var normal = pres.Fuentes.First(f => f.Nombre == "MFp");
        Assert.Equal(normal.IncertidumbreOriginal / 2.0, normal.IncertidumbreTipica, 12);

        var tanaka = pres.Fuentes.First(f => f.Nombre == "rho ecuación");
        Assert.Equal(tanaka.IncertidumbreOriginal, tanaka.IncertidumbreTipica, 12);
    }

    [Fact]
    public void El_coeficiente_de_sensibilidad_de_la_repetibilidad_vale_uno()
    {
        var (v, p, d) = Escenario(masaVolumen: true);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo());

        var rep = pres.Fuentes.First(f => f.Nombre == "CFMrep");
        Assert.Equal(1.0, rep.Ci, 6);
    }

    [Fact]
    public void Los_aportes_porcentuales_suman_cien()
    {
        var (v, p, d) = Escenario(masaVolumen: true);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo());

        double suma = pres.Fuentes.Where(f => f.IncluidaEnSuma).Sum(f => f.AportePorcentual);
        Assert.Equal(100.0, suma, 6);
    }

    [Fact]
    public void El_piso_se_aplica_cuando_la_incertidumbre_es_menor()
    {
        var (v, p, d) = Escenario(masaVolumen: false);
        d.DesviacionRepetibilidad = 0;   // sin dispersión, la incertidumbre queda muy baja

        var pres = ConstructorPresupuesto.Construir(v, p, d,
            new OpcionesCalculo { AplicarPiso = true, PisoVolumetricoPct = 0.08 });

        if (pres.IncertidumbreRelativa < 0.08)
        {
            Assert.True(pres.PisoAplicado);
            Assert.Equal(0.08, pres.IncertidumbreReportada, 12);
        }
    }

    [Fact]
    public void Sin_piso_se_informa_la_incertidumbre_calculada()
    {
        var (v, p, d) = Escenario(masaVolumen: false);
        var pres = ConstructorPresupuesto.Construir(v, p, d,
            new OpcionesCalculo { AplicarPiso = false });

        Assert.False(pres.PisoAplicado);
        Assert.Equal(pres.IncertidumbreRelativa, pres.IncertidumbreReportada, 12);
    }

    [Fact]
    public void La_incertidumbre_expandida_es_k_veces_la_combinada()
    {
        var (v, p, d) = Escenario(masaVolumen: true);
        var pres = ConstructorPresupuesto.Construir(v, p, d, new OpcionesCalculo { FactorCobertura = 2 });

        Assert.Equal(pres.IncertidumbreCombinada * 2.0, pres.IncertidumbreExpandida, 12);
    }
}

public class MotorCalculoTests
{
    private static Servicio ServicioSintetico(ConfiguracionEnsayo config, int repeticiones = 5)
    {
        var s = new Servicio
        {
            Configuracion = config,
            Magnitud = MagnitudIbp.VolumenKFv,
            CodigoPatron = "FL PR 03",
            FactorKPatron = 1000,
            FactorKIbp = 1000,
            TemperaturaReferencia = 20.0,
            DensidadPatron = 998.2
        };
        s.Datos.FechaCalibracion = new DateTime(2026, 6, 1);

        var punto = new PuntoCaudal { Etiqueta = "Qn1" };
        punto.AmbienteInicial = new CondicionAmbiental { Temperatura = 19.0, Humedad = 50, Presion = 654.2 };
        punto.AmbienteFinal = new CondicionAmbiental { Temperatura = 19.2, Humedad = 49, Presion = 653.4 };

        var rnd = new Random(1234);
        for (int i = 0; i < repeticiones; i++)
        {
            punto.Repeticiones.Add(new Repeticion
            {
                CaudalNominal = 1000,
                PulsosPatron = 100_000 + rnd.NextDouble() * 20 - 10,
                TemperaturaPatron = 20.0,
                PresionPatronKpa = 200,
                PulsosIbp = 100_000,
                TemperaturaIbp = 20.0,
                PresionIbpKpa = 200,
                TiempoSegundos = 120
            });
        }
        s.Puntos.Add(punto);
        return s;
    }

    [Fact]
    public void Calcula_un_punto_completo_sin_avisos_de_datos()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);

        var r = new MotorCalculo().Calcular(s, ins);

        Assert.Single(r.Puntos);
        var p = r.Puntos[0];
        Assert.True(p.EsValido);
        Assert.Equal(5, p.NumeroRepeticiones);
        Assert.InRange(p.FactorMedidor, 0.99, 1.01);
    }

    [Fact]
    public void El_error_es_coherente_con_el_factor_del_medidor()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);

        var p = new MotorCalculo().Calcular(s, ins).Puntos[0];

        Assert.Equal((1.0 - p.FactorMedidor) * 100.0, p.ErrorPorcentual, 9);
        Assert.Equal(s.FactorKIbp / p.FactorMedidor, p.FactorK, 9);
    }

    [Fact]
    public void El_caudal_se_deriva_de_los_pulsos_y_el_tiempo()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);

        var p = new MotorCalculo().Calcular(s, ins).Puntos[0];

        // 100000 pulsos / 1000 (pulsos/L) = 100 L en 120 s = 50 L/min
        Assert.Equal(50.0, p.Caudal, 6);
    }

    [Fact]
    public void Un_punto_sin_datos_se_marca_invalido()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        s.Puntos.Add(new PuntoCaudal { Etiqueta = "Qn2", Repeticiones = { new Repeticion() } });

        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);
        var r = new MotorCalculo().Calcular(s, ins);

        Assert.False(r.Puntos[1].EsValido);
        Assert.NotEmpty(r.Puntos[1].Avisos);
    }

    [Fact]
    public void Avisa_cuando_el_patron_tiene_certificado_vencido()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        s.Datos.FechaCalibracion = new DateTime(2026, 7, 29);

        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion("FL PR 03");
        var r = new MotorCalculo().Calcular(s, ins);

        Assert.Contains(r.Avisos, a => a.Contains("vencido"));
    }

    [Fact]
    public void Las_condiciones_ambientales_se_corrigen_con_la_recta_del_certificado()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);

        var r = new MotorCalculo().Calcular(s, ins);

        // 19.0 y 19.2 corregidas con m = 1.02326 y b = −0.52642, luego promediadas.
        double esperado = ((19.0 * 1.0232586758552793 - 0.5264172614652516)
                         + (19.2 * 1.0232586758552793 - 0.5264172614652516)) / 2.0;
        Assert.Equal(esperado, r.TemperaturaAmbiente, 9);
    }

    [Fact]
    public void El_modo_Excel_da_una_incertidumbre_distinta_de_la_correcta()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.MasaVolumen);
        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);

        var correcto = new MotorCalculo(new OpcionesCalculo { ModoExcel = false, AplicarPiso = false })
            .Calcular(s, ins).Puntos[0];
        var excel = new MotorCalculo(new OpcionesCalculo { ModoExcel = true, AplicarPiso = false })
            .Calcular(s, ins).Puntos[0];

        // El modo correcto suma más fuentes, de modo que nunca puede ser menor.
        Assert.True(correcto.Presupuesto.IncertidumbreCombinada
                 >= excel.Presupuesto.IncertidumbreCombinada);

        // El factor del medidor no cambia: los defectos afectan sólo al presupuesto.
        Assert.Equal(correcto.FactorMedidor, excel.FactorMedidor, 9);
    }

    [Fact]
    public void La_presion_en_bar_multiplica_por_cien_la_presion_de_linea()
    {
        var s = ServicioSintetico(ConfiguracionEnsayo.VolumenVolumen);
        var ins = BibliotecaInstrumentos.PorDefecto().Instrumentacion(s.CodigoPatron);

        var kpa = new MotorCalculo(new OpcionesCalculo { PresionLineaEnBar = false })
            .Calcular(s, ins).Puntos[0];
        var bar = new MotorCalculo(new OpcionesCalculo { PresionLineaEnBar = true })
            .Calcular(s, ins).Puntos[0];

        Assert.Equal(kpa.PresionPatron * 100.0, bar.PresionPatron, 6);
    }
}

public class PersistenciaTests
{
    [Fact]
    public void Un_servicio_sobrevive_al_viaje_de_ida_y_vuelta_en_JSON()
    {
        var s = Servicio.Nuevo(2, 3);
        s.Datos.Empresa = "Empresa de prueba";
        s.Configuracion = ConfiguracionEnsayo.MasaMasa;
        s.FactorKIbp = 1234.5;
        s.Puntos[0].Repeticiones[0].PulsosPatron = 99_999;

        var ruta = Path.Combine(Path.GetTempPath(), $"flujocal_{Guid.NewGuid():N}.json");
        try
        {
            RepositorioServicio.Guardar(s, ruta);
            var leido = RepositorioServicio.Cargar(ruta);

            Assert.Equal("Empresa de prueba", leido.Datos.Empresa);
            Assert.Equal(ConfiguracionEnsayo.MasaMasa, leido.Configuracion);
            Assert.Equal(1234.5, leido.FactorKIbp);
            Assert.Equal(2, leido.Puntos.Count);
            Assert.Equal(99_999, leido.Puntos[0].Repeticiones[0].PulsosPatron);
        }
        finally
        {
            if (File.Exists(ruta)) File.Delete(ruta);
        }
    }

    [Fact]
    public void La_biblioteca_por_defecto_trae_los_patrones_de_la_planilla()
    {
        var b = BibliotecaInstrumentos.PorDefecto();

        Assert.NotEmpty(b.Patrones);
        Assert.NotNull(b.BuscarPatron("FL PR 03"));
        Assert.Equal(7, b.Auxiliares.Count);
    }

    [Fact]
    public void La_biblioteca_sobrevive_al_viaje_de_ida_y_vuelta_en_JSON()
    {
        var b = BibliotecaInstrumentos.PorDefecto();
        var ruta = Path.Combine(Path.GetTempPath(), $"flujocal_lib_{Guid.NewGuid():N}.json");
        try
        {
            b.Guardar(ruta);
            var leida = BibliotecaInstrumentos.Cargar(ruta);

            Assert.Equal(b.Patrones.Count, leida.Patrones.Count);
            Assert.Equal(b.Auxiliar("FL EA 01").Puntos.Count, leida.Auxiliar("FL EA 01").Puntos.Count);
        }
        finally
        {
            if (File.Exists(ruta)) File.Delete(ruta);
        }
    }
}
