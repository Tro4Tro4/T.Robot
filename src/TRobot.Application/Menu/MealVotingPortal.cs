using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.Menu;

public sealed record MealPersonBallots(Guid EventId, string EventName, Guid PersonId, string PersonName, string? RegisteredFor,
    IReadOnlyList<MealBallotPage> Ballots);

// Organizer side of !preferenze: same eligibility, revisions and history as the private dialogue.
public sealed partial class MealVotingService
{
    private const string PortalAction = "PreferencesSavedFromPortal";

    /// <summary>Confirmed people whose preferences can be registered: adults, and children linked to an adult.</summary>
    public async Task<IReadOnlyList<MealVotingPerson>> ReadPortalPeopleAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var members = await store.ListAsync<HouseholdMember>(eventId, ct); var people = await store.ParticipationsAsync(eventId, ct);
        return people.Where(x => x.Status == ParticipationStatus.Confirmed && FindVoter(members, people, x.PersonId) is not null)
            .Select(x => new MealVotingPerson(x.PersonId, x.Name, members.Single(m => m.IsActive && m.PersonId == x.PersonId).Kind)).ToArray();
    }

    public async Task<MealPersonBallots> ReadPersonBallotsAsync(Guid actorId, Guid eventId, Guid personId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var voter = await VoterAsync(eventId, personId, ct);
        var people = (await store.ParticipationsAsync(eventId, ct)).ToDictionary(x => x.PersonId, x => x.Name);
        var cycle = Current(await store.ListAsync<MealVotingCycle>(eventId, ct));
        if (cycle?.State != MealVotingState.Open) throw new LocalValidationException("La votazione non è aperta.");
        var ballots = new List<MealBallotPage>();
        foreach (var slot in (await PublishedAsync(eventId, cycle.Id, ct)).Select(x => (x.Day, x.Meal)).Distinct())
            ballots.Add(await ReadBallotAsync(actorId, eventId, voter, personId, slot.Day, slot.Meal, ct));
        return new(eventId, (await store.EventAsync(eventId, ct))!.Name, personId, people[personId], voter == personId ? null : people[voter], ballots);
    }

    /// <summary>The voter is derived from the household, never accepted from the page.</summary>
    public Task<int> SaveFromPortalAsync(Guid actorId, Guid eventId, MealPreferenceInput input, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token => await SavePreferencesInTransactionAsync(actorId, eventId,
            input with { VoterId = await VoterAsync(eventId, input.PersonId, token) }, token, fromPortal: true), ct);

    private async Task<Guid> VoterAsync(Guid eventId, Guid personId, CancellationToken ct) =>
        FindVoter(await store.ListAsync<HouseholdMember>(eventId, ct), await store.ParticipationsAsync(eventId, ct), personId)
        ?? throw new LocalValidationException("Per registrare le preferenze la persona deve essere classificata come adulto, oppure come bambino collegato a un genitore dell'evento.");

    private static Guid? FindVoter(IReadOnlyList<HouseholdMember> members, IReadOnlyList<LocalParticipation> people, Guid personId)
    {
        var own = members.Where(x => x.IsActive && x.PersonId == personId).ToArray();
        if (own.Length != 1 || people.All(x => x.PersonId != personId)) return null;
        if (own[0].Kind == HouseholdMemberKind.Adult) return personId;
        var parent = members.SingleOrDefault(x => x.IsActive && x.Id == own[0].CompanionOfMemberId
            && x.HouseholdId == own[0].HouseholdId && x.Kind == HouseholdMemberKind.Adult);
        return parent is not null && people.Any(x => x.PersonId == parent.PersonId)
            && members.Count(x => x.IsActive && x.PersonId == parent.PersonId) == 1 ? parent.PersonId : null;
    }

    private async Task<IReadOnlyDictionary<Guid, string>> PortalAuthorsAsync(Guid eventId, IReadOnlyList<MealPreferenceChange> changes, CancellationToken ct)
    {
        if (changes.Count == 0) return new Dictionary<Guid, string>();
        var people = (await store.PeopleAsync(eventId, ct)).ToDictionary(x => x.Id, x => x.Name); var ids = changes.Select(x => x.Id).ToHashSet();
        return (await store.ListAsync<LocalAudit>(eventId, ct)).Where(x => x.Action == PortalAction && ids.Contains(x.EntityId))
            .ToDictionary(x => x.EntityId, x => people.GetValueOrDefault(x.ActorId, "un organizzatore"));
    }
}
