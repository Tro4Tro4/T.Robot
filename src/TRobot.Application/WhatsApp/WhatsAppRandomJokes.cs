using System.Globalization;
using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    public const string RandomJokeAction = "RandomJokeSent";
    public const string RandomStopAction = "RandomJokeStopped";
    public const string RandomWarning = "🤖 Diciannove !random in dieci minuti? Smettetela, sacchi di carne! Ho una birra che si scalda e un pisolino in arretrato. 🍺😤";
    public const string RandomStop = "🤖 E venti! Mobbasta veramente però, mi avete fuso i circuiti. Per 10 minuti non rispondo più a !random: vado a bere, "
        + "che è l'unica cosa che faccio volentieri. Baciate il mio lucido sedere metallico! 🍺🦾";
    public const string RandomNoTarget = "😴 Nessuna vittima disponibile. Riprova più tardi.";
    public const int RandomGroupLimit = 20;
    public const int RandomTextMaxLength = 100;
    public const int RandomSenderPercent = 5;
    private static readonly TimeSpan RandomGroupWindow = TimeSpan.FromMinutes(10);

    /// <summary>Prese in giro bonarie di !random: neutre nel genere, mai su aspetto, salute, soldi o origini.</summary>
    public static readonly IReadOnlyList<string> RandomJokeTexts =
    [
        "Sei la riunione che poteva essere una mail. E pure la mail finiva nello spam 📧🗑️",
        "Hai il carisma di un termosifone spento. A gennaio. In una baita senza finestre 🥶",
        "Sei utile come un ombrello bucato: fai scena, ma alla fine ci bagniamo tutti ☔😂",
        "Anche il tuo navigatore si è arreso: \"tra 200 metri, fai un po' come ti pare\" 🗺️🤷",
        "Se la pigrizia fosse uno sport, arriveresti tardi anche alla premiazione 🏅😴",
        "Hai la grinta di un bradipo in ferie, dopo pranzo, sull'amaca 🦥🌴",
        "Sei il lunedì mattina, senza caffè e con la pioggia ☕🌧️",
        "Il tuo neurone ha messo un annuncio: \"cercasi collega, anche part-time\" 🧠📢",
        "Persino l'eco, quando parli tu, finge di non essere in casa 🏔️🙉",
        "Sei come il Wi-Fi in montagna: ti vediamo, ma non funzioni mai 📶🏔️",
        "Balli come una sdraio che si chiude con qualcuno ancora sopra 🕺🏖️",
        "Canti così bene che i vicini hanno applaudito quando hai smesso 🎤👏",
        "Hai i riflessi di una lumaca in retromarcia col freno a mano tirato 🐌🚗",
        "Sei la prova vivente che il caffè, a volte, non può farci niente ☕🤷",
        "Il tuo talento risulta ancora in spedizione. Il corriere dice che non eri in casa 📦🚚",
        "Hai la simpatia di un aggiornamento Windows a cinque minuti dalla mezzanotte 💻😤",
        "Cucini talmente bene che il cane ha imparato a ordinare la pizza da solo 🐶🍕",
        "Hai il ritmo di una lavatrice con dentro una scarpa sola 👟🌀",
        "Se fossi un'app, ti disinstallerei. E lascerei pure una recensione: una stella ⭐📱",
        "Sei la batteria all'1% del gruppo, e il caricatore l'hai dimenticato a casa 🪫🔌",
        "La tua sveglia ha chiesto il trasferimento: dice che con te non c'è dialogo ⏰💔",
        "Hai la puntualità di un treno regionale sotto la neve, con sciopero 🚂❄️",
        "Le tue battute scadono prima del latte. E il latte almeno serve a qualcosa 🥛🤢",
        "Hai più scuse che calzini spaiati, e i calzini sono più credibili 🧦🤥",
        "Sei il coriandolo che ad agosto trovo ancora in fondo alla borsa 🎊👜",
        "Ti ho cercato su Google e mi ha risposto: \"forse cercavi qualcos'altro?\" 🔍😬",
        "Hai l'energia di una pila del 1987 trovata in fondo a un cassetto 🔋🕸️",
        "Sei l'uvetta nel panettone del gruppo: c'è sempre chi ti vuole scansare 🍞🙈",
        "Il tuo oroscopo di oggi dice soltanto: \"lascia stare, riprova domani\" 🔮🌠",
        "Sei il brindisi con l'acqua del rubinetto, nel bicchiere di plastica 🥤😐",
        "Parcheggi come se stessero piovendo meteoriti e tu avessi gli occhi chiusi ☄️🚙",
        "Hai il senso dell'orientamento di una trottola dopo tre spritz 🌀🍹",
        "Fai più rumore di lavatrice e trapano insieme, ma con meno risultati 🔊🛠️",
        "Il tostapane ha più conversazione di te, e almeno alla fine offre qualcosa 🍞💬",
        "Sei il petardo che non scoppia: tutti a distanza di sicurezza, e poi niente 🧨😶",
        "I calzini li abbini a sorte, a sentimento o per una scommessa persa? 🧦🎲",
        "La tua ombra ha chiesto le ferie: dice che seguirti è diventato imbarazzante 👤🏖️",
        "Hai lo spirito d'iniziativa di un sasso, ma il sasso almeno non si lamenta 🪨😮‍💨",
        "Sei la canzone che tutti saltano, anche quando il telefono è lontano ⏭️🎵",
        "Ogni tuo grande progetto inizia domani. Dal 2009 📅😇",
        "Sei l'ultimo pandoro in offerta a marzo: scontato, e nessuno ti prende 🎄💸",
        "Giochi a carte come se fossero scontrini da buttare 🃏🧾",
        "Russi in quattro lingue, tutte sbagliate, con i sottotitoli in dialetto 😴🌍",
        "Sei il tasto \"ricordamelo domani\" in versione umana 🔔🙄",
        "Hai la memoria di un pesce rosso distratto. Di cosa stavamo parlando? 🐠❓",
        "Il tuo piano B è sperare nel piano A. Il piano A era improvvisare 📋🤡",
        "Sei il manuale di istruzioni: enorme, incomprensibile e nessuno ti legge 📖😵",
        "Se il silenzio è d'oro, tu hai appena dichiarato bancarotta 🤐💰",
        "Apparecchi così bene che ormai mangiamo tutti in piedi 🍽️🧍",
        "Sei lo spoiler che nessuno ha chiesto, a dieci minuti dall'inizio 🎬🤬",
        "Hai la mira di chi scola la pasta e condisce il lavandino 🍝🎯",
        "Sei la vite che avanza dal mobile IKEA: servivi, ma nessuno sa a cosa 🔩🪑",
        "Il tuo unico allenamento è aprire il frigo. Tre serie da dieci 🏋️🧀",
        "Il divano ti ha messo tra i contatti stretti e chiede un po' di spazio 🛋️💔",
        "Vai più piano del mio primo processore, che andava a carbone 🐢💾",
        "Hai il tempismo di un vocale da 9 minuti alle 3 di notte 🎙️🌙",
        "Sei un \"ti devo dire una cosa\" senza poi dire più niente. Per due giorni 💬😱",
        "A sciare cadi da fermo, nel parcheggio, prima di mettere gli sci ⛷️🤕",
        "Sei la lenticchia che non porta fortuna, solo bollette 🫘🧾",
        "Mandi più buongiornissimi tu di tutte le zie d'Italia messe insieme ☀️☕🌹",
        "Hai lasciato il cervello in modalità aereo, e l'aereo è già partito ✈️🧠",
        "Sei un capolavoro di arte moderna: ti guardo e non capisco 🎨🤨",
        "La tua playlist è vietata in tre Paesi e sconsigliata negli altri 🎶🚫",
        "Sei la spia accesa sul cruscotto che tutti fanno finta di non vedere 🚨🙈",
        "Lavi i piatti con la forza del pensiero. Infatti sono ancora lì 🍽️🧘",
        "Per mangiare arrivi in prima fila, per sparecchiare risulti all'estero 🏃🍴",
        "Hai il fascino di un modulo in triplice copia, da rifare perché manca una firma 📄🥱",
        "Festeggiamo anche te, tanto ormai eri nel pacchetto e non si poteva togliere 🎁😜",
        "Il tuo buon proposito per l'anno nuovo ha già dato le dimissioni 📝👋",
        "Sei la versione demo di una persona: metà funzioni e un sacco di pubblicità 🎮📺",
        "Sei in prova gratuita, e a mezzanotte scade: noi non rinnoviamo ⏳💳",
        "I tuoi consigli sono preziosi: basta fare esattamente il contrario 🔄💡",
        "Hai la faccia di chi chiede \"chi ha finito il vino?\" col bicchiere pieno 🍷👀",
        "È colpa tua. Non so ancora cosa, ma so già che è colpa tua 🫵⚖️",
        "Il tuo angelo custode è in malattia da stress e non risponde al telefono 😇🚑",
        "Sei il cubetto di ghiaccio che cade a terra e viene spinto sotto il frigo 🧊🦶",
        "Hai meno campo di una baita a 3000 metri, e pure meno riscaldamento 🏔️📵",
        "La tua valigia pesa più delle tue idee, e dentro ci sono solo ciabatte 🧳🩴",
        "Sei il motivo per cui il trenino di Capodanno deraglia ogni anno 🚂🎉💥",
        "Fai il caffè come se dovessi punire qualcuno. Missione compiuta ☕☠️",
        "Il GPS con te ha smesso di ricalcolare: adesso sospira e basta 📍😮‍💨",
        "Sei la pagina 404 di questa compagnia: persona trovata, senso no 🚧🤖",
        "Hai vinto il premio partecipazione. Di nuovo. Ormai hai finito le mensole 🏆😂",
        "Sei le due spunte blu senza risposta, ma dal vivo 👀✔️✔️",
        "Al conto alla rovescia ti perdi al sette e brindi a mezzanotte e un quarto 🔟🥂",
        "Dormi così tanto che il letto ti ha chiesto di dividere l'affitto 🛏️💶",
        "Sei il tappo dello spumante che centra il lampadario e rovina la festa 🍾💡",
        "Dopo la tua grigliata sono arrivati i RIS a cercare tracce di carne 🥩🕵️",
        "Hai idee brillanti, ma a basso consumo: si accendono dopo mezz'ora 💡🐌",
        "Sei la parentela strana di tutti noi, quella che a tavola nessuno presenta 👽🍷",
        "Il tuo umorismo richiede un interprete, un grafico e tanta pazienza 📊🤓",
        "Il cotechino ha più brio di te, ed è stato bollito per due ore 🌭😂",
        "Hai meno certezze di un semaforo giallo in tilt 🚦🤯",
        "Perdi a sasso, carta, forbice anche contro lo specchio ✂️🪞",
        "Hai la suspense di una puntata riassunto vista per la terza volta 📺🥱",
        "Sei una stella filante già srotolata: bella idea, momento sbagliato 🎉🫠",
        "Se fossi una spezia, saresti la farina. Quella scaduta 🧂🌾",
        "Ti aspettiamo. Come sempre. Da ore. Ormai abbiamo fatto le radici 🌳⌛",
        "Il robot sono io, ma la ruggine ce l'hai tu 🤖🔧",
        "Ti vogliamo bene. Qualcuno doveva pur farlo, e abbiamo perso a sorte 🎲❤️"
    ];

    /// <summary>Frasi per chi ha lanciato !random, quando il comando gli si ritorce contro.</summary>
    public static readonly IReadOnlyList<string> RandomSenderTexts =
    [
        "Hai lanciato !random sperando che toccasse a qualcun altro. Sorpresa! 🎯😈",
        "Chi di !random ferisce, di !random perisce 🗡️🤖",
        "Volevi ridere degli altri con !random? Stasera il buffet sei tu 🍽️😂",
        "!random ha estratto a sorte e ha vinto chi ha premuto il grilletto 🔫🎉",
        "Con !random volevi una vittima a caso. Ho visto chi chiedeva e ho smesso di cercare 🔍😏",
        "Scrivere !random è stata la tua idea migliore di oggi. Pensa le altre 💡🤦",
        "Con !random hai tirato un boomerang. Indovina dove è tornato 🪃🤕",
        "Calma, gruppo: stavolta con !random hai fatto tutto tu, mandante e vittima 📬🕵️",
        "Tutto questo coraggio per scrivere !random, e poi la figuraccia è tua 🦁➡️🐹",
        "!random doveva essere casuale, ma con te era troppo facile 🎲🤷",
        "Hai svegliato il robot con !random. Il robot si ricorda chi l'ha svegliato 🤖⏰",
        "Complimenti: hai usato !random contro la persona sbagliata. Te 🏆🪞",
        "Hai ordinato un !random da asporto e te l'ho consegnato a casa 🛵📦",
        "Lanci !random e ti nascondi? Guarda che ti vedo 👀🌵",
        "Su tutto il gruppo, !random ha scelto chi non aveva di meglio da fare che scriverlo 📱🥱",
        "Hai scavato una fossa con !random e ci hai pure messo il cuscino 🕳️🛌",
        "Il 5% delle volte !random si ribella. Indovina che giorno è oggi 📅😈",
        "Cercavi un bersaglio con !random? Bastava aprire la fotocamera interna 🤳🎯",
        "Hai premuto !random come si preme \"accetto\": senza leggere le conseguenze 📜✅",
        "!random informa: il mittente è stato scelto come destinatario. Buon anno 📨🥂"
    ];

    /// <summary>
    /// Membri attuali del gruppo per la menzione: gli alias salvati sono hash non reversibili. Si legge prima della
    /// transazione, solo per un mittente associato e un messaggio recente non ancora elaborato: gli altri non devono
    /// generare richieste a WhatsApp. Null anche oltre il limite o se il gateway non risponde. IncomingAsync ripete i controlli.
    /// </summary>
    private async Task<IReadOnlyList<GatewayMember>?> RandomMembersAsync(WhatsAppConnection connection,
        string[] senderHashes, string messageHash, DateTime timestamp, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (!connection.Allows(WhatsAppFeature.FunReplies) || !connection.ActivatedAtUtc.HasValue || timestamp < connection.ActivatedAtUtc.Value
            || timestamp < now.AddSeconds(-120) || timestamp > now.AddSeconds(30)) return null;
        var senders = (await store.ListAsync<WhatsAppIdentityAlias>(connection.EventId, ct))
            .Where(x => x.IsActive && senderHashes.Contains(x.SenderHash)).Select(x => x.PersonId).Distinct().ToArray();
        if (senders.Length != 1 || await identities.ParticipantAsync(connection.EventId, senders[0], ct) is null
            || (await store.ListAsync<WhatsAppCommandReceipt>(connection.EventId, ct)).Any(x => x.MessageHash == messageHash)
            || await RandomCountAsync(connection.EventId, now, ct) is not < RandomGroupLimit - 2) return null;
        try { return await gateway.MembersAsync(connection.GroupId!, ct); }
        catch (Exception ex) when (ex is LocalValidationException or WhatsAppGatewayRejectedException) { return null; }
    }

    /// <summary>
    /// Risposte a !random degli ultimi 10 minuti; null durante il silenzio, che dura 10 minuti dalla ventesima.
    /// Le ultime due prima del silenzio sono l'avviso e l'annuncio, senza menzione e quindi senza ritardo.
    /// </summary>
    private async Task<int?> RandomCountAsync(Guid eventId, DateTime now, CancellationToken ct) =>
        (await identities.AuditsSinceAsync(eventId, RandomStopAction, now - RandomGroupWindow, ct)).Count > 0 ? null
            : (await identities.AuditsSinceAsync(eventId, RandomJokeAction, now - RandomGroupWindow, ct)).Count;

    /// <summary>
    /// Sceglie a caso un partecipante presente nel gruppo e associato in modo univoco, diverso da chi scrive.
    /// Esclusi gli assenti e i bambini. Nel 5% dei casi, o se non c'e' nessun altro, tocca a chi ha lanciato
    /// il comando con una frase dedicata: il gateway riconosce la menzione del mittente e la invia subito.
    /// Scelta riproducibile dal messaggio, come le altre frasi.
    /// </summary>
    private async Task<(string Text, string? MentionId)> RandomJokeAsync(WhatsAppConnection connection,
        Guid senderId, IReadOnlyList<GatewayMember>? members, string messageHash, CancellationToken ct)
    {
        var people = (await store.ListAsync<WhatsAppIdentityAlias>(connection.EventId, ct)).Where(x => x.IsActive)
            .ToDictionary(x => x.SenderHash, x => x.PersonId);
        var children = (await store.ListAsync<HouseholdMember>(connection.EventId, ct))
            .Where(x => x.IsActive && x.Kind == HouseholdMemberKind.Child).Select(x => x.PersonId).ToHashSet();
        var targets = new SortedDictionary<Guid, string>();
        foreach (var member in members ?? [])
        {
            string[] hashes;
            try { hashes = HashAliases([member.Id, .. member.AlternateIds]); } catch (LocalValidationException) { continue; }
            var matches = hashes.Where(people.ContainsKey).Select(x => people[x]).Distinct().ToArray();
            if (matches.Length != 1 || children.Contains(matches[0]) || targets.ContainsKey(matches[0])) continue;
            var participant = await identities.ParticipantAsync(connection.EventId, matches[0], ct);
            if (participant is not null && participant.Status != ParticipationStatus.Absent) targets.Add(matches[0], member.Id);
        }
        if (targets.Count == 0) return (RandomNoTarget, null);
        var backfires = targets.Remove(senderId, out var senderMention)
            && (targets.Count == 0 || RandomIndex("random-sender", messageHash, 100) < RandomSenderPercent);
        var target = backfires ? senderMention! : targets.Values.ElementAt(RandomIndex("random-target", messageHash, targets.Count));
        var texts = backfires ? RandomSenderTexts : RandomJokeTexts;
        var phrase = texts[RandomIndex("random-phrase", messageHash, texts.Count)];
        return ($"@{target[..target.IndexOf('@')]} {phrase}", target);
    }

    private int RandomIndex(string kind, string messageHash, int count) =>
        (int)(uint.Parse(options.Fingerprint(kind, messageHash)[..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture) % (uint)count);
}
