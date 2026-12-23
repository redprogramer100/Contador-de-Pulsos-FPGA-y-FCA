using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Calibration.Calculo;

/// <summary>
/// Conjunto de instrumentos que participan en la calibración.
/// </summary>
public sealed class Instrumentacion
{
    public PatronFlujo Patron { get; set; } = new();
    public InstrumentoAuxiliar TempPatron { get; set; } = new();
    public InstrumentoAuxiliar TempIbp { get; set; } = new();
    public InstrumentoAuxiliar PresionPatron { get; set; } = new();
    public InstrumentoAuxiliar PresionIbp { get; set; } = new();
    public InstrumentoAuxiliar EstacionTemperatura { get; set; } = new();
    public InstrumentoAuxiliar EstacionHumedad { get; set; } = new();
    public InstrumentoAuxiliar EstacionPresion { get; set; } = new();

    public IEnumerable<(string Nombre, DateTime Proxima, bool Vigente)> Vigencias(DateTime fecha)
    {
        yield return (Patron.Codigo, Patron.ProximaCalibracion, Patron.EstaVigente(fecha));
        foreach (var (nombre, ins) in new[]
        {
            ("Temp. patrón", TempPatron), ("Temp. IBP", TempIbp),
            ("Presión patrón", PresionPatron), ("Presión IBP", PresionIbp),
            ("Estación T", EstacionTemperatura), ("Estación HR", EstacionHumedad),
            ("Estación P", EstacionPresion)
        })
        {
            if (ins.Puntos.Count > 0)
                yield return (string.IsNullOrWhiteSpace(ins.Codigo) ? nombre : ins.Codigo,
                              ins.ProximaCalibracion, ins.EstaVigente(fecha));
        }
    }
}

/// <summary>
/// Motor de cálculo. Reproduce la cadena completa de la hoja 'Uncertainty':
/// corrección ambiental, densidades, factores CTL y CPL, mensurando por
/// repetición, promedios y presupuesto de incertidumbre.
/// </summary>
public sealed class MotorCalculo
{
    private readonly OpcionesCalculo _opciones;

    public MotorCalculo(OpcionesCalculo? opciones = null)
        => _opciones = opciones ?? new OpcionesCalculo();

    public ResultadoServicio Calcular(Servicio servicio, Instrumentacion instrumentos)
    {
        var resultado = new ResultadoServicio { ModoExcel = _opciones.ModoExcel };

        foreach (var (nombre, proxima, vigente) in instrumentos.Vigencias(servicio.Datos.FechaCalibracion))
        {
            if (!vigente)
                resultado.Avisos.Add(
                    $"El patrón o instrumento «{nombre}» tiene certificado vencido " +
                    $"({proxima:dd/MM/yyyy}).");
        }

        if (servicio.FactorKPatron <= 0)
            resultado.Avisos.Add("El factor K del patrón debe ser mayor que cero.");
        if (servicio.FactorKIbp <= 0)
            resultado.Avisos.Add("El factor K del IBP debe ser mayor que cero.");

        // Condiciones ambientales medias del servicio, ya corregidas.
        var ambientes = servicio.Puntos
            .SelectMany(p => new[] { p.AmbienteInicial, p.AmbienteFinal })
            .Where(a => a.Temperatura != 0 || a.Presion != 0)
            .ToList();

        var rectaT = RectaDe(instrumentos.EstacionTemperatura);
        var rectaH = RectaDe(instrumentos.EstacionHumedad);
        var rectaP = RectaDe(instrumentos.EstacionPresion);

        if (ambientes.Count > 0)
        {
            resultado.TemperaturaAmbiente = ambientes.Average(a => rectaT.Evaluar(a.Temperatura));
            resultado.HumedadAmbiente = ambientes.Average(a => rectaH.Evaluar(a.Humedad));
            resultado.PresionAmbiente = ambientes.Average(a => rectaP.Evaluar(a.Presion));

            resultado.IncertidumbreTemperaturaAmbiente =
                IncertidumbreAmbiente(instrumentos.EstacionTemperatura, ambientes.Select(a => a.Temperatura));
            resultado.IncertidumbreHumedadAmbiente =
                IncertidumbreAmbiente(instrumentos.EstacionHumedad, ambientes.Select(a => a.Humedad));
            resultado.IncertidumbrePresionAmbiente =
                IncertidumbreAmbiente(instrumentos.EstacionPresion, ambientes.Select(a => a.Presion));
        }

        bool masaVolumen = servicio.Configuracion == ConfiguracionEnsayo.MasaVolumen;

        int numero = 1;
        foreach (var punto in servicio.Puntos)
        {
            var r = CalcularPunto(punto, servicio, instrumentos, masaVolumen,
                                  rectaT, rectaH, rectaP, numero, out double densRef);
            resultado.DensidadReferencia = densRef;
            resultado.Puntos.Add(r);
            numero++;
        }

        return resultado;
    }

    private static RectaAjuste RectaDe(InstrumentoAuxiliar instrumento)
        => instrumento.Puntos.Count >= 2
            ? instrumento.RectaCorreccionMedicion()
            : new RectaAjuste(1.0, 0.0);

    /// <summary>
    /// Incertidumbre expandida de una condición ambiental:
    /// U = 2·raíz( u_dispersión² + u_certificado² + u_resolución² )
    /// </summary>
    private static double IncertidumbreAmbiente(InstrumentoAuxiliar instrumento, IEnumerable<double> lecturas)
    {
        var datos = lecturas.ToList();
        double dispersion = datos.Count >= 2 ? DesviacionTipica(datos) : 0;
        double certificado = instrumento.Puntos.Count > 0
            ? instrumento.Puntos.Max(p => p.Incertidumbre) / 2.0
            : 0;
        double resolucion = instrumento.Resolucion / Math.Sqrt(12.0);
        return 2.0 * Math.Sqrt(dispersion * dispersion
                             + certificado * certificado
                             + resolucion * resolucion);
    }

    private ResultadoPunto CalcularPunto(
        PuntoCaudal punto,
        Servicio servicio,
        Instrumentacion instrumentos,
        bool masaVolumen,
        RectaAjuste rectaT, RectaAjuste rectaH, RectaAjuste rectaP,
        int numero,
        out double densidadReferencia)
    {
        var resultado = new ResultadoPunto { Etiqueta = punto.Etiqueta };

        var repeticiones = punto.RepeticionesValidas.ToList();
        double factorPresion = _opciones.PresionLineaEnBar ? 100_000.0 : 1_000.0;

        // Presión atmosférica corregida del punto.
        var lecturasAmb = new[] { punto.AmbienteInicial, punto.AmbienteFinal }
            .Where(a => a.Presion != 0).ToList();

        double presionAtm = lecturasAmb.Count > 0
            ? lecturasAmb.Average(a => rectaP.Evaluar(a.Presion))
            : 1013.25;

        densidadReferencia = _opciones.ModoExcel
            ? Agua.DensidadFormaR9(servicio.TemperaturaReferencia, presionAtm, _opciones.CoeficienteA5)
            : Agua.Densidad(servicio.TemperaturaReferencia, presionAtm, _opciones.CoeficienteA5);

        if (repeticiones.Count == 0)
        {
            resultado.EsValido = false;
            resultado.Avisos.Add("El punto no tiene repeticiones con datos completos.");
            return resultado;
        }

        if (servicio.FactorKPatron <= 0 || servicio.FactorKIbp <= 0)
        {
            resultado.EsValido = false;
            resultado.Avisos.Add("Faltan los factores K del patrón o del IBP.");
            return resultado;
        }

        // Promedios de las magnitudes medidas.
        double pulsosPatron = repeticiones.Average(r => r.PulsosPatron);
        double pulsosIbp = repeticiones.Average(r => r.PulsosIbp);
        double tempPatron = repeticiones.Average(r => r.TemperaturaPatron);
        double tempIbp = repeticiones.Average(r => r.TemperaturaIbp);
        double presPatron = repeticiones.Average(r => r.PresionPatronKpa) * factorPresion;
        double presIbp = repeticiones.Average(r => r.PresionIbpKpa) * factorPresion;
        double tiempo = repeticiones.Average(r => r.TiempoSegundos);

        bool extrapolar = !_opciones.ModoExcel;

        double corrTempPatron = instrumentos.TempPatron.CorreccionInterpolada(tempPatron, extrapolar);
        double corrTempIbp = instrumentos.TempIbp.CorreccionInterpolada(tempIbp, extrapolar);
        double corrPresPatron = instrumentos.PresionPatron.CorreccionInterpolada(presPatron, extrapolar);
        double corrPresIbp = instrumentos.PresionIbp.CorreccionInterpolada(presIbp, extrapolar);

        foreach (var (valor, nombre) in new[]
        {
            (corrTempPatron, "temperatura del patrón"),
            (corrTempIbp, "temperatura del IBP"),
            (corrPresPatron, "presión del patrón"),
            (corrPresIbp, "presión del IBP")
        })
        {
            if (double.IsNaN(valor))
                resultado.Avisos.Add(
                    $"La lectura de {nombre} queda fuera del rango del certificado del sensor.");
        }

        corrTempPatron = Saneado(corrTempPatron);
        corrTempIbp = Saneado(corrTempIbp);
        corrPresPatron = Saneado(corrPresPatron);
        corrPresIbp = Saneado(corrPresIbp);

        double caudalMedio = repeticiones.Average(r => r.CaudalNominal);
        double mfPatron = instrumentos.Patron.FactorMedidor(caudalMedio);

        var parametros = new ParametrosModelo
        {
            FactorKPatron = servicio.FactorKPatron,
            FactorKIbp = servicio.FactorKIbp,
            DensidadReferencia = densidadReferencia,
            AplicarFactorDensidad = masaVolumen,
            CoeficienteA5 = _opciones.CoeficienteA5
        };

        // Factor del medidor de cada repetición, para la repetibilidad.
        var mfPorRepeticion = new List<double>();
        int i = 1;
        foreach (var rep in repeticiones)
        {
            var v = new VectorEntrada
            {
                PulsosPatron = rep.PulsosPatron,
                DensidadPatronLectura = masaVolumen ? servicio.DensidadPatron : 1.0,
                FactorMedidorPatron = mfPatron,
                TempPatronLectura = rep.TemperaturaPatron,
                TempPatronCal = corrTempPatron,
                PresionAtmLectura = presionAtm,
                PresionPatronLectura = rep.PresionPatronKpa * factorPresion,
                PresionPatronCal = corrPresPatron,
                PulsosIbp = rep.PulsosIbp,
                TempIbpLectura = rep.TemperaturaIbp,
                TempIbpCal = corrTempIbp,
                PresionIbpLectura = rep.PresionIbpKpa * factorPresion,
                PresionIbpCal = corrPresIbp
            };

            double mf = ModeloMF.Evaluar(v, parametros);
            mfPorRepeticion.Add(mf);

            resultado.Repeticiones.Add(new ResultadoRepeticion
            {
                Numero = i++,
                FactorMedidor = mf,
                ErrorPorcentual = (1.0 - mf) * 100.0,
                VolumenPatron = ModeloMF.VolumenPatron(v, parametros),
                VolumenIbp = ModeloMF.VolumenIbp(v, parametros),
                CtlPatron = (Agua.Densidad(v.TemperaturaPatron, v.PresionAtmosferica, parametros.CoeficienteA5) + v.DensidadEcuacion) / parametros.DensidadReferencia,
                CtlIbp = (Agua.Densidad(v.TemperaturaIbp, v.PresionAtmosferica, parametros.CoeficienteA5) + v.DensidadEcuacion) / parametros.DensidadReferencia,
                CplPatron = Agua.Cpl(v.PresionPatron, v.TemperaturaPatron),
                CplIbp = Agua.Cpl(v.PresionIbp, v.TemperaturaIbp)
            });
        }

        resultado.NumeroRepeticiones = mfPorRepeticion.Count;
        resultado.Repetibilidad = mfPorRepeticion.Count >= 2 ? DesviacionTipica(mfPorRepeticion) : 0;

        // Vector nominal, con los promedios corregidos.
        var nominal = new VectorEntrada
        {
            PulsosPatron = pulsosPatron,
            DensidadPatronLectura = masaVolumen ? servicio.DensidadPatron : 1.0,
            FactorMedidorPatron = mfPatron,
            TempPatronLectura = tempPatron,
            TempPatronCal = corrTempPatron,
            PresionAtmLectura = presionAtm,
            PresionPatronLectura = presPatron,
            PresionPatronCal = corrPresPatron,
            PulsosIbp = pulsosIbp,
            TempIbpLectura = tempIbp,
            TempIbpCal = corrTempIbp,
            PresionIbpLectura = presIbp,
            PresionIbpCal = corrPresIbp
        };

        double volumenPatron = ModeloMF.VolumenPatron(nominal, parametros);
        double volumenIbp = ModeloMF.VolumenIbp(nominal, parametros);
        double factorMedidor = volumenPatron / volumenIbp;

        resultado.FactorMedidor = factorMedidor;
        resultado.ErrorPorcentual = (1.0 - factorMedidor) * 100.0;
        resultado.FactorK = servicio.FactorKIbp / factorMedidor;
        resultado.VolumenPatron = volumenPatron;
        resultado.PulsosIbp = pulsosIbp;
        resultado.Temperatura = tempIbp + corrTempIbp;
        resultado.PresionPatron = presPatron / 1000.0;
        resultado.PresionIbp = presIbp / 1000.0;
        resultado.Caudal = tiempo > 0 ? (pulsosIbp / servicio.FactorKIbp) / tiempo * 60.0 : 0;

        var datos = ArmarDatosIncertidumbre(
            servicio, instrumentos, repeticiones, nominal,
            tempPatron, tempIbp, presPatron, presIbp, presionAtm,
            mfPorRepeticion, factorPresion);

        resultado.Presupuesto = ConstructorPresupuesto.Construir(nominal, parametros, datos, _opciones);
        resultado.IncertidumbrePorcentual = resultado.Presupuesto.IncertidumbreReportada;

        if (resultado.Presupuesto.PisoAplicado)
            resultado.Avisos.Add(
                $"Se aplicó el piso de incertidumbre: el valor calculado era " +
                $"{resultado.Presupuesto.IncertidumbreRelativa:F4} %.");

        return resultado;
    }

    private DatosIncertidumbre ArmarDatosIncertidumbre(
        Servicio servicio,
        Instrumentacion instrumentos,
        List<Repeticion> repeticiones,
        VectorEntrada nominal,
        double tempPatron, double tempIbp,
        double presPatron, double presIbp, double presionAtm,
        List<double> mfPorRepeticion,
        double factorPresion)
    {
        double Rango(Func<Repeticion, double> selector)
        {
            if (repeticiones.Count < 2) return 0;
            var valores = repeticiones.Select(selector).ToList();
            return valores.Max() - valores.Min();
        }

        return new DatosIncertidumbre
        {
            ResolucionConteo = 2.0,

            ResolucionDensidadPatron = instrumentos.Patron.Resolucion,
            IncertidumbreDensidadPatron = instrumentos.Patron.IncertidumbreDensidad,
            GradienteDensidadPatron = 0.01,

            IncertidumbreMFPatron = instrumentos.Patron.IncertidumbreMF,

            ResolucionTempPatron = instrumentos.TempPatron.Resolucion,
            IncertidumbreTempPatron = Saneado(
                instrumentos.TempPatron.IncertidumbreInterpolada(tempPatron, !_opciones.ModoExcel)),
            GradienteTempPatron = Rango(r => r.TemperaturaPatron),

            ResolucionPresionAtm = instrumentos.EstacionPresion.Resolucion,
            IncertidumbrePresionAtm = Saneado(
                instrumentos.EstacionPresion.IncertidumbreInterpolada(presionAtm, !_opciones.ModoExcel)),
            GradientePresionAtm = 0,

            IncertidumbreEcuacionTanaka = 0.00045,

            ResolucionPresionPatron = instrumentos.PresionPatron.Resolucion,
            IncertidumbrePresionPatron = Saneado(
                instrumentos.PresionPatron.IncertidumbreInterpolada(presPatron, !_opciones.ModoExcel)),
            GradientePresionPatron = Rango(r => r.PresionPatronKpa * factorPresion),

            ResolucionTempIbp = instrumentos.TempIbp.Resolucion,
            IncertidumbreTempIbp = Saneado(
                instrumentos.TempIbp.IncertidumbreInterpolada(tempIbp, !_opciones.ModoExcel)),
            GradienteTempIbp = Rango(r => r.TemperaturaIbp),

            ResolucionPresionIbp = instrumentos.PresionIbp.Resolucion,
            IncertidumbrePresionIbp = Saneado(
                instrumentos.PresionIbp.IncertidumbreInterpolada(presIbp, !_opciones.ModoExcel)),
            GradientePresionIbp = Rango(r => r.PresionIbpKpa * factorPresion),

            DesviacionRepetibilidad = mfPorRepeticion.Count >= 2 ? DesviacionTipica(mfPorRepeticion) : 0,
            NumeroRepeticiones = Math.Max(1, mfPorRepeticion.Count)
        };
    }

    private static double Saneado(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;

    /// <summary>Desviación típica muestral, con divisor n−1.</summary>
    public static double DesviacionTipica(IReadOnlyList<double> valores)
    {
        if (valores.Count < 2) return 0;
        double media = valores.Average();
        double suma = valores.Sum(v => (v - media) * (v - media));
        return Math.Sqrt(suma / (valores.Count - 1));
    }
}
