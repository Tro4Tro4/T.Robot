# Milestone 43 - Personalita' del bot

Richiesta dell'utente del 25 dicembre 2026: toni ispirati a Bender di Futurama, versione "cattivello". Testi originali, non citazioni.

## Regole di scrittura

- Il bersaglio sono gli umani in generale: mai aspetto, famiglia, assenze o soldi di una persona.
- Niente alcol, parolacce o contenuti per adulti: nel gruppo ci sono bambini.
- Comandi, date, importi, scadenze e istruzioni restano completi e leggibili; la battuta si aggiunge, non li sostituisce.
- Nessun nuovo dato personale nel gruppo.
- La battuta sulla famiglia non compare quando la famiglia e' assente.

## Cosa cambia

Solo testi in `src/TRobot.Application/WhatsApp`: presenza e soggiorno, famiglia, domande aggiuntive, promemoria, chiusura del riepilogo, `!costo`, `!aiuto`, pasti e le 40 frasi per i comandi sbagliati. Nessuna modifica a regole, database o gateway.

`!presenza forse` e `!presenza no` senza nucleo ricevono ancora la sola reazione, per scelta dell'utente. Il gateway rifiuta comunque una risposta di gruppo con testo e reazione insieme.

## Messaggio di Natale

Su richiesta esplicita, un solo messaggio al gruppo Capodanno il 25 dicembre 2026 alle 12:00 italiane, testo approvato dall'utente. Timer monouso `trobot-natale.timer` sulla VM, che usa direttamente `/send` del gateway: il messaggio non compare tra quelli del portale. Non e' un precedente per invii automatici.

## Visita in giornata

Per chi viene un solo giorno senza dormire il bot diceva "1 giorni, 0 notti" e `!costo` segnava l'alloggio "da definire". Ora i testi parlano di presenza in giornata, l'alloggio vale zero e la pagina Soggiorni ha un modulo per registrare o correggere arrivo e giorni di un confermato. Nessuna migrazione.

## Stato

Suite .NET 774/774 (773 nel giro completo, piu' un test aggiornato al nuovo testo e rieseguito), gateway 76/76, revisione indipendente APPROVED. Rilascio Web e gateway autorizzato dall'utente il 25 dicembre 2026 insieme alla M42.

Visita in giornata: suite .NET 780/780, revisione indipendente APPROVED dopo una correzione. Rilasciata il 25 dicembre 2026, solo Web: `giornata-20261225-x64`, commit `04dbbab`.
