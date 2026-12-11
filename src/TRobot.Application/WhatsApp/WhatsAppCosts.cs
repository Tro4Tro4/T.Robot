using System.Globalization;
using TRobot.Application.Accounting;
using TRobot.Application.Attendance;
using TRobot.Application.Lodging;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    private static readonly string[] CostClosings =
    [
        "🤫 Questi numeri li vedi solo tu: sono un robot, non una comare.",
        "🧾 Se qualcosa non torna, ho ragione io. Ma gli organizzatori in carne e ossa ascoltano volentieri.",
        "💳 Io faccio i conti, voi fate i bonifici: la divisione dei compiti mi sembra equa. 😎"
    ];

    private static string Eur(decimal value) =>
        (value == decimal.Truncate(value) ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',')) + " €";

    private static string Remaining(decimal due) =>
        due >= 0m ? $"👉 *Ancora da versare: {Eur(due)}*" : $"💚 *Hai un credito di {Eur(-due)}*: ti spetta un rimborso, non un conto.";

    /// <summary>
    /// Risposta privata a <c>!costo</c>: totale che paga la persona (affitto, tassa di soggiorno, adeguamento energetico e quota
    /// delle spese comuni) e, se ha un nucleo, il totale della famiglia. Nulla se per l'evento non c'e' alcuna tariffa.
    /// </summary>
    private async Task<string?> CostReplyAsync(WhatsAppConnection connection, EventParticipant participant, string[] parts, CancellationToken ct)
    {
        if (parts.Length != 1) return null;
        var eventId = connection.EventId;
        var stay = await AccommodationCostService.ComputeAsync(store, eventId, ct);
        var fees = await ParticipationFeeService.ComputeAsync(store, eventId, ct);
        var lodgingPriced = stay.Rates.Count > 0;
        if (!lodgingPriced && !fees.Configured) return null;
        var ledger = await AccountingService.ComputeAsync(store, eventId, ct);
        var closing = CostClosings[participant.PersonId.ToByteArray()[0] % CostClosings.Length];

        var mine = stay.Lines.SingleOrDefault(x => x.PersonId == participant.PersonId);
        if (mine is null)
            return "🤖 Non ti trovo tra i confermati: niente presenza, niente conto. 😇\nSe ci sei scrivi !presenza si nel gruppo e poi richiedimi il conto.";
        var fee = fees.Configured ? fees.Lines.FirstOrDefault(x => x.PersonId == participant.PersonId) : null;
        if (lodgingPriced && mine.Cost is null && fee is null)
            return $"💸🤖 *Il tuo conto, firmato T.Robot*\nPer te non riesco a farlo: {mine.Note?.TrimEnd('.')}. 🤷\nGli organizzatori sistemano i dati e poi ci riprovo: io sono bravo coi numeri, non con quelli che non ho.\n\n{closing}";

        var balances = ledger.Balances.ToDictionary(x => x.PersonId);
        BalanceLine Balance(Guid id) => balances.GetValueOrDefault(id)!;
        var lodgingPending = lodgingPriced && mine.Cost is null;
        var provisional = mine.EnergyPending || lodgingPending || fee?.SurchargePending == true;
        var share = Balance(mine.PersonId).Share;
        var total = (lodgingPriced ? mine.Total ?? 0m : 0m) + (fee?.Amount ?? 0m) + share;
        var settled = Balance(mine.PersonId).Advanced + Balance(mine.PersonId).Paid - Balance(mine.PersonId).Received;

        var text = "💸🤖 *Il tuo conto, firmato T.Robot*\nHo interrogato i miei circuiti (e la calcolatrice, per sicurezza) 🧮\n\n";
        if (lodgingPending)
            text += $"🏠 *Alloggio: da definire* ({mine.Note?.TrimEnd('.')})\n";
        else if (mine.Cost is { } lodgingCost)
        {
            text += $"🏠 *Alloggio: {Eur(mine.Total!.Value)}*{(mine.EnergyPending ? " (provvisorio)" : "")}\n"
                + $"• Affitto: {Eur(lodgingCost)} ({mine.Nights} notti, dal {mine.Arrival:dd/MM} al {mine.LastDay:dd/MM}{(mine.IsChild ? $", tariffa bambino {stay.ChildPercent}%" : "")})\n";
            if (stay.TouristTaxPerNight > 0m) text += $"• Tassa di soggiorno: {Eur(mine.TouristTax ?? 0m)}\n";
            if (stay.EnergyPerApartmentNight > 0m)
                text += $"• Adeguamento energetico: {(mine.Energy is { } energy ? Eur(energy) : "da definire, manca ancora l'appartamento")}\n";
        }
        if (fee is not null)
        {
            text += $"🎟️ *Quota di partecipazione: {Eur(fee.Amount)}*{(fee.SurchargePending ? " (provvisoria)" : "")}\n"
                + $"• {(fee.IsChild ? "Bambino" : "Adulto")}: {Eur(fee.IsChild ? fees.ChildAmount : fees.AdultAmount)}\n";
            if (fee.Surcharge > 0m) text += $"• Supplemento risposte: {Eur(fee.Surcharge)}\n";
            if (fee.SurchargePending) text += "• Risposta a costo da definire: supplemento non addebitato\n";
        }
        if (ledger.ApprovedTotal > 0m) text += $"🧾 *Spese comuni, la tua quota: {Eur(share)}*\n";
        text += $"\n💰 *Totale per te: {Eur(total)}*{(provisional ? " (provvisorio)" : "")}\n";
        if (settled != 0m) text += $"✅ Già versato o anticipato: {Eur(settled)}\n{Remaining(total - settled)}\n";

        // Nucleo: persone attive dello stesso nucleo che risultano confermate.
        var members = await store.ListAsync<HouseholdMember>(eventId, ct);
        var household = members.FirstOrDefault(x => x.IsActive && x.PersonId == participant.PersonId)?.HouseholdId;
        if (household is { } householdId)
        {
            var family = members.Where(x => x.IsActive && x.HouseholdId == householdId).Select(x => x.PersonId).Distinct().ToArray();
            var rows = stay.Lines.Where(x => family.Contains(x.PersonId)).ToArray();
            if (rows.Length > 1)
            {
                var name = (await store.ListAsync<Household>(eventId, ct)).SingleOrDefault(x => x.Id == householdId)?.Name ?? "";
                var priced = rows.Where(x => x.Cost is not null).ToArray();
                var feeByPerson = fees.Lines.Where(x => family.Contains(x.PersonId)).ToDictionary(x => x.PersonId);
                var familyTotal = priced.Sum(x => x.Total!.Value) + rows.Sum(x => Balance(x.PersonId).Share)
                    + feeByPerson.Values.Sum(x => x.Amount);
                var familySettled = rows.Sum(x => Balance(x.PersonId).Advanced + Balance(x.PersonId).Paid - Balance(x.PersonId).Received);
                text += $"\n👨‍👩‍👧 *Nucleo {SafeAttendanceName(name)}: {Eur(familyTotal)}*\n"
                    + $"{Number(rows.Length)} persone: {Number(rows.Count(x => !x.IsChild))} adulti e {Number(rows.Count(x => x.IsChild))} bambini";
                var incomplete = rows.Length - priced.Length + priced.Count(x => x.EnergyPending)
                    + feeByPerson.Values.Count(x => x.SurchargePending);
                if (incomplete > 0) text += $" (provvisorio: per {Number(incomplete)} manca qualche voce)";
                text += "\n";
                if (familySettled != 0m) text += $"✅ Già versato o anticipato dal nucleo: {Eur(familySettled)}\n{Remaining(familyTotal - familySettled)}\n";
            }
        }
        return text + "\n" + closing;
    }
}
