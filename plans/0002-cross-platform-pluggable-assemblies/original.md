# Make LiveClaude cross-platform: Windows, Linux and macOS, with the platform-specific parts in separate pluggable assemblies

## Goal

Run LiveClaude on **Windows, Linux and macOS** while keeping the two properties that make it useful:

1. **It survives.** The supervisor is registered with the operating system's own service manager and comes back after a crash, a logout and a reboot.
2. **It is managed.** The same management UI — dashboard, session editor, embedded terminal, logs, environments, hosting — works on all three.

Everything that has to differ per OS moves behind a contract and lives in its **own assembly**, loaded at runtime. `LiveClaude.Core` must contain no `#if WINDOWS`, no `RuntimeInformation.IsOSPlatform` switches and no `net10.0-windows` target.

Two decisions taken up front:

- **The UI is ported to [Avalonia](https://avaloniaui.net/) and WPF is retired**, on Windows too. One UI, one XAML dialect, one `TerminalView`. Avalonia is a managed NuGet package, so the "C# only, no Node, no web views, no native dependencies" rule in CONTRIBUTING.md survives — it is only the *Win32* part of that rule that becomes per-platform.
- **Each OS gets native packages** (zip/winget on Windows, tar.gz + .deb/.rpm on Linux, .app in a .dmg on macOS), built by a CI matrix.

---

## Where the platform actually leaks today

Mapped from the code, not guessed:

| Capability | Windows today | Linux | macOS |
|---|---|---|---|
| Pseudo terminal | ConPTY — `CreatePseudoConsole` + `CreateProcessW` with `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE` (`Core/Pty/PtyProcess.cs`, `Core/Pty/NativeMethods.cs`) | `posix_openpt`/`grantpt`/`unlockpt` + `posix_spawn` | same as Linux, libSystem instead of libutil |
| Resize | `ResizePseudoConsole` | `ioctl(TIOCSWINSZ)` | `ioctl(TIOCSWINSZ)` |
| Graceful stop | write `\x03` into the pseudo console (`PtyProcess.SendCtrlC`) | `\x03` on the master, or `killpg(SIGINT)` | same |
| Autostart as the user | Scheduled Task, logon + boot trigger (`Core/Hosting/ScheduledTaskInstaller.cs`) | systemd **user** unit + `loginctl enable-linger` | **LaunchAgent** in `~/Library/LaunchAgents` |
| Autostart before sign-in | Windows service via `sc.exe` (`Core/Hosting/WindowsServiceInstaller.cs`) | systemd **system** unit with `User=` | **LaunchDaemon** in `/Library/LaunchDaemons` with `UserName` |
| Logon-as-a-service right | LSA `SeServiceLogonRight` (`Core/Hosting/ServiceAccountRights.cs`) | n/a | n/a |
| Elevation | UAC, `Verb = "runas"` (`Core/Hosting/ProcessHelper.cs`) | `pkexec`, fall back to `sudo` | `osascript … with administrator privileges` |
| Am I elevated? | `WindowsPrincipal.IsInRole(Administrator)` | `geteuid() == 0` | `geteuid() == 0` |
| App ↔ supervisor IPC | named pipe `LiveClaude.v1` with a `PipeSecurity` ACL (`Core/Ipc/IpcServer.cs:90-112`) | Unix domain socket in `$XDG_RUNTIME_DIR`, dir mode `0700` | UDS under `~/Library/Application Support/LiveClaude` |
| Data root | `%ProgramData%\LiveClaude` (`Core/Config/ConfigStore.cs`) | XDG: `~/.config`, `~/.local/state` | `~/Library/Application Support`, `~/Library/Logs` |
| Claude CLI discovery | `claude.exe` under `%LOCALAPPDATA%`, `%APPDATA%\Claude\claude-code\<ver>` (`Core/Claude/ClaudeLocator.cs`) | `claude` on PATH, `~/.local/bin`, `~/.claude/local` — check `X_OK`, follow symlinks | plus `/opt/homebrew/bin`, `/usr/local/bin` |
| Claude credentials | `~/.claude/.credentials.json` (`Core/Claude/ClaudeCredentials.cs`) | same file | **Keychain** — `security find-generic-password` |
| Child command line | Win32 quoting rules (`ClaudeArgs.ToCommandLine`/`Quote`) | `argv[]`, no quoting at all | same |
| Stable install path | ClickOnce/winget volatile folders (`Core/Hosting/SupervisorDeployment.cs`) | n/a — paths are stable | n/a |
| Console ownership trap | real: a console owner hands its console to every child, so both hosts are `WinExe` | not a thing; the pts is the controlling terminal | not a thing |
| Reveal a file | `explorer.exe` (`App/ViewModels/ShellViewModel.cs:362`) | `xdg-open` | `open -R` |
| Management UI | WPF (`LiveClaude.App`, `LiveClaude.Terminal`) | — | — |

Everything else — `Supervisor`, `SupervisedInstance`, `BackoffPolicy`, `ConfigStore` serialization, `ClaudeArgs` flag building, `OutputInterpreter`, `VtParser`, `TerminalScreen`, the JSON-line IPC protocol — is already portable and must not be touched beyond the mechanical moves below.

---

## Target layout

```
src/
  LiveClaude.Abstractions/       net10.0            IPlatform + contracts, no dependencies
  LiveClaude.Core/               net10.0            supervision, config, IPC protocol, args, locator
  LiveClaude.Vt/                 net10.0            VT parser + screen buffer (lifted out of .Terminal)
  LiveClaude.Platform.Posix/     net10.0            shared Linux/macOS: PTY, UDS, argv, geteuid
  LiveClaude.Platform.Windows/   net10.0-windows    ConPTY, schtasks, sc.exe, LSA, pipe ACL, UAC, deployment
  LiveClaude.Platform.Linux/     net10.0            systemd user/system units, pkexec, XDG paths
  LiveClaude.Platform.MacOS/     net10.0            launchd agent/daemon, osascript, Keychain, ~/Library
  LiveClaude.Service/            net10.0            supervisor host + install/status CLI
  LiveClaude.App/                net10.0            Avalonia app, Avalonia TerminalView
tests/
  LiveClaude.Tests/              net10.0            runs everywhere, no platform assembly needed
  LiveClaude.Tests.Platform/     net10.0            PTY/IPC/installer tests, skipped off-OS
```

### How the platform assembly is plugged in

`LiveClaude.Abstractions` declares one root contract and the services hanging off it:

```csharp
public interface IPlatform
{
    string Id { get; }                           // "windows" | "linux" | "macos"
    IPtyFactory Pty { get; }
    IPathLayout Paths { get; }
    IIpcEndpointFactory Ipc { get; }
    IProcessLauncher Processes { get; }           // run, am-I-elevated, current user
    IPrivilegeElevator Elevation { get; }
    IAutostartProvider UserAutostart { get; }     // scheduled task | systemd --user | LaunchAgent
    IAutostartProvider? SystemAutostart { get; }  // service        | systemd system | LaunchDaemon
    IClaudeDiscovery Claude { get; }              // executable candidates + credential source
    IShellIntegration Shell { get; }              // reveal in file manager, open URL
    ISupervisorDeployment Deployment { get; }     // Windows: copy to a stable path; POSIX: no-op
}
```

Each platform assembly ships exactly one implementation and advertises it:

```csharp
[assembly: LiveClaudePlatform(typeof(WindowsPlatform))]
```

`LiveClaude.Core` resolves it with a ~40-line `PlatformLoader`: probe the OS, `Assembly.Load("LiveClaude.Platform.<Id>")` next to the entry assembly, read the attribute, activate. **Core references none of the implementations**, which is what keeps it on plain `net10.0` and lets a Linux package ship without a single Windows-only binary. Project files reference the platform assemblies with `ReferenceOutputAssembly="false"` under an OS condition purely so `dotnet run` copies the right one during development.

`IAutostartProvider` is the contract that preserves the current feature:

```csharp
public interface IAutostartProvider
{
    string Kind { get; }                                    // "task", "systemd-user", "launch-agent", …
    string DisplayName { get; }
    bool RequiresElevation(AutostartOptions options);
    Task<AutostartState> QueryAsync(CancellationToken ct);
    Task<AutostartResult> InstallAsync(SupervisorCommand cmd, AutostartOptions options, CancellationToken ct);
    Task<AutostartResult> UninstallAsync(CancellationToken ct);
    Task<AutostartResult> StartAsync(CancellationToken ct);
    Task<AutostartResult> StopAsync(CancellationToken ct);
    string Explain(AutostartResult result);                 // the "error 1069 means…" knowledge, per OS
}
```

`AutostartState` keeps today's three-valued `Installed` (`true` / `false` / `null` = "this account cannot read it"), because "cannot tell" is a real answer on every one of these systems, and reporting it as "not installed" is what made people install the task over and over (`ScheduledTaskInstaller.Classify`).

---

## Phases

Each phase is a separate PR, green CI, and Windows behaviour unchanged at every step.

### Phase 0 — portable baseline, no behaviour change
- Move `Vt/*` out of `LiveClaude.Terminal` into a new `LiveClaude.Vt` (`net10.0`). It has zero WPF references today, so this alone makes the VT tests runnable on Linux.
- Retarget `LiveClaude.Tests` to `net10.0`, drop `UseWPF`, move the ConPTY tests into `LiveClaude.Tests.Platform`.
- **Done when:** `dotnet test tests/LiveClaude.Tests` passes on `ubuntu-latest`.

### Phase 1 — extract `LiveClaude.Platform.Windows` (highest risk)
- Add `LiveClaude.Abstractions` and `PlatformLoader`.
- Move `Pty/*`, `Hosting/ScheduledTaskInstaller`, `WindowsServiceInstaller`, `ServiceAccountRights`, `SupervisorDeployment`, `ConsoleBridge`, the ACL half of `IpcServer.CreatePipe`, and the Win32 half of `ProcessHelper` into `LiveClaude.Platform.Windows`. Retarget `LiveClaude.Core` to `net10.0`.
- `ClaudeArgs.ToCommandLine`/`Quote` become the Windows implementation of `IProcessLauncher`; `PtyOptions` stays argv-based (it already is), and the **command preview in the session editor** gets a per-OS formatter rather than always quoting Win32-style.
- **Done when:** Windows is bit-for-bit the same — task installs, service installs, elevation prompts, terminal attaches, `install.log` records the same lines. No new tests beyond moving the existing ones; this phase is verified by running it.

### Phase 2 — `LiveClaude.Platform.Posix`: the PTY and the socket
- **PTY:** `posix_openpt(O_RDWR|O_NOCTTY)` → `grantpt` → `unlockpt` → `ptsname_r`, then **`posix_spawn`** with a `file_actions` list that opens the slave and `dup2`s it onto fds 0/1/2, plus `POSIX_SPAWN_SETSID`. **Do not use `fork`/`forkpty`** — forking a multi-threaded .NET process and running managed code before `exec` deadlocks on runtime locks. This is the single biggest trap in the whole port.
- **Reaping:** `posix_spawn` children are not known to `System.Diagnostics.Process`, so a dedicated reaper thread calls `waitpid(pid, WNOHANG)` and completes the `Exited` task. Without it every stopped server becomes a zombie.
- **Resize:** `ioctl(master, TIOCSWINSZ, &winsize)`.
- **Ctrl+C:** writing `\x03` to the master reaches the foreground process group *because* of `SETSID` plus the slave being the controlling terminal. Cover it with a test — the graceful stop is what keeps [dead bridge environments](https://github.com/anthropics/claude-code/issues/50884) from piling up, and a hard kill is exactly what creates them.
- **IPC:** an explicit `UnixDomainSocketEndPoint`, not `NamedPipeServerStream`. .NET does map named pipes onto a socket at `/tmp/CoreFxPipe_<name>` on Unix, but `NamedPipeServerStreamAcl.Create` throws `PlatformNotSupportedException` and `/tmp` is world-writable — any local user could then drive the supervisor. Put the socket in `$XDG_RUNTIME_DIR/liveclaude/` (macOS: under Application Support) with the **directory** at `0700`. The JSON-line protocol above the stream does not change.
- `HasOwnConsole` returns false on POSIX and the "windowless executable" constraint disappears — `LiveClaude.Service` can be a plain `Exe` there.
- **Done when:** `LiveClaude.Service --supervise` on Linux and macOS starts a configured session, captures its output, stops it with Ctrl+C, restarts it with backoff, and a second instance refuses to start.

### Phase 3 — autostart on Linux and macOS
- **Linux, user scope (default, mirrors the scheduled task):** unit at `~/.config/systemd/user/liveclaude.service`, `Restart=always`, `RestartSec=5`, `WantedBy=default.target`, installed with `systemctl --user enable --now`. Starting before sign-in needs `loginctl enable-linger $USER` — the exact counterpart of "Windows only lets an administrator register a boot trigger", and it must be surfaced in the UI the same way, including the graceful fallback when the user declines.
- **Linux, system scope:** `/etc/systemd/system/liveclaude.service` with `User=`, elevated through `pkexec`. Warn in the UI that a system unit does not see the user's D-Bus/keyring session — the same trap as LocalSystem not finding the Claude credentials.
- **macOS, user scope:** `~/Library/LaunchAgents/com.leandrocannizzaro.liveclaude.plist` with `RunAtLoad` and `KeepAlive`, loaded with `launchctl bootstrap gui/$UID`, state read from `launchctl print`.
- **macOS, system scope:** `/Library/LaunchDaemons/…` with `UserName`, elevated via `osascript`.
- **CLI:** generalise the verbs to `install-autostart --scope user|system`, `uninstall-autostart`, `status`, keeping `install-task` and `install-service` as Windows aliases so existing docs and scripts keep working.
- Each provider's `Explain()` carries its own failure knowledge, the way `WindowsServiceInstaller.Explain` decodes 1069/1057/1073 today: missing `enable-linger`, `Failed to connect to bus` under a system unit, `Bootstrap failed: 5` from launchctl.
- **Done when:** on each OS, installing from the UI survives a reboot and the dashboard reports the same state the OS reports.

### Phase 4 — Avalonia management UI
- Port `LiveClaude.App` to Avalonia 11: `IValueConverter` namespace, style selectors instead of WPF triggers, `IStorageProvider` instead of `OpenFileDialog`, Avalonia `DispatcherTimer`.
- Port `TerminalView` from `FrameworkElement.OnRender` to Avalonia `Control.Render`. Draw with **`GlyphRun`**, not per-cell `FormattedText` — the cell grid is the hot path, and this is where the port can quietly become slow. Keyboard translation moves from `System.Windows.Input.Key` to `Avalonia.Input.Key`.
- macOS specifics: menu-bar integration, and Claude Code keeps its OAuth token in the **Keychain** rather than `~/.claude/.credentials.json`, so `IClaudeDiscovery` needs a Keychain-backed credential reader or the Environments tab silently reports "not signed in".
- ClickOnce stays Windows-only; `ISupervisorDeployment` is a no-op elsewhere, which also makes `SupervisorLauncher`'s runtimeconfig dance Windows-only.
- **Done when:** every tab works on all three OSes, including attaching to a running instance and typing into it.

### Phase 5 — packaging and CI
- CI matrix `windows-latest` / `ubuntu-latest` / `macos-latest`; the full suite on each, platform tests skipped off-OS.
- Windows: zip, self-contained zip, winget, ClickOnce (unchanged).
- Linux: `linux-x64` and `linux-arm64` self-contained tar.gz, plus `.deb` and `.rpm` that install under `/opt/liveclaude` with a `.desktop` entry.
- macOS: `osx-x64` and `osx-arm64` `.app` bundle with `Info.plist` and `.icns`, shipped in a `.dmg`.
- **Not in scope here:** Developer ID signing and notarisation on macOS, and a cross-platform auto-updater. Both deserve their own issue; unsigned builds need the Gatekeeper right-click dance and that should be documented, not hidden.

### Phase 6 — documentation
- README: per-OS install and hosting sections; the task/service table becomes a task/service/systemd/launchd table.
- CONTRIBUTING: replace "Windows first / no native dependencies beyond Win32" with the platform-assembly rule — *new platform code goes in a platform assembly, `Core` stays clean*.
- Keep #1 as the build log and add a comment per phase, since that is where the non-obvious decisions are recorded.

---

## Decisions to settle before coding

1. **The data root on POSIX is per-user, not machine-wide.** `%ProgramData%` today is shared, so a service running under another account still reads one config. XDG and `~/Library` have no real equivalent, and a system-wide `/var/lib/liveclaude` would not be readable by the user's app. Default to per-user and let the system-scope daemon opt into `/var/lib/liveclaude` through a `LIVECLAUDE_ROOT` environment variable that `IPathLayout` honours on every OS.
2. **One supervisor per machine, or per user?** Today the named pipe is machine-global and a second supervisor stops itself (`SupervisorWorker.AnotherSupervisorIsRunningAsync`). With a per-user socket that guard becomes per-user, which is arguably more correct on a multi-user Linux box. Pick it deliberately and say so in the log message.
3. **`--continue` and the 4-hour reattach window** are CLI behaviour, not OS behaviour: unchanged everywhere.

## Acceptance criteria

- `dotnet build` and `dotnet test` are green on Windows, Linux and macOS.
- `LiveClaude.Core` targets `net10.0`, references no platform assembly, and contains no OS conditionals.
- On each OS: create a session in the UI → install autostart → reboot → the server is back at claude.ai/code, and the embedded terminal can attach to it and type into it.
- Deleting `LiveClaude.Platform.<OS>.dll` from a published folder makes the app fail with one clear message naming the missing assembly — proof the seam is real.
- Windows loses nothing: task, service, UAC flows, ClickOnce, winget, environment tracking and the dead-environment cleanup all behave as they do in v1.0.15.
