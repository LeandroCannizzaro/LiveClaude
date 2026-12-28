## Summary

Implementare un nuovo provider **Antigravity (`agy`)** per la supervisione di sessioni Remote Control in LiveClaude, seguendo l'architettura a plugin già esistente (`LiveClaude.Product.*` late-loaded via `ProductHost`), **senza modificare** i provider esistenti (`LiveClaude.Product.Claude` e `LiveClaude.Product.Cursor`).

---

## 1. Analisi del codice attuale

### 1.1 Architettura dei provider (`ProductHost` + `IAgentProduct`)
I prodotti sono completamente disaccoppiati da `LiveClaude.Core`:

- **Contratti** (`src/LiveClaude.Core/Products/` e `src/LiveClaude.Abstractions/`):
  - `IAgentProduct` (`src/LiveClaude.Core/Products/IAgentProduct.cs`): definisce `Id`, `DisplayName`, `SupportsEnvironments`, `SupportsWorktrees`, `ResolveExecutable`, `ListInstalls`, `Validate`, `EnsureReadyAsync`, `BuildLaunch`, `CreateOutputInterpreter`.
  - `IAgentAuth` (`src/LiveClaude.Core/Products/IAgentAuth.cs`): capability opzionale per stato autenticazione e login interattivo nel terminale embedded (`SupportsInteractiveLogin`, `GetAuthState`, `ShouldOfferLogin`, `BuildLoginLaunch`).
  - `[assembly: LiveClaudeProduct(typeof(...))]` (`src/LiveClaude.Abstractions/LiveClaudeProductAttribute.cs`): attributo di assembly letto da `ProductHost`.
- **Caricamento dinamico** (`src/LiveClaude.Core/Products/ProductHost.cs`):
  - Scansiona `LiveClaude.Product.*.dll` in `AppContext.BaseDirectory` senza `ProjectReference` da `Core`.
  - Include una lista di fallback per publish single-file/trimmed (`ProductHost.LoadAll()`, riga 89).
- **Supervisione** (`src/LiveClaude.Core/Supervision/SupervisedInstance.cs`):
  - Risolve `IAgentProduct` tramite `ProductHost.Get(config.ProductId)`.
  - Esegue `EnsureReadyAsync` -> `BuildLaunch` -> avvio processo **foreground** in PTY (`IPtyProcess`) con `WorkingDirectory = session.Directory` -> interpretazione output tramite `IOutputInterpreter` -> restart con `BackoffPolicy` in caso di uscita.
- **Build & Packaging**:
  - `build/ProductAssemblies.props`: elenca i progetti `<LiveClaudeProductProject>` per build ordering, copia in `$(OutDir)` / `$(PublishDir)` e inclusione nel manifest ClickOnce (`AddLiveClaudeProductAssembliesToClickOnceManifest`).
  - `.github/workflows/ci.yml`: verifica che ogni `LiveClaude.Product.*.dll` sia presente nel manifest ClickOnce.

### 1.2 Punti di accoppiamento residui (fuori dai provider)
I provider `Claude` e `Cursor` sono isolati nei rispettivi assembly (`src/LiveClaude.Product.Claude`, `src/LiveClaude.Product.Cursor`), ma l'aggiunta di un nuovo prodotto richiede minime estensioni nei punti di registrazione/configurazione/UI:

1. **ID e Fallback**: `ProductIds` (`IAgentProduct.cs`) e fallback array in `ProductHost.cs`.
2. **Modello Configurazione**: `ProductsConfig` (`src/LiveClaude.Core/Model/ProductSettings.cs`) e `SessionConfig` (`src/LiveClaude.Core/Model/SessionConfig.cs`).
3. **UI (`LiveClaude.App`)**:
   - `SessionEditorViewModel.cs` + `SessionsView.axaml`: visibilità pannello opzioni specifiche per prodotto (`IsCursorProduct`, `IsClaudeProduct`) e label/help text.
   - `ShellViewModel.cs` + `SettingsView.axaml(.cs)`: campi path CLI, lista installazioni rilevate e pulsante Sign in nella sezione *Settings → Products*.
   - `InstanceViewModel.cs`: riga di riepilogo specifica per prodotto nella dashboard.
4. **Solution / Build / CI**: `LiveClaude.slnx`, `build/ProductAssemblies.props`, `.github/workflows/ci.yml`.

### 1.3 Analisi CLI Antigravity (`agy` v1.5.2)
Dall'ispezione locale di `agy.exe` (`C:\Users\cl\AppData\Local\agy\bin\agy.exe`):

- **Modalità foreground vs daemon**:
  - `agy remote-control start [--name ...] [--session]` **registra un daemon di sistema/utente** (Scheduled Task / systemd / LaunchAgent) e termina. **Non** è adatto al loop PTY di `SupervisedInstance` (che interpreterebbe l'uscita del comando come terminazione del processo e riavvierebbe in loop con backoff).
  - `agy --remote-control [flags]` avvia una sessione CLI **in foreground** nel PTY creando la connessione Remote Control all'avvio. È il equivalente diretto di `claude remote-control` e `agent worker start`.
- **Flag CLI rilevanti per `agy --remote-control`**:
  - `--remote-control` (obbligatorio per attivare il bridge remoto)
  - `--model <model>`, `--mode <accept-edits|auto|plan>`, `--effort <low|medium|high|xhigh|max>`
  - `--agent <agent>`, `--project <id|name>`, `--add-dir <dir>` (ripetibile)
  - `--sandbox`, `--dangerously-skip-permissions`
  - `-c` / `--continue`, `--conversation <id>`
- **Autenticazione**:
  - Non esiste un sottocomando `agy login`. L'auth usa il keyring OS, flusso OAuth browser/SSH al primo avvio interattivo di `agy`, o API key. Configurazione CLI in `~/.gemini/antigravity-cli/settings.json`.

---

## 2. Piano di implementazione dettagliato

> **Principio guida**: nessuna modifica a `LiveClaude.Product.Claude` e `LiveClaude.Product.Cursor`; tutta la logica Antigravity vive in un nuovo assembly `LiveClaude.Product.Antigravity`.

### Fase 1 — Nuovo assembly `LiveClaude.Product.Antigravity`
Creare `src/LiveClaude.Product.Antigravity/LiveClaude.Product.Antigravity.csproj` (TargetFramework `net10.0`, `ProjectReference` a `LiveClaude.Abstractions` e `LiveClaude.Core`, `PackageReference` `Microsoft.Extensions.Logging.Abstractions`):

1. **`AntigravityLocator.cs`**:
   - Discovery su `PATH` (`agy.exe` / `agy`).
   - Percorsi standard Windows: `%LOCALAPPDATA%\agy\bin\agy.exe`.
   - Percorsi standard POSIX: `~/.local/bin/agy`, `~/.agy/bin/agy` (oltre a `PATH`).
   - Lettura versione via `agy --version`.
2. **`AntigravityArgs.cs`**:
   - `BuildRemoteControl(SessionConfig session, AppConfig appConfig)`: costruisce argv partendo da `--remote-control`, aggiungendo le opzioni configurate (`--model`, `--mode`, `--effort`, `--agent`, `--project`, `--add-dir`, `--sandbox`, `--dangerously-skip-permissions`, `--continue` / `--conversation`) e `ExtraArgs` (via `CliArguments.Split`).
3. **`AntigravityOutputInterpreter.cs`** (`IOutputInterpreter`):
   - `StripAnsi` e `ToLogLines` (riuso pattern `CursorOutputInterpreter` / `ClaudeOutputInterpreter`).
   - `FindSessionUrl`: estrazione URL `https://antigravity.google...` se stampato in console.
   - `Classify` & `Describe`: mappatura dei segnali `Ready`, `LoginRequired`, `FatalError`, `TrustPrompt` in base all'output reale di `agy --remote-control`.
4. **`AntigravityAgentProduct.cs`** (`IAgentProduct`, `IAgentAuth`):
   - `[assembly: LiveClaudeProduct(typeof(LiveClaude.Product.Antigravity.AntigravityAgentProduct))]`
   - `Id => ProductIds.Antigravity` (`"antigravity"`), `DisplayName => "Antigravity"`.
   - `SupportsEnvironments => false`, `SupportsWorktrees => false`.
   - `Validate`: verifica `ExtraDirs` esistenti e coerenza opzioni (es. `ConversationId` vs `ContinuePrevious`).
   - `EnsureReadyAsync`: `Task.CompletedTask` (nessun pre-patch richiesto).
   - `BuildLaunch`: risolve `agy` + `AntigravityArgs.BuildRemoteControl`, `WorkingDirectory = session.Directory`, merge `session.Environment`.
   - `IAgentAuth`: `GetAuthState` (stato `Unknown` finché non c'è probe locale affidabile, oppure verifica presenza credenziali se applicabile), `BuildLoginLaunch` per avviare `agy` interattivo nel terminale embedded quando richiesto.

### Fase 2 — Modello dati e registrazione in `LiveClaude.Core`
1. `src/LiveClaude.Core/Products/IAgentProduct.cs`: aggiungere `public const string Antigravity = "antigravity";` in `ProductIds`.
2. `src/LiveClaude.Core/Products/ProductHost.cs`: aggiungere `"LiveClaude.Product.Antigravity"` nell'array di fallback in `LoadAll()`.
3. `src/LiveClaude.Core/Model/ProductSettings.cs`:
   - Aggiungere `AntigravityProductSettings` (`Path`, `OfferLoginWhenRequired`) e proprietà `Antigravity` in `ProductsConfig` (con relativo `Clone()`).
4. `src/LiveClaude.Core/Model/SessionConfig.cs`:
   - Aggiungere `AntigravitySessionOptions` (es. `Model`, `Mode`, `Effort`, `Agent`, `Project`, `ExtraDirs`, `Sandbox`, `DangerouslySkipPermissions`, `ContinuePrevious`, `ConversationId`) e proprietà `Antigravity` in `SessionConfig` (con relativo `Clone()`).
5. `src/LiveClaude.Core/Config/ConfigMigration.cs`: verificare che configurazioni v2 esistenti deserializzino `Products.Antigravity` e `session.Antigravity` con default puliti senza richiedere breaking change.

### Fase 3 — Integrazione UI (`LiveClaude.App`)
1. **Settings → Products** (`ShellViewModel.cs`, `SettingsView.axaml`, `SettingsView.axaml.cs`):
   - Proprietà `AntigravityPath`, `AntigravityOfferLoginWhenRequired`, `DetectedAntigravityInstalls`.
   - Card/sezione dedicata in `SettingsView.axaml` con browse/selezione installazioni rilevate e pulsante "Sign in with Antigravity…".
2. **Session Editor** (`SessionEditorViewModel.cs`, `SessionsView.axaml`):
   - `IsAntigravityProduct`, `ProductHelpText`, `Load`/`BuildConfig` per `AntigravitySessionOptions`.
   - Card opzioni Antigravity visibile solo quando `IsAntigravityProduct` è `true`.
3. **Dashboard** (`InstanceViewModel.cs`):
   - Riga informativa sintetica per sessioni `ProductIds.Antigravity` (es. mode/model/effort se impostati).

### Fase 4 — Solution, Build & Packaging
1. `LiveClaude.slnx`: aggiungere `src/LiveClaude.Product.Antigravity/LiveClaude.Product.Antigravity.csproj` nella folder `/src/products/`.
2. `build/ProductAssemblies.props`: aggiungere `<LiveClaudeProductProject Include="$(_LiveClaudeSrc)LiveClaude.Product.Antigravity\LiveClaude.Product.Antigravity.csproj" />`.
3. `.github/workflows/ci.yml`: aggiungere `"LiveClaude.Product.Antigravity.dll"` alla verifica del manifest ClickOnce.

### Fase 5 — Test
1. `tests/LiveClaude.Tests/LiveClaude.Tests.csproj`: aggiungere `ProjectReference` a `LiveClaude.Product.Antigravity`.
2. Nuovi test unitari (senza toccare i test esistenti):
   - `AntigravityArgsTests.cs`: verifica generazione flag CLI (`--remote-control`, `--model`, `--mode`, `--effort`, `--add-dir`, `--sandbox`, ecc.).
   - `AntigravityOutputInterpreterTests.cs`: verifica `Classify`, `FindSessionUrl`, `StripAnsi`.
   - `AntigravityAgentProductTests.cs`: verifica `Validate`, `BuildLaunch`, `ResolveExecutable` / `ListInstalls` con path temporanei.

---

## 3. Verifiche preliminari / Punti aperti prima dell'implementazione
1. **Output reale di `agy --remote-control` in PTY**: eseguire una prova manuale in PTY per catturare le stringhe esatte di stato pronto, eventuale URL di sessione, prompt di trust workspace e errori di auth, così da tarare con precisione `AntigravityOutputInterpreter`.
2. **Comportamento senza login**: verificare se `agy` non autenticato avvia il flusso OAuth in console (stampando URL + richiesta codice) o richiede flag particolari, per definire `SupportsInteractiveLogin` e `BuildLoginLaunch` in `IAgentAuth`.
3. **Scope**: confermare che la modalità daemon (`agy remote-control start/stop/status`) resti fuori scope v1, poiché `LiveClaude` gestisce già il lifecycle come supervisore/servizio di processo foreground.
