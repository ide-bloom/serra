# Search

`serra search <app>` finds the strongest configuration of mitigations under which the workload still behaves like its baseline. The implementation is `Serra.Search.SearchEngine`; its unit tests drive it with synthetic compatibility predicates.

## 1. Planning

`SearchPlanner` sorts every catalog entry into one of three groups:

- **Excluded:** not named in `--include`, named in `--exclude`, or a sub-option of an excluded mitigation.
- **Not applicable**, with the reason recorded:
  - the build is older than `minBuild`;
  - the image bitness is not supported (DEP and SEHOP are 32-bit only; high-entropy ASLR is 64-bit only);
  - the CPU or Windows does not provide user-mode shadow stacks;
  - the mitigation needs a per-image trial and the terminal is not elevated;
  - this build rejected the creation attribute in a probe. Probes create the target suspended with just that attribute and terminate it before any of its code runs.
- **Candidates:** everything else. Each candidate is tried as a creation attribute when one exists, otherwise as a per-image setting. `--trial-mode image` makes everything a per-image setting.

Audit candidates are the candidates whose audit mode has a Security-Mitigations audit event. They also need a usable mechanism: the creation audit attribute (shadow stacks, works unelevated) or the cmdlet audit option (needs elevation).

## 2. Audit prediction

One run enforces nothing and audits all audit candidates. Every audit event (for example event 1, "would have blocked generating dynamic code") flags its mitigation. Flagged mitigations are held out of the starting configuration and recorded as evidence.

## 3. Starting configuration

All remaining candidates are included, except sub-options whose parent was flagged and the weaker side of each declared conflict. Microsoft documents the ROP checks (StackPivot, CallerCheck, SimExec) as incompatible with ACG; ACG has the higher weight and is kept.

## 4. Delta debugging

While the current configuration fails, `DeltaDebugger.MinimizeAsync` (Zeller's ddmin) finds a 1-minimal failing subset: one that fails, while removing any single member makes it pass. Every subset tested is closed under its requirements, so strict CFG is never tested without CFG.

- **A one-element subset** is an incompatibility: that mitigation is excluded.
- **A larger subset** is an interaction: only its lowest-weight member is excluded, and the evidence names its partners.
- Mitigations that required the excluded one are dropped with "dependency" evidence.

Then the loop repeats until the configuration passes.

## 5. Minimization

Every exclusion, strongest first, is re-added to the passing configuration on its own: audit-flagged mitigations, ddmin exclusions, conflict losers and dropped sub-options whose requirements are present. If the result passes, the mitigation is enabled; this catches audit false positives and over-exclusion.

Two cases get extra handling:

- **Conflicts.** If the mitigation conflicts with enabled ones that weigh less in total (with their dependents), the re-add swaps them out. For example, audit prediction holds ACG out, so the weaker ROP check that conflicts with it is enabled first; minimization then tries ACG in its place.
- **Failed re-adds.** When a re-add fails, ddmin runs on that configuration to find out whether the failure is an interaction. If the minimal failing subset contains other mitigations that weigh less than the one being re-added, those are excluded instead (with `interaction` evidence) and the reduced configuration is tested. This repeats until it passes or the partners would weigh as much as the mitigation itself.

  On Windows 11 23H2 this finds an interaction Microsoft does not document: with the per-image payload restrictions applied (EAF, EAF+ and IAF were in the failing configuration), enforced ACG logs Security-Mitigations event 2 even though the workload still runs. ACG is kept, and the lower-weight payload restrictions that ddmin isolates are excluded.

Otherwise the failure is recorded as further evidence, and the mitigation stays incompatible.

## Flake control

`ConfigurationEvaluator` runs a configuration until a decision is reached, and caches every verdict, so ddmin and minimization never pay twice for the same configuration.

- An **enforcement event** for a mitigation under test makes the configuration incompatible immediately.
- Otherwise, after each run, a one-sided Fisher exact test compares the configuration's failures against the baseline's (`FlakeStatistics.FisherOneSided`). A p-value below 0.05 means incompatible.
- A configuration is compatible once it has `--runs-per-config` passes and its failures are not significant.
- Reaching the run cap (2 × runs-per-config + 1) without a decision is treated as incompatible, which is the conservative choice.

Against a clean baseline of five runs, a deterministic failure is decided after two runs (p = 1/21).

## Budget

The time budget is checked before every run. When it runs out, the search reports the best proven configuration so far: the highest-scoring configuration that received a full compatible verdict. Mitigations that were neither proven compatible nor proven incompatible are listed as untested.

## Evidence chain

Each mitigation's outcome lists its evidence in order. The kinds are `audit-event`, `failed-trial` (minimal failing configuration, the verdict's reason and the last trial id), `interaction`, `dependency`, `conflict`, `minimization`, `not-applicable` and `excluded`. Every configuration tried is in `search.json` under `verdicts`, and every run (exit code, process tree, events, crash signals, step results, checkpoints, oracle violations) is under `runs`.

## Hardening score

The score is the sum of enabled weights divided by the sum of weights of every mitigation possible on this build, for this image's bitness and for this CPU. Mitigations that only lack elevation still count toward the maximum, so an unelevated search cannot look stronger than it is. The report breaks the score down by mitigation, with each weight's rationale.
