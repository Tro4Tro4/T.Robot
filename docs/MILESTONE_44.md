# M44 - Chiusura evento

Richiesta dell'utente del 25 dicembre 2026: chiudere un evento finito (Vodala 2026) e zittire il bot nel suo gruppo, con un saluto prima della chiusura.

## Comportamento

- Pagina **Chiusura evento** nel menu dell'evento, visibile solo agli amministratori che lo gestiscono.
- **Saluto facoltativo**: testo proposto e modificabile, salvato come bozza. Si invia solo dalla normale anteprima WhatsApp con conferma. La chiusura non invia mai nulla da sola.
- **Chiusura** con conferma e controllo di revisione. In un'unica transazione: evento chiuso, gruppo disattivato, messaggi reali in coda annullati, scheduler automatico spento, storico registrato.
- **Il gateway non si spegne**: è unico per tutti gli eventi, quindi viene tolto solo il gruppo chiuso. Se il gateway non risponde l'evento si chiude lo stesso e il sito ignora già i comandi di quel gruppo.
- Se nessun altro evento usa WhatsApp, la pagina propone di scollegare il dispositivo con una conferma separata.
- **Dopo la chiusura** tutto è in sola consultazione, tranne spese e pagamenti. Nessun dato viene cancellato.
- **Riapertura** con conferma: i dati tornano modificabili, il gruppo resta scollegato e i messaggi annullati non ripartono.
- Gli eventi chiusi stanno in una sezione separata dell'elenco; la dashboard si apre su un evento ancora aperto.

## Tecnica

- `Event.ClosedAtUtc`, migrazione additiva `EventClosure` (una colonna facoltativa, nessuna riga modificata).
- `LocalOperations.ChangeAsync` rifiuta le modifiche a un evento chiuso, nella stessa transazione della scrittura: i moduli futuri sono protetti senza codice aggiuntivo. Le eccezioni usano esplicitamente `ChangeEvenIfClosedAsync`: contabilità, letture coerenti dei costi, chiusura, spegnimento ed esiti WhatsApp.
- I servizi con archivio proprio (presenze, dati evento, nomi) fanno lo stesso controllo.
- Sulla VM, senza gruppi attivi, controllo automatico e ripristino non fanno nulla. `release.py` richiede invece almeno un gruppo collegato: con tutti gli eventi chiusi la procedura di rilascio andrà adattata.

## Limiti accettati

- Un nome condiviso corretto da un evento aperto cambia anche negli eventi chiusi: la persona è unica.
- Messaggi già in fase di invio al momento della chiusura possono ancora arrivare finché il gateway non riceve i gruppi aggiornati. Se il processo si interrompe proprio in quel momento, restano segnati "in invio" e vanno verificati nel gruppo.
- L'assegnazione degli organizzatori resta modificabile anche su un evento chiuso.

## Stato

Suite .NET 787/787 il 25 dicembre 2026, revisione indipendente APPROVED dopo la correzione di due difetti (scollegamento concorrente del dispositivo, saluto precedente dopo una riapertura).

Rilasciata il 25 dicembre 2026, solo Web: `chiusura-evento-20261225-x64`, commit `f686a68`, migrazione `20261225093948_EventClosure` provata prima su copia. Attivazione, verifica e collaudo riusciti. Vodala 2026 chiusa da un amministratore dal portale lo stesso giorno, dopo il saluto: gruppo rilasciato, Capodanno 2027 ancora collegato.
