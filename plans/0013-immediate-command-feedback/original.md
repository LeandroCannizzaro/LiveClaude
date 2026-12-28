## Obiettivo

Dopo un clic su Start, Stop o Install l’utente deve capire subito quale operazione è stata accettata, a quale sessione o provider si riferisce e come riconoscerne il completamento. Il piano copre il feedback nel punto di interazione e l’avanzamento per fasi. Le altre sessioni e la navigazione devono restare utilizzabili.

## 1. Feedback nel punto di interazione

- [ ] **Dashboard, Start / Stop / Restart.** Al primo clic mostrare testo e indicatore sulla riga. Start passa da “Avvio richiesto” a “Avvio in corso” e poi allo stato comunicato dal supervisore. Stop mostra “Arresto in corso” anche durante l’attesa dell’uscita ordinata. Restart mostra prima l’arresto e poi l’avvio. Una risposta IPC che accetta il comando non basta a dichiarare il processo pronto. Distinguere accesso richiesto, attesa del prossimo tentativo, errore e perdita di connessione. Offrire Terminal o log quando pertinenti.
- [ ] **Sessioni.** Durante salvataggio, eliminazione o applicazione di una configurazione mostrare il nome della sessione e l’azione in corso. Se la modifica comporta un riavvio, mostrare anche la transizione sulla riga in dashboard. Una duplicazione o modifica ancora locale va presentata come bozza. Per Trust, Run once e Open local Codex segnalare la preparazione, l’eventuale installazione e l’apertura del terminale.
- [ ] **Terminale, login e pairing.** Segnalare connessione al processo supervisionato oppure apertura del client locale secondo il provider. Mostrare quando il terminale è pronto per l’input. Se interviene browser, app esterna o prompt interattivo, indicare dove proseguire. Mostrare “Accesso completato” o “Associato” solo quando verificabile. Coprire errori di avvio, timeout e disconnessioni.
- [ ] **Connessione e letture.** Coprire avvio dell’app, connessione o riconnessione al supervisore, Refresh generale, rilevamento delle CLI e delle versioni, stato del servizio, aggiornamento ambienti e caricamento log. Mantenere visibili gli ultimi dati con un’indicazione di aggiornamento. Distinguere lista vuota, dati precedenti ed errore. Accorpare refresh concorrenti e ignorare risultati tardivi dopo un cambio di selezione.
- [ ] **Impostazioni.** Segnalare salvataggio e applicazione quando richiedono disco, IPC o rilevamento eseguibili. Verificare che scansioni, letture e preparazione delle anteprime potenzialmente lente lascino libero il thread UI. Per operazioni puramente locali e istantanee basta il normale riscontro del controllo.

## 2. Avanzamento per fasi

| Flusso | Fasi e risultato atteso |
| --- | --- |
| Installazione o aggiornamento CLI gestita | Risoluzione versione e piattaforma → eventuale attesa di un’altra installazione → download → verifica integrità → estrazione o copia → verifica eseguibile e versione → disponibile. Mostrare provider e versione. Coprire download ripreso, mirror, versione già installata e piattaforma non supportata. |
| Installazione automatica al primo utilizzo | Riutilizzare gli stessi eventi in Dashboard, Terminale, login e avvii da Sessions. Se installa il servizio, trasmettere il progresso via IPC alla sessione che aspetta. Due sessioni sullo stesso provider devono poter seguire l’unica installazione. Alla fine riprendere l’azione originaria. |
| CLI esterna | Per selezione, rilevamento o verifica mostrare ricerca, controllo del percorso e versione rilevata. Se manca l’eseguibile, offrire il percorso corretto nelle impostazioni del provider. |
| Aggiornamento di LiveClaude | Riutilizzare il progresso già presente in ShellViewModel. Distinguere controllo disponibilità, download, avvio dell’installer esterno ed eventuale riapertura. Per un aggiornamento manuale indicare il passaggio richiesto. Evitare di dichiarare installata la nuova versione prima che sia verificata. |
| Servizio e avvio automatico | Per host utente e di sistema coprire installazione, aggiornamento, rimozione, avvio e arresto. Mostrare preparazione, eventuale attesa di autorizzazione del sistema, esecuzione e verifica dello stato finale. Rendere distinguibili autorizzazione rifiutata, servizio fermo e host ancora in connessione. |
| Ambienti remoti | Per eliminazioni multiple mostrare preparazione, eventuale arresto della sessione collegata, eliminazione dell’elemento e aggiornamento elenco. Avanzamento “3 di 8”, esito per elemento e riepilogo dei successi parziali. Mostrare eventuali tentativi successivi senza ripetere gli elementi già completati. |

## Ordine di implementazione

1. **Stato e comandi.** Partire da ShellViewModel.WithInstance, InstanceViewModel, HostingViewModel, EnvironmentsViewModel e dai controlli esistenti. Definire stati condivisi per richiesta, esecuzione, attesa dell’utente, completamento ed errore. Associare ogni operazione alla risorsa interessata. Impostare lo stato prima del primo await, gestire le eccezioni e liberare sempre i controlli in uscita. Bloccare i doppi clic e soltanto le azioni incompatibili.
2. **Dashboard e supervisore.** Collegare richiesta locale, notifiche di stato e snapshot. Conservare il feedback cambiando scheda. Alla riconnessione rileggere lo stato autorevole. Identificare i tentativi in modo che un evento vecchio non chiuda un comando successivo. Lo stato grafico transitorio deve restare distinto dalla scelta persistente di avviare o fermare la sessione.
3. **Progresso reale.** Strumentare le fasi già presenti in ManagedCli, dal lock al controllo della versione. Propagare fase, byte trasferiti e totale opzionale attraverso chiamate dirette e IPC, con aggiornamenti a frequenza limitata. Usare percentuali solo con un totale affidabile, altrimenti indicatore indeterminato e byte ricevuti. Per batch usare il conteggio degli elementi. Offrire Annulla solo dove esiste cancellazione effettiva e sicura.
4. **Applicazione alle altre viste.** Collegare progressivamente Terminale, Sessions, Settings, Service & startup, Environments, Logs e aggiornamenti. Usare testo leggibile e accessibile anche senza colore o animazione. Lasciare gli errori visibili vicino all’azione, con dettaglio o log e possibilità di riprovare quando appropriato. Evitare indicatori lampeggianti per operazioni brevissime.
5. **Verifica e manuale.** Aggiornare le istruzioni della dashboard e dell’installazione con il significato degli stati e le azioni disponibili quando serve un intervento.

## Criteri di accettazione e test

- [ ] Con risposte artificialmente ritardate, il primo clic dà riscontro al primo aggiornamento della UI. Il doppio clic invia un solo comando. Mentre A si arresta si può operare su B.
- [ ] Provare arresto lento, restart, errore CLI, login richiesto e caduta IPC dopo l’accettazione. Nessun falso “In esecuzione” o “Fermo”; il ritorno alla dashboard recupera lo stato effettivo.
- [ ] Provare tutti i provider applicabili con CLI esterna, gestita già presente e installazione al primo avvio. Coprire host incorporato e servizio separato, due sessioni concorrenti, download senza dimensione, ripresa, checksum errato e nuovo tentativo.
- [ ] Provare aggiornamento dell’app, elevazione annullata, batch con errore parziale e cambio di sessione durante un refresh lento. Nessun controllo resta disabilitato dopo un errore e nessun esito viene attribuito alla riga sbagliata.
- [ ] Aggiungere test mirati sulle transizioni e sulla consegna del progresso via IPC, più verifica UI con tastiera, temi chiaro/scuro e operazioni rapide e lente sulle piattaforme supportate.

Collegamenti: #7 per onboarding e installazione CLI, #11 per UI e aggiornamento dell’app.
