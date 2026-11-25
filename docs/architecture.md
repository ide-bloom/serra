# Architecture

Serra is a .NET 10 / C# 14 solution with two front ends that share one engine.

```
src/
  Serra.Core/          catalog (data-driven), workload model + YAML, run results, oracles, scoring,
                       flake statistics, perceptual hash, report builder, workspace
  Serra.Launch/        trial launcher: CreateProcessW with mitigation attributes, job objects,
                       completion-port process tracking, timeouts, exit capture, attribute probes
  Serra.Observe/       Security-Mitigations event-log reader (wevtapi), event-to-mitigation mapping,
                       WER and Application Error crash signals
  Serra.Observe.Etw/   live ETW session (TraceEvent) for the desktop app and the elevated tests
  Serra.Workload/      trial executor, console driver, GUI driver client, recorders, SerraSession
  Serra.Workload.Uia/  serra-uia.exe: UI Automation (FlaUI) replay and recording host
  Serra.Search/        audit prediction, ddmin, flake-controlled evaluation, minimization, planner
  Serra.Policy/        Exploit Protection XML, journal, IFEO snapshots, cmdlets, apply/rollback,
                       per-image trial scopes, fleet merge
  Serra.Cli/           serra.exe (System.CommandLine, Native AOT)
  Serra.App/           WPF desktop app (Fluent theme)
testapps/              C++ programs with known incompatibilities, their workloads and expectations
tests/Serra.Tests/             platform-independent unit tests
tests/Serra.IntegrationTests/  real Windows tests (elevated ones skip when not elevated)
```

## Dependencies between projects

```mermaid
flowchart TD
    Core[Serra.Core]
    Launch[Serra.Launch] --> Core
    Observe[Serra.Observe] --> Core
    Etw[Serra.Observe.Etw] --> Observe
    Search[Serra.Search] --> Core
    Policy[Serra.Policy] --> Core
    Workload[Serra.Workload] --> Launch & Observe & Search & Policy
    Uia[serra-uia] --> Core
    Cli[serra.exe] --> Workload
    App[Serra.App] --> Workload & Etw
    Workload -. process .-> Uia
```

`Serra.Core`, `Serra.Search` and `Serra.Policy` target plain `net10.0`, so the algorithmic parts (search, statistics, scoring, XML, journal, YAML) build and test on any OS. Everything that calls Windows targets `net10.0-windows`.

## Native AOT

`serra.exe` is published with Native AOT, which shapes three decisions:

- **JSON** uses source-generated `JsonSerializerContext`s, and **YAML** uses YamlDotNet's representation model rather than its reflection serializer.
- **Native interop** uses source-generated `LibraryImport` declarations: process creation, job objects, completion ports, process queries and the event-log API.
- **Two libraries are kept out of the AOT binary.** FlaUI depends on built-in COM interop, so GUI recording and replay run in `serra-uia.exe`, which attaches to the trial process by PID and returns JSON. TraceEvent is not AOT-compatible, so the CLI reads Security-Mitigations events from the event log, which also works unelevated. The desktop app (JIT-compiled) adds a live ETW feed through `Serra.Observe.Etw`.
- **Cmdlets run out of process.** The ProcessMitigations module ships with Windows PowerShell 5.1, so Serra calls `Set-ProcessMitigation` and `Get-ProcessMitigation` through `powershell.exe -EncodedCommand`. It validates every value placed in the script first, and does not host System.Management.Automation in-process.

## A trial, end to end

1. `WorkloadTrialExecutor` splits the requested mitigations into creation-attribute mitigations and per-image mitigations (from the plan).
2. Per-image mitigations go through `ImageTrialScope`: snapshot, journal entry, then `Set-ProcessMitigation -Name <image> -Enable ...`.
3. `CreationAttributes.Compose` turns the creation-attribute mitigations into the two policy words, the two audit words and the child-process flags. When options share a field, the most specific one wins (strict CFG over CFG, strict shadow stacks over compatible mode).
4. `TrialLauncher` creates the process suspended with those attributes, assigns it to a job object with kill-on-close and a completion port, and resumes it. Console workloads are started detached from any console, with only their three pipe handles inheritable. A hidden console would make the program spawn its own `conhost.exe`, which child-process and Win32k policies block, and the harness would cause false incompatibilities.
5. The console driver feeds stdin and checks exit code, output patterns and output files. The GUI driver runs the steps in `serra-uia`.
6. `TrialObserver` reads Security-Mitigations events (both channels) and WER and Application Error events for the job's process ids, within the trial's time window and matching the image names. Events reach the log about a second after the process exits, so it waits 1.5 seconds first; if the run looks anomalous or audits mitigations and no event is there yet, it keeps polling for up to 3 more seconds.
7. `OracleEvaluator` compares the run with the baseline oracle.
8. The per-image scope restores the snapshot and completes the journal entry.

## Front ends

`SerraSession` (in Serra.Workload) is the shared API: baseline, plan, search, proven configurations and journal recovery. The CLI and the desktop app are thin layers over it, so both behave identically.
