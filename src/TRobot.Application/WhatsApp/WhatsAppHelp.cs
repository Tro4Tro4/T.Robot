using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    public const string PresenceHelp = "🤖 *T.Robot · Ci sei a Capodanno?*\n\n"
        + "🎉 *Ci sono!*\n!presenza si\n"
        + "Ti faccio una domanda alla volta, così non ti confondi. Rispondi qui nel gruppo:\n\n"
        + "📅 *Quando arrivi?*\nScrivi la data, per esempio 30/12 oppure 30/12/2026.\n\n"
        + "🧳 *Quanti giorni resti?*\nScrivi solo il numero, da 1 a 31. Contiamo anche il giorno di arrivo!\n"
        + "Esempio: arrivo 30/12 e 4 giorni = fino al 02/01, per 3 notti.\nVieni solo in giornata, per esempio a cena? Scrivi 1: niente notti.\n\n"
        + "🏡 *Tutta la famiglia o missione in solitaria?*\n"
        + "Se sei un adulto del nucleo, ti chiedo se confermare le stesse date per tutti:\n"
        + "• sì = tutta la famiglia;\n• no = tu e i bambini collegati a te, con le tue date.\n"
        + "Se compili per te, basta confermare il tuo riepilogo con sì. I dettagli si salvano alla conferma finale.\n\n"
        + "🤔 *Devo ancora decidere*\n!presenza forse\n\n"
        + "😢 *Non riesco a venire*\n!presenza no\n"
        + "Forse e no cambiano subito la tua presenza. Se sei un adulto con altri partecipanti nel nucleo, ti chiedo se vale per tutti:\n"
        + "• sì = tutta la famiglia;\n• no = tu e i bambini collegati a te;\n• !annulla = solo tu.\n\n"
        + "✏️ *Vuoi correggere le date?*\n!presenza modifica (serve la presenza confermata)\nSe le date sono già registrate scegli 1 per l'arrivo, 2 per la durata, 3 per entrambi; altrimenti ti chiedo l'arrivo. Hai 15 minuti per completare le risposte.\n\n"
        + "Hai le istruzioni. Se sbagli adesso, è talento. 😎";

    private const string HelpTitle = "🤖 *T.Robot · Aiuto*\nLo sapevo che senza di me eravate perduti. Scrivi !aiuto seguito dalla voce:\n\n";
    private const string HelpNotFound = "🤖 Voce non trovata o non attiva. Hai sbagliato perfino a chiedere aiuto: notevole.\n\n";
    private const string SummaryHelp = "📊 *Riepilogo presenze*\n!riepilogo [pagina]\nMostra quanti hanno confermato, adulti e bambini, indecisi, assenti e senza risposta, con i conteggi per nucleo.\n\n"
        + "!riepilogo gg/mm[/aaaa] [pagina]\nStesso riepilogo per un giorno preciso, per esempio !riepilogo 31/12. Conta i confermati il cui soggiorno comprende quel giorno. Indecisi, assenti e senza risposta restano complessivi.";
    private const string MealsHelpMenu = "*Vedere il menu*\n!menu\nI piatti decisi dagli organizzatori, da oggi in poi, con chi se ne occupa.\n!menu gg/mm\nUn solo giorno, per esempio !menu 31/12.";
    private const string MealsHelpProposalsOpen = "*Proporre un piatto*\n!proponi\nTi scrivo in privato: scegli giorno, pasto e piatto e dici se ti offri di cucinarlo. "
        + "Serve la presenza confermata con le date del soggiorno e puoi proporre solo nei giorni in cui ci sei. "
        + "Hai cinque minuti per ogni piatto; !annulla interrompe. Dopo la conferma puoi proporne subito un altro o scrivere fine. La raccolta resta aperta finché gli organizzatori non la chiudono.";
    private const string MealsHelpProposalsClosed = "*Proporre un piatto*\nLa raccolta delle proposte è chiusa.";
    private const string MealsHelpVoteOpen = "!preferenze\nTi scrivo in privato: scegli per chi (te o un bambino collegato), poi giorno e pasto, poi i piatti. "
        + "Si vota nei giorni del soggiorno confermato di chi riceve il voto. Puoi sceglierne più di uno; controlli il riepilogo e salvi con !conferma. Hai cinque minuti dall'avvio; !annulla scarta le modifiche.";
    private const string MealsHelpVoteClosed = "!preferenze\nIl voto è chiuso: ti scrivo in privato i risultati finali, scegliendo persona, giorno e pasto.";
    private const string MealsHelpVoteNotYet = "!preferenze sarà disponibile quando gli organizzatori apriranno il voto.";
    private const string CostsHelp = "💸 *Il tuo conto*\n!costo\nTe lo mando in privato, solo a te: affitto, tassa di soggiorno, adeguamento energetico e la tua quota delle spese comuni approvate, "
        + "con quanto hai già versato o anticipato e quanto resta. Se sei in un nucleo attivo aggiungo il totale della famiglia; per i bambini vale la tariffa ridotta, senza adeguamento energetico.\n\n"
        + "Nel gruppo non compare nessun importo. Serve la presenza confermata e almeno una tariffa di alloggio impostata dagli organizzatori; `!costo` va scritto da solo, senza argomenti.";

    private readonly record struct HelpState(bool Todo, MealVotingState? Vote, bool ProposalsOpen, bool Costs)
    {
        public string VoteHelp => Vote switch { MealVotingState.Open => MealsHelpVoteOpen, MealVotingState.Closed => MealsHelpVoteClosed, _ => MealsHelpVoteNotYet };
    }

    private async Task<string> HelpReplyAsync(WhatsAppConnection connection, string[] parts, CancellationToken ct)
    {
        var state = await HelpStateAsync(connection, ct);
        var topic = parts.Length == 2 ? parts[1].ToLowerInvariant() : null;
        var text = topic switch
        {
            null when parts.Length == 1 => await HelpIndexWithDeadlineAsync(connection, state, ct),
            "presenza" or "presenze" when connection.Allows(WhatsAppFeature.Attendance) => await WithAttendanceDeadlineAsync(connection.EventId, PresenceHelp, ct),
            "riepilogo" or "riepiloghi" when connection.Allows(WhatsAppFeature.Information) => SummaryHelp,
            "costi" or "costo" when connection.Allows(WhatsAppFeature.Information) && state.Costs => CostsHelp,
            "pasti" or "pasto" or "piatti" or "menu" or "proponi" or "preferenze"
                when connection.Allows(WhatsAppFeature.Information) || connection.Allows(WhatsAppFeature.MealProposals) || connection.Allows(WhatsAppFeature.MealPreferences) => MealsHelp(connection, state),
            "elenchi" or "elenco" or "todo" or "impegni" or "prendo" or "fatto"
                when state.Todo && (connection.Allows(WhatsAppFeature.Information) || connection.Allows(WhatsAppFeature.Operations)) => ListsHelp(connection, state),
            _ => null
        };
        return text ?? HelpNotFound + await HelpIndexWithDeadlineAsync(connection, state, ct);
    }

    private async Task<string> HelpIndexWithDeadlineAsync(WhatsAppConnection connection, HelpState state, CancellationToken ct) =>
        await WithAttendanceDeadlineAsync(connection.EventId, HelpIndex(connection, state), ct);

    private static string HelpIndex(WhatsAppConnection connection, HelpState state)
    {
        var text = HelpTitle;
        if (connection.Allows(WhatsAppFeature.Attendance)) text += "!aiuto presenza - conferme, date e famiglia\n";
        if (connection.Allows(WhatsAppFeature.Information)) text += "!aiuto riepilogo - chi c'è e quando\n";
        if (connection.Allows(WhatsAppFeature.Information) && state.Costs) text += "!aiuto costi - quanto ti costa il soggiorno\n";
        if (connection.Allows(WhatsAppFeature.Information) || connection.Allows(WhatsAppFeature.MealProposals) || connection.Allows(WhatsAppFeature.MealPreferences))
            text += "!aiuto pasti - il menu e le tue proposte";
        if (state.Todo && (connection.Allows(WhatsAppFeature.Information) || connection.Allows(WhatsAppFeature.Operations)))
            text += "\n!aiuto elenchi - incarichi da prendere";
        if (connection.Allows(WhatsAppFeature.FunReplies)) text = text.TrimEnd() + "\n!random - una cattiveria a caso, a una persona a caso";
        return text.TrimEnd();
    }

    private static string MealsHelp(WhatsAppConnection connection, HelpState state)
    {
        var sections = new List<string> { "🍝 *Pasti*" };
        if (connection.Allows(WhatsAppFeature.Information)) sections.Add(MealsHelpMenu);
        if (connection.Allows(WhatsAppFeature.MealProposals)) sections.Add(state.ProposalsOpen ? MealsHelpProposalsOpen : MealsHelpProposalsClosed);
        // The vote is mentioned only for events that already have one: new votes are suspended in the portal.
        if (connection.Allows(WhatsAppFeature.MealPreferences) && state.Vote is not null) sections.Add("*Votare i piatti*\n" + state.VoteHelp);
        return string.Join("\n\n", sections);
    }

    private static string ListsHelp(WhatsAppConnection connection, HelpState state)
    {
        var text = "📋 *Elenchi*\nServe la presenza confermata; i bambini non possono usare i comandi che modificano.";
        if (connection.Allows(WhatsAppFeature.Information) && state.Todo)
            text += "\n\n✅ *Cose da fare*\n!todo [pagina] - mostra le attività\n!prendo <rif> - ti proponi per un'attività\n!fatto <rif> - segni come completata un'attività tua";
        if (connection.Allows(WhatsAppFeature.Operations))
        {
            var verbs = new List<string>();
            if (connection.Allows(WhatsAppFeature.Information) && state.Todo) verbs.Add("!prendo e !fatto");
            if (verbs.Count > 0)
                text += $"\n\n🙋 Per {string.Join(", ", verbs)} ti rispondo con un codice: invia !conferma <codice> entro cinque minuti e solo allora la modifica viene salvata.";
        }
        return text;
    }

    private async Task<HelpState> HelpStateAsync(WhatsAppConnection connection, CancellationToken ct)
    {
        var cycles = await store.ListAsync<MealVotingCycle>(connection.EventId, ct);
        // At most one cycle is not closed; with only closed cycles the voting is closed for good.
        MealVotingState? vote = cycles.FirstOrDefault(x => x.State != MealVotingState.Closed)?.State ?? (cycles.Count > 0 ? MealVotingState.Closed : null);
        var proposalsOpen = cycles.Count == 0 || cycles.Any(x => x.State == MealVotingState.Collection);
        // Same condition as !costo: without at least one accommodation rate the command stays silent.
        var costs = (await store.ListAsync<AccommodationRate>(connection.EventId, ct)).Count > 0;
        return new(await ListApprovedAsync(connection, WhatsAppListKind.Todo, ct), vote, proposalsOpen, costs);
    }

    // Same check as !menu/!todo; an unreadable (e.g. too long) list counts as not active.
    private async Task<bool> ListApprovedAsync(WhatsAppConnection connection, WhatsAppListKind kind, CancellationToken ct)
    {
        try
        {
            var pages = await ListPagesAsync(connection.EventId, kind, ct);
            return await IsApprovedAsync(connection, kind, ListFingerprint(connection, kind, pages), ct);
        }
        catch (LocalValidationException) { return false; }
    }
}
