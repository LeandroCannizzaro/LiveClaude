# Fasi di lavoro

## F0 — Loop event-driven e rendering incrementale (`LiveClaude.Cli`)

**Obiettivo**: eliminare il polling fisso a 33 ms e le attese IPC dal thread UI.

- Introdurre un meccanismo di wakeup event-driven (`SemaphoreSlim` / `Channel`) risvegliato da:
  - input tastiera (task dedicato su `Console.ReadKey(intercept: true)` o drain immediato);
  - eventi IPC (`StatusChanged`, `TerminalOutput`, `CliInstallProgress`);
  - timer periodico (es. refresh uptime / log tail).
- Spostare `GetStatusAsync` in un task asincrono separato dal loop di rendering; aggiornare `ctx.Status` e segnalare `dirty = true` solo al completamento.
- Aggiungere un flag `dirty`: chiamare `RenderFrame` + `Flush` **solo** quando lo stato visibile è cambiato (o al resize del terminale).
- Avvolgere l'output di `AnsiBuffer.Flush` con `\x1b[?2026h` … `\x1b[?2026l` (*synchronized output*).

**Criteri di accettazione F0**:
- A terminale fermo (nessun input e nessun evento), utilizzo CPU vicino a 0%.
- Pressione continua delle frecce (`key repeat`) seguita senza ritardi percepibili.

---

## F1 — Caching delle viste pesanti (`SessionsView`, `SettingsView`, `LogsView`)

**Obiettivo**: azzerare I/O su disco e allocazioni superflue durante navigazione e rendering.

- **`SessionsView`**: memorizzare in cache la *Command Preview* (`_cachedPreviewCmd`, `_cachedPreviewError`) e ricalcolarla solo quando cambia `_selectedSession` o un campo di `_draft` viene modificato.
- **`SettingsView`**:
  - separare la definizione statica delle voci dalla risoluzione dei percorsi CLI;
  - memorizzare in cache i risultati di `prod.ResolveExecutable(cfg)` (ricalcolandoli solo all'attivazione del tab, dopo `SaveSettingsAsync`, o dopo `InstallManagedCliAsync` / modifica path);
  - evitare di ricostruire `items` in `HandleKeyAsync` per il solo spostamento cursore o cambio sotto-tab.
- **`LogsView`**:
  - per `supervisor.log`, leggere incrementalmente solo la parte finale del file (`FileStream` seek dalla fine per gli ultimi N KB, o lettura incrementale per offset) senza svuotare `_lines` prima del caricamento;
  - memorizzare in cache la lista filtrata (`_filteredLines`) ricalcolandola solo quando cambiano `_lines` o `_filter`.

**Criteri di accettazione F1**:
- Scorrimento sessioni, cambio sotto-tab in `Settings` (`←`/`→`), scorrimento voci in `Settings` (`↑`/`↓`) e scorrimento `Logs` fluidi e istantanei.
- Test unitari su caching e lettura coda log in `tests/LiveClaude.Tests/`.

---

## F2 — Nuovo progetto `LiveClaude.TgCli` con `Terminal.Gui` v2

**Obiettivo**: realizzare la versione `Terminal.Gui` della CLI come progetto parallelo `src/LiveClaude.TgCli`.

- Aggiungere `src/LiveClaude.TgCli/LiveClaude.TgCli.csproj` alla soluzione `LiveClaude.slnx` con riferimento a `Terminal.Gui` (v2) e ai progetti core (`LiveClaude.Abstractions`, `LiveClaude.Core`, `LiveClaude.Vt`, `LiveClaude.Service`).
- Implementare `Program.cs` (comandi CLI + lancio TUI `Terminal.Gui` senza parametri o con `tui`).
- Implementare le 7 viste su `Terminal.Gui`:
  - `DashboardView` (lista istanze, dettagli, azioni Start/Stop/Restart, barra stato/connessione)
  - `SessionsView` (lista + form editor + command preview cachata)
  - `TerminalView` (stream PTY + invio input)
  - `LogsView` (sorgenti, filtro, follow/pause, scroll con tastiera e mouse)
  - `EnvironmentsView` (lista ambienti, cleanup stale/duplicates)
  - `HostingView` (stato autostart user/system e comandi install/start/stop)
  - `SettingsView` (sotto-tab General, Products con cache `ResolveExecutable`, Theme)
- Applicare il tema coerente con `TuiTheme` (`Default Dark`, `Default Light`, `Nord`).

**Criteri di accettazione F2**:
- `LiveClaude.TgCli` si compila e si avvia senza errori su Windows, Linux e macOS.
- Tutte le viste principali sono navigabili sia da tastiera che da mouse.

---

## F3 — Verifica multipiattaforma, test e packaging

**Obiettivo**: validare entrambi gli eseguibili in CI e nei pacchetti di rilascio.

- Aggiungere test di smoke/unit per `LiveClaude.TgCli` in `tests/LiveClaude.Tests/`.
- Valutare l'inclusione opzionale di `LiveClaude.TgCli` negli script di packaging (`publish.ps1`, `build-linux-packages.sh`, `build-macos-packages.sh`) e in `.github/workflows/ci.yml`.
- Verificare il funzionamento su Windows Console (`conhost.exe`), Windows Terminal, Linux e macOS.
