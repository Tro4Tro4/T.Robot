using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.Menu;

public sealed record MealPlanEntry(Guid Id, int Revision, DateOnly Day, MealKind Meal, string DishName,
    MealProposalEntry? Proposal, string? CookWarning);
public sealed record MealPlanPage(Guid EventId, string EventName, DateOnly EventDay, DateOnly FirstDay, DateOnly LastDay,
    IReadOnlyList<MealPlanEntry> Items, IReadOnlyList<MealProposalEntry> AvailableProposals);

public sealed class MealPlanService(ILocalStore store, LocalOperations operations, MealProposalService proposals)
{
    private const string Module = "MealPlan";
    /// <summary>Same limit as the days accepted by !proponi.</summary>
    private const int DaysAroundEvent = 31;

    public async Task<MealPlanPage> ReadAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var archive = (await proposals.ReadAsync(actorId, eventId, ct)).Proposals;
        var items = (await store.ListAsync<MealPlanItem>(eventId, ct)).Where(x => !x.IsRemoved).ToArray();
        var participations = (await store.ParticipationsAsync(eventId, ct)).ToDictionary(x => x.PersonId);
        var stays = (await store.ListAsync<AttendanceStay>(eventId, ct)).ToDictionary(x => x.Id);
        var eventDay = LocalDay(ev);
        return new(eventId, ev.Name, eventDay, eventDay.AddDays(-DaysAroundEvent), eventDay.AddDays(DaysAroundEvent),
            items.OrderBy(x => x.Day).ThenBy(x => x.Meal).ThenBy(x => x.DishName).ThenBy(x => x.Id).Select(x =>
            {
                var source = archive.SingleOrDefault(p => p.Id == x.ProposalId);
                return new MealPlanEntry(x.Id, x.Revision, x.Day, x.Meal, x.DishName, source, CookWarning(source, x.Day));
            }).ToArray(),
            archive.Where(p => p.WithdrawnAtUtc is null && items.All(x => x.ProposalId != p.Id)).ToArray());

        // Information only: who cooks is agreed between people, so it never blocks the choice of the day.
        string? CookWarning(MealProposalEntry? source, DateOnly day)
        {
            if (source is not { OffersToCook: true }) return null;
            if (participations.GetValueOrDefault(source.PersonId)?.Status != ParticipationStatus.Confirmed)
                return $"{source.PersonName} si era offerto di cucinare, ma la presenza non è confermata.";
            return stays.GetValueOrDefault(source.PersonId) is { } stay && (day < stay.Arrival || day > stay.LastDay)
                ? $"{source.PersonName} si era offerto di cucinare, ma quel giorno non è presente." : null;
        }
    }

    /// <summary>Without a proposal the dish is an addition by the organizers.</summary>
    public Task<Guid> AddAsync(Guid actorId, Guid eventId, Guid id, Guid? proposalId, DateOnly day, MealKind meal, string? dishName,
        CancellationToken ct = default) => operations.ChangeAsync(actorId, eventId, async token =>
        {
            // The page generates the identifier: a repeated submission must not add the dish twice.
            if (await store.FindAsync<MealPlanItem>(eventId, id, token) is { } existing)
                return existing.IsRemoved ? throw new LocalConflictException("Il piatto è stato tolto dal menu. Ricarica la pagina per aggiungerlo di nuovo.") : id;
            await RequireDayAsync(eventId, day, token);
            if (proposalId is { } source)
            {
                if (await store.FindAsync<MealProposal>(eventId, source, token) is not { WithdrawnAtUtc: null } proposal)
                    throw new LocalValidationException("Proposta non disponibile nell'evento.");
                if ((await store.ListAsync<MealPlanItem>(eventId, token)).Any(x => x.ProposalId == source && !x.IsRemoved))
                    throw new LocalConflictException("Questa proposta è già nel menu.");
                dishName = proposal.DishName;
            }
            store.Add(new MealPlanItem(eventId, id, proposalId, day, meal, RequireDish(dishName)));
            operations.Audit(eventId, actorId, id, Module, "DishAdded");
            await store.SaveAsync(token); return id;
        }, ct);

    public Task<bool> UpdateAsync(Guid actorId, Guid eventId, Guid id, int revision, DateOnly day, MealKind meal, string? dishName,
        CancellationToken ct = default) => operations.ChangeAsync(actorId, eventId, async token =>
        {
            var item = await ItemAsync(eventId, id, revision, token);
            // If the event date moved, a dish left outside the range can still be renamed.
            if (day != item.Day) await RequireDayAsync(eventId, day, token);
            if (!item.Update(day, meal, RequireDish(dishName))) return false;
            operations.Audit(eventId, actorId, id, Module, "DishUpdated");
            await store.SaveAsync(token); return true;
        }, ct);

    public Task<bool> RemoveAsync(Guid actorId, Guid eventId, Guid id, int revision, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            (await ItemAsync(eventId, id, revision, token)).Remove();
            operations.Audit(eventId, actorId, id, Module, "DishRemoved");
            await store.SaveAsync(token); return true;
        }, ct);

    private async Task<MealPlanItem> ItemAsync(Guid eventId, Guid id, int revision, CancellationToken ct)
    {
        var item = await store.FindAsync<MealPlanItem>(eventId, id, ct) ?? throw new LocalAccessException();
        LocalOperations.Revision(item, revision); return item;
    }
    private async Task RequireDayAsync(Guid eventId, DateOnly day, CancellationToken ct)
    {
        var eventDay = LocalDay(await store.EventAsync(eventId, ct) ?? throw new LocalAccessException());
        if (Math.Abs(day.DayNumber - eventDay.DayNumber) > DaysAroundEvent)
            throw new LocalValidationException($"Scegli un giorno dal {eventDay.AddDays(-DaysAroundEvent):dd/MM/yyyy} al {eventDay.AddDays(DaysAroundEvent):dd/MM/yyyy}.");
    }
    private static string RequireDish(string? name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 200 ? name
        : throw new LocalValidationException("Scrivi il nome del piatto, massimo 200 caratteri.");
    private static DateOnly LocalDay(Event ev) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
}
