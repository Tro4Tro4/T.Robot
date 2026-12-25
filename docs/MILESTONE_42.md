# M42 - Gateway WhatsApp sempre attivo

Stato al 24 dicembre 2026: codice sulla branch `correzione/gateway-sempre-attivo`. Protezione della VM **installata** (vedi sotto); Web e gateway nuovi **non rilasciati**. Nessuna migrazione e nessun nuovo comando WhatsApp.

## Problema

Analisi in sola lettura della VM Google del 24 dicembre 2026, su richiesta dell'utente:

- Gli aggiornamenti automatici di Ubuntu (`unattended-upgrades` e `needrestart`) hanno riavviato sito e gateway il 9 dicembre (06:37 UTC), il 12 dicembre (06:09 UTC) e il 24 dicembre (06:22 UTC). In tutti e tre i casi il gateway non e' tornato collegato da solo.
- Il 9 e il 12 dicembre `resume-gateway.py` ha rinunciato dopo circa un minuto. Causa probabile: l'attesa di 45 secondi del sito su una VM occupata dagli aggiornamenti. Il 24 dicembre un secondo arresto durante il ripristino ha lasciato il servizio `failed`; l'origine di quel secondo arresto non e' stata individuata.
- (Prima della prova del 25 dicembre) Un `!presenza si` scritto nel gruppo Capodanno il 21 dicembre alle 00:27 UTC, con servizio attivo e associazione corretta, non e' stato elaborato. La chiave del mittente e' stata aggiornata in quel minuto, quindi il gateway ha ricevuto qualcosa. La causa **non e' accertata**: i contatori sono solo in memoria e scarti e rifiuti non lasciavano log.
- Il gateway e' stato riavviato il 24 dicembre alle 14:42 UTC con autorizzazione dell'utente: due gruppi attivi, nessun QR, nessun messaggio inviato.

### Causa dei comandi persi (25 dicembre 2026)

- Nuova prova dal gruppo Capodanno, `!presenza si` alle 03:10 ora italiana: messaggio decifrato alle 02:11:19 UTC, nessuna presenza salvata. Contatori azzerati dal backup prima della lettura.
- Prova osservata in diretta con `!aiuto` alle 08:31 UTC: il gateway l'ha accettato e inoltrato, il sito non ha risposto entro 10 secondi, `callbackFailed=1`. Un minuto dopo il sito rispondeva in 0,03-0,12 secondi.
- Causa: dopo ore di inattivita' la memoria del sito finisce in parte su disco (114 MB in swap, pressione di I/O al 77%) e ricaricarla supera i 10 secondi. Per il messaggio delle 03:10 e' la causa quasi certa, per quello del 21 dicembre molto probabile ma non dimostrabile.

## Soluzione

1. **Controllo automatico** (`deploy/oracle/gateway-watchdog.py`, unit `trobot-whatsapp-watchdog.service` e `.timer`): ogni 2 minuti confronta servizio, connessione e gruppi con le autorizzazioni nel DB. Avvia il servizio fermo, ripete il ripristino o riattiva i gruppi. Attese crescenti da 2 a 30 minuti, azzerate quando tutto torna regolare. Dopo 10 minuti scrive una riga `ATTENZIONE` con priorita' di errore.
2. **Limiti del controllo:** nessuna azione durante backup, avvii, arresti o ripristini in corso; nessun pairing; nessuna azione se manca l'autorizzazione nel DB (quindi lo scollegamento dal portale e' rispettato) o la sessione. `release.py` lo sospende durante il rilascio e lo riattiva alla fine.
3. **Ripristino piu' paziente:** 180 s per il sito, 60 s per il gateway, 120 s per la connessione. Un gruppo autorizzato ma non disponibile viene segnalato, solo come numero.
4. **Gateway:** dopo un collegamento riuscito continua a riprovare, fino a un tentativo ogni 5 minuti. Un pairing mai riuscito resta limitato a 5 tentativi. `/health` espone `reconnecting`. L'arresto termina entro 10 secondi.
5. **Log degli scarti:** righe con vocabolario fisso, al massimo 30 al minuto. Mai testo, numeri, ID, nomi o dettagli delle eccezioni; la chat normale non viene registrata. Il sito scrive `Messaggio WhatsApp rifiutato: accesso|conflitto|validazione`.
6. **Sito lento:** il gateway aspetta il sito fino a 45 secondi invece di 10 e, per tempo scaduto, rete o errore 5xx, riprova una sola volta (30 secondi). Se il sito e' irraggiungibile o in errore attende prima 10 secondi. Nessun nuovo tentativo per rifiuti 4xx, messaggi piu' vecchi di circa 2 minuti o connessione cambiata. La ricevuta univoca per messaggio impedisce la doppia esecuzione.
7. **Aggiornamenti di sistema** (`deploy/google/needrestart-trobot.conf`): restano automatici, ma non riavviano piu' T.Robot. Il backup notturno riavvia gia' il gateway; ora riavvia anche il sito, solo se usa librerie di sistema sostituite.

8. **Sessione non accettata:** se serve un nuovo collegamento, il ripristino termina con codice 3 e il controllo non riprova. Lo stesso accade con `auth_state_unavailable`, che puo' dipendere anche da un errore temporaneo di scrittura (per esempio disco pieno): prima di rifare il QR verificare lo spazio e riavviare il gateway.
9. **Sito sempre pronto:** 220 MB protetti per il sito (`MemoryLow` su `trobot.service` e su `system.slice`) e una richiesta locale alla pagina di login a intervalli casuali fra 11 e 18 minuti (`trobot-keepalive.timer`). Nessun traffico pubblico, accesso o modifica ai dati.

## Leggere i log

```bash
sudo journalctl -u trobot-whatsapp -u trobot-whatsapp-watchdog -u trobot-whatsapp-resume --since today
```

| Riga | Significato |
|---|---|
| `messaggi_arretrati_scartati motivo=N` | N messaggi consegnati da WhatsApp come arretrati, non eseguiti |
| `messaggio_scartato motivo=non_decifrato` | messaggio arrivato ma non leggibile |
| `messaggio_scartato motivo=orario_non_valido_o_vecchio` | piu' vecchio di 2 minuti o precedente alla connessione |
| `sito_non_ha_elaborato motivo=http_4xx`, `http_5xx`, `tempo_scaduto`, `rete` | rifiuto, errore o mancata risposta del sito |
| `sito_non_ha_elaborato motivo=messaggio_scaduto` | superati i 2 minuti, per esempio in coda dietro una richiesta lenta |
| `sito_nuovo_tentativo motivo=...` | primo invio al sito fallito, secondo tentativo in corso |
| `comando_gia_elaborato` | salvato dal primo tentativo; la risposta nel gruppo puo' essere andata persa |
| `comando_ignorato_dal_sito` | mittente non associato o funzione disattivata |
| `comando_scartato motivo=non_riconosciuto` | testo con `!` non previsto |

## Installazione sulla VM

`publish.py` non installa questi file: vanno copiati a mano come root **prima** di `activate`, con copia di sicurezza dei precedenti.

| File | Destinazione | Permessi |
|---|---|---|
| `deploy/oracle/resume-gateway.py`, `gateway-watchdog.py`, `backup-with-gateway.sh` | `/opt/trobot/ops/` | 700 |
| `deploy/oracle/trobot-whatsapp-resume.service`, `trobot-whatsapp-watchdog.service`, `.timer` | `/etc/systemd/system/` | 644 |
| `deploy/google/needrestart-trobot.conf` | `/etc/needrestart/conf.d/trobot.conf` | 644 |

Poi `systemd-analyze verify` sulle unit, `perl -c` sul file di needrestart, `systemctl daemon-reload` e `systemctl enable --now trobot-whatsapp-watchdog.timer`. Conservare il drop-in `trobot-whatsapp-resume.service.d/override.conf`. Per una manutenzione manuale del gateway fermare prima il timer, altrimenti il controllo riavvia il servizio.

Il controllo funziona anche con il gateway attuale, quindi si puo' installare prima della release di Web e gateway.

### Installazione del 24 dicembre 2026

Su richiesta esplicita dell'utente, alle 15:11 UTC, senza riavviare Web o gateway (stesso processo prima e dopo). File precedenti identici al repository e copiati in `/root/trobot-provisioning/m42-20261224-151122`. `systemd-analyze verify` senza avvisi, T.Robot escluso da needrestart e altri servizi invariati, controlli automatici riusciti, nessun guasto rilevato e due gruppi attivi.

Per annullare: `systemctl disable --now trobot-whatsapp-watchdog.timer`, ripristino dei tre file dalla copia, rimozione delle due unit `watchdog`, di `gateway-watchdog.py` e di `/etc/needrestart/conf.d/trobot.conf`, poi `systemctl daemon-reload`.

### Installazione del 25 dicembre 2026

Su richiesta dell'utente, alle 08:43 UTC, senza riavviare Web o gateway: `trobot-keepalive.service` e `.timer` in `/etc/systemd/system/`, `deploy/google/trobot-memory.conf` in `trobot.service.d/memory.conf`, `deploy/google/system-slice-memory.conf` in `system.slice.d/trobot-memory.conf`. Protezione attiva nel kernel (230686720 byte su entrambi i livelli), due richieste di prova riuscite. Per annullare: disabilitare il timer, eliminare i quattro file e `systemctl daemon-reload`.

Conferma della causa: `!aiuto` nel gruppo Capodanno perso alle 08:31 UTC con sito inattivo, elaborato alle 08:39 UTC con sito pronto. L'effetto della protezione dopo molte ore di inattivita' e' ancora da verificare.

**Prossimi rilasci:** usare `release.py` di questa branch, che sospende il controllo. Con una versione precedente fermare prima il timer a mano, altrimenti il controllo puo' riavviare il gateway durante la migrazione.

## Verifiche

Eseguite il 24 dicembre 2026 su Windows, senza connessioni WhatsApp reali:

- Build .NET (SDK 10.0.401): 0 errori, restano gli avvisi noti NU1902/NU1903 su Identity 10.0.6.
- Suite .NET completa: 773/773, in quattro gruppi disgiunti paralleli.
- Gateway: 69/69 con Node 24.22.0. I test usano trasporti finti; `npm ci` non e' riuscito per l'installazione locale di npm incompleta, quindi l'avvio con Baileys reale non e' stato provato.
- Script Python: ripristino 18, controllo 20, rilascio 21, backup 11 (1 saltato su Windows).
- Revisione indipendente: prima CHANGES REQUESTED (controllo attivo durante il rollback, sessione revocata ritentata senza fine, attese ereditate fra guasti diversi), poi APPROVED dopo le correzioni.

Aggiornamento del 25 dicembre 2026 (attesa piu' lunga, secondo tentativo, sito sempre pronto): suite .NET 774/774, gateway 76/76, script Python 22 + 18 + 21 + 11 (1 saltato). Revisione indipendente del secondo tentativo APPROVED; il rilievo sui messaggi scaduti in coda e' stato corretto dopo la revisione, con test dedicati.

## Limiti

- Nessuna notifica esterna: `ATTENZIONE` resta nel journal. Il canale (per esempio email) va scelto con l'utente.
- I messaggi arrivati mentre il gateway e' scollegato restano persi. Il loro recupero richiede un lavoro separato sull'idempotenza e sui limiti di tempo.
- La tolleranza agli errori di battitura (`! presenza`, `!presenzasi`) non e' inclusa.
- Sulla VM non e' stato provato un guasto reale: finora il controllo ha visto solo una connessione regolare.
