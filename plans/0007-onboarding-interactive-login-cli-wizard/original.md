## Summary

On a fresh machine, refreshing Environments fails with:

> No Claude Code sign-in found on this machine. Run `claude /login` first.

LiveClaude already discovers CLIs, reads OAuth credentials, and can run interactive PTY sessions — but the UI cannot drive **interactive login for any agent product that needs it**, and it cannot install missing agent CLIs. This issue covers both gaps as a single onboarding capability.

**Goal:** when required agent tooling and/or interactive sign-in is missing, LiveClaude guides the user through install + login inside the app.

**Architecture constraint (hard):** Core, App shell, and shared services must stay **product-agnostic**. Argv, credential probes, install URLs, and login mechanics for Claude / Cursor / future agents live only in `LiveClaude.Product.*` plugins behind `IAgentProduct` (and related product interfaces). The base layer orchestrates by `productId` + abstract contracts — it must not hardcode `claude /login`, `agent login`, credential file paths, or vendor-specific install commands.

---

## Problem statement

### Observed failure

1. User installs LiveClaude on a machine where an agent CLI is present but not signed in (or credentials are absent for the current Windows user).
2. User opens **Environments** → **Refresh** (or Delete).
3. Environments client loads Claude credentials via platform discovery.
4. When credentials are null, it throws with the message above.
5. UI shows the error; there is no in-app action to fix it.

Related paths today:

- Missing / expired token before HTTP (Environments)
- HTTP 401/403 → “sign in again…”
- Supervised process: `OutputSignal.LoginRequired` → `InstanceState.NeedsAttention` (message only)
- Terminal: “Open claude here” starts a product CLI with empty argv; user must complete login manually
- Cursor already has a session flag to launch interactive login as the supervised plan; Claude does not; neither is exposed as a shared, product-agnostic onboarding path

### Product gap

| Capability | Shared base | Per-product plugin |
|---|---|---|
| Detect CLI | Orchestration only | Locator / `ResolveExecutable` / `ListInstalls` |
| Interactive login launch | **Missing** generic host | Cursor has login launch; Claude does not; must both implement the same contract |
| Manual Sign-in CTA in UI | **Missing** (must be product-id driven) | Display name + login plan |
| Download + install if missing | **Missing** generic wizard + secure downloader | Default URL, hash, invoke strategy |
| Editable install URL + security checks | Shared policy engine | Product supplies defaults / allowlist hosts |

---

## Goals / non-goals

### Goals

1. **Interactive login for every product that needs it** (Claude **and** Cursor today; future agents later) — manual CTAs and offered/automatic launch when the product reports that sign-in is required.
2. **Never silent** — confirm before opening login; never invent OAuth outside the vendor CLI.
3. **Prerequisite install wizard** when one or more required product CLIs are missing:
   - Explain which products are needed for the user’s intent (sessions / Environments / etc.).
   - Default download/install URLs from the product plugin, editable by the user.
   - User selects which missing tools to install.
   - Shared downloader runs security checks; product strategy performs install + verify.
4. **Process identity:** login/credential writes run as the interactive user (same profile the user-scope supervisor will read).
5. **No contamination of the base environment** with agent-specific details (see Architecture below).

### Non-goals (v1)

- Bundling vendor binaries inside the LiveClaude installer.
- Custom silent MSIs that replace vendor installers.
- Storing OAuth tokens inside LiveClaude config.
- LiveClaude-owned Anthropic API key for Environments.
- Auto-install without consent.
- App/Core knowledge of vendor argv, credential file layouts, or install scripts.

---

## Architecture: product-agnostic base

### Principle

```
App / Core (generic)                         Product plugin (specific)
────────────────────                         ─────────────────────────
EnsureSignedIn(productId)         ──────►    IsSignedIn? / NeedsLogin?
StartInteractiveLogin(productId)  ──────►    BuildLoginLaunch(...)
EnsureTooling(productIds)         ──────►    InstallDefaults / InstallStrategy
SecureDownload(url, policy)       ◄──────    DefaultUrl, Sha256, AllowedHosts
OpenInteractiveTerminal(plan)     ◄──────    LaunchPlan (exe + argv + cwd)
```

The shell may show **“Sign in with {DisplayName}”** and **“Install {DisplayName}…”** using `IAgentProduct.DisplayName`. It must not branch on `if (productId == "claude")` for argv or credential paths.

### Contract extensions (proposed)

Prefer extending `IAgentProduct` (or a small optional interface co-located with products, discovered via the same product host) so Core/App only depend on abstractions:

```csharp
// Conceptual — names flexible; lives next to IAgentProduct
public interface IAgentAuth
{
    /// <summary>True when this product has an interactive CLI login flow.</summary>
    bool SupportsInteractiveLogin { get; }

    /// <summary>Product-owned check (file, keychain, key path, …). Base must not interpret how.</summary>
    AgentAuthState GetAuthState(AppConfig appConfig);

    /// <summary>Launch plan for interactive login in the embedded terminal (UI process identity).</summary>
    LaunchPlan? BuildLoginLaunch(AppConfig appConfig, string workingDirectory);
}

public enum AgentAuthStatus { Unknown, SignedIn, SignedOut, Expired }

public sealed record AgentAuthState(AgentAuthStatus Status, string? UserMessage);

public interface IAgentInstall
{
    string? DefaultInstallUrl { get; }
    string? DefaultInstallSha256 { get; }
    IReadOnlyList<string> AllowedInstallHosts { get; }

    /// <summary>After a verified download, run vendor install. Returns human error or null.</summary>
    Task<string?> InstallAsync(CliInstallContext context, CancellationToken ct);

    /// <summary>Re-probe via ResolveExecutable / version. Product-specific success criteria.</summary>
    Task<bool> VerifyInstalledAsync(AppConfig appConfig, CancellationToken ct);
}
```

Environments remains a **Claude product feature** (Anthropic environments API). Auth failure there should resolve to `productId = ProductIds.Claude` and then call the generic login host — not open-code Claude login in `EnvironmentsViewModel`.

Install wizard lists **products from `ProductHost`**, not a Core enum of vendor names. If Core needs an id, use `string productId` already used by sessions.

### What must NOT land in Core/App

- String literals for vendor login argv (`"/login"`, `"login"`, `"setup-token"`, …)
- Hardcoded paths like `~/.claude/.credentials.json` outside existing platform discovery (already behind `IClaudeDiscovery`; do not add Cursor equivalents into Core — keep in Cursor product)
- Vendor install script bodies or `winget` package ids in App UI code (product `IAgentInstall` owns them)
- UI copy that assumes only Claude needs login

Cursor interactive login is **in scope for the same phases as Claude**, implemented inside `LiveClaude.Product.Cursor`, invoked through the shared host.

---

## Current architecture (relevant)

```
UI (Avalonia)                         Supervisor (user task / service)
├─ product-agnostic onboarding        ├─ SupervisedInstance → PTY
│   └─ InteractiveLoginHost           │    └─ IOutputInterpreter → NeedsAttention
│   └─ ToolingWizard + SecureDownload └─ product.BuildLaunch / BuildLoginLaunch
├─ EnvironmentsViewModel (Claude API feature → asks login host for ProductIds.Claude)
├─ TerminalPane → LocalTerminalSession(LaunchPlan)
└─ Settings → foreach product: Sign in / Install
```

Shared infrastructure to reuse:

- `OpenInteractiveTerminal` / local PTY (UI identity)
- Secure download patterns (HTTPS + SHA) — generalize; do not couple to Cursor’s sqlite patcher
- `IPrivilegeElevator` for elevation when a product install strategy requires it
- Existing Cursor login launch inside the Cursor product — **lift behind `IAgentAuth`**, do not special-case in App

**Identity constraint:** LocalSystem supervisor cannot see the interactive user’s credentials. Login must run in the UI process (or same user). Document in UX.

---

## Proposed UX

### A. Sign-in (any product that supports it)

Surfaces call `InteractiveLoginHost` with a `productId` (and optional working directory):

1. **Environments** — on Claude auth failure → Sign in with **{Claude DisplayName}** (+ Open Terminal).
2. **Terminal** — product picker or per-product **Sign in** actions built from `ProductHost` where `SupportsInteractiveLogin`.
3. **NeedsAttention** — when interpreter reports `LoginRequired`, use the **session’s productId** → Sign in.
4. **Settings → Products** — each product row: **Sign in…** if supported.
5. **Automatic offer** (not silent):
   - Startup / first use: for each relevant product with CLI present and `GetAuthState` → SignedOut/Expired and `OfferLoginWhenRequired` → modal “{DisplayName} is not signed in. Sign in now?”
   - Environments auth failure → same host for Claude.
   - Supervised `LoginRequired` → confirm once, then login launch for that session’s product.

Flow (generic):

1. `product.ResolveExecutable` — if null → tooling wizard for that productId.
2. `plan = product.BuildLoginLaunch(...)` — if null → show product `UserMessage`.
3. Open local PTY with `plan`.
4. On exit / Retry → `GetAuthState`; if SignedIn, refresh dependent UI (Environments for Claude, clear attention, etc.).

### B. Missing tooling wizard

Trigger: startup, session start, login when CLI missing, Settings install actions.

Wizard is fed by `IReadOnlyList<IAgentProduct>` / `IAgentInstall` statuses:

1. Title: required tooling for LiveClaude.
2. One row per missing (or selected) product: DisplayName, status, editable URL (default from plugin), optional SHA, include checkbox.
3. Actions: Download & install selected / Skip / Open URL in browser.
4. Progress + log.
5. Shared secure downloader; per-product `InstallAsync` + `VerifyInstalledAsync`.

User overrides persisted under product settings without App knowing vendor semantics (`InstallUrl`, `InstallSha256`, `OfferLoginWhenRequired` on each product settings object — already product-scoped).

---

## Security model (download & install)

Shared policy engine in Core/App; product supplies defaults and host allowlist entries.

1. HTTPS only.
2. Host allowlist = union of built-in common CDNs + product `AllowedInstallHosts`; off-list → strong confirm.
3. No silent elevation.
4. Temp dir under `%TEMP%\LiveClaude\cli-install\<guid>\`.
5. Size cap.
6. Magic / content sniff.
7. SHA-256 when provided; otherwise explicit “unverified download” consent.
8. MotW handling on Windows after verification.
9. Execute via product strategy on a local path — never `iex` a remote string from a user-edited URL without saving + verifying first.
10. Redacted logs; no tokens.
11. Success = product `VerifyInstalledAsync`.

Deferred: Authenticode publisher mapping, cert pinning.

---

## Technical design (base vs plugin)

### Base (Core / App)

- `InteractiveLoginHost` — `StartLoginAsync(productId, directory?)`, offer modal, wire Terminal.
- `ToolingWizard` / `SecureCliDownloader` — product-id list in, progress out.
- Typed auth failure for Environments mapped to **Claude productId** + generic host (Environments-specific API code stays; login UX does not).
- Settings/Terminal/Dashboard bind to `ProductHost` enumeration.

### Plugins

- **Claude product:** `IAgentAuth` (credentials via existing discovery), `BuildLoginLaunch`, `IAgentInstall` (official URL/strategy). Login argv / setup-token details stay here.
- **Cursor product:** expose existing login launch through `IAgentAuth`; add `IAgentInstall`; keep `RunLoginInTerminal` as product/session behavior that calls the same `BuildLoginLaunch`.

### Config

Keep overrides on existing per-product settings objects. No new Core enum of vendors.

### Startup orchestration

1. Determine relevant `productId`s (from saved sessions + features in use; Environments implies Claude).
2. Probe installs via `ResolveExecutable`.
3. Wizard for missing.
4. For each relevant product with `SupportsInteractiveLogin` and not signed in → offer login via host.
5. Normal UI.

---

## Implementation plan (phased)

### Phase 0 — Spike (0.5–1 day)

- [ ] Confirm Claude interactive login launch shape **inside Claude product** (argv vs REPL keystrokes).
- [ ] Confirm Cursor login launch still correct; map to `IAgentAuth`.
- [ ] Confirm official install URLs / hash availability per product (documented in each plugin).
- [ ] Freeze interface shapes so App has zero vendor strings.

### Phase 1 — Product-agnostic interactive login host

- [ ] Add `IAgentAuth` (or equivalent) + implementations in Claude and Cursor products.
- [ ] `InteractiveLoginHost` + Terminal/Settings CTAs generated from `ProductHost`.
- [ ] Environments auth failure → host(`ProductIds.Claude`).
- [ ] NeedsAttention `LoginRequired` → host(session.ProductId).
- [ ] Auto-offer modal per product (`OfferLoginWhenRequired`).
- [ ] Tests: host dispatches by productId; plugins unit-test their own login plans; App tests use fakes — **no vendor argv in App tests**.

### Phase 2 — Install wizard + secure download

- [ ] `IAgentInstall` on Claude + Cursor products.
- [ ] Generic wizard UI + `SecureCliDownloader`.
- [ ] Config URL/SHA overrides on product settings.
- [ ] Triggers: startup, session start, login-when-missing-CLI, Settings.
- [ ] Tests: URL/hash/allowlist in shared engine; product install strategies tested in product test projects.

### Phase 3 — Hardening & docs

- [ ] README first-run (product-agnostic wording).
- [ ] CHANGELOG.
- [ ] Failure copy; LocalSystem / wrong-account warning.
- [ ] Audit: grep App/Core for vendor login/install strings — should be empty (except Environments API / existing Claude discovery boundaries already established).

---

## Acceptance criteria

1. Claude missing/expired sign-in: Environments shows error **and** Sign in works via generic host; after success, Refresh works.
2. Cursor missing sign-in: user can Sign in from Settings/Terminal/NeedsAttention the same way; session `LoginRequired` uses the same host.
3. Manual Sign in is available for every product that implements `SupportsInteractiveLogin`.
4. Missing CLIs: wizard lists products by DisplayName, editable default URLs from plugins, user selects one/both, secure download + install + verify.
5. Hash mismatch / non-HTTPS / off-allowlist rules enforced by shared engine.
6. **App/Core contain no new Claude/Cursor-specific login argv, install scripts, or credential-path logic** — only product interfaces + Environments’ existing Claude API boundary.
7. Login/install run as the interactive user appropriate for the user-scope supervisor.

---

## Test plan

- [ ] Unit: fake `IAgentAuth` / `IAgentInstall` products — host and wizard behavior.
- [ ] Unit (Claude product): login launch + auth state.
- [ ] Unit (Cursor product): login launch + auth state (existing login behavior preserved).
- [ ] Unit: shared URL validators / SHA mismatch / allowlist.
- [ ] Manual: Claude-only signed-out; Cursor-only signed-out; both missing CLIs; one of each.
- [ ] Manual: security negative cases (http, bad hash, random host).
- [ ] Grep/audit: no vendor login strings in App/Core from this work.
- [ ] Regression: Environments force-delete 409; non-auth API errors without Sign-in CTA.

---

## Open questions (for evaluation)

1. **Claude login launch shape** (product-internal): process argv vs REPL injection?
2. **Default URLs / hash pins:** per-plugin constants vs signed manifest fetched by shared engine?
3. **Wizard aggressiveness:** blocking vs soft banner?
4. **Automatic login:** modal + one click (recommended) vs auto-open Terminal?
5. **POSIX install in v1:** full strategies vs “Open URL + rediscovery” stub in plugins?
6. **Package managers:** should a product’s `InstallAsync` prefer winget/brew when present?
7. **Optional interface vs fattening `IAgentProduct`:** prefer `IAgentAuth` / `IAgentInstall` as separate interfaces implemented by product classes to keep the core product surface stable?

---

## Suggested rollout

1. Phase 1 first (unblocks Environments + Cursor login parity through one host).
2. Phase 2 wizard with conservative security defaults.
3. Manual vendor CLI login remains possible; in-app path is the supported UX.

## References (code)

- `src/LiveClaude.Core/Products/IAgentProduct.cs` — product contract to extend / complement
- `src/LiveClaude.Core/Products/ProductHost.cs` — discovery of product plugins
- `src/LiveClaude.Core/Claude/EnvironmentsClient.cs` — Claude Environments API (feature boundary)
- `src/LiveClaude.Product.Claude/*` — Claude auth/login/install details belong here
- `src/LiveClaude.Product.Cursor/*` — Cursor auth/login/install details belong here (existing login launch)
- `src/LiveClaude.App/Views/TerminalPane.axaml.cs` / `MainWindow.OpenInteractiveTerminal` — generic PTY host
- `src/LiveClaude.App/ViewModels/EnvironmentsViewModel.cs` — should call login host, not vendor argv
