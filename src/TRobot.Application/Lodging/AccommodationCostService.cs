using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.Lodging;

/// <summary>
/// Costo dell'alloggio di una persona: affitto (tariffa per le sue notti, ridotta per i bambini), tassa di soggiorno e quota
/// dell'adeguamento energetico (solo adulti). Un importo nullo significa dato mancante (soggiorno, tariffa o appartamento).
/// </summary>
public sealed record AccommodationCostLine(Guid PersonId, string Name, bool IsChild, int? Nights, decimal? Rate, decimal? Cost, string? Note,
    DateOnly? Arrival = null, DateOnly? LastDay = null, decimal? TouristTax = null, decimal? Energy = null, bool EnergyPending = false)
{
    /// <summary>Totale dovuto per l'alloggio, senza l'adeguamento energetico se e' ancora da definire.</summary>
    public decimal? Total => Cost is null ? null : Cost + (TouristTax ?? 0m) + (Energy ?? 0m);
}

public sealed record AccommodationCostOverview(Guid EventId, string EventName, IReadOnlyList<AccommodationRate> Rates, int ChildPercent,
    int SettingsRevision, IReadOnlyList<AccommodationCostLine> Lines, decimal Total, int WithoutCost,
    decimal TouristTaxPerNight = 0m, decimal EnergyPerApartmentNight = 0m, int EnergyPending = 0);

public sealed class AccommodationCostService(ILocalStore store, LocalOperations operations)
{
    public Task<AccommodationCostOverview> OverviewAsync(Guid actorId, Guid eventId, CancellationToken ct = default) =>
        operations.ChangeEvenIfClosedAsync(actorId, eventId, token => ComputeAsync(store, eventId, token), ct);

    /// <summary>Calcolo condiviso con la risposta WhatsApp: nessuna autorizzazione, il chiamante l'ha gia' verificata.</summary>
    internal static async Task<AccommodationCostOverview> ComputeAsync(ILocalStore store, Guid eventId, CancellationToken token)
    {
        var ev = await store.EventAsync(eventId, token) ?? throw new LocalAccessException();
        var rates = (await store.ListAsync<AccommodationRate>(eventId, token)).OrderBy(x => x.Nights).ToArray();
        var settings = await store.FindAsync<AccommodationPricingSettings>(eventId, eventId, token);
        var percent = settings?.ChildPercent ?? 50;
        var tax = settings?.TouristTaxPerNight ?? 0m; var energyRate = settings?.EnergyPerApartmentNight ?? 0m;
        var stays = (await store.ListAsync<AttendanceStay>(eventId, token)).ToDictionary(x => x.Id);
        var members = await store.ListAsync<HouseholdMember>(eventId, token);
        var confirmed = (await store.ParticipationsAsync(eventId, token)).DistinctBy(x => x.PersonId)
            .Where(x => x.Status == ParticipationStatus.Confirmed).ToArray();

        var children = members.Where(x => x.IsActive && x.Kind == HouseholdMemberKind.Child).Select(x => x.PersonId).ToHashSet();

        // Adeguamento energetico: ogni notte l'importo degli appartamenti in cui dorme almeno un confermato (bambini compresi)
        // si divide tra gli adulti che dormono quella notte in uno di essi. Un appartamento vuoto non si paga.
        var rooms = (await store.ListAsync<LodgingRoom>(eventId, token)).ToDictionary(x => x.Id, x => x.ApartmentId);
        var apartmentOf = (await store.ListAsync<LodgingAssignment>(eventId, token))
            .Where(x => x.RoomId.HasValue && rooms.ContainsKey(x.RoomId.Value)).ToDictionary(x => x.PersonId, x => rooms[x.RoomId!.Value]);
        var occupiedByNight = new Dictionary<DateOnly, HashSet<Guid>>();
        var adultsByNight = new Dictionary<DateOnly, int>();
        foreach (var person in confirmed)
        {
            if (!stays.TryGetValue(person.PersonId, out var stay) || !apartmentOf.TryGetValue(person.PersonId, out var apartment)) continue;
            for (var night = 0; night < stay.Nights; night++)
            {
                var key = stay.Arrival.AddDays(night);
                if (!occupiedByNight.TryGetValue(key, out var occupied)) occupiedByNight[key] = occupied = [];
                occupied.Add(apartment);
                if (!children.Contains(person.PersonId)) adultsByNight[key] = adultsByNight.GetValueOrDefault(key) + 1;
            }
        }

        var lines = confirmed.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(person =>
        {
            var child = children.Contains(person.PersonId);
            if (!stays.TryGetValue(person.PersonId, out var stay))
                return new AccommodationCostLine(person.PersonId, person.Name, child, null, null, null, "Soggiorno da completare");
            // Chi viene in giornata non dorme: l'alloggio non e' "da definire", vale zero.
            if (stay.Nights == 0)
                return new AccommodationCostLine(person.PersonId, person.Name, child, 0, null, 0m,
                    "In giornata: nessun costo di alloggio", stay.Arrival, stay.LastDay, 0m, 0m);
            var rate = rates.FirstOrDefault(r => r.Nights == stay.Nights);
            if (rate is null)
                return new AccommodationCostLine(person.PersonId, person.Name, child, stay.Nights, null, null,
                    $"Manca la tariffa per {stay.Nights} {(stay.Nights == 1 ? "notte" : "notti")}", stay.Arrival, stay.LastDay);
            var cost = child ? AccommodationCostRules.ChildShare(rate.Amount, percent) : rate.Amount;
            var touristTax = decimal.Round(tax * stay.Nights, 2, MidpointRounding.AwayFromZero);
            decimal? energy = null; var pending = false;
            if (energyRate > 0m)
            {
                if (child) energy = 0m;
                else if (apartmentOf.ContainsKey(person.PersonId))
                    energy = decimal.Round(Enumerable.Range(0, stay.Nights)
                        .Select(n => stay.Arrival.AddDays(n)).Sum(night => energyRate * occupiedByNight[night].Count / adultsByNight[night]), 2, MidpointRounding.AwayFromZero);
                else pending = true;
            }
            return new AccommodationCostLine(person.PersonId, person.Name, child, stay.Nights, rate.Amount, cost,
                pending ? "Adeguamento energetico da definire: manca l'appartamento" : null, stay.Arrival, stay.LastDay, touristTax, energy, pending);
        }).ToArray();
        return new AccommodationCostOverview(eventId, ev.Name, rates, percent, settings?.Revision ?? 0, lines,
            lines.Sum(x => x.Total ?? 0m), lines.Count(x => x.Cost is null), tax, energyRate, lines.Count(x => x.EnergyPending));
    }

    /// <summary>Crea o aggiorna la tariffa per un numero di notti. Una tariffa non si elimina: si corregge l'importo.</summary>
    public Task<bool> SaveRateAsync(Guid actorId, Guid eventId, int nights, decimal amount, bool confirmed, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            Confirm(confirmed);
            AccommodationCostRules.Nights(nights); AccommodationCostRules.Amount(amount);
            var existing = (await store.ListAsync<AccommodationRate>(eventId, token)).SingleOrDefault(x => x.Nights == nights);
            var id = existing?.Id ?? Guid.NewGuid();
            if (existing is null) store.Add(new AccommodationRate(eventId, id, nights, amount));
            else if (!existing.Update(amount)) return false;
            operations.Audit(eventId, actorId, id, "Lodging", "AccommodationRateSaved");
            await store.SaveAsync(token); return true;
        }, ct);

    public Task<bool> SetChildPercentAsync(Guid actorId, Guid eventId, int percent, int revision, bool confirmed, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            Confirm(confirmed);
            var (settings, fresh) = await SettingsAsync(eventId, revision, token);
            var changed = settings.Update(percent);
            if (!fresh && !changed) return false;
            if (fresh) store.Add(settings);
            operations.Audit(eventId, actorId, eventId, "Lodging", "AccommodationChildPercentChanged");
            await store.SaveAsync(token); return true;
        }, ct);

    /// <summary>Imposta tassa di soggiorno (a persona a notte) e adeguamento energetico (ad appartamento a notte).</summary>
    public Task<bool> SetChargesAsync(Guid actorId, Guid eventId, decimal touristTaxPerNight, decimal energyPerApartmentNight, int revision,
        bool confirmed, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            Confirm(confirmed);
            AccommodationCostRules.Amount(touristTaxPerNight); AccommodationCostRules.Amount(energyPerApartmentNight);
            var (settings, fresh) = await SettingsAsync(eventId, revision, token);
            var changed = settings.UpdateCharges(touristTaxPerNight, energyPerApartmentNight);
            if (!fresh && !changed) return false;
            if (fresh) store.Add(settings);
            operations.Audit(eventId, actorId, eventId, "Lodging", "AccommodationChargesChanged");
            await store.SaveAsync(token); return true;
        }, ct);

    private async Task<(AccommodationPricingSettings Settings, bool Fresh)> SettingsAsync(Guid eventId, int revision, CancellationToken token)
    {
        var settings = await store.FindAsync<AccommodationPricingSettings>(eventId, eventId, token);
        var fresh = settings is null; settings ??= new AccommodationPricingSettings(eventId);
        LocalOperations.Revision(settings, revision);
        return (settings, fresh);
    }

    private static void Confirm(bool confirmed)
    { if (!confirmed) throw new LocalValidationException("Conferma esplicitamente l'operazione."); }
}
