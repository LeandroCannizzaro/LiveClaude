# Implementation plans

The short rule is in [AGENTS.md](../AGENTS.md#issues-and-plans).

## One place for each thing

| Where | What |
|---|---|
| Issue body | Digest of the plan: purpose, scope, progress, decisions, links |
| Sub-issue body | Digest of one phase, with a link to its section |
| Issue comments | Discussion, questions, progress, outcomes |
| Plan folder | Analysis, design, pull requests, acceptance criteria, status |
| Pull request | The code, linked to its sub-issue; it updates the plan when the plan changes |

A digest is written for the reader of the issue. It is not an extract: if a paragraph could be pasted from the plan,
link it instead.

## Folder

`<issue number, four digits>-<English slug>`, for example `0013-immediate-command-feedback`. It never changes name.

Without an issue there is no plan, only a draft: `draft-<yyyymmdd>-<slug>`, ignored by git, never linked. If the folder
already exists, stop and choose another slug. It takes the issue number when the issue is created. Never use a
placeholder number.

- Always a folder, whatever the size, with `README.md` (header, index, summary, goals, decisions) and one status file.
- Longer plans add one file per topic: `analysis.md`, `architecture.md`, …, `phases.md`.
- Migrated historical issues preserve their verbatim original issue text in `original.md`.
- References between sections are relative links. Section numbers never change once published.
- Plans are in Italian; code, identifiers, slugs and file names in English. Status values are the Italian words below.

## Status

Exactly one `status_<status>.md` per folder:

| Status | Meaning | Next |
|---|---|---|
| `proposta` | Under review: nothing may be implemented | `approvato`, `superato` |
| `approvato` | Approved by the owner | `in-corso`, `proposta`, `superato` |
| `in-corso` | At least one phase has started | `completato`, `proposta`, `superato` |
| `completato` | Acceptance criteria met | `superato` |
| `superato` | Replaced or abandoned; the last row says why and links what replaces it | — |

The file holds every transition, oldest first:

```markdown
# Stato: approvato

| Data | Da | A | Motivo |
|---|---|---|---|
| 2026-12-28 | — | proposta | Prima stesura |
| 2026-12-29 | proposta | approvato | Approvato dal proprietario, rev. 1, commit `abc1234` |
```

To change status, in one commit: `git mv` the file to the new name, update its title, add a row. Rows are never edited.
The status is written nowhere else, and no link names this file: link the folder or its `README.md`.
All of them at once: `ls plans/*/status_*`.

## Header

```markdown
# Title

Issue: [LeandroCannizzaro/LiveClaude#13](https://github.com/LeandroCannizzaro/LiveClaude/issues/13)

Rev. 1 · Data: 2026-12-28 · Base: `main` @ `7943083`
```

## Order of work

1. Open the issue first, even with a two-line digest: GitHub assigns the number, so two plans can never share it.
   Agents need the owner's approval to open it; until then the work is a draft.
2. Write the plan with `status_proposta.md`. Commit and push with the owner's approval.
3. Check the links on GitHub, then add them to the issue.
4. Record every decision in the plan first, then its line in the issue.
5. Before replacing an issue body, check that nobody edited it meanwhile.

Links point to `main` for the current text, and to a commit for an approved version.

## Template: issue

```markdown
## Obiettivo
## Piano
## Fuori ambito
## Avanzamento
- [ ] F0 — …
## Decisioni
| # | Decisione | Stato |
```

## Template: sub-issue

```markdown
Fase F1 di #13 · [Piano](link to the section)

## Cosa fa
## Cosa resta fuori
## Pull request
- [ ] F1.1 — …
## Fatto quando
```

## Plans

| Issue | Plan |
|---|---|
| [1](https://github.com/LeandroCannizzaro/LiveClaude/issues/1) | [Build log: from "how do I keep Remote Control alive?" to v1.0.15](0001-initial-build-log/README.md) |
| [2](https://github.com/LeandroCannizzaro/LiveClaude/issues/2) | [Cross-platform: Windows, Linux and macOS with pluggable per-platform assemblies](0002-cross-platform-pluggable-assemblies/README.md) |
| [6](https://github.com/LeandroCannizzaro/LiveClaude/issues/6) | [Multi-product agent sessions (Claude + Cursor)](0006-multi-product-agent-sessions/README.md) |
| [7](https://github.com/LeandroCannizzaro/LiveClaude/issues/7) | [Onboarding: product-agnostic interactive login + CLI install wizard](0007-onboarding-interactive-login-cli-wizard/README.md) |
| [10](https://github.com/LeandroCannizzaro/LiveClaude/issues/10) | [New provider: Antigravity Remote Control (agy)](0010-antigravity-remote-control-provider/README.md) |
| [11](https://github.com/LeandroCannizzaro/LiveClaude/issues/11) | [UI redesign (no-scroll tabs, Settings, Themes), MSI packaging, Auto-update & English docs](0011-ui-redesign-msi-autoupdate-docs/README.md) |
| [12](https://github.com/LeandroCannizzaro/LiveClaude/issues/12) | [Aggiungere OpenAI Codex come provider remoto di LiveClaude](0012-openai-codex-remote-provider/README.md) |
| [13](https://github.com/LeandroCannizzaro/LiveClaude/issues/13) | [Feedback immediato per i comandi e avanzamento per fasi delle operazioni lunghe](0013-immediate-command-feedback/README.md) |
