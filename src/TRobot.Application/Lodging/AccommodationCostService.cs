using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.Lodging;

/// <summary>Costo dell'alloggio di una persona: tariffa per le sue notti, ridotta per i bambini. Cost e' nullo se manca un dato.</summary>
public sealed record AccommodationCostLine(Guid PersonId, string Name, bool IsChild, int? Nights, decimal? Rate, decimal? Cost, string? Note);

public sealed record AccommodationCostOverview(Guid EventId, string EventName, IReadOnlyList<AccommodationRate> Rates, int ChildPercent,
    int SettingsRevision, IReadOnlyList<AccommodationCostLine> Lines, decimal Total, int WithoutCost);

public sealed class AccommodationCostService(ILocalStore store, LocalOperations operations)
{
    public Task<AccommodationCostOverview> OverviewAsync(Guid actorId, Guid eventId, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            var ev = await store.EventAsync(eventId, token) ?? throw new LocalAccessException();
            var rates = (await store.ListAsync<AccommodationRate>(eventId, token)).OrderBy(x => x.Nights).ToArray();
            var settings = await store.FindAsync<AccommodationPricingSettings>(eventId, eventId, token);
            var percent = settings?.ChildPercent ?? 50;
            var stays = (await store.ListAsync<AttendanceStay>(eventId, token)).ToDictionary(x => x.Id);
            var members = await store.ListAsync<HouseholdMember>(eventId, token);
            var lines = (await store.ParticipationsAsync(eventId, token)).DistinctBy(x => x.PersonId)
                .Where(x => x.Status == ParticipationStatus.Confirmed).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(person =>
                {
                    var child = members.Any(m => m.PersonId == person.PersonId && m.IsActive && m.Kind == HouseholdMemberKind.Child);
                    if (!stays.TryGetValue(person.PersonId, out var stay))
                        return new AccommodationCostLine(person.PersonId, person.Name, child, null, null, null, "Soggiorno da completare");
                    var rate = rates.FirstOrDefault(r => r.Nights == stay.Nights);
                    if (rate is null)
                        return new AccommodationCostLine(person.PersonId, person.Name, child, stay.Nights, null, null,
                            stay.Nights == 0 ? "Nessuna notte: nessun costo di alloggio" : $"Manca la tariffa per {stay.Nights} notti");
                    var cost = child ? AccommodationCostRules.ChildShare(rate.Amount, percent) : rate.Amount;
                    return new AccommodationCostLine(person.PersonId, person.Name, child, stay.Nights, rate.Amount, cost, null);
                }).ToArray();
            return new AccommodationCostOverview(eventId, ev.Name, rates, percent, settings?.Revision ?? 0, lines,
                lines.Sum(x => x.Cost ?? 0m), lines.Count(x => x.Cost is null));
        }, ct);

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
            var settings = await store.FindAsync<AccommodationPricingSettings>(eventId, eventId, token);
            var fresh = settings is null; settings ??= new AccommodationPricingSettings(eventId);
            LocalOperations.Revision(settings, revision);
            var changed = settings.Update(percent);
            if (!fresh && !changed) return false;
            if (fresh) store.Add(settings);
            operations.Audit(eventId, actorId, eventId, "Lodging", "AccommodationChildPercentChanged");
            await store.SaveAsync(token); return true;
        }, ct);

    private static void Confirm(bool confirmed)
    { if (!confirmed) throw new LocalValidationException("Conferma esplicitamente l'operazione."); }
}
