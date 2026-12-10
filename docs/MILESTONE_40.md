# M40 - Rilascio su Google di M39 e costi alloggio

Stato al 10 dicembre 2026: pacchetto Web e gateway caricati e messi in stage sulla VM, servizi non toccati, `current` invariato. Attivazione non eseguita.

## Obiettivo

Portare in produzione due gruppi di funzioni che erano solo nel repository:

- M39, risposte alle domande dal portale (9 dicembre, `docs/MILESTONE_39.md`).
- Tassa di soggiorno, adeguamento energetico, `!costo` in privato, dashboard con adulti e bambini, riepilogo senza la riga "fuori nucleo attivo" (3 dicembre, `docs/DECISIONS.md`).

Il DB operativo era gia' a `20261203221404_AccommodationExtraCharges`, cioe' all'ultima migrazione del codice: il rilascio non contiene SQL e non puo' far regredire lo schema.

## Codice rilasciato

- Commit `5ac5f2c`, che unisce il codice integrato dalla copia di lavoro (`ba2a94e`, cherry-pick di `2e8bf7c` e `437f25c`) e la correzione del fine riga descritta sotto.
- Il gateway e' incluso perche' `gateway.js` cambia: `!costo` ammesso tra i comandi e risposta privata solo per il mittente verificato del gruppo autorizzato.

## Correzione del fine riga nel gateway

Il primo `stage` si e' fermato con `gateway_dependencies_changed`. Causa: il repository ha `core.autocrlf=true` e nessun `.gitattributes`, quindi il checkout Windows scrive `package.json` e `package-lock.json` in CRLF mentre la release attiva sulla VM li ha in LF. Lo stesso valeva per i sorgenti `.js`, che sarebbero stati distribuiti con fine riga Windows.

Correzione: `.gitattributes` con `gateway/** text eol=lf` e ripristino dei file del gateway dal repository. Ora `package.json` ha hash `f63f324d...` e `package-lock.json` `b4e521b1...`, identici a `/opt/trobot/gateway/current`. Il pacchetto del Web non e' coinvolto: lo produce `dotnet publish`.

## Contenuto del pacchetto

`presenze-costi-20261210-x64`, in `.local/gcp/releases/presenze-costi-20261210-x64`:

- Web: 227 file, 9.310.032 byte, sha256 `84d3a6230627b6e08ddf557b8480ca777b5c94a1989a1040c0778ae5c5d82572`.
- Gateway: 8 file (`src/*.js`, `package.json`, `package-lock.json`), 26.920 byte, sha256 `afa1eb5f77d98aca2002b818c9d40c0064c283bd59b027759391d5a5bd60a0ba`.
- Nessuna migrazione: `remote_migration` e `local_migration` valgono entrambe `20261203221404_AccommodationExtraCharges`.

## Verifiche

Sul codice del commit `ba2a94e`:

- Build Release senza errori, con due avvisi NU1902 su `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.6 (non introdotti da questa modifica).
- Suite .NET: 766 test superati, 0 falliti.
- Gateway: `node --test` 65 test superati, compreso il test della risposta privata di `!costo`.
- `dotnet ef migrations has-pending-model-changes` pulito; il modello EF non cambia rispetto al DB operativo.
- Parita' con la copia di lavoro: le uniche differenze residue sono i cinque file di M39, che la copia non conteneva.

Sulla VM, dopo `prepare`, `upload` e `stage`:

- Release estratta in `/opt/trobot/app/releases/presenze-costi-20261210-x64` e `/opt/trobot/gateway/releases/presenze-costi-20261210-x64`, con runtime `linux-x64` verificato.
- `node_modules` copiato dalla release attiva, sintassi dei sorgenti e import di `@whiskeysockets/baileys`, `qrcode` e `pino` verificati come utente `trobot-whatsapp`.
- Nessun file SQL in `/opt/trobot/ops/migrations`.
- `services_changed: false` in upload e stage: Web, gateway, Caddy e timer di backup mai fermati.

## Passo successivo

```bash
python deploy/google/publish.py activate presenze-costi-20261210-x64
python deploy/google/publish.py verify   presenze-costi-20261210-x64
python deploy/google/smoke.py
```

`activate` non richiede `--allow-changes`: non c'e' migrazione. La procedura fa un backup coerente con DB, chiavi, sessione e configurazione Web, ferma timer, recovery, gateway e Web, cambia `current`, riavvia il gateway e aspetta la connessione al gruppo autorizzato; in caso di errore torna da sola ai binari precedenti `costo-20261203b-x64`.

## Rischi e limiti

- Il riavvio del gateway interrompe WhatsApp per qualche minuto; durante i rilasci M36 due tentativi lasciarono fermi gateway e timer. Qui non cambia `resume-gateway.py`, quindi non c'e' il rischio di un recovery incompatibile.
- Le pagine nuove non sono state aperte in un browser: la tabella delle risposte di M39 e il modulo tassa/energia dei Costi alloggio sono verificati solo da test di integrazione.
- `!aiuto` non elenca ancora `!costo`.
- Restano validi i limiti delle singole funzioni nelle sezioni del 3 e 9 dicembre di `docs/DECISIONS.md`.
