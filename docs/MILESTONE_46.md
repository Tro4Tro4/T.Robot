# M46 - Inserimenti dei partecipanti anche dal portale

Regola generale dell'utente del 26 dicembre 2026: ogni inserimento o conferma possibile dal bot deve essere possibile anche dal portale. Questa milestone chiude le lacune emerse dalla verifica.

## Comportamento

- **Proposte pasti:** l'organizzatore inserisce una proposta per conto di un partecipante. Stesse regole di `!proponi`: presenza confermata, giorno dentro il soggiorno, raccolta aperta. L'archivio indica chi l'ha inserita.
- **Preferenze pasti:** a votazione aperta si sceglie una persona e si salvano i piatti graditi, un pasto alla volta. Adulti confermati e bambini confermati collegati a un genitore; il votante è ricavato dal nucleo, mai dalla pagina. Lo storico indica l'organizzatore.
- **Presenza per tutta la famiglia:** dalla pagina Soggiorni si sceglie il nucleo, poi le persone per cui vale, la presenza e le date. Indeciso e Assente conservano le date già registrate, come nel bot. Con le date fisse valgono quelle dell'evento.
- Un dialogo di presenza aperto su WhatsApp viene chiuso per le persone modificate e per il genitore collegato. Un dialogo di voto aperto rileva la modifica alla risposta successiva e chiede di ricominciare.
- I comandi del bot non cambiano.

## Tecnica

- Nessuna migrazione: l'autore dal portale è ricavato dagli audit `ProposedFromPortal` e `PreferencesSavedFromPortal`.
- La pagina della famiglia usa un'impronta di nucleo, presenze e date: se cambiano nel frattempo il salvataggio viene rifiutato.
- Funziona anche con il gateway disattivato.

## Fuori dalla milestone

`!porto`, `!prendo` e `!fatto`, finché i moduli Menu e Attività restano sospesi nel portale.

## Stato

Il 26 dicembre 2026 suite completa 807/807 e modello EF allineato. La revisione indipendente ha dato APPROVED con rilievi minori; dopo aver corretto quelli che potevano far registrare dati sbagliati sono stati ripetuti i test delle aree toccate (141 esecuzioni positive, compreso un nuovo test), non l'intera suite. Pagine non provate in un browser.

Il 29 dicembre 2026 la suite completa è stata ripetuta sul codice finale, 808/808. Rilasciata lo stesso giorno su richiesta dell'utente insieme a M45, solo Web: `menu-pasti-20261229-x64`, commit `4f323fe`, migrazione `20261226085346_MealPlan` provata prima su copia. `activate`, `verify` e `smoke.py` riusciti. Nessun dato di prova inserito: le nuove pagine vanno ancora usate dal vero.
