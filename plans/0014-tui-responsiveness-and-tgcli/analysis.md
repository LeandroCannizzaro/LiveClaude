# Analisi tecnica e colli di bottiglia

## 1. Colli di bottiglia individuati in `LiveClaude.Cli`

### 1.1 Loop principale e input (`src/LiveClaude.Cli/Tui/TuiApp.cs`)
- Il ciclo principale esegue `RenderFrame` + `buffer.Flush(Console.Out)` ad ogni iterazione, seguito da `await Task.Delay(33, ct)`. Su Windows la granularità del timer di sistema (~15.6 ms) trasforma i 33 ms in ~45 ms reali tra una lettura tastiera e la successiva, rendendo il *key repeat* scattoso.
- Anche in assenza di input o eventi IPC, l'intera griglia viene ricostruita e diffata ~30 volte al secondo.
- Ogni 2 secondi `await conn.Api.GetStatusAsync(ct)` gira in linea nel loop UI, bloccando la lettura della tastiera per tutta la durata della chiamata IPC.
- `SafeWidth()` / `SafeHeight()` interrogano `Console.WindowWidth` / `Console.WindowHeight` ad ogni frame.

### 1.2 Tab `Sessions` (`src/LiveClaude.Cli/Tui/Views/SessionsView.cs`)
- `Render(...)` richiama `product.BuildLaunch(_draft, ctx.Config, ...)` ad ogni frame (30 volte/s) e ad ogni pressione di freccia. Per i vari provider, `BuildLaunch` risolve l'eseguibile su filesystem e `PATH`, introducendo I/O continuo durante lo scorrimento della lista sessioni.

### 1.3 Tab `Settings` (`src/LiveClaude.Cli/Tui/Views/SettingsView.cs`)
- `BuildItems(_draft, ctx)` viene invocato sia in `HandleKeyAsync` che in `Render` (due volte per ogni singolo tasto premuto, più 30 volte/s nel loop).
- Nel sotto-tab `Products`, `BuildItems` esegue `prod.ResolveExecutable(cfg)` per **tutti i prodotti** (`Claude`, `Cursor`, `Antigravity`, `Codex`), effettuando scansioni directory/`PATH`/`File.Exists` decine di volte al secondo.
- Questo spiega perché sia il cambio sotto-tab (`←`/`→`) sia lo scorrimento delle voci (`↑`/`↓`) risultino visibilmente "arrugginiti".

### 1.4 Tab `Logs` (`src/LiveClaude.Cli/Tui/Views/LogsView.cs`)
- Ogni 1.5s `Render` lancia `_ = ReloadAsync(ctx)` che esegue `_lines.Clear()` prima dell'`await` (causando sfarfallio durante lo scroll) e legge l'intero `supervisor.log` con `File.ReadAllLinesAsync(path)` invece di leggere solo la coda del file.
- Ad ogni frame riesegue `_lines.Where(l => l.Contains(_filter, ...)).ToList()` su tutte le 500 righe.

### 1.5 Rendering (`src/LiveClaude.Cli/Tui/AnsiBuffer.cs`)
- `Flush` non utilizza il bracketing *synchronized output* (`\x1b[?2026h` … `\x1b[?2026l`), che sui terminali moderni evita tearing e sfarfallio durante gli aggiornamenti rapidi.

---

## 2. Architettura di `LiveClaude.TgCli` con `Terminal.Gui` v2

- **Libreria**: `Terminal.Gui` v2 (licenza MIT, pacchetto NuGet multipiattaforma per Windows Console API, Linux/macOS terminfo/ANSI).
- **Vantaggi per LivePlatform**:
  - `MainLoop` nativo basato su eventi (zero polling, latenza tastiera immediata).
  - Driver console dedicati per OS, supporto mouse (click, scroll wheel), resize automatico, gestione focus (`Tab`/`Shift+Tab`).
  - Widget riusabili (`TabView`, `ListView`, `TableView`, `TextField`, `Dialog`, `ScrollView`) che forniscono una base comune per future interfacce terminale/desktop di LivePlatform.
- **Precauzione**: anche in `LiveClaude.TgCli` il caching di `BuildLaunch`, `ResolveExecutable` e coda log è obbligatorio, poiché `Terminal.Gui` elimina il lag del driver ma non quello dell'I/O applicativo.
