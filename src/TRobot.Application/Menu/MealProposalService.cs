using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.Menu;

/// <param name="EnteredBy">Organizer who entered the proposal from the portal; null when it was confirmed on WhatsApp.</param>
public sealed record MealProposalEntry(Guid Id, Guid PersonId, string PersonName, DateOnly Day, MealKind Meal,
    string DishName, bool OffersToCook, DateTime CreatedAtUtc, DateTime? WithdrawnAtUtc, string? EnteredBy = null);
public sealed record MealProposer(Guid PersonId, string Name, DateOnly Arrival, DateOnly LastDay);
public sealed record MealProposalPage(Guid EventId, string EventName, string TimeZoneId, IReadOnlyList<MealProposalEntry> Proposals,
    bool CollectionOpen, IReadOnlyList<MealProposer> Proposers);
public sealed record MealProposalInput(Guid Id, Guid PersonId, DateOnly Day, MealKind Meal, string? DishName, bool OffersToCook);

public sealed class MealProposalService(ILocalStore store, LocalOperations operations, TimeProvider clock)
{
    private const string Module = "MealProposals";
    private const string FromPortal = "ProposedFromPortal";

    public async Task<MealProposalPage> ReadAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        var proposals = await operations.ReadAsync<MealProposal>(actorId, eventId, ct);
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var people = (await store.PeopleAsync(eventId, ct)).ToDictionary(x => x.Id, x => x.Name);
        var entered = (await store.ListAsync<LocalAudit>(eventId, ct)).Where(x => x.Module == Module && x.Action == FromPortal)
            .ToDictionary(x => x.EntityId, x => people.GetValueOrDefault(x.ActorId, "un organizzatore"));
        var stays = (await store.ListAsync<AttendanceStay>(eventId, ct)).ToDictionary(x => x.Id);
        var proposers = (await store.ParticipationsAsync(eventId, ct))
            .Where(x => x.Status == ParticipationStatus.Confirmed && stays.ContainsKey(x.PersonId))
            .Select(x => new MealProposer(x.PersonId, x.Name, stays[x.PersonId].Arrival, stays[x.PersonId].LastDay)).ToArray();
        return new(eventId, ev.Name, ev.TimeZoneId, proposals.OrderBy(x => x.Day).ThenBy(x => x.Meal).ThenBy(x => x.CreatedAtUtc)
            .Select(x => new MealProposalEntry(x.Id, x.PersonId, people.GetValueOrDefault(x.PersonId, "Partecipante"),
                x.Day, x.Meal, x.DishName, x.OffersToCook, x.CreatedAtUtc, x.WithdrawnAtUtc, entered.GetValueOrDefault(x.Id))).ToArray(),
            await CollectionOpenAsync(eventId, ct), proposers);
    }

    /// <summary>Same rules as !proponi, entered by an organizer on behalf of a participant.</summary>
    public Task<Guid> AddAsync(Guid actorId, Guid eventId, MealProposalInput input, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            // The page generates the identifier: a repeated submission must not create a second proposal.
            if (await store.FindAsync<MealProposal>(eventId, input.Id, token) is { } existing)
                return existing.PersonId == input.PersonId && existing.Day == input.Day && existing.Meal == input.Meal
                    && existing.DishName == input.DishName?.Trim() && existing.OffersToCook == input.OffersToCook ? input.Id
                    : throw new LocalConflictException("Questa proposta era già stata registrata con dati diversi. Ricarica la pagina.");
            if (!await CollectionOpenAsync(eventId, token)) throw new LocalValidationException("La raccolta delle proposte è chiusa.");
            var participant = (await store.ParticipationsAsync(eventId, token)).SingleOrDefault(x => x.PersonId == input.PersonId)
                ?? throw new LocalValidationException("Il partecipante non appartiene all'evento.");
            if (participant.Status != ParticipationStatus.Confirmed)
                throw new LocalValidationException("Per proporre un piatto serve la presenza confermata della persona.");
            var stay = await store.FindAsync<AttendanceStay>(eventId, input.PersonId, token)
                ?? throw new LocalValidationException("Per proporre un piatto servono le date del soggiorno della persona.");
            if (input.Day < stay.Arrival || input.Day > stay.LastDay)
                throw new LocalValidationException($"Giorno fuori dal soggiorno di {participant.Name}, dal {stay.Arrival:dd/MM/yyyy} al {stay.LastDay:dd/MM/yyyy}.");
            var ev = await store.EventAsync(eventId, token) ?? throw new LocalAccessException();
            var eventDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
            if (Math.Abs(input.Day.DayNumber - eventDay.DayNumber) > 31)
                throw new LocalValidationException($"Scegli un giorno dal {eventDay.AddDays(-31):dd/MM/yyyy} al {eventDay.AddDays(31):dd/MM/yyyy}.");
            if (string.IsNullOrWhiteSpace(input.DishName) || input.DishName.Trim().Length > 200)
                throw new LocalValidationException("Scrivi il nome del piatto, massimo 200 caratteri.");
            store.Add(new MealProposal(eventId, input.PersonId, input.Day, input.Meal, input.DishName, input.OffersToCook,
                clock.GetUtcNow().UtcDateTime, input.Id));
            operations.Audit(eventId, actorId, input.Id, Module, FromPortal);
            await store.SaveAsync(token); return input.Id;
        }, ct);

    private async Task<bool> CollectionOpenAsync(Guid eventId, CancellationToken ct)
    {
        var cycles = await store.ListAsync<MealVotingCycle>(eventId, ct);
        return cycles.Count == 0 || cycles.Any(x => x.State == MealVotingState.Collection);
    }
}
