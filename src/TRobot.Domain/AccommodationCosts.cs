namespace TRobot.Domain;

/// <summary>Tariffa dell'alloggio per un numero di notti: importo a persona adulta (solo EUR).</summary>
public sealed class AccommodationRate : ILocalRecord
{
    private AccommodationRate() { }
    public AccommodationRate(Guid eventId, Guid id, int nights, decimal amount)
    {
        EventId = Guard.Id(eventId, nameof(eventId)); Id = Guard.Id(id, nameof(id));
        Nights = AccommodationCostRules.Nights(nights); Amount = AccommodationCostRules.Amount(amount);
    }
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public int Nights { get; private set; }
    public decimal Amount { get; private set; }
    public int Revision { get; private set; }
    public bool Update(decimal amount)
    {
        AccommodationCostRules.Amount(amount);
        if (Amount == amount) return false;
        var revision = checked(Revision + 1); Amount = amount; Revision = revision; return true;
    }
}

/// <summary>Impostazioni dei costi dell'alloggio per evento: percentuale della tariffa dovuta per i bambini.</summary>
public sealed class AccommodationPricingSettings : ILocalRecord
{
    private AccommodationPricingSettings() { }
    public AccommodationPricingSettings(Guid eventId) { Id = EventId = Guard.Id(eventId, nameof(eventId)); }
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public int Revision { get; private set; }
    public int ChildPercent { get; private set; } = 50;
    /// <summary>Tassa di soggiorno: importo a persona (bambini compresi) per ogni notte.</summary>
    public decimal TouristTaxPerNight { get; private set; }
    /// <summary>Adeguamento energetico: importo per appartamento per ogni notte; il totale degli appartamenti occupati si divide tra gli adulti presenti quella notte.</summary>
    public decimal EnergyPerApartmentNight { get; private set; }
    public bool Update(int childPercent)
    {
        AccommodationCostRules.Percent(childPercent);
        if (childPercent == ChildPercent) return false;
        var revision = checked(Revision + 1); ChildPercent = childPercent; Revision = revision; return true;
    }
    public bool UpdateCharges(decimal touristTaxPerNight, decimal energyPerApartmentNight)
    {
        AccommodationCostRules.Amount(touristTaxPerNight); AccommodationCostRules.Amount(energyPerApartmentNight);
        if (touristTaxPerNight == TouristTaxPerNight && energyPerApartmentNight == EnergyPerApartmentNight) return false;
        var revision = checked(Revision + 1);
        TouristTaxPerNight = touristTaxPerNight; EnergyPerApartmentNight = energyPerApartmentNight; Revision = revision; return true;
    }
}

public static class AccommodationCostRules
{
    public static int Nights(int value) =>
        value is < 1 or > 30 ? throw new ArgumentException("Le notti devono essere da 1 a 30.") : value;
    public static int Percent(int value) =>
        value is < 0 or > 100 ? throw new ArgumentException("La percentuale dei bambini deve essere da 0 a 100.") : value;
    public static decimal Amount(decimal value)
    {
        if (value is < 0 or > 100000 || decimal.Round(value, 2) != value)
            throw new ArgumentException("Importo da 0 a 100.000 EUR, con centesimi esatti.");
        return value;
    }
    /// <summary>Quota di un bambino: percentuale della tariffa adulta, arrotondata al centesimo (meta' verso l'alto).</summary>
    public static decimal ChildShare(decimal adultAmount, int percent) =>
        decimal.Round(adultAmount * percent / 100m, 2, MidpointRounding.AwayFromZero);
}
