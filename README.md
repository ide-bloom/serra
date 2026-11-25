# Serra

**Serra finds the strongest set of Windows exploit protections each application can run with, proves the result by replaying a real workload, and exports a deployable Exploit Protection policy.**

[![CI](https://github.com/ide-bloom/serra/actions/workflows/ci.yml/badge.svg)](https://github.com/ide-bloom/serra/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/ide-bloom/serra?include_prereleases)](https://github.com/ide-bloom/serra/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

![Serra searching for an application's strongest compatible configuration](docs/media/demo.gif)

*The demo recording is a placeholder until the first release; [docs/media/README.md](docs/media/README.md) describes how to record it.*

> About the name: Richard Serra works in massive weathering steel, hardened to stand up to anything. Serra hardens each application as far as it can take.

## Why Serra exists

Windows ships per-application exploit protections that most software never turns on: Arbitrary Code Guard, Code Integrity Guard, strict Control Flow Guard, hardware-enforced stack protection, child process blocking, Win32k system call blocking, image load restrictions, extension point disabling, heap and handle validation, export and import address filtering, and more. Microsoft's Exploit Protection table lists 21 of them. Most are off by default because some applications break under them.

Microsoft's guidance for turning them on is manual: evaluate in audit mode, test on a group of devices, find what breaks, remove it, and repeat. Product security teams used to do this by hand for every release.

- [Exploit protection overview](https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection)
- [Evaluate exploit protection](https://learn.microsoft.com/en-us/defender-endpoint/evaluate-exploit-protection)
- [Enable exploit protection](https://learn.microsoft.com/en-us/defender-endpoint/enable-exploit-protection)
- [Customize exploit protection](https://learn.microsoft.com/en-us/defender-endpoint/customize-exploit-protection)
- [Exploit protection reference](https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection-reference)

**A short history.** These mitigations started life in EMET, the Enhanced Mitigation Experience Toolkit, a separate download that applied them to chosen applications. With the Windows 10 Fall Creators Update (version 1709), Microsoft built EMET's mitigations into Windows as Exploit Protection, part of [Windows Defender Exploit Guard](https://www.microsoft.com/en-us/security/blog/2017/10/23/windows-defender-exploit-guard-reduce-the-attack-surface-against-next-generation-malware/). EMET reached end of support on July 31, 2018 ([Microsoft Learn](https://learn.microsoft.com/en-us/defender-endpoint/exploit-protection)). The protections now ship with every copy of Windows, but choosing them is still left to people.

Serra automates that choice. You record a representative workload once. Serra then searches for the strongest combination of mitigations under which the workload behaves identically. Trials apply mitigations only to the processes Serra launches, so the machine does not change until you approve the result. The output is Microsoft's standard Exploit Protection XML, deployable through PowerShell, Intune or Group Policy, plus a report of the evidence behind every setting.

## How it works

```mermaid
flowchart LR
    R[record<br/>workload YAML] --> B[baseline<br/>N unmitigated runs:<br/>oracle + flake rate]
    B --> P[plan<br/>catalog, build, bitness,<br/>hardware, elevation,<br/>attribute probe]
    P --> A[audit prediction<br/>one run, audit mode]
    A --> F{full candidate set<br/>passes?}
    F -- no --> D[ddmin<br/>minimal failing subset<br/>→ exclude]
    D --> F
    F -- yes --> M[minimize<br/>re-add each exclusion]
    M --> O[report + search.json<br/>evidence chain, score]
    O --> X[export<br/>Exploit Protection XML]
    X --> AP[apply<br/>journal + backup]
    AP --> RB[rollback<br/>exact restore]
    O --> FM[fleet merge<br/>intersect machines]
```

1. **Record** a workload: UI Automation steps for windowed programs, or arguments, stdin and expected output for console programs.
2. **Baseline:** run it unmitigated several times. The majority result becomes the oracle, and the failure count becomes the flake rate.
3. **Plan:** keep the catalog mitigations that are possible here (build, image bitness, CPU shadow stack support, elevation). Then probe each creation attribute against the real image without running it.
4. **Audit prediction:** one run with every audit-capable mitigation in audit mode. Mitigations reported by audit events are held out of the starting set.
5. **Search:** start from everything that remains. While the configuration fails, delta debugging (ddmin) isolates a minimal failing subset and removes it; for an interaction, only the lowest-weight member goes. Then every exclusion is re-tried on its own to undo over-exclusion.
6. **Flake control:** a configuration is compatible only after it passes `--runs-per-config` times, and its failures, if any, must not be significantly more frequent than the baseline's (one-sided Fisher exact test). An enforcement event for a mitigation under test is proof on its own.
7. **Report, export, apply, rollback, fleet merge.**

Details: [architecture](docs/architecture.md), [search](docs/search.md), [policy](docs/policy.md), [journal](docs/journal.md).

## Install

Download a release zip from [Releases](https://github.com/ide-bloom/serra/releases):

- `serra-cli-<version>-<win-x64|win-arm64>.zip`: `serra.exe` (Native AOT) and `serra-uia.exe` (the UI Automation host for GUI workloads).
- `serra-app-<version>-<win-x64|win-arm64>.zip`: the desktop app (`Serra.App.exe`) and `serra-uia.exe`.

Each release has `SHA256SUMS` and GitHub build provenance attestations (`gh attestation verify <zip> --repo ide-bloom/serra`).

Requirements: Windows 11 (x64 or Arm64). Searches work in a normal terminal. Per-image mitigations, most audit prediction, `apply` and `rollback` need an elevated terminal.

To build from source you need the .NET 10 SDK. The C++ test applications also need Visual Studio Build Tools ("Desktop development with C++") and CMake.

```powershell
dotnet build Serra.slnx -c Release
dotnet publish src/Serra.Cli -c Release -r win-x64 -o publish/cli   # Native AOT CLI
```

## Quick start

```powershell
mkdir C:\serra-work; cd C:\serra-work
serra doctor                                   # what this machine supports
serra record C:\Tools\mytool.exe --arg data.txt --output-file result.txt
serra search mytool --budget 20                # finds the strongest compatible configuration
serra report mytool                            # runs\mytool\report.html and report.json
serra export --out policy.xml                  # Exploit Protection XML for every searched app
serra apply policy.xml                         # elevated: apply with journal and backup
serra rollback                                 # elevated: restore exactly what was there
```

## CLI reference

Global options: `--workspace <dir>` (default: `SERRA_WORKSPACE`, then the current directory), `--catalog <file>`, `--verbose`.

| Command | What it does |
|---|---|
| `serra catalog [--markdown] [--json]` | Lists the mitigations Serra knows on this build: id, how a trial applies it (creation attribute or temporary per-image setting), audit support, weight and minimum build. `--verbose` adds the documentation link. |
| `serra record <exe> [--name <app>] [--arg <a>]... [--stdin <file>] [--output-file <path>]... [--cwd <dir>] [--timeout <s>] [--gui] [--baseline-runs N]` | Launches the program and records a workload. Console programs run once, and their exit code and first output lines become expectations. Windowed programs are recorded from UI Automation events; type `c`, `t` or `s` and Enter to add a checkpoint, and `q` to finish. Then captures a baseline. |
| `serra edit <app>` | Opens `workloads/<app>.yaml` in `VISUAL`, `EDITOR` or Notepad, then validates it. |
| `serra baseline <app> [--runs N]` | Runs the workload unmitigated N times (default 5) to establish the oracle and the flake rate. |
| `serra search <app> [--budget <minutes>] [--runs-per-config N] [--include <ids>] [--exclude <ids>] [--trial-mode auto\|image] [--no-audit]` | Finds the strongest compatible configuration. Defaults: 30 minutes, 3 runs. `--trial-mode image` applies every mitigation as a per-image setting, which also covers child processes of the same image (needs elevation). Writes `runs/<app>/search.json` and the report. |
| `serra report <app>` | Rebuilds `runs/<app>/report.html` and `report.json` from the last search. |
| `serra export [--apps <list>] --out policy.xml` | Writes Exploit Protection XML for the proven configurations. |
| `serra apply policy.xml` | Elevated. Backs up the current settings of every image in the policy (exported XML plus raw Image File Execution Options values), journals the operation, and imports the policy with `Set-ProcessMitigation -PolicyFilePath`. |
| `serra rollback [--id <journal id>]` | Elevated. Restores the backed-up per-image settings exactly. |
| `serra fleet merge <search.json>... [--out merged.json] [--policy policy.xml]` | Merges results from several machines. It keeps only what every machine proved compatible and lists which machine held back each setting. |
| `serra doctor` | Checks the Windows build, elevation, shadow stack support, the ProcessMitigations module, Security-Mitigations event access, the UI Automation host, creation-attribute support and the journal. |

Every command replays unfinished journal entries at start (see [Safety](#safety)).

## Desktop app

`Serra.App.exe` is a WPF app with the Windows 11 Fluent theme (it follows the system light or dark setting, or you can choose one in Settings). Its views:

- **Applications:** score, status and last search.
- **Record:** the workload recorder with a live step list.
- **Search:** live progress (configurations tried, current subset, elapsed and remaining budget). When the app runs elevated, it also shows a live Security-Mitigations event feed.
- **Results:** per-mitigation status and evidence chain.
- **Policy:** export, apply and rollback.
- **Fleet merge.**
- **Settings.**

## The mitigation catalog

The catalog is data: [`catalog/mitigations.json`](catalog/mitigations.json), rendered in [docs/catalog.md](docs/catalog.md). It has 29 entries: Microsoft's 21-row table split into individually testable options, plus hardware-enforced stack protection and its strict mode. Only mitigations that Exploit Protection XML can deploy are included. FSCTL system call blocking is left out because `Set-ProcessMitigation -PolicyFilePath` ignores it and `Get-ProcessMitigation` does not export it. Each entry records:

- the Exploit Protection XML element and attribute, and the cmdlet option;
- the process-creation attribute bits, verified against Windows SDK `winbase.h`, or none when only a per-image setting exists;
- audit support and the Security-Mitigations event IDs for audit and enforcement;
- requirements and conflicts, the minimum build, applicable bitness and hardware;
- a security weight with a written rationale, Microsoft's compatibility notes, and source URLs.

A unit test fails if any entry lacks a source or the catalog is inconsistent.

## Writing workloads

A workload only proves what it exercises, so make it representative: open documents, use the features people use, and include the plug-ins they load. See [docs/workloads.md](docs/workloads.md). A minimal console workload:

```yaml
name: mytool
kind: console
target:
  executable: C:\Tools\mytool.exe
  arguments: ["--input", "data.txt"]
timeoutSeconds: 60
console:
  expect:
    exitCode: 0
    stdout: ['^done$']
    files:
    - {path: result.txt}        # hash compared against the baseline
```

A GUI workload:

```yaml
name: editor
kind: gui
target:
  executable: C:\Apps\editor.exe
steps:
- waitWindow: {title: "Editor"}
- setValue: {automationId: "text", value: "hello"}
- invoke: {name: "Save", controlType: "Button"}
- expectValue: {automationId: "status"}     # value established by the baseline
- screenshot: {name: "main"}
- close: {}
oracles:
  screenshotTolerance: 10
```

## Safety

- **Creation attributes change nothing on the machine.** For mitigations that have one, a trial launches the workload with `PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY` (both policy words), `PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY` or the audit-policy attribute, inside a job object that is killed when the trial ends.
- **Per-image settings are temporary and journaled.** Some mitigations exist only as per-image settings (payload restrictions, image dependency integrity), and most audit modes are per-image too. For those, Serra snapshots the image's whole key under Image File Execution Options and journals the snapshot in `%ProgramData%\Serra\journal` before changing anything. It then applies the setting with `Set-ProcessMitigation` and restores the snapshot right after the trial.
- **Crash-safe.** Journal records are written to a temporary file, flushed to disk and renamed into place. Every start of `serra` or the app replays unfinished entries, so a trial interrupted by a crash, kill or power loss never leaves settings behind. See [docs/journal.md](docs/journal.md).
- **Apply and rollback are exact.** `apply` backs up the exported XML and the raw registry values of every affected image, and `rollback` restores the raw values.
- Serra never writes system-wide (`SystemConfig`) settings.

## Limitations

- **Services and system processes are out of scope.** Serra launches the processes it tests; it does not test services, drivers or processes Windows starts.
- **A workload only proves what it exercises.** A code path the workload never runs (a rarely used plug-in, a print dialog, an update check) can still break under the exported policy. Use representative workloads and pilot rings, as Microsoft recommends.
- **Creation-attribute trials cover the launched process only.** Windows does not pass most creation-time mitigations to child processes. For multi-process applications, use `--trial-mode image` (elevated), which applies settings per image the way the exported policy will.
- **Elevation.** Unelevated, mitigations that exist only as per-image settings are reported as not applicable, and audit prediction is limited to hardware stack protection. Those mitigations still count toward the maximum score.
- Policies key settings on the image file name, as Exploit Protection does, so every program with that file name gets them.
- Audit modes without a Security-Mitigations event (fonts, Prefer System32, SEHOP) cannot predict anything; the search tests those mitigations directly.

## FAQ

**Does a search change my machine?** Not in the default trial mode when unelevated: every trial uses creation attributes. Elevated searches use temporary, journaled per-image settings only for mitigations that need them.

**Why did a mitigation come out incompatible?** Open the report. Every exclusion has an evidence chain: the failing trial, the oracle that broke (exit code, crash, checkpoint, screenshot) and any enforcement event.

**My workload is flaky.** Raise `--runs` on the baseline so the flake rate is measured well; the search's statistical test accounts for it. Remove sources of nondeterminism from checkpoints, for example timestamps in output.

**Can I deploy the result with Intune or Group Policy?** Yes. The export is the standard Exploit Protection XML. Intune: Endpoint security > Attack surface reduction > Exploit Protection. Group Policy: "Use a common set of exploit protection settings".

**Why is there a separate `serra-uia.exe`?** UI Automation is a COM API, and FlaUI uses .NET's built-in COM interop, which Native AOT does not support. GUI recording and replay therefore run in a small JIT-compiled host.

## Roadmap

- Recording and replay of multi-window and modal-dialog workflows with richer selectors.
- Path-specific policies for images whose file names collide.
- A pilot mode that applies an exported policy in audit mode on a fleet and imports the resulting events.
- Signed release binaries.

## Contributing, security, license

- [CONTRIBUTING.md](CONTRIBUTING.md): building, testing and catalog changes.
- [SECURITY.md](SECURITY.md): reporting vulnerabilities privately.
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)
- [MIT License](LICENSE); third-party components are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
