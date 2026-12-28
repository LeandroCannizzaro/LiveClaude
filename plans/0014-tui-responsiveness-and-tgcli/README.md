# Ottimizzazione reattività TUI (`LiveClaude.Cli`) e nuova CLI su `Terminal.Gui` (`LiveClaude.TgCli`)

Issue: [LeandroCannizzaro/LiveClaude#14](https://github.com/LeandroCannizzaro/LiveClaude/issues/14)

Rev. 1 · Data: 2026-12-28 · Base: `main` @ `44081ad`

## Indice

1. [Analisi tecnica e colli di bottiglia](analysis.md)
2. [Fasi di lavoro e criteri di accettazione](phases.md)

## 1. Sintesi

Questo piano persegue due obiettivi complementari e multipiattaforma (Windows, Linux, macOS):

1. **Rendere istantanea e fluida la TUI attuale (`LiveClaude.Cli`)**: eliminare il polling a 33 ms, le chiamate IPC sincrone nel loop UI e i ricalcoli/I/O su disco ad ogni frame in `SessionsView`, `SettingsView` e `LogsView`, mantenendo `AnsiBuffer` leggero e privo di dipendenze esterne.
2. **Creare `LiveClaude.TgCli` su `Terminal.Gui` v2**: affiancare una seconda CLI/TUI basata su `Terminal.Gui` (MIT, multipiattaforma) che replichi le viste di `LiveClaude.Cli` e funga da riferimento architetturale e banco di prova per le future interfacce terminale/desktop di LivePlatform.

## 2. Obiettivi

- Latenza input tastiera < 5 ms su scorrimento sessioni, log, sotto-tab e voci di `Settings` in `LiveClaude.Cli`.
- Zero I/O su disco e zero chiamate IPC bloccanti durante il ciclo di rendering.
- Nuovo eseguibile `LiveClaude.TgCli` compilabile e funzionante su `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, con supporto nativo mouse, focus, scroll e temi.

## 3. Decisioni

| # | Decisione | Motivazione |
|---|---|---|
| D1 | Mantenere `LiveClaude.Cli` basata su `AnsiBuffer` ottimizzato | Nessuna dipendenza esterna, binario minimo, estetica invariata |
| D2 | Creare un progetto separato `src/LiveClaude.TgCli` su `Terminal.Gui` v2 | Consente sperimentazione pulita per LivePlatform senza impattare `LiveClaude.Cli` |
| D3 | Condividere la logica CLI/connessione (`SupervisorConnection`, `CliArgs`, `CliOutput`) o mantenerla allineata | Evita duplicazione dei comandi non interattivi tra `LiveClaude.Cli` e `LiveClaude.TgCli` |
