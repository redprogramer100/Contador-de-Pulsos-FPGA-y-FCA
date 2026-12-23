namespace ElectronicaLab.Application.Signatures;

/// <summary>
/// Registro en memoria de las firmas electrónicas emitidas y aún no usadas (QA2-013, 21 CFR 11.70). Cada firma lleva un
/// identificador único (<see cref="ElectronicSignature.Id"/>) que se consume la primera vez que se presenta: una firma
/// solo sirve para una operación, solo si la emitió <see cref="IElectronicSignatureService"/> en este proceso y solo para
/// la operación que dice su <see cref="ElectronicSignature.Meaning"/>. Es seguro entre hilos. Se registra como singleton.
/// </summary>
public sealed class ElectronicSignatureLedger
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, ElectronicSignature> _pending = [];
    private readonly TimeProvider _timeProvider;

    /// <summary>Crea el registro.</summary>
    /// <param name="timeProvider">Reloj (para olvidar las firmas caducadas que nunca se usaron).</param>
    public ElectronicSignatureLedger(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    /// <summary>Firmas emitidas pendientes de uso (para pruebas y diagnóstico).</summary>
    public int PendingCount
    {
        get
        {
            lock (_sync)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Da a la firma un identificador nuevo y la anota como pendiente de uso.</summary>
    /// <param name="signature">Firma recién verificada (su <see cref="ElectronicSignature.Id"/> se sustituye).</param>
    /// <returns>Firma con su identificador de un solo uso.</returns>
    public ElectronicSignature Issue(ElectronicSignature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ElectronicSignature issued = signature with { Id = Guid.NewGuid() };
        lock (_sync)
        {
            ForgetExpired();
            _pending.Add(issued.Id, issued);
        }

        return issued;
    }

    /// <summary>
    /// Consume la firma: es válida si se emitió aquí, no se usó antes, no se modificó y su significado es uno de los
    /// esperados. Una vez presentada (válida o no por el significado) ya no se puede volver a usar.
    /// </summary>
    /// <param name="signature">Firma presentada.</param>
    /// <param name="acceptedMeanings">Significados que admite la operación (p. ej. «Guardar la biblioteca de instrumentos»).</param>
    /// <returns><c>true</c> si se puede usar para esta operación.</returns>
    public bool TryConsume(ElectronicSignature? signature, params string[] acceptedMeanings)
    {
        ArgumentNullException.ThrowIfNull(acceptedMeanings);
        if (signature is null || signature.Id == Guid.Empty)
        {
            return false;
        }

        lock (_sync)
        {
            // Debe ser exactamente la firma emitida: un «with» que cambie el usuario, la hora o el significado no sirve.
            if (!_pending.TryGetValue(signature.Id, out ElectronicSignature? issued) || issued != signature)
            {
                return false;
            }

            _pending.Remove(signature.Id);
        }

        return acceptedMeanings.Contains(signature.Meaning, StringComparer.Ordinal);
    }

    private void ForgetExpired()
    {
        DateTimeOffset limit = _timeProvider.GetUtcNow() - ElectronicSignatureRules.MaxAge;
        foreach (Guid id in _pending.Where(pair => pair.Value.SignedUtc < limit).Select(pair => pair.Key).ToList())
        {
            _pending.Remove(id);
        }
    }
}
