# LiveClaude — agent instructions

Canonical rules for anyone (or any AI) working in this repository: **Claude**, **Cursor**, **Antigravity**, **GitHub Copilot**, and humans. Other tool-specific files only point here; do not duplicate policy.

---

## Language of conversation

Agents must talk to the repository owner **in Italian**: replies, status updates and summaries are written in Italian. Code, identifiers, comments, commit messages and documentation keep the language the repository already uses (English), unless the owner asks otherwise.

---

## Issues and plans

The issue **summarizes** and the plan lives in `plans/`, versioned with the code.

- **Issue body**: a digest written for the issue: what the plan does, why, progress, decisions in one line each, links.
  Never the plan's own text, whatever its length.
- **Sub-issue**: the same, for its phase. Created when the phase starts.
- **Plan**: always a folder, `plans/<number>-<slug>/`, small or large. Never attached to an issue or copied in it.
- **Status** is the name of the one `status_<status>.md` in the folder (`proposta`, `approvato`, `in-corso`,
  `completato`, `superato`), which lists every transition with its date. Only the owner approves; nothing is
  implemented while it is `proposta`.
- **Decisions** taken in a comment are final once the plan records them.
- Discussion and outcomes go in issue comments.

Details and templates: [plans/README.md](plans/README.md).
