# M48 - Comando !random

Richiesta dell'utente del 30 dicembre 2026: un comando di puro divertimento per il gruppo di Capodanno. `!random` tagga un partecipante a caso con una presa in giro bonaria scelta tra 100 frasi, ciascuna con emoji e di massimo 100 caratteri (il limite iniziale di 50 è stato portato a 100 dall'utente il 31 dicembre).

## Comportamento

- `!random` da solo, nel gruppo autorizzato e da un mittente associato. Con argomenti o in privato è ignorato.
- Risposta nel gruppo: `@persona frase`, con menzione vera di WhatsApp.
- La frase arriva dopo un ritardo casuale tra 30 e 180 secondi (richiesta dell'utente del 31 dicembre), senza conferme immediate e senza bloccare gli altri comandi. L'attesa è solo in memoria nel gateway: un riavvio nel frattempo fa perdere la battuta. Il testo fisso senza menzione parte subito.
- Può uscire chiunque sia nel gruppo e associato a un partecipante, tranne chi scrive. Esclusi gli assenti e i bambini.
- Nel 5% dei casi il messaggio torna a chi ha lanciato il comando, con una di 20 frasi dedicate a chi ha scritto `!random` (richiesta del 31 dicembre). Questo messaggio parte subito, senza ritardo. Chi scrive riceve la frase dedicata anche se nel gruppo non c'è nessun altro sorteggiabile. Se chi scrive è assente o un bambino vale l'estrazione normale.
- Massimo 20 risposte ogni 10 minuti per evento. La diciannovesima è un avviso fisso in stile Bender, la ventesima annuncia il silenzio: da lì il bot ignora `!random` per 10 minuti esatti. Entrambe partono subito; le battute già in attesa arrivano comunque. Se nessuno è taggabile o l'elenco dei membri non è leggibile, risponde con un testo fisso senza menzione.
- Usa la funzione "Risposte spiritose" del pannello WhatsApp, evento per evento. Nei gruppi nuovi è spenta: va attivata per ricevere risposta. Con la funzione attiva la voce compare in `!aiuto`.

## Tecnica

- Il DB conserva solo impronte dei numeri: Application legge i membri dal gateway prima della transazione, solo per mittenti associati e messaggi recenti non ancora elaborati, ne calcola le impronte e restituisce l'identificativo scelto in `ReplyMentionId`. L'identificativo non viene salvato né scritto nei log.
- Il gateway accetta una menzione solo in risposta a `!random` nel gruppo e solo se il testo la contiene.
- `ReplyMentionId` è omesso dal JSON quando manca: il gateway precedente rifiuta campi sconosciuti, quindi gli altri comandi restano compatibili con la Web nuova.
- Scelta riproducibile dal messaggio, ricevuta `WhatsAppCommandReceipt`, audit `RandomJokeSent`. Nessuna migrazione.

Le frasi sono in `src/TRobot.Application/WhatsApp/WhatsAppRandomJokes.cs`.

## Stato

Rilasciata su Google il 31 dicembre 2026 su richiesta dell'utente, Web e gateway `random-20261231b-x64`, commit `236eba0`, nessuna migrazione. `activate`, `verify` e `smoke.py` riusciti. 821/821 test .NET, 78/78 test del gateway su Node 24, revisione indipendente APPROVED. "Risposte spiritose" risulta attiva per Capodanno 2027. Prova reale nel gruppo il 31 dicembre: invio riuscito dopo circa 90 secondi, tag visualizzato correttamente (confermato dall'utente). Ritorno al mittente, avviso e silenzio non ancora visti dal vivo.

Avviso alla diciannovesima risposta e silenzio dopo la ventesima: implementati il 31 dicembre 2026, 822/822 test .NET. Rilasciati lo stesso giorno, solo Web `random-stop-20261231-x64`, commit `273a3e8`: `activate`, `verify` e `smoke.py` riusciti.
