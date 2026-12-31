# Google Cloud - hosting T.Robot

**Stato al 27 novembre 2026** (infrastruttura e dati descritti al 25 novembre, release aggiornate qui sotto). Il 24 novembre l'utente ha spostato T.Robot da Azure a Google Cloud. Il trasferimento è stato fatto fuori da questo repository, che ne conserva solo i materiali privati in `.local`. Google è l'unica fonte operativa.

## Infrastruttura

- Progetto `t-robot-515709`, VM `trobot`, zona `us-central1-c`, tipo `e2-micro` x86_64 (circa 1 GB di RAM), disco da 29 GB, IP pubblico `34.29.22.143`. `trobot-capodanno.duckdns.org` punta qui.
- Firewall: `allow-trobot-web` (80/443 da ovunque), più le regole `default-*` del progetto (SSH 22, RDP 3389, ICMP, traffico interno).
- Release attive al 27 novembre: Web `/opt/trobot/app/releases/domande-presenza-20261127-x64` (M37), gateway `/opt/trobot/gateway/releases/waversion-20261203-x64` (M36 con revisione WhatsApp Web dinamica, rilasciata il 3 dicembre, vedi `docs/DECISIONS.md`; la precedente `multi-evento-20261127d-x64` resta per il rollback). Il DB è aggiornato all'ultima migrazione, `20261127142715_AttendanceStayModeAndQuestions` (59 tabelle). Le release precedenti (`md-20261121-x64`, `m34-x64`, `multi-evento-20261127-x64`, `...b-x64`, `...c-x64`) restano sul disco, non attive.

**Codice non rilasciato (al 3 dicembre 2026).** Il repository contiene M38 (rubrica comune tra gli eventi WhatsApp, nessuna migrazione), ruolo amministratore globale e reset password, eventi di un solo giorno con soggiorno implicito, totali delle domande in `!riepilogo` e pagina Costi alloggio. Le migrazioni `20261203140243_AccountAuditAdminActions` e `20261203213127_AccommodationCosts` non sono applicate al DB operativo. Per pubblicarle usare `publish.py` con backup e prova su copia; la migrazione dell'audit ricostruisce `AccountAudits` e richiede `--allow-changes AccountAudits`.

Stato ricavato dai documenti del repository: nessun controllo live sulla VM.
- Gli script operativi in `/opt/trobot/ops` (`backup.py`, `backup-with-gateway.sh`, `resume-gateway.py`) e le unit systemd sono gli stessi di Azure.

## Accesso amministrativo

- CLI `gcloud` installata con scoop (bucket `extras`) e autenticata con l'account Google del progetto. Progetto predefinito: `t-robot-515709`.
- Chiave SSH `~/.ssh/google_compute_engine` registrata nei metadati del progetto da `gcloud compute ssh`. L'utente remoto ha `sudo` senza password.
- La chiave host ED25519 (`SHA256:oT+xRu5pCYgZ9tq3NlJ/dQ4HNwnMIvI7nyz2yQGjnu0`) è stata confrontata con l'output di cloud-init nella console seriale e fissata in `.local/gcp/known_hosts`.
- Accesso con OpenSSH: `ssh -i ~/.ssh/google_compute_engine -o UserKnownHostsFile=.local/gcp/known_hosts -o StrictHostKeyChecking=yes <utente>@34.29.22.143`.

## Dati

- Il DB operativo deriva dal backup del 23 ottobre 2026, cioè dall'export Oracle verso Azure, portato all'ultima migrazione. Le modifiche fatte su Azure fra il 23 ottobre e il 24 novembre non sono presenti: per esempio, nessuna proposta pasti.
- Il 25 novembre la VM Azure non era più raggiungibile (SSH e HTTPS in timeout). L'utente ha deciso di non recuperarla: i pochi dati mancanti verranno reinseriti a mano dal portale.
- L'evento di simulazione rimosso il 23 ottobre non è presente nel DB operativo.

## Backup

- Il 25 novembre `trobot-backup.timer` era disabilitato e non era mai partito. Prima di attivarlo è stato eseguito un backup di prova: esito positivo, 8,1 MB con DB, chiavi, configurazione e sessione WhatsApp, integrità e foreign key verificate. Il gateway, fermato durante la copia, si è riconnesso da solo al gruppo autorizzato in circa due minuti.
- Il timer è abilitato e attivo: ogni giorno alle 03:30 UTC, con un ritardo casuale fino a 15 minuti. I backup restano sulla VM in `/var/backups/trobot`, senza rotazione automatica né copia esterna.

## Avvio automatico

Il 25 novembre `trobot.service`, `trobot-whatsapp.service` e `caddy.service` risultavano `disabled`: dopo un riavvio della VM non sarebbero ripartiti da soli. Su richiesta dell'utente sono stati abilitati all'avvio (`systemctl enable`, senza riavviarli). Il gateway richiama `trobot-whatsapp-resume.service` tramite `Wants=`. Dopo la modifica tutti i servizi risultano attivi, con NRestarts=0, e il sito risponde 200. Il comportamento dopo un riavvio reale non è ancora stato collaudato.

## Procedura di rilascio

Script versionati in `deploy/google/`. Generalizzano le procedure Azure già usate con successo, adattate a x64.

- `publish.py`: driver locale, da eseguire sul PC dalla root del repository.
- `release.py`: script remoto, eseguito come root e installato in `/opt/trobot/ops/release.py`.
- `smoke.py`: collaudo pubblico.
- `test_release.py`: test offline (`python -m unittest deploy/google/test_release.py`).

La configurazione dell'host è in `.local/gcp/host.json`, che non è versionato e contiene host, utente, chiave e `known_hosts`. Il materiale di ogni release finisce in `.local/gcp/releases/<nome>`.

```powershell
python deploy/google/publish.py prepare  <nome> [--gateway]   # build linux-x64, pacchetti e hash, SQL dalla migrazione presente sulla VM
python deploy/google/publish.py release  <nome>               # upload + stage + activate + verify + smoke
# oppure un passo alla volta: upload, stage, activate [--allow-changes T1,T2], verify; poi python deploy/google/smoke.py
```

Nome consigliato: `<argomento>-AAAAMMGG-x64`. Ogni nome si usa una sola volta: un tentativo fallito richiede un nome nuovo.

Cosa fa:

1. **prepare.** Pretende che `src/` e `gateway/` non abbiano modifiche non committate, poi registra il commit. Esegue `dotnet publish` in Release `linux-x64` framework-dependent e crea il pacchetto del Web, escludendo DB, chiavi, sessioni e configurazioni di produzione. Con `--gateway` crea anche il pacchetto del gateway: solo `src/*.js`, `package.json` e `package-lock.json`. Legge l'ultima migrazione applicata sul DB della VM e, se il codice ne ha di più recenti, genera lo script SQL con `dotnet ef migrations script`. Rifiuta di procedere se la VM è più avanti del codice.
2. **upload.** Copia i pacchetti e `release.py` in `~/trobot-staging/<nome>` dell'utente SSH, installa `release.py` e ne verifica l'hash sulla VM.
3. **stage.** Estrae i pacchetti in `releases/<nome>`, dopo aver verificato hash e file ammessi. Controlla che il runtime sia `linux-x64`. Per il gateway pretende dipendenze identiche alla release attiva: copia `node_modules`, poi verifica sintassi e import come utente del servizio. Copia l'SQL in `/opt/trobot/ops/migrations`. Non tocca i servizi.
4. **activate.**
   - Richiede servizi attivi e gateway connesso al gruppo autorizzato.
   - Ferma timer, recovery, gateway e Web.
   - Fa un backup coerente, con DB, chiavi, sessione e configurazione Web.
   - Se c'è una migrazione, la prova prima su una copia del backup e poi la applica in transazione, con foreign key verificate prima del commit. Ogni tabella e colonna preesistente deve restare, con lo stesso numero di righe e righe identiche sulle colonne vecchie. Fanno eccezione le tabelle passate con `--allow-changes`: per le migrazioni che aggiornano dati va deciso esplicitamente.
   - Cambia `current` in modo atomico e avvia il Web, verificando che DB, configurazione, chiavi, identità WhatsApp e associazione al gruppo siano invariati.
   - Avvia il gateway, che richiama il recovery, e aspetta che sia `connected` sul gruppo autorizzato. Poi riattiva il timer.
   - In caso di errore torna da solo ai binari precedenti e lascia lo schema migrato, che resta additivo. Non ripristina mai un DB vecchio. Se nemmeno il rollback si verifica, ferma gateway e timer.
   - Il contesto della release resta in `/root/trobot-provisioning/<nome>-context.json`.
5. **verify.** Controlla:
   - release correnti;
   - servizi attivi e abilitati all'avvio;
   - gateway connesso al gruppo;
   - integrità, foreign key e history delle migrazioni;
   - NRestarts.
6. **smoke.** Controlla:
   - TLS e login;
   - 12 pagine riservate;
   - stato live del gateway;
   - asset identici ai sorgenti;
   - moduli sospesi 404;
   - POST senza antiforgery rifiutati;
   - logout.

Non modifica dati.

Verifiche del 25 novembre 2026:

- 17 test offline positivi.
- Script EF reale da `AddHouseholdRenameFingerprint` a `MessageDelivery` applicato con successo a una copia locale del backup del 23 ottobre: 56 tabelle, 133 tra indici e altri oggetti, foreign key preservate.
- `prepare`, `upload` e `stage` eseguiti sulla VM con la release di prova `check-20261125-x64`, poi rimossa. La release attiva e i servizi non sono cambiati.
- Smoke pubblico positivo sul sito attuale.
- Revisione indipendente: prima CHANGES REQUESTED (falsi fallimenti dovuti a scritture del Web avviato e a rotazione delle chiavi, segnali, stage parziale, controlli dello schema), poi APPROVED dopo le correzioni.

Rilasci reali del 27 novembre 2026 (prime esecuzioni di `activate` in produzione):

- **M36**, Web e gateway `multi-evento-20261127d-x64`, commit `b333de3`, con `--allow-changes WhatsAppConnections`. Servirono quattro nomi: i tentativi `...-x64`, `...b-x64` e `...c-x64` fallirono per difetti poi corretti (gruppi multipli in `release.py`, permessi della cartella `ops/migrations` con umask 077, `;` mancante nello script SQL, `POST` invece di `PUT /groups` nel recovery). Dettagli in `docs/MILESTONE_36.md`. Il secondo tentativo lasciò fermi per qualche minuto gateway e timer di backup: la procedura sa tornare ai binari precedenti, ma non se il recovery installato sulla VM è incompatibile con il gateway da riavviare.
- **M37**, solo Web, `domande-presenza-20261127-x64`, commit `8fea061`, con `--allow-changes AttendanceCollectionSettings`. Nessun problema. Dettagli in `docs/MILESTONE_37.md`.

Regole emerse:

- `publish.py` non installa `deploy/oracle/resume-gateway.py`: se cambia, va copiato a mano in `/opt/trobot/ops/resume-gateway.py` (root, `700`, con backup del vecchio file) prima di `activate`. Lo script attuale funziona sia con il gateway M36 (`PUT /groups`) sia con il precedente (ripiego su `POST /group`), quindi il rollback resta possibile.
- Prima di `activate` con una migrazione conviene provarla su una copia del DB di produzione: `sqlite3.backup` in `/var/lib/trobot/diag-*.db` come utente `trobot`, poi `sudo -u trobot python3 /opt/trobot/ops/release.py db-migrate <copia> /opt/trobot/ops/migrations/<nome>.sql <sha256>`, poi eliminare la copia e i file `-wal`, `-shm`, `-journal`.
- Lo script generato da EF dev'essere controllato: ogni istruzione di `migrationBuilder.Sql(...)` termina con `;`, altrimenti `statements()` la fonde con la successiva.
- Le migrazioni che aggiungono solo colonne con default e tabelle nuove (M37) non ricostruiscono tabelle e si verificano senza sorprese; un `CHECK` su tabella esistente forza invece la ricostruzione in SQLite.

Limiti: le migrazioni che eliminano colonne, tabelle o righe vengono rifiutate e richiedono una procedura dedicata. Le vecchie release e i backup non vengono rimossi in automatico.

## Stato reale della produzione al 10 dicembre 2026

Rilevato con accesso alla VM (non dai documenti precedenti, che erano indietro):

- Web e gateway attivi: `costo-20261203b-x64`. Sul disco restano anche `costi-alloggio-20261203-x64`, `costo-20261203-x64`, `organizzatori-20261203-x64`, `soggiorno-implicito-20261203-x64` e le release precedenti.
- DB operativo: `20261203221404_AccommodationExtraCharges`, 61 tabelle. Quindi sono gia applicate `AccountAuditAdminActions`, `AccommodationCosts` e una migrazione successiva che aggiunge `EnergyPerApartmentNight` e `TouristTaxPerNight` a `AccommodationPricingSettings`.
- Il codice attivo contiene gli extra charges di alloggio (i due campi compaiono nel `TRobot.Web.dll` in esercizio), ma **non** contiene M39: `QuestionAnsweredFromPortal` e assente dal DLL.
- Il repository, al 10 dicembre 2026, **non** aveva quel codice: integrato nello stesso giorno dalla copia di lavoro `C:/Users/andre/Desktop/T.Robot/T.Robot` (commit `2e8bf7c` e `437f25c`), la migrazione versionata e ora `20261203221404_AccommodationExtraCharges` e aggiunge le stesse due colonne con default 0. La copia conteneva anche `!costo` in privato, la dashboard adulti/bambini e il riepilogo senza la riga "fuori nucleo attivo", ma non M39: M39 e stato conservato e le due modifiche convivono.

Conseguenza: il prossimo rilascio deve contenere sia M39 sia gli extra charges, cosa che ora vale per il codice unito. Il DB operativo e gia a `20261203221404_AccommodationExtraCharges`, quindi il pacchetto Web non ha SQL da applicare.

Release `presenze-costi-20261210-x64` preparata, caricata e messa in stage il 10 dicembre 2026 con Web (227 file) e gateway, commit `5ac5f2c`, e **non ancora attivata**: il DB e' gia' allineato, quindi senza SQL e senza `--allow-changes`. Dettagli, verifiche e comandi in `docs/MILESTONE_40.md`.

Release `m39-admin-costi-20261210-x64` preparata lo stesso giorno e poi **annullata**: pacchetto Web `linux-x64` (227 file) e SQL da `AttendanceStayModeAndQuestions` a `AccommodationCosts` erano stati caricati e messi in stage, ma `activate` non e stato eseguito perche il DB e piu avanti del codice e il rilascio avrebbe fatto regredire il portale. Lo stage e stato rimosso da `/opt/trobot/app/releases` e `/opt/trobot/ops/migrations`; i servizi non sono stati fermati e `current` non e cambiato.

### Stato dopo l'attivazione dell'11 dicembre 2026

- Web e gateway attivi: `presenze-costi-20261211-x64` (commit `d119a67`). Contiene M39, tassa di soggiorno ed energia, `!costo` in privato, dashboard adulti/bambini e la voce `costi` di `!aiuto`.
- DB operativo invariato: `20261203221404_AccommodationExtraCharges`, 61 tabelle; `activate` senza SQL e senza `--allow-changes`.
- `activate` ha creato il backup automatico e non ha eseguito rollback; `verify` e `smoke.py` positivi; `restarts` a zero per Web e gateway.
- `presenze-costi-20261210-x64` resta in stage su Web e gateway e non va attivato: si puo' rimuovere a mano dalle due cartelle `releases`.
- Bersaglio di rollback: `costo-20261203b-x64`.

### Stato dopo il rilascio delle quote di partecipazione (11 dicembre 2026)

- Web attivo: `quote-partecipazione-20261211-x64` (commit `2fed2c0`, 227 file). Gateway invariato: `presenze-costi-20261211-x64`.
- DB operativo portato a `20261211170724_ParticipationFees` con la migrazione additiva `ParticipationFees` (colonna `Surcharge` su `AttendanceQuestionOptions`, tabella `ParticipationFeeSettings`), 62 tabelle. Nessun `--allow-changes`.
- `activate`: rehearsal sulla copia del backup positivo, righe preesistenti conservate, identita WhatsApp e gruppo invariati. `verify` e `smoke.py` positivi, `restarts` a zero.
- Bersaglio di rollback: `presenze-costi-20261211-x64` (i binari precedenti restano sul disco; lo schema resta migrato).

La prova di quella migrazione su copia sintetica era comunque positiva: storia avanzata, righe di audit identiche, nessuna tabella persa, hash e conteggi invariati (tranne `__EFMigrationsHistory`), nessuna violazione di foreign key, CHECK di `AccountAudits` esteso a `PasswordReset` e `AdministratorRevoked`. `--allow-changes AccountAudits` non risulta necessario, perche le righe vengono ricostruite identiche e `release.py` lo verifica.

### Stato dopo il rilascio M42 e M43 (25 dicembre 2026)

- Web attivo: `energia-adulti-20261225-x64` (commit `2a6d5b4`), DB a `20261225093948_EventClosure`. Gateway attivo: `bender-m42-20261225-x64` (commit `ca54197`, branch `correzione/gateway-sempre-attivo`, non ancora unita a `main`). 62 tabelle.
- `activate`, `verify` e `smoke.py` positivi, `restarts` a zero. Attivi watchdog, richiesta locale periodica e memoria protetta (`docs/MILESTONE_42.md`).
- Bersaglio di rollback: Web `camere-20261225-x64`, gateway `presenze-costi-20261211-x64`.
- I prossimi rilasci devono partire da questa branch o da una `main` che la contenga: il vecchio `release.py` non sospende il watchdog.

### Stato dopo il rilascio M45 e M46 (29 dicembre 2026)

- Web attivo: `menu-pasti-20261229-x64` (commit `4f323fe`, branch `correzione/gateway-sempre-attivo`). Gateway invariato: `bender-m42-20261225-x64`.
- DB a `20261226085346_MealPlan`, 63 tabelle. Migrazione solo additiva, nessun `--allow-changes`; prova su copia e righe preesistenti conservate.
- `activate`, `verify` e `smoke.py` positivi, `restarts` a zero.
- Bersaglio di rollback: Web `energia-adulti-20261225-x64`.
- `diag-rehearsal.db`, copia di prova del 3 dicembre rimasta in `/var/lib/trobot`, eliminata il 29 dicembre su richiesta dell'utente: non in uso e senza righe assenti dal DB attivo.

### Stato dopo l'aggiornamento di sicurezza (29 dicembre 2026)

- Web attivo: `identity-sicurezza-20261229-x64` (commit `e002c37`), pacchetti Microsoft 10.0.16. Gateway invariato: `bender-m42-20261225-x64`. DB invariato: `20261226085346_MealPlan`, 63 tabelle.
- Runtime ASP.NET Core 10.0.16 installato in `/opt/dotnet` accanto alla 10.0.15, da archivio ufficiale con SHA-512 verificato. .NET sceglie da solo la patch più recente: verificato sul processo in esecuzione.
- `activate`, `verify` e `smoke.py` positivi, `restarts` a zero.
- `publish.py` non aggiorna il runtime: a ogni correzione di sicurezza di ASP.NET Core va aggiornato a parte anche `/opt/dotnet`.
- Rollback del solo sito: Web `menu-pasti-20261229-x64`, che resta sul runtime 10.0.16. Per tornare al runtime 10.0.15, vulnerabile, vanno tolte le tre cartelle `10.0.16` in `host/fxr` e `shared/*` e riavviato `trobot.service`.

### Stato dopo il rilascio M47 (29 dicembre 2026)

- Web attivo: `menu-persone-20261229-x64` (commit `bd62f8c`). Gateway invariato: `bender-m42-20261225-x64`. Runtime .NET 10.0.16.
- DB a `20261229142638_MealPlanAssignments`, 64 tabelle. Migrazione solo additiva, provata su copia, nessun `--allow-changes`.
- `activate`, `verify` e `smoke.py` positivi, `restarts` a zero. La pagina `/MealVoting` risponde 404: voto sospeso.
- Bersaglio di rollback: Web `identity-sicurezza-20261229-x64`.

### Stato dopo il rilascio M48 (31 dicembre 2026)

- Web attivo: `random-stop-20261231-x64` (commit `273a3e8`). Gateway attivo: `random-20261231b-x64` (commit `236eba0`). DB invariato: `20261229142638_MealPlanAssignments`, 64 tabelle.
- `activate`, `verify` e `smoke.py` positivi, `restarts` a zero.
- Bersaglio di rollback: Web `random-20261231b-x64`, gateway `bender-m42-20261225-x64`.
- Eseguito da una macchina senza Python nel PATH: `publish.py` funziona con il Python incluso in Google Cloud SDK (`platform/bundledpython`) e con `.local/dotnet` nel PATH.

### Accesso dalla macchina di sviluppo

Configurati il 10 dicembre 2026: Cloud SDK 595.0.0 installato con winget (`%LOCALAPPDATA%\Google\Cloud SDK`), login con l'account del progetto, chiave `~/.ssh/google_compute_engine` generata da `gcloud compute ssh` e registrata nei metadati, utente SSH `andre` con `sudo -n`. `.local/gcp/host.json` (non versionato) contiene host, utente, chiave e `known_hosts`; la chiave host ED25519 e stata confrontata con `ssh-keyscan` e coincide con la fingerprint documentata.

## Punti aperti

- Manca una copia dei backup fuori dalla VM.
- `publish.py` non gestisce il recovery (`resume-gateway.py`) né la prova della migrazione su copia: oggi sono passaggi manuali, descritti sopra.
- Il flusso multi-evento (M36) e le domande della presenza (M37) non sono stati collaudati dal telefono.

Le procedure e la cronologia Azure restano in [AZURE_CLOUD.md](AZURE_CLOUD.md) come riferimento storico.
