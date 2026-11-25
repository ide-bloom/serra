# Serra — Full Build Prompt

Build **Serra**, an open-source Windows tool that finds the strongest set of exploit protections each application can run with, proves the result by replaying real workloads, and exports a deployable policy, as a complete, production-quality GitHub repository in a single run. Do not stop at a scaffold, an outline, or a partial implementation. Every feature in this document must be implemented, compile cleanly, be covered by tests, and be documented accurately. When a mitigation, PowerShell cmdlet, event, or process-creation attribute detail is uncertain, check the official Microsoft documentation for Exploit Protection, `Set-ProcessMitigation`/`Get-ProcessMitigation`, the Security-Mitigations event provider, and `UpdateProcThreadAttribute` before writing code, and choose the approach that actually works on current Windows 11 (24H2, 25H2, 26H1). Use the latest stable versions of every dependency at build time.

The repository lives at `github.com/ide-bloom/serra`.

About the name: Richard Serra works in massive weathering steel, hardened to stand up to anything; Serra hardens each application as far as it can take.

---

## 0. Build environment

- Build this on Windows 11 (x64) with the .NET 10 SDK, Visual Studio Build Tools ("Desktop development with C++" workload, used only for the C++ test applications), CMake, and Git. Run from an elevated terminal for the integration tests.
- Add `bin/`, `obj/`, `publish/`, `artifacts/`, `build/`, `out/` and `runs/` to `.gitignore` before the first build. Never commit build output or run data.
- If you are running in a non-Windows or storage-limited environment instead: pass `--artifacts-path /tmp/serra-artifacts` to every `dotnet` command so output never lands in the working tree. Set `EnableWindowsTargeting=true` so the Windows-targeted projects restore and compile. Run the platform-independent tests (search algorithm, scoring, policy XML generation and parsing, workload model), and rely on the GitHub Actions Windows workflow for the real build and test run. In your final summary, list exactly which checks could not be run.

---

## 1. What Serra is and why it exists

Windows ships 21 per-application exploit protections: Arbitrary Code Guard, Code Integrity Guard, strict Control Flow Guard, hardware-enforced stack protection, child process blocking, Win32k system call blocking, image load restrictions, extension point disabling, heap and handle validation, export and import address filtering, and more. Most were left off by default for application-compatibility reasons. Microsoft's guidance for turning them on is manual: test on 10 to 50 devices to find which mitigations are incompatible, remove those, and repeat. Product security teams used to do this research by hand for each release. Nothing automates it.

Serra does. For each application, it records a representative workload once, then searches for the strongest combination of mitigations under which that workload behaves identically. Search runs apply mitigations only to the processes Serra launches, so the machine is not changed until the user approves the result. Serra exports Microsoft's standard Exploit Protection XML (deployable through PowerShell, Intune or Group Policy) with a report of the evidence behind every setting. Link Microsoft's Exploit Protection documentation (evaluate, enable, customize, reference) and the history of EMET in the README.

---

## 2. Platform and stack

- C# 14 / .NET 10. Targets: `win-x64` and `win-arm64`.
- **Binaries:**
  - `serra.exe`: CLI, System.CommandLine, Native AOT.
  - `Serra.App`: WPF desktop app with the Fluent theme.
- **Libraries:** FlaUI (UI Automation recording and replay), Microsoft.Diagnostics.Tracing.TraceEvent (Security-Mitigations events and process events), System.Management.Automation (only where a cmdlet is the documented interface), Microsoft.Extensions.Logging, xUnit, FluentAssertions.
- **Native interop:** through source-generated P/Invoke (`LibraryImport`): `CreateProcess` with `PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY` (including the second policy word for newer mitigations), job objects, and Windows Error Reporting / crash detection.

---

## 3. Architecture

```
src/
  Serra.Core/        mitigation catalog (data-driven), workload model, run results, scoring, policy model
  Serra.Launch/      trial launcher: mitigation attributes, job object, timeouts, crash and exit capture
  Serra.Observe/     Security-Mitigations ETW/event-log consumer, process tree tracking, WER/crash signals
  Serra.Workload/    recorder and replayer: UI Automation scripts, console scripts, oracles
  Serra.Search/      audit-mode prediction, delta debugging, flake control, result minimization
  Serra.Policy/      Exploit Protection XML export/import, apply with journal, rollback
  Serra.Cli/         serra.exe
  Serra.App/         WPF app
testapps/             C++ programs with known incompatibilities (Section 9)
docs/
```

**Subcommands:**

| Command | Behavior |
|---|---|
| `catalog` | List the mitigations Serra knows on this Windows build: name, how a trial applies it (creation attribute or temporary per-image setting), audit support, weight, and documentation link. |
| `record <exe> [--name <app>]` | Launch the app and record a workload: UI actions through UI Automation, or for console apps the arguments, stdin, and expected outputs. Capture a baseline. |
| `edit <app>` | Open the workload YAML. |
| `baseline <app> [--runs N]` | Run the workload unmitigated N times and establish the oracle and flake rate. |
| `search <app> [--budget <minutes>] [--runs-per-config N] [--include <list>] [--exclude <list>]` | Find the strongest compatible configuration. |
| `report <app>` | Build the HTML and JSON report. |
| `export [--apps <list>] --out policy.xml` | Write the Exploit Protection XML. |
| `apply policy.xml` / `rollback` | Apply with a journal and backup of current settings, or restore exactly. |
| `fleet merge <results...>` | Merge results from several machines into one policy, taking the intersection of what is proven safe everywhere. |
| `doctor` | Build support, privileges, event provider access. |

---

## 4. Mitigation catalog

The catalog is data (`catalog/mitigations.json`), not code. For each mitigation it records:
- Its Exploit Protection name.
- The process-creation attribute bits that apply it to a launched process, if any.
- The per-image setting used if no creation attribute exists.
- Whether an audit mode exists and which events report it.
- Dependencies and conflicts between mitigations.
- The minimum Windows build.
- A security weight with a written rationale.
- Microsoft's documented compatibility notes.

Verify every entry against current Microsoft documentation and record the source URL in the entry. A test fails if any entry lacks a source.

---

## 5. Trials without changing the machine

- **Creation attributes:** for mitigations that can be applied through process-creation attributes, Serra launches the workload's process with those attributes in a job object. Child processes inherit where Windows supports it, and the observer tracks the whole tree.
- **Per-image settings:** for mitigations only available as per-image settings, Serra applies the setting temporarily for that image through the documented interface, records it first in a crash-safe journal (`%ProgramData%\Serra\journal`), and restores it immediately after the trial. On startup, Serra replays any unfinished journal so an interrupted trial can never leave settings behind.
- **Every trial records:** exit code, crash and WER signals, mitigation events (enforce and audit), workload step results, oracle comparisons, duration, and process-tree information.

---

## 6. Workloads and oracles

- **GUI workloads:** YAML steps executed with FlaUI: launch, wait for a window, invoke, set value, select, keyboard input, expect element, expect value, expect window title, expect file, close. The recorder generates steps from UI Automation events and lets the user add checkpoints.
- **Console workloads:** command, arguments, stdin, expected exit code, expected stdout/stderr patterns, and expected output files with hashes.
- **Oracles:** the workload completes; the exit code matches the baseline; no crash or WER report; no enforcement event for the mitigations under test; checkpoints match the baseline (UI structure, values, file hashes); and optionally a perceptual-hash screenshot comparison with a tolerance.
- **Flake control:** the baseline establishes how often the unmitigated workload fails. Search treats a configuration as compatible only if it passes `runs-per-config` times, with a statistical test against the baseline flake rate.

---

## 7. Search

1. **Audit prediction:** run the workload once with every audit-capable mitigation in audit mode, collect the audit events, and mark the mitigations they show would break.
2. **Start** from the full set of remaining candidates allowed on this build, respecting dependencies and conflicts.
3. **If that configuration fails,** use delta debugging (ddmin) to isolate minimal incompatible subsets. Remove them and repeat until a passing configuration remains.
4. **Minimize** the incompatible set: try re-adding each excluded mitigation on its own, to catch interactions that delta debugging over-excluded.
5. **Record** every configuration tested, every result, and the evidence chain for each exclusion (which trial failed, which oracle broke, which event fired).
6. **Hardening score:** the sum of enabled mitigation weights against the maximum possible for this build, shown with the rationale.

A time budget is respected. When it runs out, Serra reports the best proven configuration so far and what remains untested.

---

## 8. Policy export, apply and rollback

- **Export:** write Exploit Protection XML in the exact schema the Windows cmdlets import. Validate it by round-tripping through the import and export path on the build machine during tests.
- **Apply:** back up the current settings for every affected image (exported XML plus the raw per-image values), apply the new policy, and record a journal.
- **Rollback:** restores the backup exactly.
- **Fleet merge:** intersect proven-compatible sets across machines and note which machines constrained which settings.

---

## 9. Test applications

C++ programs with known, deliberate incompatibilities:
- `ann-jit`: allocates and executes generated code. Incompatible with Arbitrary Code Guard.
- `ann-spawn`: starts a child process. Incompatible with child process blocking.
- `ann-loader`: loads an unsigned DLL from its own folder. Incompatible with Code Integrity Guard (Microsoft-signed only) and the related image restrictions.
- `ann-gui`: creates windows. Incompatible with Win32k system call blocking.
- `ann-remote`: loads a DLL from a network-style path (simulated with a local share path in CI where possible, otherwise skipped with a documented reason). Incompatible with remote image blocking.
- `ann-clean`: a console app that is compatible with everything applicable.

For each one, `search` must infer exactly the expected compatible set.

---

## 10. Desktop app

WPF with the Fluent theme, dark and light, clean and professional. Views:
- **Applications:** score, status, last search.
- **Workload recorder** with live step list.
- **Search:** live progress (configurations tried, current subset, elapsed and remaining budget).
- **Results:** per-mitigation status with the evidence chain.
- **Policy:** export, apply, rollback.
- **Fleet merge.**
- **Settings.**

---

## 11. Repository contents

- `README.md`, with these sections:
  - One-line pitch and badges (CI, release, license).
  - Demo GIF at `docs/media/demo.gif` (include a placeholder and recording instructions).
  - Why Serra exists, with the Microsoft documentation from Section 1.
  - How it works, with a Mermaid diagram.
  - Install, quick start, CLI reference.
  - The mitigation catalog.
  - Workload writing guide.
  - Safety: how trials avoid changing the machine, and the journal.
  - Limitations: services and system processes are out of scope, and a workload only proves what it exercises.
  - FAQ, roadmap, contributing, security, license.
- `docs/`: `architecture.md`, `catalog.md` (generated from the catalog), `workloads.md`, `search.md`, `policy.md`, `journal.md`.
- `CHANGELOG.md` (Keep a Changelog format), `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, issue and PR templates, `.editorconfig`, `Directory.Build.props` (nullable enabled, warnings as errors, analyzers on).
- License: MIT, with `THIRD_PARTY_NOTICES.md`.

---

## 12. Tests

**Unit tests** cover:
- Catalog validation (sources present, dependencies consistent).
- ddmin on synthetic compatibility predicates, including interactions.
- Flake statistics.
- Scoring.
- XML generation and parsing.
- Journal replay after a simulated crash.
- Workload YAML parsing.

**Integration tests** (elevated Windows runners):
- Every test app's search result matches the expected compatible set.
- Audit prediction flags the expected mitigations.
- Export → apply → rollback leaves per-image settings exactly as before (compared before and after).
- An interrupted trial is recovered by the journal on the next start.

---

## 13. CI/CD

GitHub Actions on `windows-latest` (and `windows-11-arm` for an Arm64 build and smoke test), with all actions pinned by commit SHA:
- **Every push:** `dotnet format --verify-no-changes`, build with warnings as errors, `dotnet test`, integration tests, `dotnet list package --vulnerable --include-transitive`, and CodeQL (C#, C++).
- **Tags matching `v*`:** publish the CLI (Native AOT) and the WPF app for x64 and Arm64; zip them with README, LICENSE and notices; generate `SHA256SUMS`; run `actions/attest-build-provenance`; create a GitHub Release whose notes come from the matching CHANGELOG section.
- Dependabot for NuGet and GitHub Actions.

---

## 14. Code standards

- Nullable reference types on, analyzers at a high level, warnings as errors.
- No `async void` outside UI event handlers; `CancellationToken` through every long-running operation.
- Every interaction with system settings goes through the journal.
- Doc comments on public types. Comments explain why, not what.
- Never commit secrets or literal token-shaped strings.

---

## 15. Definition of done

- `dotnet publish` produces the AOT CLI and the WPF app for x64 and Arm64.
- Every test application's search result matches expectations.
- Export, apply and rollback are exact.
- Journal recovery works.
- All tests pass and builds are clean.
- The README describes only what actually exists.

Finish with a full pass over every file: remove TODOs, dead code and placeholder text, and fix any mismatch between the documentation and the real behavior.
