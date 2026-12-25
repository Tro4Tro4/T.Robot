using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.Attendance;

/// <summary>Quota di una persona: importo calcolato, supplementi delle risposte e motivo di un eventuale "da definire".</summary>
public sealed record ParticipationFeeLine(Guid PersonId, string Name, bool IsChild, bool HasSurcharge, bool SurchargePending,
    decimal Surcharge, decimal Amount, string? Note);

public sealed record ParticipationFeeOverview(Guid EventId, string EventName, bool Configured, decimal AdultAmount, decimal ChildAmount,
    int SettingsRevision, IReadOnlyList<ParticipationFeeLine> Lines, int Adults, int Children, int WithSurcharge,
    int Pending, decimal Total, int Undecided, int Absent, int WithoutResponse);

/// <summary>
/// Unico calcolo della quota di partecipazione, condiviso da portale e WhatsApp. La quota e' l'importo adulto o bambino
/// piu' la somma dei costi delle risposte scelte: nessun significato dipende dal testo della risposta.
/// I totali derivano sempre dalle presenze confermate e non vengono salvati.
/// </summary>
public sealed class ParticipationFeeService(ILocalStore store, LocalOperations operations)
{
    public Task<ParticipationFeeOverview> OverviewAsync(Guid actorId, Guid eventId, CancellationToken ct = default) =>
        operations.ChangeEvenIfClosedAsync(actorId, eventId, token => ComputeAsync(store, eventId, token), ct);

    /// <summary>Calcolo senza autorizzazione: il chiamante l'ha gia' verificata (pagina e comando privato).</summary>
    internal static async Task<ParticipationFeeOverview> ComputeAsync(ILocalStore store, Guid eventId, CancellationToken ct)
    {
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var settings = await store.FindAsync<ParticipationFeeSettings>(eventId, eventId, ct);
        var adult = settings?.AdultAmount ?? 0m;
        var child = settings?.ChildAmount ?? 0m;
        var configured = settings is not null && (adult > 0m || child > 0m);

        var people = (await store.ParticipationsAsync(eventId, ct)).DistinctBy(x => x.PersonId).ToArray();
        var confirmed = people.Where(x => x.Status == ParticipationStatus.Confirmed).ToArray();
        // Bambino = classificazione attiva del nucleo; chi non ha nucleo o classificazione e' un adulto (regola del riepilogo).
        var children = (await store.ListAsync<HouseholdMember>(eventId, ct))
            .Where(x => x.IsActive && x.Kind == HouseholdMemberKind.Child).Select(x => x.PersonId).ToHashSet();
        var activeQuestions = (await store.ListAsync<AttendanceQuestion>(eventId, ct)).Where(x => x.IsActive)
            .Select(x => x.Id).ToHashSet();
        // Ogni risposta puo' avere un costo, impostato dal portale: si sommano i costi delle risposte effettivamente date.
        var priced = (await store.ListAsync<AttendanceQuestionOption>(eventId, ct))
            .Where(x => x.Surcharge > 0m && activeQuestions.Contains(x.QuestionId)).ToArray();
        var priceByOption = priced.ToDictionary(x => x.Id, x => x.Surcharge);
        var pricedQuestions = priced.Select(x => x.QuestionId).ToHashSet();
        var answers = (await store.ListAsync<AttendanceAnswer>(eventId, ct)).ToArray();
        var byPerson = answers.GroupBy(x => x.PersonId).ToDictionary(g => g.Key, g => g.ToArray());

        var lines = new List<ParticipationFeeLine>();
        if (configured)
        {
            foreach (var person in confirmed.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var isChild = children.Contains(person.PersonId);
                var given = byPerson.GetValueOrDefault(person.PersonId) ?? [];
                var surcharge = given.Sum(x => priceByOption.GetValueOrDefault(x.OptionId));
                // Risposta mancante a una domanda che puo' cambiare l'importo: il supplemento non si addebita e la persona e' da definire.
                var answered = given.Select(x => x.QuestionId).ToHashSet();
                var pending = pricedQuestions.Any(x => !answered.Contains(x));
                lines.Add(new(person.PersonId, person.Name, isChild, surcharge > 0m, pending, surcharge,
                    ParticipationFeeRules.Total(adult, child, isChild, surcharge),
                    pending ? "Risposta a costo da definire: supplemento non addebitato" : null));
            }
        }

        return new(eventId, ev.Name, configured, adult, child, settings?.Revision ?? 0, lines,
            lines.Count(x => !x.IsChild), lines.Count(x => x.IsChild), lines.Count(x => x.HasSurcharge), lines.Count(x => x.SurchargePending),
            lines.Sum(x => x.Amount),
            people.Count(x => x.Status == ParticipationStatus.Undecided), people.Count(x => x.Status == ParticipationStatus.Absent),
            people.Count(x => x.Status == ParticipationStatus.NoResponse));
    }

    /// <summary>Salva gli importi base dell'evento: adulto e bambino.</summary>
    public Task<bool> SetFeesAsync(Guid actorId, Guid eventId, decimal adultAmount, decimal childAmount,
        int revision, bool confirmed, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            Confirm(confirmed);
            ParticipationFeeRules.Amount(adultAmount); ParticipationFeeRules.Amount(childAmount);
            var settings = await store.FindAsync<ParticipationFeeSettings>(eventId, eventId, token);
            var fresh = settings is null; settings ??= new(eventId);
            LocalOperations.Revision(settings, revision);
            var changed = settings.Update(adultAmount, childAmount);
            if (fresh) store.Add(settings);
            if (!fresh && !changed) return false;
            operations.Audit(eventId, actorId, eventId, "Attendance", "ParticipationFeesChanged");
            await store.SaveAsync(token); return true;
        }, ct);

    /// <summary>Imposta il costo aggiuntivo di una risposta a una domanda: vale per chiunque la scelga.</summary>
    public Task<bool> SetOptionCostAsync(Guid actorId, Guid eventId, Guid optionId, decimal surcharge, int revision,
        bool confirmed, CancellationToken ct = default) =>
        operations.ChangeAsync(actorId, eventId, async token =>
        {
            Confirm(confirmed);
            var option = await store.FindAsync<AttendanceQuestionOption>(eventId, optionId, token) ?? throw new LocalAccessException();
            LocalOperations.Revision(option, revision);
            if (!option.SetSurcharge(surcharge)) return false;
            operations.Audit(eventId, actorId, option.Id, "Attendance", "QuestionOptionCostChanged");
            await store.SaveAsync(token); return true;
        }, ct);

    private static void Confirm(bool confirmed)
    { if (!confirmed) throw new LocalValidationException("Conferma esplicitamente l'operazione."); }
}
