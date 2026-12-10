# M39 - Risposte alle domande dal portale

Disegno e stato dell'implementazione del 9 dicembre 2026. Stato: implementata nel repository e inclusa nel rilascio `presenze-costi-20261210-x64` preparato il 10 dicembre (vedi `docs/MILESTONE_40.md`), non ancora attivato; non provata in un browser.

## Richiesta

L'utente ha aggiunto due presenze dal portale nell'evento Vodala. Non poteva indicare la risposta alla domanda aggiuntiva "Come salirai al Vodala" e le due persone non comparivano nel conteggio dei soggiorni, pur essendo presenti nel riepilogo presenze.

## Anomalia verificata

- La registrazione della presenza dal portale (`OrganizerAttendanceService.SetAsync`) cambia solo lo stato della partecipazione. Non crea un soggiorno e non tocca le domande.
- Con le date fisse il soggiorno implicito, introdotto il 3 dicembre, fa comparire la persona in tabella e nei conteggi giornalieri. Quel codice pero' non e' nella release Web attiva su Google, che resta la M37 del 27 novembre.
- Causa dei due sintomi: presenza confermata senza soggiorno salvato e nessun percorso per le risposte dal portale. Non e' un difetto dei conteggi: mancava il dato.

## Comportamento nuovo

- Nella pagina **Soggiorni**, sotto ogni domanda attiva, c'e' una tabella con i soli partecipanti confermati. Ogni riga ha la risposta corrente preselezionata e il pulsante Salva.
- Salvare registra o corregge la risposta nella stessa entita' del dialogo WhatsApp (`AttendanceAnswer`): una sola riga per persona e domanda, con `SenderId` uguale all'organizzatore e `AnsweredAtUtc` in UTC.
- La risposta compare subito nei conteggi della domanda in pagina e nei totali di `!riepilogo`.
- Regole: la domanda deve essere attiva, l'opzione deve appartenere alla domanda, la persona deve appartenere all'evento ed essere confermata. Serve la conferma esplicita tramite la casella del modulo; ogni riga invia `Confirmed=true` con il proprio pulsante.
- Audit `QuestionAnsweredFromPortal` con modulo `Attendance`. Salvare la stessa risposta non crea righe ne' audit aggiuntivi.
- Le domande disattivate conservano le risposte ma non si possono modificare dal portale fino alla riattivazione.

## File interessati

- `src/TRobot.Application/WhatsApp/WhatsAppAttendanceQuestions.cs`: record `AttendanceAnswerView`, campo `Answers` in `AttendanceQuestionView`, metodo `SaveAttendanceAnswerAsync`.
- `src/TRobot.Web/Models/AttendanceCollectionModels.cs`: `AttendanceAnswerInput`.
- `src/TRobot.Web/Controllers/StaysController.cs`: azione `Answer`.
- `src/TRobot.Web/Views/Stays/Index.cshtml`: tabella delle risposte e avviso esito.
- `tests/TRobot.Tests/WhatsAppAttendanceQuestionsTests.cs`: test `OrganizerRecordsAndCorrectsAnAnswerFromThePortal`.

## Schema e migrazioni

Nessuna modifica al modello EF: `AttendanceAnswer` esiste dalla migrazione `AttendanceStayModeAndQuestions`. `dotnet ef migrations has-pending-model-changes` resta pulito.

## Verifiche

- Build della soluzione senza errori e senza avvisi.
- Test di integrazione WhatsApp: 221 superati, 0 falliti, compreso il nuovo test.
- Il nuovo test copre: rifiuto per persona non ancora confermata, prima risposta, vista con la risposta, correzione con revisione incrementata e `SenderId` dell'organizzatore, salvataggio ripetuto senza modifiche, conferma mancante, organizzatore non autorizzato e domanda disattivata.
- Modello EF invariato.
- Pagina non aperta in un browser: manca ancora questa verifica.

## Limiti

- La tabella mostra solo i partecipanti confermati. Per un indeciso o un'assente la risposta si registra dopo la conferma della presenza.
- La pagina non crea il soggiorno salvato quando le date sono fisse: resta il soggiorno implicito per tabella, conteggi e riepilogo. I flussi che leggono solo il soggiorno salvato (`!proponi`, voto dei pasti) richiedono ancora un soggiorno completo, come documentato il 3 dicembre.
