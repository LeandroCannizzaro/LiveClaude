# Build log: from "how do I keep Remote Control alive?" to v1.0.15

This issue records how LiveClaude came to exist and, more usefully, **why each fix looks the way it
does**. It is written after the fact, in one sitting, from the session that produced v1.0.0 through
v1.0.15 in a single day.

It is kept as an issue rather than a document because most of the value is in the failures: several
of the bugs below were invisible in the UI, reported success while doing nothing, or masked each
other. Anyone touching the hosting, deployment or environment code should read the phase that covers
it before changing it.

## What the project is

One supervised `claude remote-control` server per project directory on a Windows machine, restarted
after a crash, at logon and after a reboot — hosted by a scheduled task or a Windows service — plus a
desktop app to configure it, an embedded terminal (ConPTY + a VT emulator written for this project)
and cleanup of the bridge environments that accumulate on the account.

## Phases

| # | Phase | Versions |
|---|---|---|
| 1 | Research: what the CLI already offers | — |
| 2 | Building it | 1.0.0 |
| 3 | The dark theme that was not dark | 1.0.1 |
| 4 | Dead environments: cause and cure | 1.0.2 – 1.0.4 |
| 5 | Scheduled task: the boot trigger needs an administrator | 1.0.5 |
| 6 | Windows service: two bugs, neither about permissions | 1.0.6 |
| 7 | ClickOnce does not ship what the supervisor needs | 1.0.7 |
| 8 | Reporting the truth: task state, pipes, Mark of the Web | 1.0.8 – 1.0.10 |
| 9 | The install that installed nothing | 1.0.11 |
| 10 | Making the invisible visible | 1.0.12 – 1.0.13 |
| 11 | The ghost in the supervisor folder | 1.0.14 – 1.0.15 |
| 12 | What this cost, and what to keep | — |

Each phase is a comment below.
