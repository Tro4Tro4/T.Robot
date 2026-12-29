using System.Security.Cryptography;
using System.Text;
using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed record FamilyOption(Guid HouseholdId, string Name, int People);
public sealed record FamilyMemberRow(Guid PersonId, string Name, HouseholdMemberKind Kind, ParticipationStatus Status, AttendanceStay? Stay, Guid? ParentId);
public sealed record FamilyAttendancePage(Guid EventId, string EventName, Guid HouseholdId, string HouseholdName, bool AskStayDates,
    DateOnly EventDay, int EventDays, IReadOnlyList<FamilyMemberRow> Members, string Snapshot);
public sealed record FamilyAttendanceInput(Guid HouseholdId, IReadOnlyList<Guid> PersonIds, ParticipationStatus Status,
    DateOnly? Arrival, int? Days, string? Snapshot, bool Confirmed);

// Organizer side of the "tutta la famiglia" answers. It must work with the gateway disabled, so it uses its own snapshot.
public sealed partial class WhatsAppService
{
    public async Task<IReadOnlyList<FamilyOption>> FamiliesAsync(Guid actorId, Guid eventId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var people = (await store.ParticipantsAsync(eventId, ct)).Select(x => x.Id).ToHashSet();
        var members = (await store.ListAsync<HouseholdMember>(eventId, ct)).Where(x => x.IsActive && people.Contains(x.PersonId)).ToLookup(x => x.HouseholdId);
        return (await store.ListAsync<Household>(eventId, ct)).Where(x => members[x.Id].Count() > 1)
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => new FamilyOption(x.Id, x.Name, members[x.Id].Count())).ToArray();
    }

    public async Task<FamilyAttendancePage> FamilyAttendanceAsync(Guid actorId, Guid eventId, Guid householdId, CancellationToken ct = default)
    {
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var household = await store.FindAsync<Household>(eventId, householdId, ct) ?? throw new LocalAccessException();
        var settings = await store.FindAsync<AttendanceCollectionSettings>(eventId, eventId, ct);
        var people = (await store.ParticipationsAsync(eventId, ct)).ToDictionary(x => x.PersonId);
        var stays = (await store.ListAsync<AttendanceStay>(eventId, ct)).ToDictionary(x => x.Id);
        var members = (await store.ListAsync<HouseholdMember>(eventId, ct))
            .Where(x => x.IsActive && x.HouseholdId == householdId && people.ContainsKey(x.PersonId)).OrderBy(x => x.Id).ToArray();
        var value = $"{ev.Id}:{ev.StartsAtUtc.Ticks}:{ev.TimeZoneId};{settings?.AskStayDates}:{settings?.EventDays};{householdId};" + string.Join(';',
            members.Select(x => $"{x.Id}:{x.PersonId}:{x.Revision}:{people[x.PersonId].Status}:{stays.GetValueOrDefault(x.PersonId)?.Revision}"));
        var eventDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
        return new(eventId, ev.Name, householdId, household.Name, settings?.AskStayDates ?? true, eventDay, settings?.EventDays ?? 1,
            members.OrderBy(x => x.Kind).ThenBy(x => people[x.PersonId].Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => new FamilyMemberRow(x.PersonId, people[x.PersonId].Name, x.Kind, people[x.PersonId].Status, stays.GetValueOrDefault(x.PersonId),
                    members.SingleOrDefault(m => m.Id == x.CompanionOfMemberId)?.PersonId)).ToArray(),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))));
    }

    /// <summary>
    /// Registra la stessa risposta per i componenti scelti di un nucleo. "Confermato" salva anche le date, come nel dialogo
    /// WhatsApp; "forse" e "assente" conservano i soggiorni gia' registrati. Restituisce quante persone sono cambiate.
    /// </summary>
    public Task<int> SaveFamilyAttendanceAsync(Guid actorId, Guid eventId, FamilyAttendanceInput input, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            Confirm(input.Confirmed);
            if (input.Status is not (ParticipationStatus.Confirmed or ParticipationStatus.Undecided or ParticipationStatus.Absent))
                throw new LocalValidationException("Scegli Confermato, Indeciso o Assente.");
            var page = await FamilyAttendanceAsync(actorId, eventId, input.HouseholdId, token);
            if (page.Snapshot != input.Snapshot)
                throw new LocalConflictException("Presenze, date o nucleo sono cambiati. Controlla i dati aggiornati e riprova.");
            var selected = input.PersonIds.Distinct().ToArray();
            if (selected.Length == 0) throw new LocalValidationException("Scegli almeno una persona.");
            if (selected.Any(id => page.Members.All(x => x.PersonId != id))) throw new LocalValidationException("Una persona non appartiene più al nucleo.");
            var confirming = input.Status == ParticipationStatus.Confirmed;
            var (arrival, days) = page.AskStayDates ? (input.Arrival, input.Days) : (page.EventDay, page.EventDays);
            if (confirming)
            {
                if (arrival is null || days is null) throw new LocalValidationException("Indica arrivo e giorni.");
                if (Math.Abs(arrival.Value.DayNumber - page.EventDay.DayNumber) > 31)
                    throw new LocalValidationException($"L'arrivo deve essere fra il {page.EventDay.AddDays(-31):dd/MM/yyyy} e il {page.EventDay.AddDays(31):dd/MM/yyyy}.");
                if (days is < 1 or > 31) throw new LocalValidationException("I giorni devono essere da 1 a 31.");
            }
            var now = clock.GetUtcNow().UtcDateTime; var operation = Guid.NewGuid(); var changed = 0;
            // Un dialogo WhatsApp aperto non deve sovrascrivere la risposta registrata: vale anche per quello del genitore, che risponde per i figli.
            foreach (var personId in selected.Concat(page.Members.Where(x => selected.Contains(x.PersonId)).Select(x => x.ParentId).OfType<Guid>()).Distinct())
                await CloseAttendanceAsync(eventId, personId, token);
            foreach (var personId in selected)
            {
                var participant = await identities.ParticipantAsync(eventId, personId, token) ?? throw new LocalAccessException();
                var previous = participant.Status; var touched = participant.ChangeStatus(input.Status, now);
                if (touched)
                    store.Add(new ParticipationReceipt(eventId, personId, actorId, $"organizer-family-{operation:N}-{personId:N}", previous, input.Status, now, AttendanceOrigin.Organizer));
                if (confirming)
                {
                    var stay = await store.FindAsync<AttendanceStay>(eventId, personId, token);
                    if (stay is null || stay.Arrival != arrival || stay.Days != days)
                    {
                        var change = new AttendanceStayChange(eventId, personId, actorId, actorId, stay?.Arrival, stay?.Days, previous, arrival!.Value, days!.Value, now);
                        if (stay is null) { stay = new(eventId, personId); store.Add(stay); }
                        stay.Set(arrival.Value, days.Value); store.Add(change); touched = true;
                        operations.Audit(eventId, actorId, change.Id, "Attendance", "StaySavedFromPortal");
                    }
                }
                if (touched) changed++;
            }
            await store.SaveAsync(token); return changed;
        }, ct);
}
