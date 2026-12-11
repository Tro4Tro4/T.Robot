namespace TRobot.Domain;

/// <summary>
/// Quota di partecipazione di un evento: unico punto di configurazione degli importi per adulto e bambino.
/// I supplementi non stanno qui: ogni risposta a una domanda puo' avere il proprio costo. I totali non vengono mai salvati.
/// </summary>
public sealed class ParticipationFeeSettings : ILocalRecord
{
    private ParticipationFeeSettings() { }
    public ParticipationFeeSettings(Guid eventId) { Id = EventId = Guard.Id(eventId, nameof(eventId)); }
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public int Revision { get; private set; }
    /// <summary>Quota di una persona adulta.</summary>
    public decimal AdultAmount { get; private set; }
    /// <summary>Quota di un bambino classificato nel nucleo attivo.</summary>
    public decimal ChildAmount { get; private set; }

    public bool Update(decimal adultAmount, decimal childAmount)
    {
        ParticipationFeeRules.Amount(adultAmount);
        ParticipationFeeRules.Amount(childAmount);
        if (AdultAmount == adultAmount && ChildAmount == childAmount) return false;
        var revision = checked(Revision + 1);
        AdultAmount = adultAmount; ChildAmount = childAmount; Revision = revision;
        return true;
    }
}

public static class ParticipationFeeRules
{
    /// <summary>Importo in EUR con massimo due decimali, da 0 a 100.000.</summary>
    public static decimal Amount(decimal value)
    {
        if (value is < 0 or > 100000 || decimal.Round(value, 2) != value)
            throw new ArgumentException("Importo da 0 a 100.000 EUR, con centesimi esatti.");
        return value;
    }

    /// <summary>
    /// Quota di una persona: importo adulto o bambino in base alla classificazione del nucleo, piu' la somma dei costi
    /// delle risposte date. Nessun significato particolare e' legato al testo della risposta.
    /// </summary>
    public static decimal Total(decimal adultAmount, decimal childAmount, bool isChild, decimal surcharge)
    {
        Amount(adultAmount); Amount(childAmount); Amount(surcharge);
        return (isChild ? childAmount : adultAmount) + surcharge;
    }
}
