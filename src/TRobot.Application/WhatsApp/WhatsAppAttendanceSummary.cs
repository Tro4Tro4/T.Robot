using System.Globalization;
using TRobot.Application.Attendance;
using TRobot.Application.Local;
using TRobot.Application.Simulation;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    private async Task<string> AttendanceSummaryReplyAsync(Guid eventId, int page, CancellationToken ct, DateOnly? day = null)
    {
        // Event-scoped participation is the source of truth: a sender's confirmation never
        // implies confirmation of their family, and an alias is not needed to be counted.
        var people = (await store.ParticipationsAsync(eventId, ct)).DistinctBy(x => x.PersonId).ToArray();
        var confirmed = people.Where(x => x.Status == ParticipationStatus.Confirmed).Select(x => x.PersonId).ToHashSet();
        var fixedDates = await AttendanceSettingsAsync(eventId, ct) is { AskStayDates: false };
        var stays = await WithImplicitStaysAsync(eventId, confirmed,
            (await store.ListAsync<AttendanceStay>(eventId, ct)).ToDictionary(x => x.Id), ct);
        var missingStays = confirmed.Count(x => !stays.ContainsKey(x));
        if (day.HasValue)
            confirmed.RemoveWhere(x => !stays.TryGetValue(x, out var stay) || stay.Arrival > day.Value || stay.LastDay < day.Value);
        var members = (await store.ListAsync<HouseholdMember>(eventId, ct))
            .Where(x => x.IsActive && confirmed.Contains(x.PersonId)).ToArray();
        // Chi non ha un nucleo attivo (o una classificazione) e' un adulto: i bambini sono solo quelli dichiarati nei nuclei.
        var children = members.Count(x => x.Kind == HouseholdMemberKind.Child);
        var adults = confirmed.Count - children;
        var summaryCommand = day.HasValue ? "!riepilogo " + day.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "!riepilogo";
        var blocks = (await store.ListAsync<Household>(eventId, ct))
            .OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Id)
            .Select(h => (Household: h, Members: members.Where(x => x.HouseholdId == h.Id).ToArray()))
            .Where(x => x.Members.Length > 0)
            .Select(x => $"🏡 *{OperationalListText.PublicText(x.Household.Name)}*\n"
                + $"{Count(x.Members.Length, "confermato", "confermati")} · {Count(x.Members.Count(m => m.Kind == HouseholdMemberKind.Adult), "adulto", "adulti")} · {Count(x.Members.Count(m => m.Kind == HouseholdMemberKind.Child), "bambino", "bambini")}")
            .ToArray();
        var pages = Math.Max(1, (blocks.Length + 4) / 5);
        if (page > pages) return $"ℹ️ Pagina inesistente. Come la tua mira.\n{PagesAvailable(pages)} Riparti da:\n{summaryCommand} 1";
        var dateHeading = day.HasValue ? " · " + day.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "";
        // Quote di partecipazione: solo totali aggregati, mai importi individuali. Nel riepilogo giornaliero non c'entrano.
        var fees = day.HasValue ? null : await ParticipationFeeService.ComputeAsync(store, eventId, ct);
        var feesTotals = fees is null ? "" : AttendanceFeesTotals(fees);
        string Compose(string extras) => $"🎉 *PRESENZE{dateHeading} · Pagina {Number(page)}/{Number(pages)}*\n\n"
            + $"✅ Confermati: {Number(confirmed.Count)}\n👥 Adulti: {Number(adults)} · Bambini: {Number(children)}\n"
            + $"🤔 Indecisi: {Number(people.Count(x => x.Status == ParticipationStatus.Undecided))} · Assenti: {Number(people.Count(x => x.Status == ParticipationStatus.Absent))} · Senza risposta: {Number(people.Count(x => x.Status == ParticipationStatus.NoResponse))}\n"
            + (fixedDates ? "" : $"🧳 Confermati con soggiorno da completare: {Number(missingStays)}" + (day.HasValue ? " (esclusi dal giorno)" : "") + "\n")
            + "\n"
            + (extras.Length == 0 ? "" : extras + "\n\n")
            + (blocks.Length == 0 ? "Nessun nucleo con presenze confermate per ora." : string.Join("\n\n", blocks.Skip((page - 1) * 5).Take(5)))
            + (page < pages ? $"\n\n➡️ Pagina successiva:\n{summaryCommand} {Number(page + 1)}" : "")
            + (confirmed.Count == 0 ? "\n\n🤖 Zero umani. Una festa di soli robot: perfetta." : "\n\n🔥 Tutti questi umani e nemmeno uno alla mia altezza.");
        // Totali delle domande aggiuntive solo in prima pagina, e solo se il messaggio resta nel limite di WhatsApp.
        var reply = Compose("");
        if (page == 1)
        {
            var extras = string.Join("\n\n", new[] { await AttendanceQuestionTotalsAsync(eventId, confirmed, ct), feesTotals }
                .Where(x => x.Length > 0));
            if (extras.Length > 0 && Compose(extras).Length <= 2000) reply = Compose(extras);
        }
        if (reply.Length > 2000) throw new LocalValidationException("Riepilogo troppo lungo per la risposta WhatsApp.");
        return reply;
    }

    private static string AttendanceFeesTotals(ParticipationFeeOverview fees)
    {
        if (!fees.Configured) return "";
        var text = "💶 *Quote di partecipazione*\n"
            + $"👤 Adulti: {Number(fees.Adults)} · 🧒 Bambini: {Number(fees.Children)} · 🎟️ Con supplemento: {Number(fees.WithSurcharge)}\n"
            + $"💰 Totale: {Eur(fees.Total)}";
        if (fees.Pending > 0)
            text += $"\n⚠️ Da definire: {Number(fees.Pending)} (supplemento non addebitato)";
        return text;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Count(int value, string one, string many) => $"{Number(value)} {(value == 1 ? one : many)}";
    private static string PagesAvailable(int pages) => pages == 1 ? "Disponibile 1 pagina." : $"Disponibili {Number(pages)} pagine.";
}
