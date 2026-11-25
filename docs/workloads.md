# Writing workloads

A workload is a YAML file in `workloads/<app>.yaml` inside a Serra workspace. It says what to launch, what to do with it, and how to tell whether it behaved like the unmitigated baseline. `serra record` writes one for you; `serra edit` opens it.

Paths are resolved against the workload file's folder. Environment variables (`%NAME%`) are expanded in the executable path, the working directory and the arguments.

## Common fields

```yaml
name: myapp                 # letters, digits, '-', '_' and '.'
kind: console               # or gui
target:
  executable: C:\Apps\myapp.exe
  arguments: ["--flag", "value with spaces"]
  workingDirectory: C:\Apps  # default: the executable's folder
  environment: {MYAPP_MODE: test}
timeoutSeconds: 60          # per run; the whole process tree is killed after this
oracles:
  exitCode: true            # exit code must match the baseline
  noCrash: true             # no failure exit status, WER report or Application Error event
  noEnforcementEvents: true # no Security-Mitigations enforcement event for a mitigation under test
  checkpoints: true         # checkpoint values must match the baseline
  screenshotTolerance: 10   # optional: max Hamming distance of 64-bit perceptual hashes
```

## Console workloads

```yaml
console:
  stdin: "first line\nsecond line\n"   # written to stdin, then stdin is closed
  expect:
    exitCode: 0                        # the run only completes with this exit code
    stdout: ['^ready$', 'processed \d+ items']   # regular expressions, each must match
    stderr: []
    files:
    - {path: out.txt, sha256: 9f86d0...}  # fixed expected hash
    - {path: log.txt}                     # hash compared against the baseline
```

Output is normalized to `\n` line endings before matching, and patterns use multiline mode, so `^` and `$` match at line boundaries. `serra record` turns the first five stable output lines into anchored patterns. It skips lines that look like timestamps, durations, GUIDs or addresses.

## GUI workloads

Steps run in order through UI Automation; the first failing step ends the run. Elements are found by any combination of `automationId`, `name`, `className` and `controlType`, and all given properties must match. Win32 controls expose their control id as the automation id.

| Step | Arguments | Meaning |
|---|---|---|
| `launch` | none | Marks the start; the application is already launched by the trial. |
| `waitWindow` | `title` (substring, optional), `timeout` | Waits for a top-level window. |
| `invoke` | selector | Invoke pattern (buttons, menu items), or a click if the element has none. |
| `setValue` | selector, `value` | Value pattern. |
| `select` | selector, `item` | Selects a list or combo box item by name. |
| `keys` | `text` and/or `press: [CONTROL, S]` | Types text, or presses keys together (virtual key names). |
| `wait` | `seconds` | Fixed delay. |
| `expectElement` | selector, `timeout` | The element must exist. |
| `expectValue` | selector, `value` (optional) | Value pattern value, or the element name. Without `value`, the baseline sets the expected value. |
| `expectTitle` | `title` (optional) | Main window title. |
| `expectFile` | `path`, `sha256` (optional) | A file the application wrote. |
| `screenshot` | `name` | Captures the main window's perceptual hash; compared when `screenshotTolerance` is set. |
| `close` | none | Closes the application's windows. Without it, Serra ends the process tree after the last step. |

Recording (`serra record` on a windowed program, or the desktop app's Record view) produces steps from UI Automation events: invocations, selections and value changes. Consecutive keystrokes into one field are combined into a single `setValue`. Add checkpoints while recording: the focused element's value, the window title or a screenshot.

## Checkpoints and oracles

A checkpoint without a fixed expectation gets its value from the baseline: the majority value across baseline runs. Baseline runs that disagree with the majority count toward the flake rate, which the search uses to tell flakiness from real incompatibility. Keep checkpoints deterministic, and avoid values that contain times, counters or random identifiers.

## What makes a good workload

- Exercise the features users depend on, especially anything that loads plug-ins, generates code, starts other programs or renders untrusted content.
- Keep it short enough to run many times: a search runs it dozens of times.
- Make it deterministic: fixed input files, no network dependence, no timing-sensitive checks.
- A workload only proves what it exercises. Mitigations Serra enables for a workload that never opens the print dialog say nothing about printing.
