## Summary

Piano di rinnovamento completo per **pubblicazione/auto-aggiornamento** (sul modello di `LiveHelpDesk`), **documentazione in inglese** e **restyling dell'interfaccia utente** (layout senza scroll a schede, nuova sezione `Settings` con gestione temi/color picker, rimozione footer).

> **Lingua dell'applicazione e della documentazione**: **Inglese** (`en-US`).

---

## 1. Pubblicazione MSI, Auto-Update, About, Manuale, Release Notes & Hits.sh

### 1.1 Packaging MSI (WiX v4/v5) — stile `LiveHelpDesk`
- Creare `packaging/LiveClaude.Setup/LiveClaude.Setup.wixproj` e `Package.wxs`:
  - Installazione `perMachine` in `ProgramFiles64Folder\LiveClaude`.
  - `MajorUpgrade` con `UpgradeCode` dedicato e `util:CloseApplication` per chiudere gentilmente `LiveClaude.exe` durante l'upgrade.
  - Marker di registro `HKLM\Software\LiveClaude` (`Installed = 1`) per il rilevamento del tipo di installazione.
  - `ServiceControl` per fermare/rimuovere l'eventuale servizio Windows `LiveClaude` in fase di aggiornamento/disinstallazione.
  - Inclusione completa degli assembly dinamici (`LiveClaude.Product.*.dll`, `LiveClaude.Platform.*.dll`) e di `LiveClaude.Service.exe`.
- Creare gli script di build e packaging in `packaging/`:
  - `publish.ps1`, `build-msi.ps1`, `build-zip.ps1` (con `install.ps1` / `uninstall.ps1` per il canale ZIP portatile).
- Aggiornare `.github/workflows/release.yml`:
  - Generazione `LiveClaude-<version>-x64.msi` e `LiveClaude-<version>-win-x64.zip` (mantenendo gli artefatti Linux/macOS).
  - Generazione `update.json` con `version`, `publishedAt`, `notesUrl`, `msi` (`url`, `sha256`, `size`), `zip` (`url`, `sha256`, `size`).
  - Verifica bloccante sui tag `v*` tramite `packaging/release-notes.ps1 -Check -Version <ver>`.
- Aggiornare `.github/workflows/pages.yml` per scaricare `update.json` dall'ultima Release e pubblicarlo su GitHub Pages insieme a `docs/`.

### 1.2 Auto-aggiornamento in app (`LiveClaude.App`)
- Introdurre `src/LiveClaude.App/Services/Updates.cs` (adattato da `LiveHelpDesk.App/Services/Updates.cs`):
  - `InstallKindDetector`: distingue `Msi`, `ZipPerUser`, `ZipAllUsers`, `None` (dev/build folder).
  - `UpdateChecker`: legge `update.json` da GitHub Pages (con override `LIVECLAUDE_UPDATE_URL` per test locali) e confronta le versioni.
  - `UpdateInstaller`: scarica il pacchetto, verifica lo SHA-256, avvia `msiexec /i` o lo script di aggiornamento ZIP e chiude l'app in sicurezza.
- Aggiungere il **bottone di aggiornamento** nella barra superiore di `MainWindow.axaml` (visibile/evidenziato quando è disponibile una nuova versione, con link alle release notes e trigger download/installazione).
- Aggiungere unit test per `UpdateVersions`, `UpdateChecker.Evaluate` e `InstallKindDetector`.

### 1.3 Finestra About & Immagine open-source
- Scegliere/includere un'immagine/illustrazione open-source rappresentativa del prodotto in `src/LiveClaude.App/Assets/` (con relativa attribuzione licenza in `AboutWindow` / `THIRD-PARTY-NOTICES.md`).
- Aggiornare `AboutWindow.axaml(.cs)`: mostrare l'immagine, descrizione aggiornata multi-prodotto (Claude Code, Cursor, Antigravity), versione, licenza MIT e pulsanti verso *User Manual*, *Release Notes*, *Repository* e *License*.
- Aggiungere il bottone **About** nella barra superiore in alto, **allineato a destra**.

### 1.4 Manuale utente (EN), Note di rilascio & Contatore Hits.sh
- **Manuale utente (`docs/index.html`)**: espandere e arricchire significativamente in **inglese** (panoramica multi-prodotto Claude/Cursor/Antigravity, installazione MSI/ZIP/Linux/macOS, servizio Windows / systemd / launchd, auto-aggiornamento, personalizzazione temi, troubleshooting).
- **Note di rilascio (`docs/release-notes.html` + `packaging/release-notes.ps1`)**: pagina dedicata con sezioni ancorate `#vX.Y.Z` e check automatico in CI sui tag.
- **Contatore installazioni Hits.sh**:
  - Creare `packaging/count-installation.ps1` che effettua una singola richiesta silenziosa a `https://hits.sh/leandrocannizzaro.github.io/liveclaude/installations.svg` al termine dei setup riusciti (MSI con `INSTALLCOUNTER=1`, `install.ps1` / script POSIX con flag di opt-out).
  - Mostrare in `docs/index.html` il totale tramite badge `shields.io` in sola lettura sull'API JSON (`https://hits.sh/api/urns/leandrocannizzaro.github.io/liveclaude/installations`) — **mai** l'URL `.svg` diretto nelle pagine web.
  - Aggiungere test Pester/PowerShell per verificare endpoint e opt-out.

---

## 2. Revisione UI: Barra superiore & Sezione `Sessions` (zero scroll)

### 2.1 Barra superiore (`MainWindow.axaml`)
- A sinistra: `LiveClaude (vX.Y.Z)` con la versione tra parentesi accanto al titolo + pill stato connessione supervisore.
- A destra: bottone **Update** (quando disponibile / check), **Refresh**, e **About** allineato all'estrema destra.

### 2.2 Sezione `Sessions` (`SessionsView.axaml`)
- **Comandi in alto**: spostare in una toolbar superiore dedicata i bottoni di azione della sessione (`New session`, `Save session`, `Trust this directory…`, `Run once in terminal…`, `Delete`), includendo **`New session`** direttamente dentro il tab `Sessions`.
- **Eliminare lo `ScrollViewer`** dall'editor sessione organizzando i blocchi in un **`TabControl` interno**:
  - Tab **General & Product**: selezione `Product`, `Name`, `Directory` + `Browse…`, `Enabled`, `AutoStart` (e flag base).
  - Tab **Product Options** (dinamico in base al prodotto selezionato, suddiviso se necessario in 2 colonne compatte o sub-tab per evitare qualsiasi scroll):
    - *Claude*: `Spawn mode` + `Permission mode` + `Capacity` + `Model` + `Session prefix/id` + `ExtraArgs` + checkbox (`ContinuePrevious`, `Sandbox`, `Verbose`, `CreateSessionInDir`).
    - *Cursor*: `ExtraWorkerDirs` + `ApiKeyPath` / `AuthTokenFile` + `ExtraArgs` + checkbox.
    - *Antigravity*: `Mode`, `Effort`, `Model`, `Agent`, `Project`, `ExtraDirs`, `ConversationId`, `ExtraArgs`, checkbox.
  - Tab **Command Preview**: anteprima completa del `LaunchPlan` generato e pulsante `Update preview`.

---

## 3. Revisione UI: Sezione `Service & startup` (zero scroll)

- Scorporare le impostazioni generali e dei prodotti dalla vista `Service & startup` (spostandole nel nuovo tab `Settings`).
- Nella vista `Service & startup` mantenere solo la gestione dell'host/servizio di supervisione:
  - **Toolbar comandi in alto** (es. `Refresh status` / azioni contestuali).
  - **Schede (`TabControl`) senza `ScrollViewer`**:
    - Tab **User session host** (Scheduled Task / systemd user / LaunchAgent: stato, summary, `Install / update`, `Start`, `Stop`, `Remove`, output risultato).
    - Tab **System-wide host** (Windows Service / systemd system / LaunchDaemon, visibile se supportato: configurazione account/password, `Install`, `Start`, `Stop`, `Remove`, output risultato).

---

## 4. Nuova sezione `Settings` nella barra dei tab + Gestione Temi & Color Picker

### 4.1 Nuovo tab `Settings` (`MainWindow.axaml` -> `AppSettingsView.axaml`)
- Aggiungere il tab **Settings** nella `TabControl` principale, organizzato in **schede interne senza scroll**:
  - **Tab `General`**:
    - Opzioni supervisore e backoff (`HealthCheckSeconds`, `LogTailLines`, `LogMaxSizeMb`, `UsePseudoConsole`, `GracefulStopSeconds`, `BackoffInitialSeconds`, `BackoffMaxSeconds`, `BackoffMultiplier`, `BackoffResetAfterHealthySeconds`, `BackoffMaxRestarts`) + pulsante `Save settings`.
    - Sezione cartelle di sistema (spostata dal footer): visualizzazione `ConfigPath` + bottoni **`Open config folder`** e **`Open logs folder`**.
  - **Tab `Products`**:
    - Configurazione CLI e opzioni globali per **Claude Code**, **Cursor** e **Antigravity** (spostate dall'attuale `SettingsView.axaml`).
  - **Tab `Appearance / Theme`**:
    - **Selettore temi predefiniti** (es. *Default Dark*, *Light*, *Midnight Blue*, *Forest Dark*, *High Contrast*).
    - **Color Picker** (usando `Avalonia.Controls.ColorPicker` / `ColorView`) per personalizzare i singoli token cromatici dell'app (`BackgroundColor`, `SurfaceColor`, `SurfaceAltColor`, `BorderColor`, `TextColor`, `MutedTextColor`, `AccentColor`, `AccentHoverColor`, `SuccessColor`, `WarningColor`, `DangerColor`, `TerminalBackgroundColor`).
    - Pulsante **Reset to preset** e **Apply / Save**.

### 4.2 Infrastruttura Temi (`LiveClaude.Core` + `LiveClaude.App`)
- Aggiungere `ThemeSettings` in `AppConfig` (`PresetName`, `Dictionary<string, string>? CustomColors` con valori hex `#RRGGBB`).
- Convertire i riferimenti ai colori/brush in `Themes/Dark.axaml` e nelle viste da `StaticResource` a **`DynamicResource`** (dove necessario per l'aggiornamento a caldo) e introdurre un `ThemeService` che applica il preset o gli override custom su `Application.Current.Resources` (e `RequestedThemeVariant` per Light/Dark) in tempo reale.

---

## 5. Rimozione Footer & Spostamento Versione

- Rimuovere completamente la riga `Footer` (`Grid.Row="2"`) da `MainWindow.axaml`:
  - `ConfigPath`, `Open config folder` e `Open logs folder` vengono spostati in **Settings → General**.
  - Il pulsante versione a destra viene rimosso (la finestra About si apre dal nuovo bottone **About** in alto a destra).
  - La versione dell'app viene visualizzata in alto a sinistra accanto a `LiveClaude` tra parentesi: **`LiveClaude (vX.Y.Z)`**.

---

## Fasi di implementazione proposte

- [ ] **Fase 1 — UI Layout, Rimozione Footer & `Service & startup` senza scroll**: header con `LiveClaude (vX.Y.Z)` e bottone `About` a destra; rimozione footer; refactoring `Service & startup` a schede.
- [ ] **Fase 2 — Sezione `Sessions` senza scroll**: toolbar comandi in alto (`New session` incluso) + editor a schede (`General & Product`, `Product Options`, `Command Preview`).
- [ ] **Fase 3 — Nuova sezione `Settings` + Gestione Temi & Color Picker**: tab `Settings` (`General` con bottoni config/logs, `Products`, `Appearance`), `ThemeSettings` in `AppConfig`, `ThemeService` con preset e `DynamicResource`.
- [ ] **Fase 4 — Packaging MSI, Hits.sh & Release Pipeline**: `LiveClaude.Setup` (WiX), script `build-msi.ps1`/`build-zip.ps1`/`count-installation.ps1`/`release-notes.ps1`, aggiornamento `release.yml` e `pages.yml`.
- [ ] **Fase 5 — Auto-Update, About & Documentazione EN**: `Updates.cs` + bottone update in barra superiore, nuova `AboutWindow` con immagine open-source, manuale utente `docs/index.html` arricchito in inglese, `docs/release-notes.html` e badge Hits.sh.
