## Summary

LiveClaude oggi supervisiona solo `claude remote-control`. Vogliamo estenderlo a **più prodotti agente** (Claude + Cursor per iniziare), con:

- sezione Settings dedicata ai prodotti (estensibile)
- scelta del prodotto in fase di creazione sessione
- implementazioni dietro interfaccia, **un assembly separato per prodotto**
- nucleo (`LiveClaude.Core`) agnostico rispetto ai dettagli del prodotto

Primo prodotto nuovo: **Cursor My Machines** via:

```bash
agent worker start --name "my-devbox"
```

Docs: [My Machines](https://cursor.com/docs/cloud-agent/self-hosted/my-machines) · [CLI worker parameters](https://cursor.com/docs/cli/reference/parameters)

---

## Contesto attuale

| Pezzo | Stato |
| --- | --- |
| `SessionConfig` | 1:1 con flag Claude remote-control |
| `SupervisedInstance` | lancia Claude in PTY, interpreta output Claude |
| Environments | API Anthropic bridge |
| Pattern riusabile | OS platforms late-loaded (`PlatformLoader` + attribute, nessun ProjectReference da Core) |

Coupling da rompere: `ClaudeArgs`, `OutputInterpreter`, `EnvironmentsClient`, `AppConfig.ClaudePath`, editor sessioni Claude-only.

---

## Architettura proposta

```mermaid
flowchart TB
  subgraph app [LiveClaude.App]
    Settings[Settings Products section]
    Editor[Session editor product picker]
  end
  subgraph core [LiveClaude.Core]
    Supervisor[Supervisor / SupervisedInstance]
    Config[AppConfig + SessionConfig]
    ProductHost[ProductHost loader]
  end
  subgraph abs [LiveClaude.Abstractions]
    IProduct[IAgentProduct]
  end
  subgraph products [Product assemblies late-loaded]
    Claude[LiveClaude.Product.Claude]
    Cursor[LiveClaude.Product.Cursor]
  end
  Editor --> Config
  Settings --> Config
  Supervisor --> ProductHost
  ProductHost --> IProduct
  Claude -.implements.-> IProduct
  Cursor -.implements.-> IProduct
  Supervisor -->|"EnsureReady + BuildLaunch + Interpret"| IProduct
```

### Contratti (`LiveClaude.Abstractions`)

Nuovo facet prodotto (parallelo a `IPlatform`, **non** dentro le assembly OS):

- `IAgentProduct`
  - `Id` (`claude` / `cursor`), `DisplayName`
  - discovery CLI
  - `Validate(session)`
  - `BuildLaunch(session, appConfig) → LaunchPlan` (exe, argv, cwd, env)
  - `CreateOutputInterpreter()`
  - opzionale `IEnvironmentTracker?`
  - **`EnsureReadyAsync(...)`** — hook pre-start (no-op Claude; patch Windows sqlite per Cursor)
- `LiveClaudeProductAttribute` + `ProductLoader` / `ProductHost`
  - carica `LiveClaude.Product.{Name}.dll` da `AppContext.BaseDirectory` come `PlatformLoader`
  - Core **non** ha ProjectReference alle implementazioni
- Catalogo runtime: assembly shippati con l’app; Core enumera i prodotti disponibili

### Config

**Sezione Products** in `AppConfig`:

- `Products.Claude` — path CLI, track environments, …
- `Products.Cursor` — path `agent`, auth (login / API key path), **toggle auto-patch Windows sqlite**, …
- Estensibile: nuova chiave per prodotto futuro + version bump / migration

**`SessionConfig`:**

- campi comuni: `Id`, `Name`, `Directory`, `Enabled`, `AutoStart`, `ExtraArgs`, `Environment`
- `ProductId`
- opzioni tipizzate per prodotto (JSON polymorphism `ClaudeOptions` / `CursorOptions`, o bag deserializzata dal prodotto)
- migration: sessioni esistenti → `ProductId = "claude"` + campi Claude attuali
- deprecare `AppConfig.ClaudePath` top-level → `Products.Claude.Path` (alias di lettura finché Version non sale)

### Core supervision

`SupervisedInstance` diventa product-agnostic:

1. Resolve `IAgentProduct` da `session.ProductId`
2. `EnsureReadyAsync` (qui la patch Cursor)
3. `BuildLaunch` → PTY start
4. Interpreter del prodotto (ready / attention / URL / fatal)
5. Environments / worktrees solo se il prodotto espone la capability

Spostare in `LiveClaude.Product.Claude`: `ClaudeArgs`, `OutputInterpreter`, `EnvironmentsClient`, discovery Claude-specifica.  
Lasciare in Core: loop, backoff, PTY, IPC, config store.

### Cursor product (`LiveClaude.Product.Cursor`)

- Discovery di `agent` (PATH + `%LOCALAPPDATA%\cursor-agent` / analoghi POSIX)
- Args v1: `worker start --name <Name>` (+ `--worker-dir`, verbose/debug, auth da config)
- Interpreter: connected / auth fail / crash ABI sqlite / debug
- **Scope v1:** My Machines only — **no Team Pools** (`--pool`)

#### Particolarità Cursor (My Machines)

- Worker long-lived, outbound-only (no inbound ports)
- cwd / `--worker-dir` = checkout git con remote atteso (routing per repo)
- Auth personale: `agent login`, `--api-key`, o `--auth-token-file` (non service-account per My Machines)
- Trigger esterni usano `worker=` / `machine=` con lo stesso `--name`

#### Windows: auto-patch `better-sqlite3` (obbligatorio)

Bug noto: su Windows `agent worker start` crasha perché `better_sqlite3.node` è compilato per **NODE_MODULE_VERSION 127** mentre il Node bundled richiede **137**. Remote Control / My Machines restano offline (“No self-hosted workers…”).

- Report: [forum #168254](https://forum.cursor.com/t/windows-agent-worker-start-fails-better-sqlite3-node-module-version-127-vs-137-remote-control-broken/168254)
- Workaround ufficiale Cursor: WSL
- Workaround nativa Windows (verificata a mano): sostituire il `.node` con il prebuild WiseLibs corretto

LiveClaude deve applicare la patch **automaticamente** in `EnsureReadyAsync` prima di avviare il worker (`WindowsBetterSqlite3Patcher` dentro il prodotto Cursor, non in Core):

1. Trovare la versione più recente in `%LOCALAPPDATA%\cursor-agent\versions\*`
2. Individuare `better_sqlite3.node` e l’ABI richiesto (o fallire sul messaggio 127 vs 137)
3. Se mismatch: scaricare prebuild matching (oggi es. `better-sqlite3-v12.12.0-node-v137-win32-x64` da WiseLibs), estrarre, sostituire in `node_modules\better-sqlite3\build\Release\`
4. Idempotente: skip se ABI già ok; ri-eseguire dopo update CLI (nuova cartella version)
5. Persistenza stato (versione agent + hash/ABI) sotto state dir LiveClaude
6. Errore chiaro in UI se download/patch fallisce; setting per disabilitare quando Cursor shippa il package fisso
7. Solo Windows; Linux/macOS no-op

Script di riferimento usato in prova:

```powershell
$ver = (Get-ChildItem "$env:LOCALAPPDATA\cursor-agent\versions" | Sort-Object Name -Descending | Select-Object -First 1).Name
$dest = "$env:LOCALAPPDATA\cursor-agent\versions\$ver\node_modules\better-sqlite3\build\Release\better_sqlite3.node"

$tmp = Join-Path $env:TEMP "better-sqlite3-v137"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$tgz = Join-Path $tmp "prebuild.tar.gz"
Invoke-WebRequest -Uri "https://github.com/WiseLibs/better-sqlite3/releases/download/v12.12.0/better-sqlite3-v12.12.0-node-v137-win32-x64.tar.gz" -OutFile $tgz
tar -xzf $tgz -C $tmp

$src = Get-ChildItem -Path $tmp -Recurse -Filter "better_sqlite3.node" | Select-Object -First 1
Copy-Item -Force $src.FullName $dest

agent worker start --name "my-devbox"
```

### UI

- **Settings → Products**: Claude CLI, Cursor Agent CLI, toggle patch Windows, track environments Claude
- **Sessions**: pick prodotto alla creazione → campi comuni + campi specifici
  - Claude: spawn / permission / capacity / …
  - Cursor: worker name, extra `--worker-dir`, hint auth
- Preview comando dal `LaunchPlan` del prodotto
- Dashboard: badge prodotto; tab Environments resta Claude-only (nascosta se non applicabile)

### Packaging / test

- Shippare `LiveClaude.Product.Claude.dll` e `LiveClaude.Product.Cursor.dll` accanto all’exe (come Platform DLL), senza deps.json refs da App/Core
- Unit test Core con fake `IAgentProduct`
- Test patcher Cursor con fixture layout versioni (mock download / no rete)

---

## Fasi di implementazione

- [ ] **1. Contratti + loader + migration config** (`ProductId`, sezione Products)
- [ ] **2. Estrarre Claude** in `LiveClaude.Product.Claude` senza regressioni
- [ ] **3. Cursor v1**: My Machines launch + UI campi minimi + discovery
- [ ] **4. Windows sqlite auto-patch** in `EnsureReadyAsync` + setting + logging
- [ ] **5. Polish**: interpreter Cursor, README, Environments gated, copy UI multi-prodotto

---

## Fuori scope (v1)

- Team Pools (`agent worker --pool …`)
- Rinominare il brand / path `%ProgramData%\LiveClaude`
- Supporto prodotti oltre Claude e Cursor

---

## Domande aperte per review

1. Naming prodotto in UI: tenere “LiveClaude” o copy più neutro (“sessions / agents”)?
2. Per Cursor: una sessione LiveClaude = un worker (un name) con uno o più `--worker-dir`, o un worker per directory?
3. Auth Cursor in Settings: solo path API key / “usa login esistente”, o flusso `agent login` embedded nel terminale (come trust Claude)?
