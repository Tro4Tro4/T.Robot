using System.Text.RegularExpressions;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    private static bool AttendanceCandidate(string text) => Regex.IsMatch(text.Trim(), @"^(?:\d{1,2}[/\.\-]\d{1,2}(?:[/\.\-]\d{4})?|\d{1,3}|s[iì]|no)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static string SafeAttendanceName(string text) => new(text.Where(c => !char.IsControl(c)
        && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format && c is not '*' and not '_' and not '~' and not '`' and not '@').Take(80).ToArray());

    private async Task<string> StartAttendanceAsync(WhatsAppConnection connection, EventParticipant participant, DateTime now, CancellationToken ct)
    {
        if (await IsAttendanceChildAsync(connection.EventId, participant.PersonId, ct))
        {
            await CloseAttendanceAsync(connection.EventId, participant.PersonId, ct);
            return "👨‍👩‍👧 Per le date dei bambini risponde il genitore collegato al nucleo. Comanda lui, o almeno ci crede: chiedigli di completare !presenza si oppure !presenza modifica.";
        }
        var dialogue = await store.FindAsync<AttendanceDialogue>(connection.EventId, participant.PersonId, ct);
        if (dialogue is null) { dialogue = new(connection.EventId, participant.PersonId); store.Add(dialogue); }
        dialogue.Start(connection.ActorId!.Value, connection.GroupId!, connection.Revision, now);
        var name = (await store.ParticipantsAsync(connection.EventId, ct)).Single(x => x.Id == participant.PersonId).Name;
        var settings = await AttendanceSettingsAsync(connection.EventId, ct);
        if (settings is { AskStayDates: false })
            return await WithAttendanceDeadlineAsync(connection.EventId, await StartFixedStayAsync(connection, participant, dialogue, settings, name, now, ct), ct);
        return await WithAttendanceDeadlineAsync(connection.EventId, $"🎉 {SafeAttendanceName(name)}, ci sei! Pazienza, la festa sopravviverà. Quando arrivi?\nScrivi gg/mm oppure gg/mm/aaaa.\n!annulla interrompe i dettagli.", ct);
    }

    private async Task<string> WithAttendanceDeadlineAsync(Guid eventId, string text, CancellationToken ct)
    {
        var deadline = await AttendanceDeadlineTextAsync(eventId, ct);
        return deadline is null ? text : text + "\n\n" + deadline;
    }

    private async Task<Guid?> AttendanceHouseholdAsync(Guid eventId, Guid personId, CancellationToken ct)
    {
        var members = await store.ListAsync<HouseholdMember>(eventId, ct);
        var participants = await store.ParticipantsAsync(eventId, ct);
        var own = members.Where(x => x.IsActive && x.PersonId == personId).ToArray();
        return own.Length == 1 && own[0].Kind == HouseholdMemberKind.Adult
            && members.Any(x => x.IsActive && x.HouseholdId == own[0].HouseholdId && x.PersonId != personId
                && participants.Any(p => p.Id == x.PersonId)) ? own[0].HouseholdId : null;
    }

    private async Task<string> StartAttendanceEditAsync(WhatsAppConnection connection, EventParticipant participant, DateTime now, CancellationToken ct)
    {
        if (await IsAttendanceChildAsync(connection.EventId, participant.PersonId, ct))
            return "👨‍👩‍👧 Le date dei bambini seguono il genitore collegato al nucleo: la modifica va confermata da lui.";
        if (participant.Status != ParticipationStatus.Confirmed)
            return "ℹ️ Vuoi modificare una presenza che non esiste? Ambizioso. Prima scrivi !presenza si, poi parliamo di date.";
        var dialogue = await store.FindAsync<AttendanceDialogue>(connection.EventId, participant.PersonId, ct);
        if (dialogue is null) { dialogue = new(connection.EventId, participant.PersonId); store.Add(dialogue); }
        if (await AttendanceSettingsAsync(connection.EventId, ct) is { AskStayDates: false } fixedSettings)
        {
            dialogue.Start(connection.ActorId!.Value, connection.GroupId!, connection.Revision, now);
            if (await store.FindAsync<AttendanceStay>(connection.EventId, participant.PersonId, ct) is null)
            {
                // Presenza confermata senza soggiorno (per esempio ricostruita): lo completa con le date dell'evento.
                var ownName = (await store.ParticipantsAsync(connection.EventId, ct)).Single(x => x.Id == participant.PersonId).Name;
                return await WithAttendanceDeadlineAsync(connection.EventId,
                    await StartFixedStayAsync(connection, participant, dialogue, fixedSettings, ownName, now, ct), ct);
            }
            // Le date seguono l'evento: si possono solo rivedere le risposte alle domande aggiuntive.
            var again = await AdvanceAttendanceQuestionAsync(connection.EventId, dialogue, null,
                "✏️ Le date seguono l'evento: puoi rivedere solo le risposte aggiuntive. Hai 15 minuti, e io ho di meglio da fare.", ct);
            return dialogue.Step == AttendanceDialogueStep.Closed
                ? "ℹ️ Per questo evento la presenza vale per la data dell'evento e non ci sono altri dettagli da modificare. Mi hai svegliato per niente." : again;
        }
        var stay = await store.FindAsync<AttendanceStay>(connection.EventId, participant.PersonId, ct);
        var household = await AttendanceHouseholdAsync(connection.EventId, participant.PersonId, ct);
        dialogue.Start(connection.ActorId!.Value, connection.GroupId!, connection.Revision, now);
        dialogue.BeginEdit(stay?.Arrival, stay?.Days, household,
            await AttendanceSnapshotAsync(connection.EventId, participant.PersonId, household, ct));
        var text = stay is null ? "🧳 Soggiorno lasciato a metà, tipico degli umani. Quando arrivi?\nScrivi gg/mm oppure gg/mm/aaaa."
            : $"✏️ Registrato: {StayText(stay.Arrival, stay.Days)}.\nGià cambiato idea? Che sorpresa. Cosa vuoi cambiare?\n1 = arrivo\n2 = durata\n3 = entrambi";
        return await WithAttendanceDeadlineAsync(connection.EventId, text + "\n!annulla conserva i dati registrati. Hai 15 minuti.", ct);
    }

    private async Task<bool> IsAttendanceChildAsync(Guid eventId, Guid personId, CancellationToken ct) =>
        (await store.ListAsync<HouseholdMember>(eventId, ct)).Any(x => x.IsActive && x.PersonId == personId && x.Kind == HouseholdMemberKind.Child);

    private async Task<List<Guid>> AttendanceIndividualTargetsAsync(Guid eventId, Guid personId, CancellationToken ct)
    {
        var members = await store.ListAsync<HouseholdMember>(eventId, ct);
        var own = members.Where(x => x.IsActive && x.PersonId == personId).ToArray();
        var targets = new List<Guid> { personId };
        if (own.Length != 1 || own[0].Kind != HouseholdMemberKind.Adult) return targets;
        var participants = (await store.ParticipantsAsync(eventId, ct)).Select(x => x.Id).ToHashSet();
        targets.AddRange(members.Where(x => x.IsActive && x.Kind == HouseholdMemberKind.Child
            && x.HouseholdId == own[0].HouseholdId && x.CompanionOfMemberId == own[0].Id
            && participants.Contains(x.PersonId)).Select(x => x.PersonId).Distinct().Order());
        return targets;
    }

    private async Task<bool> CloseAttendanceAsync(Guid eventId, Guid personId, CancellationToken ct)
    {
        var dialogue = await store.FindAsync<AttendanceDialogue>(eventId, personId, ct);
        if (dialogue is null || dialogue.Step == AttendanceDialogueStep.Closed) return false;
        dialogue.Close(); return true;
    }

    // Runs within IncomingAsync's authorized, serializable SQLite transaction; no external effects here.
    private async Task<string?> AttendanceReplyAsync(WhatsAppConnection connection, EventParticipant participant, string text, DateTime now, DateTime messageUtc, CancellationToken ct)
    {
        var dialogue = await store.FindAsync<AttendanceDialogue>(connection.EventId, participant.PersonId, ct);
        if (dialogue is null || dialogue.Step == AttendanceDialogueStep.Closed) return null;
        // The transport carries whole seconds; allow messages in the starting second,
        // but never apply an older, previously ignored reply to a newly started dialogue.
        if (messageUtc.Ticks < dialogue.StartedAtUtc.Ticks - dialogue.StartedAtUtc.Ticks % TimeSpan.TicksPerSecond) return null;
        if (dialogue.Step == AttendanceDialogueStep.FamilyStatus)
            return await FamilyStatusReplyAsync(connection, participant, dialogue, text, now, ct);
        if (dialogue.ActorId != connection.ActorId || dialogue.GroupId != connection.GroupId || dialogue.ConnectionRevision != connection.Revision
            || now < dialogue.StartedAtUtc || now >= dialogue.ExpiresAtUtc)
        { var inQuestion = dialogue.Step == AttendanceDialogueStep.Question; dialogue.Close();
            return inQuestion ? "⌛ Domande scadute o collegamento cambiato. Ho visto ghiacciai più svegli. La presenza resta salvata: per rispondere riparti con !presenza modifica."
                : "⌛ Tempo scaduto o collegamento cambiato. Ho visto ghiacciai più svegli. Riparti con !presenza si."; }
        if (text.Equals("!annulla", StringComparison.OrdinalIgnoreCase))
        { dialogue.Close(); return "👌 Interrotto. Tutto quel lavoro per niente, tipico di voi umani. Presenza e soggiorni già registrati restano salvati."; }
        if (await IsAttendanceChildAsync(connection.EventId, participant.PersonId, ct))
        { dialogue.Close(); return "👨‍👩‍👧 Le date dei bambini seguono il genitore collegato al nucleo. Ripartite dal suo !presenza modifica."; }
        if (dialogue.Step == AttendanceDialogueStep.Question)
            return await AttendanceQuestionReplyAsync(connection, participant, dialogue, text.Trim().ToLowerInvariant(), now, ct);
        if (dialogue.IsEdit && dialogue.InitialSnapshotHash != await AttendanceSnapshotAsync(connection.EventId, participant.PersonId, dialogue.HouseholdId, ct))
        { dialogue.Close(); return "🔄 Presenze, soggiorni o nucleo sono cambiati mentre ci pensavi. Riparti con !presenza modifica per usare i dati aggiornati."; }
        text = text.Trim().ToLowerInvariant();
        var ev = (await store.EventAsync(connection.EventId, ct))!;
        var eventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
        if (dialogue.Step == AttendanceDialogueStep.EditChoice)
        {
            if (!int.TryParse(text, out var choice) || choice is < 1 or > 3) return "✏️ Erano tre numeri, sacco di carne. Scrivi 1 per l'arrivo, 2 per la durata oppure 3 per entrambi.";
            dialogue.ChooseEdit(choice);
            return choice == 2 ? "🧳 Per quanti giorni dovrò sopportarti? Scrivi da 1 a 31, arrivo e ultimo giorno inclusi. " + DayVisitHint
                : "📅 Quando arrivi? Stavolta pensaci. Scrivi gg/mm oppure gg/mm/aaaa.";
        }
        if (dialogue.Step == AttendanceDialogueStep.Arrival)
        {
            var arrival = ParseArrival(text, eventDate);
            if (!arrival.HasValue || Math.Abs(arrival.Value.DayNumber - eventDate.DayNumber) > 31)
                return $"📅 Complimenti, hai sbagliato un calendario. Scrivi una data valida, gg/mm o gg/mm/aaaa, dal {eventDate.AddDays(-31):dd/MM/yyyy} al {eventDate.AddDays(31):dd/MM/yyyy}.";
            dialogue.SetArrival(arrival.Value);
            if (dialogue.PreserveDays)
                return await SummarizeAttendanceAsync(connection, participant, dialogue, dialogue.Days!.Value, ct);
            var name = (await store.ParticipantsAsync(connection.EventId, ct)).Single(x => x.Id == participant.PersonId).Name;
            return $"🧳 {SafeAttendanceName(name)}, per quanti giorni dovrò sopportarti? Scrivi un numero da 1 a 31 (arrivo e ultimo giorno inclusi). " + DayVisitHint;
        }
        if (dialogue.Step == AttendanceDialogueStep.Days)
        {
            if (!int.TryParse(text, out var days) || days is < 1 or > 31) return "🧮 Scrivi i giorni, da 1 a 31, sacco di carne. Hai pure le dita per contare, compreso il giorno di arrivo.";
            return await SummarizeAttendanceAsync(connection, participant, dialogue, days, ct);
        }
        if (text is not ("si" or "sì" or "no")) return "✅ Rispondi sì oppure no. Due opzioni, puoi farcela. !annulla interrompe i dettagli.";
        if (dialogue.SnapshotHash != await AttendanceSnapshotAsync(connection.EventId, participant.PersonId, dialogue.HouseholdId, ct))
        { dialogue.Close(); return "🔄 Presenze, soggiorni o nucleo sono cambiati mentre ci pensavi. Riparti con !presenza si per confermare dati aggiornati."; }
        if (text == "no" && !dialogue.HouseholdId.HasValue)
        { dialogue.Close(); return "👌 Soggiorno non salvato. Giornata rovinata, grazie. Per correggere le date riparti con !presenza si."; }
        return await SaveAttendanceAsync(connection, participant, dialogue, text, now, ct);
    }

    // Salva i soggiorni confermati (snapshot gia' verificato dal chiamante) e passa alle domande aggiuntive.
    private async Task<string> SaveAttendanceAsync(WhatsAppConnection connection, EventParticipant participant, AttendanceDialogue dialogue,
        string text, DateTime now, CancellationToken ct, string? lead = null)
    {
        var targets = await AttendanceIndividualTargetsAsync(connection.EventId, participant.PersonId, ct);
        if (text != "no" && dialogue.HouseholdId.HasValue)
        {
            var participants = await store.ParticipantsAsync(connection.EventId, ct);
            targets = (await store.ListAsync<HouseholdMember>(connection.EventId, ct))
                .Where(x => x.IsActive && x.HouseholdId == dialogue.HouseholdId && participants.Any(p => p.Id == x.PersonId)).Select(x => x.PersonId).Distinct().ToList();
        }
        foreach (var person in targets)
        {
            var target = (await identities.ParticipantAsync(connection.EventId, person, ct))!;
            var stay = await store.FindAsync<AttendanceStay>(connection.EventId, person, ct);
            var change = new AttendanceStayChange(connection.EventId, person, participant.PersonId, connection.ActorId!.Value,
                stay?.Arrival, stay?.Days, target.Status, dialogue.Arrival!.Value, dialogue.Days!.Value, now);
            if (stay is null) { stay = new(connection.EventId, person); store.Add(stay); }
            stay.Set(dialogue.Arrival.Value, dialogue.Days.Value); target.ChangeStatus(ParticipationStatus.Confirmed, now);
            store.Add(change); operations.Audit(connection.EventId, connection.ActorId.Value, change.Id, "Attendance", "StayConfirmed");
        }
        var fixedStay = await AttendanceSettingsAsync(connection.EventId, ct) is { AskStayDates: false };
        var saved = text != "no" && dialogue.HouseholdId.HasValue ? (fixedStay ? "🎉 Presenza salvata per tutta la famiglia! Umani in confezione risparmio." : "🎉 Presenza e date salvate per tutta la famiglia! Umani in confezione risparmio.")
            : targets.Count > 1 && !fixedStay && dialogue.Days == 1 ? $"🎉 Presenza in giornata salvata per te e {Count(targets.Count - 1, "bambino collegato", "bambini collegati")}! Mangiate e sparite: vi ammiro."
            : targets.Count > 1 ? $"🎉 {(fixedStay ? "Presenza" : "Soggiorno")} salvat{(fixedStay ? "a" : "o")} per te e {Count(targets.Count - 1, "bambino collegato", "bambini collegati")}! Io ho fatto tutto, tu hai premuto due tasti. Prego."
            : !fixedStay && dialogue.Days == 1 ? "🎉 Presenza in giornata salvata! Mangi e sparisci: ti ammiro. Per correggerla usa !presenza modifica."
            : fixedStay ? "🎉 Presenza salvata! Io ho fatto tutto, tu hai premuto due tasti. Prego." : "🎉 Soggiorno salvato! Io ho fatto tutto, tu hai premuto due tasti. Prego. Per correggerlo usa !presenza modifica.";
        if (lead is not null) saved = lead + "\n📅 La tua presenza vale per la data dell'evento.";
        return await AdvanceAttendanceQuestionAsync(connection.EventId, dialogue, null, saved, ct);
    }

    // Evento con date fisse: nessuna domanda su arrivo e durata. La presenza copre i giorni dell'evento e,
    // se c'e' un nucleo, serve solo la conferma per tutta la famiglia (stesso passaggio delle date libere).
    private async Task<string> StartFixedStayAsync(WhatsAppConnection connection, EventParticipant participant, AttendanceDialogue dialogue,
        AttendanceCollectionSettings settings, string name, DateTime now, CancellationToken ct)
    {
        var ev = (await store.EventAsync(connection.EventId, ct))!;
        var eventDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(ev.StartsAtUtc, TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZoneId)));
        dialogue.SetArrival(eventDate);
        var prompt = await SummarizeAttendanceAsync(connection, participant, dialogue, settings.EventDays, ct);
        if (dialogue.HouseholdId.HasValue) return prompt;
        return await SaveAttendanceAsync(connection, participant, dialogue, "si", now, ct, $"🎉 {SafeAttendanceName(name)}, ci sei! Pazienza, la festa sopravviverà.");
    }

    private const string DayVisitHint = "Se vieni solo in giornata e non dormi, scrivi 1.";

    // Un solo giorno significa nessun pernottamento: "1 giorni, 0 notti" era fuorviante.
    private static string StayText(DateOnly arrival, int days) => days == 1
        ? $"solo il {arrival:dd/MM/yyyy}, in giornata, senza dormire"
        : $"dal {arrival:dd/MM/yyyy} al {arrival.AddDays(days - 1):dd/MM/yyyy}, {days} giorni e {days - 1} {(days == 2 ? "notte" : "notti")}";

    private static string FamilyStatusLabel(ParticipationStatus status) => status == ParticipationStatus.Absent ? "assente" : "forse";
    private static string FamilyStatusCommand(ParticipationStatus status) => status == ParticipationStatus.Absent ? "no" : "forse";

    // Called after the sender's own status is saved: the snapshot must include it.
    private async Task<string?> StartFamilyStatusAsync(WhatsAppConnection connection, EventParticipant participant, ParticipationStatus status, DateTime now, CancellationToken ct)
    {
        var household = await AttendanceHouseholdAsync(connection.EventId, participant.PersonId, ct);
        if (!household.HasValue) return null;
        var snapshot = await AttendanceSnapshotAsync(connection.EventId, participant.PersonId, household, ct);
        var dialogue = await store.FindAsync<AttendanceDialogue>(connection.EventId, participant.PersonId, ct);
        if (dialogue is null) { dialogue = new(connection.EventId, participant.PersonId); store.Add(dialogue); }
        dialogue.StartFamilyStatus(connection.ActorId!.Value, connection.GroupId!, connection.Revision, now, status, household.Value, snapshot);
        var family = await store.FindAsync<Household>(connection.EventId, household.Value, ct);
        var children = (await AttendanceIndividualTargetsAsync(connection.EventId, participant.PersonId, ct)).Count - 1;
        return $"👨‍👩‍👧 Segnato \"{FamilyStatusLabel(status)}\" per te. Vale per tutta la famiglia {SafeAttendanceName(family!.Name)}?\nSì per tutti, no "
            + (children == 0 ? "solo per te" : $"per te e {Count(children, "bambino collegato", "bambini collegati")}") + ". !annulla lascia solo te.";
    }

    // Runs within IncomingAsync's transaction; other members change only after an explicit, fresh answer.
    private async Task<string> FamilyStatusReplyAsync(WhatsAppConnection connection, EventParticipant participant, AttendanceDialogue dialogue, string text, DateTime now, CancellationToken ct)
    {
        var status = dialogue.FamilyStatus!.Value;
        var label = FamilyStatusLabel(status);
        if (dialogue.ActorId != connection.ActorId || dialogue.GroupId != connection.GroupId || dialogue.ConnectionRevision != connection.Revision
            || now < dialogue.StartedAtUtc || now >= dialogue.ExpiresAtUtc)
        { dialogue.Close(); return $"⌛ Domanda scaduta o collegamento cambiato: \"{label}\" resta solo per te. Ho visto ghiacciai più svegli. Per la famiglia ripeti !presenza {FamilyStatusCommand(status)}."; }
        if (text.Equals("!annulla", StringComparison.OrdinalIgnoreCase))
        { dialogue.Close(); return $"👌 Va bene: \"{label}\" resta solo per te. Che spreco di domanda."; }
        if (await IsAttendanceChildAsync(connection.EventId, participant.PersonId, ct))
        { dialogue.Close(); return "👨‍👩‍👧 Per il nucleo risponde il genitore collegato: resta cambiato solo il tuo stato."; }
        text = text.Trim().ToLowerInvariant();
        if (text is not ("si" or "sì" or "no")) return "👨‍👩‍👧 Rispondi sì per tutta la famiglia oppure no. Due opzioni, puoi farcela. !annulla lascia solo te.";
        if (dialogue.SnapshotHash != await AttendanceSnapshotAsync(connection.EventId, participant.PersonId, dialogue.HouseholdId, ct))
        { dialogue.Close(); return $"🔄 Presenze, soggiorni o nucleo sono cambiati mentre ci pensavi. Ripeti !presenza {FamilyStatusCommand(status)} per usare i dati aggiornati."; }
        var targets = await AttendanceIndividualTargetsAsync(connection.EventId, participant.PersonId, ct);
        if (text != "no")
        {
            var participants = await store.ParticipantsAsync(connection.EventId, ct);
            targets = (await store.ListAsync<HouseholdMember>(connection.EventId, ct))
                .Where(x => x.IsActive && x.HouseholdId == dialogue.HouseholdId && participants.Any(p => p.Id == x.PersonId)).Select(x => x.PersonId).Distinct().Order().ToList();
        }
        foreach (var person in targets.Where(x => x != participant.PersonId))
        {
            var target = (await identities.ParticipantAsync(connection.EventId, person, ct))!;
            var previous = target.Status;
            if (!target.ChangeStatus(status, now)) continue;
            // One technical receipt per changed member (derived hash, never a real message id);
            // the audit names the sender as author. Stays and history are preserved.
            var receipt = new WhatsAppIncomingReceipt(connection.EventId,
                options.Fingerprint("attendance-family-status", $"{dialogue.EventId}:{dialogue.Id}:{dialogue.StartedAtUtc.Ticks}:{dialogue.Revision}:{person}"),
                person, connection.ActorId!.Value, previous, status, now);
            store.Add(receipt); operations.Audit(connection.EventId, participant.PersonId, receipt.Id, "WhatsApp", "FamilyPresenceApplied");
        }
        dialogue.Close();
        return text != "no" ? $"👨‍👩‍👧 Fatto! \"{label}\" per tutta la famiglia." + (status == ParticipationStatus.Absent ? "" : " Umani in confezione risparmio.")
            : targets.Count > 1 ? $"👌 Segnato \"{label}\" per te e {Count(targets.Count - 1, "bambino collegato", "bambini collegati")}."
            : $"👌 Va bene: \"{label}\" resta solo per te.";
    }

    private async Task<string> SummarizeAttendanceAsync(WhatsAppConnection connection, EventParticipant participant, AttendanceDialogue dialogue, int days, CancellationToken ct)
    {
        var household = dialogue.IsEdit ? dialogue.HouseholdId : await AttendanceHouseholdAsync(connection.EventId, participant.PersonId, ct);
        dialogue.Summarize(days, household, await AttendanceSnapshotAsync(connection.EventId, participant.PersonId, household, ct));
        var fixedStay = await AttendanceSettingsAsync(connection.EventId, ct) is { AskStayDates: false };
        var summary = fixedStay ? $"📅 La presenza vale per l'evento: dal {dialogue.Arrival:dd/MM/yyyy}, {days} {(days == 1 ? "giorno" : "giorni")}.\n"
            : $"📅 Hai scelto: {StayText(dialogue.Arrival!.Value, days)}.\n";
        if (household.HasValue)
        {
            var family = await store.FindAsync<Household>(connection.EventId, household.Value, ct);
            var children = (await AttendanceIndividualTargetsAsync(connection.EventId, participant.PersonId, ct)).Count - 1;
            return summary + $"👨‍👩‍👧 Confermi {(fixedStay ? "la presenza" : "le stesse date")} per tutta la famiglia {SafeAttendanceName(family!.Name)}?\nSì per tutti, no "
                + (children == 0 ? "solo per te" : $"per te e {Count(children, "bambino collegato", "bambini collegati")}") + ". !annulla per interrompere.";
        }
        if (!fixedStay && days == 1)
            return summary + "✅ Confermi la visita in giornata? Sì per salvare, no per ricominciare e rovinarmi la giornata.";
        return summary + "✅ Confermi il tuo soggiorno? Sì per salvare, no per ricominciare e rovinarmi la giornata.";
    }

    private async Task<string> AttendanceSnapshotAsync(Guid eventId, Guid personId, Guid? householdId, CancellationToken ct)
    {
        var members = await store.ListAsync<HouseholdMember>(eventId, ct);
        var own = members.Where(x => x.PersonId == personId).OrderBy(x => x.Id).ToArray();
        // A lone adult still belongs to a nucleus: additions/reactivations must invalidate
        // the proposal even when no family-wide confirmation was offered initially.
        var activeOwn = own.Where(x => x.IsActive).ToArray();
        var effectiveHousehold = householdId ?? (activeOwn.Length == 1 ? activeOwn[0].HouseholdId : (Guid?)null);
        var scope = effectiveHousehold.HasValue ? members.Where(x => x.HouseholdId == effectiveHousehold || x.PersonId == personId).OrderBy(x => x.Id).ToArray() : own;
        var family = effectiveHousehold.HasValue ? await store.FindAsync<Household>(eventId, effectiveHousehold.Value, ct) : null;
        var ev = (await store.EventAsync(eventId, ct))!;
        var value = $"event:{ev.Revision};family:{family?.Id}:{family?.Revision};" + string.Join(';', scope.Select(x => $"{x.Id}:{x.PersonId}:{x.HouseholdId}:{x.Revision}:{x.IsActive}:{x.Kind}:{x.CompanionOfMemberId}"));
        var people = await store.ParticipantsAsync(eventId, ct);
        foreach (var person in scope.Select(x => x.PersonId).Append(personId).Distinct().Order())
        {
            var participant = await identities.ParticipantAsync(eventId, person, ct);
            var stay = await store.FindAsync<AttendanceStay>(eventId, person, ct);
            value += $";p:{person}:{people.Any(x => x.Id == person)}:{participant?.Status}:{participant?.UpdatedAtUtc?.Ticks}:s:{stay?.Revision}";
        }
        return options.Fingerprint("attendance-snapshot", value);
    }

    private static DateOnly? ParseArrival(string text, DateOnly eventDate)
    {
        var parts = text.Split('/', '.', '-');
        if (parts.Length is not (2 or 3) || !int.TryParse(parts[0], out var day) || !int.TryParse(parts[1], out var month)) return null;
        var candidates = new List<DateOnly>();
        var years = parts.Length == 3 && int.TryParse(parts[2], out var year) ? new[] { year } : parts.Length == 2 ? new[] { eventDate.Year - 1, eventDate.Year, eventDate.Year + 1 } : [];
        foreach (var y in years) { try { candidates.Add(new(y, month, day)); } catch (ArgumentOutOfRangeException) { } }
        return candidates.OrderBy(x => Math.Abs(x.DayNumber - eventDate.DayNumber)).ThenBy(x => x).Cast<DateOnly?>().FirstOrDefault();
    }
}
