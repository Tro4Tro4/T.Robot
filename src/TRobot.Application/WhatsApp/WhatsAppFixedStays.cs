using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    /// <summary>
    /// Con le date fisse la presenza vale per i giorni dell'evento: crea il soggiorno mancante dei partecipanti gia'
    /// confermati (per esempio presenze ricostruite o confermate prima dell'opzione). Non tocca i soggiorni esistenti.
    /// </summary>
    public Task<int> CompleteFixedStaysAsync(Guid actorId, Guid eventId, bool confirmed, CancellationToken ct = default)
    {
        Confirm(confirmed);
        return operations.ChangeAsync(actorId, eventId, async token =>
        {
            if (await AttendanceSettingsAsync(eventId, token) is not { AskStayDates: false } settings)
                throw new LocalValidationException("Disponibile solo quando le date seguono l'evento.");
            var ev = await store.EventAsync(eventId, token) ?? throw new LocalAccessException();
            var eventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
            var withStay = (await store.ListAsync<AttendanceStay>(eventId, token)).Select(x => x.Id).ToHashSet();
            var missing = (await store.ParticipationsAsync(eventId, token)).DistinctBy(x => x.PersonId)
                .Where(x => x.Status == ParticipationStatus.Confirmed && !withStay.Contains(x.PersonId)).ToArray();
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var person in missing)
            {
                var stay = new AttendanceStay(eventId, person.PersonId);
                stay.Set(eventDate, settings.EventDays); store.Add(stay);
                var change = new AttendanceStayChange(eventId, person.PersonId, actorId, actorId, null, null,
                    ParticipationStatus.Confirmed, eventDate, settings.EventDays, now);
                store.Add(change); operations.Audit(eventId, actorId, change.Id, "Attendance", "StayCompletedFromEvent");
            }
            if (missing.Length > 0) await store.SaveAsync(token);
            return missing.Length;
        }, ct);
    }

    /// <summary>
    /// Con le date fisse un confermato senza soggiorno salvato e' comunque presente per i giorni dell'evento:
    /// restituisce i soggiorni impliciti (non persistiti) da affiancare a quelli esistenti. Vuoto se le date si chiedono.
    /// </summary>
    private async Task<Dictionary<Guid, AttendanceStay>> WithImplicitStaysAsync(Guid eventId, IEnumerable<Guid> confirmed,
        Dictionary<Guid, AttendanceStay> stays, CancellationToken ct)
    {
        if (await AttendanceSettingsAsync(eventId, ct) is not { AskStayDates: false } settings) return stays;
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var eventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
        foreach (var id in confirmed.Where(x => !stays.ContainsKey(x)).ToArray())
        {
            var stay = new AttendanceStay(eventId, id); stay.Set(eventDate, settings.EventDays); stays[id] = stay;
        }
        return stays;
    }

    /// <summary>Totali per risposta delle domande attive, tra le persone indicate (solo conteggi, nessun nome).</summary>
    private async Task<string> AttendanceQuestionTotalsAsync(Guid eventId, IReadOnlySet<Guid> people, CancellationToken ct)
    {
        var (active, options) = await ActiveAttendanceQuestionsAsync(eventId, ct);
        if (active.Count == 0) return "";
        var answers = await store.ListAsync<AttendanceAnswer>(eventId, ct);
        var blocks = active.Select(question =>
        {
            var given = answers.Where(a => a.QuestionId == question.Id && people.Contains(a.PersonId)).ToArray();
            var lines = options.Where(o => o.QuestionId == question.Id).OrderBy(o => o.Position)
                .Select(o => $"• {o.Text}: {Number(given.Count(a => a.OptionId == o.Id))}").ToList();
            var none = people.Count - given.Select(a => a.PersonId).Distinct().Count();
            if (none > 0) lines.Add($"• Senza risposta: {Number(none)}");
            return $"❓ *{question.Text}*\n" + string.Join('\n', lines);
        });
        return string.Join("\n\n", blocks);
    }
}
