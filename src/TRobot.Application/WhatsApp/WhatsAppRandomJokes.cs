using System.Globalization;
using TRobot.Application.Local;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    public const string RandomJokeAction = "RandomJokeSent";
    public const string RandomNoTarget = "😴 Nessuna vittima disponibile. Riprova più tardi.";
    public const int RandomGroupLimit = 20;
    public const int RandomTextMaxLength = 50;
    private static readonly TimeSpan RandomGroupWindow = TimeSpan.FromMinutes(10);

    /// <summary>Prese in giro bonarie di !random: neutre nel genere, mai su aspetto, salute, soldi o origini.</summary>
    public static readonly IReadOnlyList<string> RandomJokeTexts =
    [
        "Sei la riunione che poteva essere una mail.",
        "Hai il carisma di un termosifone spento.",
        "Sei utile come un ombrello bucato.",
        "Anche il tuo navigatore si è arreso.",
        "Se la pigrizia fosse uno sport, arriveresti tardi.",
        "Hai la grinta di un bradipo in ferie.",
        "Sei il lunedì mattina delle persone.",
        "Il tuo neurone chiede un collega.",
        "Persino l'eco evita di risponderti.",
        "Sei come il Wi-Fi in montagna: non prendi.",
        "Balli come una sdraio che si chiude.",
        "Canti così bene che piove in cantina.",
        "Hai riflessi da lumaca in retromarcia.",
        "Sei la prova che il caffè non basta.",
        "Il tuo talento è ancora in spedizione.",
        "Hai la simpatia di un aggiornamento Windows.",
        "Cucini talmente bene che il cane ordina pizza.",
        "Hai il ritmo di una lavatrice scarica.",
        "Se fossi un'app, ti disinstallerei.",
        "Sei la batteria all'1% del gruppo.",
        "La tua sveglia ha chiesto il trasferimento.",
        "Sei puntuale come un treno sotto la neve.",
        "Le tue battute scadono prima del latte.",
        "Hai più scuse che calzini spaiati.",
        "Sei il coriandolo che trovi ad agosto.",
        "Ti ho cercato su Google: \"forse cercavi altro\".",
        "Hai l'energia di una pila del 1987.",
        "Sei l'uvetta nel panettone del gruppo.",
        "Il tuo oroscopo oggi dice: lascia stare.",
        "Sei il brindisi con l'acqua del rubinetto.",
        "Parcheggi come se piovessero meteoriti.",
        "Hai il senso dell'orientamento di una trottola.",
        "Fai più rumore di lavatrice e trapano insieme.",
        "Il tostapane ha più conversazione di te.",
        "Sei il petardo che non scoppia.",
        "Abbini i calzini a sorte o a sentimento?",
        "La tua ombra ha chiesto le ferie.",
        "Hai lo spirito d'iniziativa di un sasso.",
        "Sei la canzone che tutti saltano.",
        "Ogni tuo progetto inizia sempre domani.",
        "Sei l'ultimo pandoro in offerta a marzo.",
        "Giochi a carte come se fossero scontrini.",
        "Russi in quattro lingue, tutte sbagliate.",
        "Sei il tasto \"ricordamelo domani\" in persona.",
        "Hai la memoria di un pesce rosso distratto.",
        "Il tuo piano B è sperare nel piano A.",
        "Sei il manuale che nessuno legge.",
        "Se il silenzio è d'oro, tu sei al verde.",
        "Apparecchi così bene che mangiamo in piedi.",
        "Sei lo spoiler che nessuno ha chiesto.",
        "Hai la mira di chi butta la pasta fuori.",
        "Sei la vite che avanza dal mobile IKEA.",
        "Ti alleni solo ad aprire il frigo.",
        "Il divano ti ha messo tra i contatti stretti.",
        "Vai più piano del mio primo processore.",
        "Hai il tempismo di un vocale da 9 minuti.",
        "Sei il vocale da 9 minuti.",
        "Sciare? Tu cadi anche da fermo.",
        "Sei la lenticchia che non porta fortuna.",
        "Mandi più buongiornissimi tu che le zie.",
        "Hai lasciato il cervello in modalità aereo.",
        "Sei un capolavoro. Di arte incompresa.",
        "La tua playlist è vietata in tre Paesi.",
        "Sei la spia accesa che tutti ignorano.",
        "Lavi i piatti con la forza del pensiero.",
        "Prima fila a tavola, ultima fila ai piatti.",
        "Hai il fascino di un modulo in triplice copia.",
        "Festeggiamo anche te. Ormai sei nel pacchetto.",
        "Il tuo buon proposito? Troppo ottimista.",
        "Sei la versione demo di una persona.",
        "Sei in prova gratuita: non rinnoviamo.",
        "I tuoi consigli andrebbero letti al contrario.",
        "Hai la faccia da \"chi ha finito il vino?\".",
        "È colpa tua. Non so cosa, ma è colpa tua.",
        "Il tuo angelo custode è in malattia da stress.",
        "Sei il cubetto di ghiaccio che cade a terra.",
        "Hai meno campo di una baita a 3000 metri.",
        "La tua valigia pesa più delle tue idee.",
        "Sei il trenino di Capodanno che deraglia.",
        "Fai il caffè come fosse una punizione.",
        "Il GPS ti dice: \"arrangiati\".",
        "Sei la pagina 404 di questa compagnia.",
        "Hai vinto il premio partecipazione. Di nuovo.",
        "Sei il \"letto\" senza risposta.",
        "Conti alla rovescia e ti perdi al sette.",
        "Dormi così tanto che il letto paga l'affitto.",
        "Sei il tappo che finisce sul lampadario.",
        "La tua grigliata è un'indagine dei RIS.",
        "Hai idee brillanti, ma a basso consumo.",
        "Sei la parentela strana di tutti noi.",
        "Il tuo umorismo richiede un interprete.",
        "Anche il cotechino ha più brio di te.",
        "Hai meno certezze di un semaforo giallo.",
        "Perdi a sasso, carta, forbice allo specchio.",
        "Hai la suspense di una puntata riassunto.",
        "Sei la stella filante già srotolata.",
        "Se fossi una spezia, saresti la farina.",
        "Ti aspettiamo. Come sempre. Da ore.",
        "Il robot sono io, ma la ruggine ce l'hai tu.",
        "Ti vogliamo bene. Qualcuno deve pur farlo."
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
            || !await RandomAllowedAsync(connection.EventId, now, ct)) return null;
        try { return await gateway.MembersAsync(connection.GroupId!, ct); }
        catch (Exception ex) when (ex is LocalValidationException or WhatsAppGatewayRejectedException) { return null; }
    }

    private async Task<bool> RandomAllowedAsync(Guid eventId, DateTime now, CancellationToken ct) =>
        (await identities.AuditsSinceAsync(eventId, RandomJokeAction, now - RandomGroupWindow, ct)).Count < RandomGroupLimit;

    /// <summary>
    /// Sceglie a caso un partecipante presente nel gruppo e associato in modo univoco, chi scrive compreso.
    /// Esclusi gli assenti e i bambini. Scelta riproducibile dal messaggio, come le altre frasi.
    /// </summary>
    private async Task<(string Text, string? MentionId)> RandomJokeAsync(WhatsAppConnection connection,
        IReadOnlyList<GatewayMember>? members, string messageHash, CancellationToken ct)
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
        var target = targets.Values.ElementAt(RandomIndex("random-target", messageHash, targets.Count));
        var phrase = RandomJokeTexts[RandomIndex("random-phrase", messageHash, RandomJokeTexts.Count)];
        return ($"🎲 @{target[..target.IndexOf('@')]} {phrase}", target);
    }

    private int RandomIndex(string kind, string messageHash, int count) =>
        (int)(uint.Parse(options.Fingerprint(kind, messageHash)[..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture) % (uint)count);
}
