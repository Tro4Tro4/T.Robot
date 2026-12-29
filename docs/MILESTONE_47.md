# M47 - Persone per piatto e menu nel gruppo

Richiesta dell'utente del 29 dicembre 2026: i pasti non si votano più, si gestiscono dal portale; serve un comando per vedere i pasti decisi per giorno; le persone si assegnano dal portale, anche più di una.

## Scelte dell'utente

- I nomi delle persone assegnate sono visibili nel gruppo con `!menu`.
- Le persone si assegnano al singolo piatto, non al pasto.
- Un piatto è visibile appena entra nel menu, senza approvazione. Finché il menu è vuoto il bot risponde con una battuta.

## Comportamento

- **Menu dei pasti**: su ogni piatto si assegnano una o più persone, con un compito facoltativo (massimo 80 caratteri). Riassegnare una persona ne aggiorna il compito; un compito vuoto non cancella quello esistente. Chi non è confermato o non è presente quel giorno è segnalato, mai bloccato. Chi si era offerto di cucinare è indicato, mai assegnato da solo.
- **`!menu`**: giorni da oggi in poi, con piatti e persone. `!menu gg/mm`, `!menu 31`, `!menu oggi` e `!menu domani` mostrano un giorno solo. Se il testo è troppo lungo il bot indica come chiedere gli altri giorni; un giorno con molti piatti si divide in pagine (`!menu gg/mm 2`).
- **Voto sospeso**: la pagina Preferenze pasti risponde 404 e sparisce dal menu del portale (`PortalModules:Enabled:Voting` a `false`). `!preferenze` spiega in privato che decidono gli organizzatori. Codice e dati restano: in produzione non è mai stata aperta una votazione.
- `!proponi` resta invariato.

## Tecnica

- `MealPlanAssignment` e migrazione additiva `20261229142638_MealPlanAssignments`: una sola tabella nuova. Rimozione logica, una riga per piatto e persona, storico `DishAssigned` e `DishUnassigned`.
- `!menu` non legge più il vecchio modulo Menu, sospeso e vuoto, e non richiede l'approvazione dell'elenco. `!porto` non è più citato nell'aiuto.
- Gateway invariato: lasciava già passare `!menu` con un argomento.

## Fuori dalla milestone

Avvisi automatici alle persone assegnate, conferma del compito dal bot, lista della spesa.

## Stato

Rilasciata su Google il 29 dicembre 2026 su richiesta dell'utente, solo Web: `menu-persone-20261229-x64`, commit `bd62f8c`, migrazione provata prima su copia; `activate`, `verify` e `smoke.py` riusciti. Il 29 dicembre 2026: 813/813 test .NET, modello EF allineato, revisione indipendente APPROVED dopo le correzioni (pagine per i giorni con molti piatti, compito vuoto che non cancella quello esistente). In produzione `MealVotingCycles` è vuota. Non provate le pagine in un browser né `!menu` dal telefono.
