# Milestone 41 - Quote di partecipazione per evento

Data: 11 dicembre 2026. Rilasciato su Google Cloud l'11 dicembre 2026 con la release `quote-partecipazione-20261211-x64` (commit `2fed2c0`).

## Obiettivo

Calcolare i conti delle partecipazioni di un evento da presenze e risposte, con un unico punto di configurazione degli importi e un'unica funzione usata da portale e WhatsApp. Primo caso d'uso: Vodala 2026 (19 dicembre), 40 EUR ad adulto, 20 EUR a bimbo, supplemento per chi sale col gatto.

Su richiesta dell'utente durante il lavoro il supplemento e' stato reso generico: **ogni risposta a una domanda chiusa puo' avere un costo in EUR**. Il calcolo non dipende da parole come "gatto".

## Modello dei dati

| Dato | Dove |
| --- | --- |
| Stato della presenza | `EventParticipants.Status` (`Confirmed`, `Undecided`, `Absent`, `NoResponse`) |
| Adulto o bimbo | `HouseholdMembers.Kind` del nucleo attivo; senza nucleo o classificazione vale adulto |
| Date | `AttendanceStay`; per gli eventi a data fissa il soggiorno e' implicito |
| Risposte alle domande | `AttendanceAnswers` (una riga per persona e domanda), opzioni in `AttendanceQuestionOptions` |
| Costo di una risposta | `AttendanceQuestionOptions.Surcharge` (decimal, default 0) |
| Importi base | `ParticipationFeeSettings` per evento: `AdultAmount`, `ChildAmount` |

Formula effettiva: `(bimbo ? ChildAmount : AdultAmount) + somma dei Surcharge delle risposte date`. Contano solo i confermati: gli indecisi sono mostrati a parte, gli assenti esclusi. Se una domanda ha risposte a costo e la persona non ha risposto, il supplemento non viene addebitato e la persona e' "da definire".

I totali non vengono salvati: sono ricalcolati a ogni lettura, quindi si aggiornano subito dopo una presenza, una risposta dal gruppo o dal portale e dopo `!presenza modifica` (che per gli eventi a data fissa riapre proprio le domande).

## Comportamento

- **Soggiorni** (portale): sezione "Quote di partecipazione" con importi adulto e bambino, totale, conteggi (adulti, bambini, con supplemento, da definire, forse esclusi, assenti esclusi) e tabella per persona con supplemento, quota e note. Accanto a ogni risposta della sezione domande c'e' un campo "Costo EUR" con "Salva costo".
- **`!riepilogo`**: blocco aggregato con adulti, bambini, persone con supplemento e totale; nessun nome e nessun importo individuale. Compare solo in prima pagina e solo se il messaggio resta sotto i 2000 caratteri. Non compare nel riepilogo giornaliero.
- **`!costo`**: somma la quota di partecipazione (con la voce del supplemento) al totale personale e al totale del nucleo. Il comando ora risponde anche agli eventi che hanno solo le quote e nessuna tariffa di alloggio.
- Il denaro pubblicato nel gruppo resta solo aggregato, coerentemente con la regola del progetto.

## Autorizzazioni e validazione

Importi con massimo due decimali e tetto di 100.000 EUR. Salvataggi solo da organizzatore attivo dell'evento, con conferma esplicita, revisione ottimistica e audit (`ParticipationFeesChanged`, `QuestionOptionCostChanged`). Le risposte dal portale continuano a passare dal servizio validato esistente.

## File

- `src/TRobot.Domain/ParticipationFees.cs`: entita' e `ParticipationFeeRules`.
- `src/TRobot.Domain/AttendanceQuestion.cs`: `Surcharge` e `SetSurcharge` sull'opzione.
- `src/TRobot.Application/Attendance/ParticipationFeeService.cs`: calcolo unico, salvataggio importi e costi.
- `src/TRobot.Application/WhatsApp/AttendanceOverview.cs`, `WhatsAppAttendanceQuestions.cs`, `WhatsAppAttendanceSummary.cs`, `WhatsAppCosts.cs`.
- `src/TRobot.Web/Controllers/StaysController.cs`, `Models/AttendanceCollectionModels.cs`, `Views/Stays/Index.cshtml`, `Program.cs`.
- `src/TRobot.Infrastructure/Persistence/ParticipationFeeConfiguration.cs`, `AttendanceQuestionConfiguration.cs`.
- Migrazione `20261211170724_ParticipationFees`: colonna `Surcharge` (default 0) e tabella `ParticipationFeeSettings`.
- `tests/TRobot.Tests/ParticipationFeeTests.cs`.

## Verifiche

Build 0 errori (restano gli avvisi NU1902/NU1903 su Identity 10.0.6 gia' noti). Test mirati su quote, costi, riepiloghi, soggiorni, presenze e migrazioni: 168 superati. Suite completa: **772/772 superati**, uscita 0, 10 m 53 s (5 test nuovi rispetto ai 767 precedenti).

## Rilascio su Google Cloud

- Release `quote-partecipazione-20261211-x64`, solo Web (227 file), commit `2fed2c0`, unita a `main` in fast-forward e pubblicata su GitHub.
- Migrazione `20261211170724_ParticipationFees` da `20261203221404_AccommodationExtraCharges`: colonna `Surcharge` con default e tabella `ParticipationFeeSettings`. Solo istruzioni additive, nessuna ricostruzione, nessun `--allow-changes`.
- `activate`: rehearsal sulla copia del backup positivo, migrazione applicata, righe preesistenti conservate, file protetti e identita WhatsApp invariate, gruppo originale riconnesso.
- `verify`: servizi attivi e abilitati, integrita e foreign key positive, DB a `20261211170724_ParticipationFees` con 62 tabelle, `restarts` a zero per Web e gateway.
- `smoke.py`: TLS, login, 12 pagine riservate, gateway connesso al gruppo, asset allineati ai sorgenti, 8 GET/POST su moduli sospesi a 404, 3 POST senza antiforgery rifiutati, logout.
- Bersaglio di rollback: `presenze-costi-20261211-x64` (binari precedenti; lo schema resta migrato, la migrazione e' additiva).

## Limiti

- Non impostati gli importi reali su Vodala 2026: tariffa adulto, tariffa bimbo e costo della risposta "con il gatto" vanno salvati dal portale.
- Nessun invio WhatsApp reale di prova e nessun salvataggio su dati di produzione.
- La data di nascita non e' modellata: "bimbo fino a 12 anni" resta la classificazione decisa dall'organizzatore.
