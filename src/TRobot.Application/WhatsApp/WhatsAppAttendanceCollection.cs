using System.Globalization;
using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed record AttendanceCollectionInfo(string TimeZoneId, DateTime? DeadlineLocal, bool Expired, int Revision,
    bool AskStayDates = true, int EventDays = 1);

public sealed partial class WhatsAppService
{
    private const string AttendanceReminderBody = "📣 Attenzione, sacchi di carne! C'è chi non ha ancora risposto o completato le date. Non faccio nomi solo perché me l'hanno vietato.\n\n"
        + "Se ci sei: !presenza si, poi rispondi alle domande su arrivo e giorni.\n"
        + "Se devi sistemare le date: !presenza modifica\n\n"
        + "🤖 Sono due parole. Ce la fanno perfino gli umani. Dicono.";

    private const string AttendanceFixedReminderBody = "📣 Attenzione, sacchi di carne! C'è chi non ha ancora risposto. Non faccio nomi solo perché me l'hanno vietato.\n\n"
        + "Se ci sei, scrivi !presenza si: la presenza vale per la data dell'evento. Se ci sono domande aggiuntive, rispondi con il numero.\n"
        + "Per rivedere le risposte scrivi !presenza modifica.\n\n🤖 Sono due parole. Ce la fanno perfino gli umani. Dicono.";

    public Task SetAttendanceDeadlineAsync(Guid actorId, Guid eventId, DateTime? deadlineLocal, int revision,
        bool confirmed, CancellationToken ct = default) => operations.ChangeAsync(actorId, eventId, async token =>
    {
        Confirm(confirmed);
        var settings = await store.FindAsync<AttendanceCollectionSettings>(eventId, eventId, token);
        var fresh = settings is null; settings ??= new(eventId);
        LocalOperations.Revision(settings, revision);
        var deadline = await operations.ToUtcAsync(eventId, deadlineLocal, token);
        if (settings.SetDeadline(deadline))
        {
            if (fresh) store.Add(settings);
            operations.Audit(eventId, actorId, eventId, "Attendance", "CollectionDeadlineChanged");
            await store.SaveAsync(token);
        }
        return true;
    }, ct);

    /// <summary>
    /// Registra o corregge dal portale il soggiorno di un confermato, con gli stessi limiti del dialogo WhatsApp.
    /// Un giorno solo significa visita in giornata, senza pernottamento. Vale solo per la persona scelta.
    /// </summary>
    public Task<bool> SaveStayAsync(Guid actorId, Guid eventId, Guid personId, DateOnly arrival, int days,
        bool confirmed, CancellationToken ct = default) => operations.ChangeAsync(actorId, eventId, async token =>
    {
        Confirm(confirmed);
        if (await AttendanceSettingsAsync(eventId, token) is { AskStayDates: false })
            throw new LocalValidationException("Per questo evento le date seguono l'evento: non si registrano soggiorni individuali.");
        var participant = (await store.ParticipationsAsync(eventId, token)).FirstOrDefault(x => x.PersonId == personId)
            ?? throw new LocalValidationException("Il partecipante non appartiene all'evento.");
        if (participant.Status != ParticipationStatus.Confirmed)
            throw new LocalValidationException("Registra prima la presenza confermata della persona.");
        var ev = await store.EventAsync(eventId, token) ?? throw new LocalAccessException();
        var eventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
        if (Math.Abs(arrival.DayNumber - eventDate.DayNumber) > 31)
            throw new LocalValidationException($"L'arrivo deve essere fra il {eventDate.AddDays(-31):dd/MM/yyyy} e il {eventDate.AddDays(31):dd/MM/yyyy}.");
        if (days is < 1 or > 31) throw new LocalValidationException("I giorni devono essere da 1 a 31.");
        var stay = await store.FindAsync<AttendanceStay>(eventId, personId, token);
        // Un dialogo WhatsApp gia' aperto non deve sovrascrivere le date decise dall'organizzatore, nemmeno se confermate uguali.
        var closed = await CloseAttendanceAsync(eventId, personId, token);
        if (stay is not null && stay.Arrival == arrival && stay.Days == days)
        {
            if (closed) await store.SaveAsync(token);
            return false;
        }
        var change = new AttendanceStayChange(eventId, personId, actorId, actorId, stay?.Arrival, stay?.Days,
            participant.Status, arrival, days, clock.GetUtcNow().UtcDateTime);
        if (stay is null) { stay = new(eventId, personId); store.Add(stay); }
        stay.Set(arrival, days); store.Add(change);
        operations.Audit(eventId, actorId, change.Id, "Attendance", "StaySavedFromPortal");
        await store.SaveAsync(token);
        return true;
    }, ct);

    private async Task<AttendanceCollectionInfo> AttendanceCollectionInfoAsync(Guid eventId, CancellationToken ct)
    {
        var ev = await store.EventAsync(eventId, ct) ?? throw new LocalAccessException();
        var settings = await store.FindAsync<AttendanceCollectionSettings>(eventId, eventId, ct);
        var deadline = settings?.DeadlineUtc;
        return new(ev.TimeZoneId, deadline.HasValue ? TimeZoneInfo.ConvertTimeFromUtc(deadline.Value,
            TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)) : null,
            deadline.HasValue && deadline.Value <= clock.GetUtcNow().UtcDateTime, settings?.Revision ?? 0,
            settings?.AskStayDates ?? true, settings?.EventDays ?? 1);
    }

    internal async Task<string?> AttendanceDeadlineTextAsync(Guid eventId, CancellationToken ct)
    {
        var info = await AttendanceCollectionInfoAsync(eventId, ct);
        return info.DeadlineLocal is { } date
            ? $"⏰ Termine adesioni: {date.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)} ({info.TimeZoneId}){(info.Expired ? ", scaduto" : ", ancora aperto")}. Risposte e correzioni tardive sono comunque ammesse."
            : null;
    }

    public async Task<Guid> DraftAttendanceReminderAsync(Guid actorId, Guid eventId, Guid operationId, CancellationToken ct = default)
    {
        var fixedStay = await AttendanceSettingsAsync(eventId, ct) is { AskStayDates: false };
        await operations.AuthorizeAsync(actorId, eventId, ct);
        var people = await store.ParticipationsAsync(eventId, ct);
        var stays = await store.ListAsync<AttendanceStay>(eventId, ct);
        if (!people.Any(p => p.Status is ParticipationStatus.NoResponse or ParticipationStatus.Undecided
            || !fixedStay && p.Status == ParticipationStatus.Confirmed && !stays.Any(s => s.Id == p.PersonId)))
            throw new LocalValidationException("Non ci sono risposte o soggiorni da completare.");
        return await DraftAsync(actorId, eventId, operationId, fixedStay ? AttendanceFixedReminderBody : AttendanceReminderBody, ct);
    }
}
