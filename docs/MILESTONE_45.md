# M45 - Menu dei pasti dal portale

Richiesta dell'utente del 26 dicembre 2026: definire il menu dal portale, potendo cambiare giorno e aggiungere pasti. Valutata e scartata dall'utente l'ipotesi di togliere il giorno da `!proponi`: raccolta e voto su WhatsApp restano invariati.

## Comportamento

- Pagina **Menu dei pasti** (`/MealPlan?eventId=...`), nel menu dell'evento e collegata da Proposte pasti. Solo organizzatori assegnati.
- Le proposte ricevute entrano nel menu con giorno e pasto già compilati e modificabili. Non serve aver aperto o chiuso il voto.
- Gli organizzatori aggiungono anche piatti che nessuno ha proposto.
- Giorno, pasto e nome di ogni piatto si cambiano in ogni momento; un piatto si può togliere e rimettere.
- La proposta originale e le preferenze votate non cambiano mai. Se il piatto è stato spostato, la pagina mostra il giorno proposto in origine.
- Avviso, mai blocco, se chi si era offerto di cucinare non è confermato o non è presente quel giorno.
- Giorni ammessi: 31 prima e 31 dopo la data dell'evento, come in `!proponi`.
- Evento chiuso: sola consultazione.

## Tecnica

- `MealPlanItem` e `MealPlanService`; migrazione additiva `20261226085346_MealPlan`, una sola tabella `MealPlanItems`, nessuna riga esistente modificata.
- Una proposta sta nel menu una volta sola (indice univoco filtrato). La rimozione è logica, con storico `MealPlan` per aggiunte, modifiche e rimozioni.
- Il vecchio modulo Menu, sospeso, non è stato riusato: ha quantità e responsabili ma non giorno e pasto, e alimenta i comandi `!menu` e `!porto`.

## Fuori dalla milestone

Pubblicazione del menu su WhatsApp, incarichi e lista della spesa.

## Stato

Sviluppo locale, non rilasciata. Il 26 dicembre 2026: 802 test .NET, eseguiti in blocchi separati; un test storico di migrazione (`ClosureUpgradeKeepsExistingEventsOpen`) falliva perché contava le tabelle sull'ultima migrazione, è stato fissato alla propria e ripetuto con esito positivo. Modello EF allineato, revisione indipendente APPROVED. Il rilascio su Google richiede una richiesta esplicita, backup e prova della migrazione su copia.
