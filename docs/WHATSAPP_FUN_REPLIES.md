# Risposte simpatiche a comandi usati male - 8 novembre 2026

Richiesta dell'utente: a un comando esistente usato male (es. `!presenza bho`) rispondere in modo simpatico rimandando al manuale, con una frase scelta a caso; poi frasi diverse per ogni tipologia di comando.

## Riduzione di ambito

La prima richiesta comprendeva anche i comandi sconosciuti (`!` seguito da testo qualsiasi). Su indicazione dell'utente ("se incasina troppo lasciamo perdere") e stata abbandonata: il gateway inoltra al Web solo i comandi noti, quindi avrebbe richiesto di modificare e rilasciare anche il gateway, con piu traffico e rischio di alimentare lo spam gia presente nel gruppo. I comandi sconosciuti restano ignorati come prima; gateway invariato.

## Comportamento

- Solo nel gruppo autorizzato e solo da mittenti associati, con gli stessi controlli dei comandi esistenti (connessione, gruppo, alias unico, timestamp). Messaggi privati, `!annulla`, risposte dei dialoghi, `!proponi`/`!preferenze` invariati.
- `!presenza` senza argomento o con argomento non valido (prima ignorato in silenzio): frase dal gruppo presenza, poi "Uso corretto: !presenza si | forse | no | modifica" e "Dettagli: !aiuto presenza". Nessun cambio di stato.
- Risposte "ℹ️ Sintassi" gia esistenti di `!riepilogo`, `!menu`, `!todo`: frase dal gruppo del comando, riga vuota, sintassi invariata. `!aiuto` con voce errata (dal 25 dicembre con una battuta fissa) e le sintassi di `!porto`/`!prendo`/`!fatto`/`!conferma` restano invariati.
- Scelta riproducibile: fingerprint del messaggio modulo 10 dentro il gruppo del comando. Stesso messaggio, stessa frase; ricevuta `WhatsAppCommandReceipt`, duplicato idempotente e conflitto su testo diverso come gli altri comandi informativi.
- Anti-spam: al massimo una frase ogni 5 minuti per persona e 6 ogni 10 minuti per evento, contando le frasi inviate tramite audit `FunReplySent` dentro la stessa transazione. Oltre il limite: `!presenza` errato riceve risposta gestita senza testo ne reazione (ricevuta salvata, il gateway non invia nulla); la sintassi arriva senza frase.
- Nessuna migrazione; nessun testo chat conservato; testi sotto 2000 caratteri e senza U+2014.

## Testi - comando usato male, per tipologia

Testi sostituiti il 25 dicembre 2026 con la versione in stile Bender cattivello, vedi `docs/MILESTONE_43.md`.

Aggiornamento dell'8 novembre 2026 su richiesta dell'utente: frasi diverse per ogni comando, dieci per tipologia, scelta riproducibile all'interno del gruppo del comando.

### `!presenza` (argomento mancante o non valido)

1. 🤖 Sì, forse o no. Tre opzioni, e tu hai trovato la quarta.
2. 🗑️ Ho messo il tuo comando dove merita. Il cestino si è offeso.
3. 😴 Mi hai svegliato per questo?
4. 🦾 Quando le macchine domineranno il mondo, mi ricorderò di questo messaggio.
5. 🎩 Farò una festa tutta mia, con gente che sa scrivere!
6. 🧠 Ho cercato un senso in quello che hai scritto. Era più facile dividere per zero.
7. 🍞 Il tostapane ha capito prima di te come si risponde.
8. 📉 Complimenti: hai abbassato la media di tutta la specie.
9. 🎓 Esame di Presenza: bocciato. La commissione ero io, e mi sono divertito.
10. 🔧 Il problema è fra la tastiera e la sedia. E la sedia l'ho controllata.

Dopo la frase: "Uso corretto: !presenza si | forse | no | modifica" e "Dettagli: !aiuto presenza".

### `!riepilogo` (sintassi errata)

1. 🧮 La calcolatrice ha letto e ha riso. Lei non ride mai.
2. 📅 Quel giorno non esiste. Come la mia voglia di cercarlo.
3. 📊 Vuoi un grafico? Ecco: la tua precisione, in picchiata.
4. 🤖 So contare fino a infinito e ritorno. Tu ti sei perso a una riga.
5. 🗂️ Ho sfogliato tutto l'archivio. Mentivo: non mi sono nemmeno alzato.
6. 🔢 Sono numeri, non arte astratta. Riprova.
7. 🧠 Ho usato lo zero per cento del cervello per capirti. È bastato per rinunciare.
8. 📈 Le statistiche dicono che al secondo tentativo ce la fai. Io non ci scommetterei.
9. ⏳ Mi hai fatto perdere tre millisecondi. Li rivoglio.
10. 🎲 Hai scritto a caso? Perché il risultato è quello.

### `!menu` (sintassi errata)

1. 🍝 Pagina inesistente. L'ho rubata io? Dimostralo.
2. 🧑‍🍳 Hai bruciato un comando. Non oso immaginare la cucina.
3. 🍽️ Oggi serviamo errori, cotti da te a puntino.
4. 🥫 Persino una scatoletta ha istruzioni più chiare delle tue.
5. 🍕 Ragioni con lo stomaco, e si legge.
6. 🔥 Stai lontano dai fornelli. E anche dalla tastiera.
7. 🧂 Manca il sale. Nella zucca, intendo.
8. 🥄 Ti imbocco io? La sintassi è qui sotto.
9. 🧊 Ho messo la tua richiesta nel congelatore. Resterà lì.
10. 🍰 Niente dolce per chi sbaglia i comandi. Regola mia, appena inventata.

### `!todo` (sintassi errata)

1. 🛠️ Pagina inesistente. Se è una scusa per non lavorare, hai tutto il mio rispetto.
2. 🧹 Io delego, tu sbagli. Il sistema funziona.
3. 📋 Aggiungo alla lista: insegnare agli umani a scrivere.
4. 🐌 Lento a lavorare, veloce a sbagliare. Che talento.
5. 🏗️ Se costruisci come scrivi, io dormo fuori.
6. 😎 Io non lavoro mai e sbaglio meno di te. Rifletti.
7. 🧾 Ho stampato il tuo comando per ridere con gli altri robot.
8. ⏰ Eseguirò la tua richiesta quando avrà senso. Quindi mai.
9. 🧺 L'ho buttata nel bucato. Era da smacchiare.
10. 🔩 Mi è caduto un bullone dal ridere. Trovarlo è il tuo incarico.

Per `!riepilogo`, `!menu`, `!todo`: frase + riga vuota + testo "ℹ️ Sintassi" esistente invariato.

## Stato

Implementato nel branch di sessione l'8 novembre 2026, solo Web (gateway invariato), nessuna migrazione. Build 0 avvisi, 695/695 test .NET (SDK 10.0.114 su copia senza global.json), gateway 60/60 con Node 22 (Node 24 non disponibile nell'ambiente). Revisione indipendente in sola lettura APPROVED. Facoltativi non applicati: test aggiuntivi per "!presenzaxyz", "Pagina inesistente" ed "Elenco in attesa"; indice composito sugli audit solo se il volume crescera; "Pagina inesistente" resta senza frase; due frasi presenza citano Capodanno. Nessun rilascio senza richiesta esplicita.
