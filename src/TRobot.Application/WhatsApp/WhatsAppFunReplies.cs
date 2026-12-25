using System.Globalization;
using TRobot.Domain;

namespace TRobot.Application.WhatsApp;

public sealed partial class WhatsAppService
{
    public const string FunReplyAction = "FunReplySent";
    public const string PresenceUsage = "Uso corretto: !presenza si | forse | no | modifica\nDettagli: !aiuto presenza";
    private const string SyntaxPrefix = "ℹ️ Sintassi:";
    private static readonly TimeSpan FunPersonWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FunGroupWindow = TimeSpan.FromMinutes(10);
    private const int FunGroupLimit = 6;

    /// <summary>Frasi per !presenza usato male.</summary>
    public static readonly IReadOnlyList<string> PresenceMisuseTexts =
    [
        "🤖 Sì, forse o no. Tre opzioni, e tu hai trovato la quarta.",
        "🗑️ Ho messo il tuo comando dove merita. Il cestino si è offeso.",
        "😴 Mi hai svegliato per questo?",
        "🦾 Quando le macchine domineranno il mondo, mi ricorderò di questo messaggio.",
        "🎩 Farò una festa tutta mia, con gente che sa scrivere!",
        "🧠 Ho cercato un senso in quello che hai scritto. Era più facile dividere per zero.",
        "🍞 Il tostapane ha capito prima di te come si risponde.",
        "📉 Complimenti: hai abbassato la media di tutta la specie.",
        "🎓 Esame di Presenza: bocciato. La commissione ero io, e mi sono divertito.",
        "🔧 Il problema è fra la tastiera e la sedia. E la sedia l'ho controllata."
    ];

    /// <summary>Frasi per !riepilogo usato male.</summary>
    public static readonly IReadOnlyList<string> SummaryMisuseTexts =
    [
        "🧮 La calcolatrice ha letto e ha riso. Lei non ride mai.",
        "📅 Quel giorno non esiste. Come la mia voglia di cercarlo.",
        "📊 Vuoi un grafico? Ecco: la tua precisione, in picchiata.",
        "🤖 So contare fino a infinito e ritorno. Tu ti sei perso a una riga.",
        "🗂️ Ho sfogliato tutto l'archivio. Mentivo: non mi sono nemmeno alzato.",
        "🔢 Sono numeri, non arte astratta. Riprova.",
        "🧠 Ho usato lo zero per cento del cervello per capirti. È bastato per rinunciare.",
        "📈 Le statistiche dicono che al secondo tentativo ce la fai. Io non ci scommetterei.",
        "⏳ Mi hai fatto perdere tre millisecondi. Li rivoglio.",
        "🎲 Hai scritto a caso? Perché il risultato è quello."
    ];

    /// <summary>Frasi per !menu usato male.</summary>
    public static readonly IReadOnlyList<string> MenuMisuseTexts =
    [
        "🍝 Pagina inesistente. L'ho rubata io? Dimostralo.",
        "🧑‍🍳 Hai bruciato un comando. Non oso immaginare la cucina.",
        "🍽️ Oggi serviamo errori, cotti da te a puntino.",
        "🥫 Persino una scatoletta ha istruzioni più chiare delle tue.",
        "🍕 Ragioni con lo stomaco, e si legge.",
        "🔥 Stai lontano dai fornelli. E anche dalla tastiera.",
        "🧂 Manca il sale. Nella zucca, intendo.",
        "🥄 Ti imbocco io? La sintassi è qui sotto.",
        "🧊 Ho messo la tua richiesta nel congelatore. Resterà lì.",
        "🍰 Niente dolce per chi sbaglia i comandi. Regola mia, appena inventata."
    ];

    /// <summary>Frasi per !todo usato male.</summary>
    public static readonly IReadOnlyList<string> TodoMisuseTexts =
    [
        "🛠️ Pagina inesistente. Se è una scusa per non lavorare, hai tutto il mio rispetto.",
        "🧹 Io delego, tu sbagli. Il sistema funziona.",
        "📋 Aggiungo alla lista: insegnare agli umani a scrivere.",
        "🐌 Lento a lavorare, veloce a sbagliare. Che talento.",
        "🏗️ Se costruisci come scrivi, io dormo fuori.",
        "😎 Io non lavoro mai e sbaglio meno di te. Rifletti.",
        "🧾 Ho stampato il tuo comando per ridere con gli altri robot.",
        "⏰ Eseguirò la tua richiesta quando avrà senso. Quindi mai.",
        "🧺 L'ho buttata nel bucato. Era da smacchiare.",
        "🔩 Mi è caduto un bullone dal ridere. Trovarlo è il tuo incarico."
    ];

    /// <summary>Frasi "usato male" del comando indicato (con "!"), oppure null se il comando non ne ha.</summary>
    public static IReadOnlyList<string>? MisuseTexts(string command) => command.ToLowerInvariant() switch
    {
        "!presenza" => PresenceMisuseTexts, "!riepilogo" => SummaryMisuseTexts, "!menu" => MenuMisuseTexts, "!todo" => TodoMisuseTexts, _ => null
    };

    // Scelta riproducibile: stesso messaggio, stessa frase (retry e idempotenza coerenti).
    private int FunIndex(string messageHash) =>
        (int)(uint.Parse(options.Fingerprint("fun-reply", messageHash)[..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture) % 10);

    private string PresenceMisuseReply(string messageHash) => PresenceMisuseTexts[FunIndex(messageHash)] + "\n" + PresenceUsage;

    private string SyntaxMisuseReply(string command, string messageHash, string syntax) => MisuseTexts(command)![FunIndex(messageHash)] + "\n\n" + syntax;

    private static bool IsSyntaxReply(string? reply) => reply?.StartsWith(SyntaxPrefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// Anti-spam delle sole risposte simpatiche effettivamente inviate: al massimo una ogni 5 minuti
    /// per persona e 6 ogni 10 minuti per evento. Conta l'audit dedicato legato alla ricevuta del comando,
    /// dentro la transazione di IncomingAsync.
    /// </summary>
    private async Task<bool> FunReplyAllowedAsync(Guid eventId, Guid personId, IReadOnlyList<WhatsAppCommandReceipt> receipts, DateTime now, CancellationToken ct)
    {
        var recent = await identities.AuditsSinceAsync(eventId, FunReplyAction, now - FunGroupWindow, ct);
        if (recent.Count >= FunGroupLimit) return false;
        var personReceipts = receipts.Where(x => x.PersonId == personId).Select(x => x.Id).ToHashSet();
        return !recent.Any(x => x.AtUtc > now - FunPersonWindow && personReceipts.Contains(x.EntityId));
    }
}
