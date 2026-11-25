using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Serra.Core.Catalog;
using Serra.Core.Results;

namespace Serra.Search;

/// <summary>
/// Finds the strongest configuration under which the workload still behaves like its baseline:
/// audit prediction, then delta debugging from the full candidate set, then minimization of the
/// exclusions. Every configuration tried and every exclusion's evidence chain is recorded.
/// </summary>
public sealed partial class SearchEngine
{
    private readonly MitigationCatalog _catalog;
    private readonly ITrialExecutor _executor;
    private readonly SearchOptions _options;
    private readonly ILogger _logger;
    private readonly IProgress<SearchProgress>? _progress;
    private readonly TimeProvider _time;

    private readonly List<TrialRun> _runs = [];
    private readonly Dictionary<string, List<Evidence>> _evidence = new(StringComparer.Ordinal);
    private readonly HashSet<string> _proven = new(StringComparer.Ordinal);
    private ImmutableSortedSet<string> _best = [];
    private ImmutableSortedSet<string> _current = [];
    private string _phase = "starting";
    private DateTimeOffset _started;
    private DateTimeOffset _deadline;

    public SearchEngine(MitigationCatalog catalog, ITrialExecutor executor, SearchOptions options, ILogger logger,
        IProgress<SearchProgress>? progress = null, TimeProvider? time = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _progress = progress;
        _time = time ?? TimeProvider.System;
    }

    public async Task<SearchOutcome> RunAsync(SearchPlan plan, int baselineRuns, int baselineFailures, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _started = _time.GetUtcNow();
        _deadline = _started + _options.Budget;
        var evaluator = new ConfigurationEvaluator(_executor, _options, baselineFailures, baselineRuns, _deadline, _time, OnRun, RecordProven);
        var excluded = new List<string>();
        var predicted = ImmutableSortedSet<string>.Empty.WithComparer(StringComparer.Ordinal);
        var exhausted = false;

        try
        {
            predicted = await PredictAsync(plan, evaluator, cancellationToken).ConfigureAwait(false);

            _phase = "full configuration";
            _current = StartConfiguration(plan, predicted, excluded);
            await EliminateAsync(evaluator, excluded, cancellationToken).ConfigureAwait(false);

            _phase = "minimization";
            await MinimizeAsync(evaluator, excluded, cancellationToken).ConfigureAwait(false);
            _best = _current;
        }
        catch (BudgetExhaustedException)
        {
            exhausted = true;
            LogBudgetExhausted(_logger, _best.Count);
        }

        var final = exhausted ? _best : _current;
        var outcomes = BuildOutcomes(plan, final, exhausted);
        var untested = outcomes.Where(o => o.Status == MitigationStatus.Untested).Select(o => o.Id).ToImmutableSortedSet(StringComparer.Ordinal);
        return new SearchOutcome(final, outcomes, evaluator.Verdicts, _runs, predicted, exhausted, untested);
    }

    // Step 1: one run with every audit-capable candidate in audit mode; audit events mark the
    // mitigations that would break the workload.
    private async Task<ImmutableSortedSet<string>> PredictAsync(SearchPlan plan, ConfigurationEvaluator evaluator, CancellationToken cancellationToken)
    {
        if (!_options.AuditPrediction || plan.AuditCandidates.IsEmpty)
        {
            return [];
        }

        _phase = "audit prediction";
        var run = await evaluator.RunOnceAsync(new TrialRequest([], plan.AuditCandidates, "audit prediction"), cancellationToken).ConfigureAwait(false);
        var flagged = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var e in run.Events.Where(e => e.IsAudit && e.MitigationId is not null && plan.AuditCandidates.Contains(e.MitigationId)))
        {
            flagged.Add(e.MitigationId!);
            AddEvidence(e.MitigationId!, new Evidence("audit-event", run.Id, $"audit run reported event {e.EventId}: {e.Detail}", e.EventId));
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            LogPredicted(_logger, flagged.Count, string.Join(", ", flagged));
        }
        return flagged.ToImmutableSortedSet(StringComparer.Ordinal);
    }

    // Step 2: every remaining candidate, minus sub-options whose parent is out and the weaker side of
    // each declared conflict.
    private ImmutableSortedSet<string> StartConfiguration(SearchPlan plan, ImmutableSortedSet<string> predicted, List<string> excluded)
    {
        excluded.AddRange(predicted);
        var start = _catalog.DropUnsatisfied(plan.Candidates.Except(predicted));
        foreach (var dropped in plan.Candidates.Except(predicted).Except(start))
        {
            var dep = _catalog[dropped].Requires.First(r => !start.Contains(_catalog[r].Id));
            AddEvidence(dropped, new Evidence("dependency", null, $"requires {dep}, which audit prediction flagged"));
            excluded.Add(dropped);
        }

        foreach (var id in start.OrderByDescending(id => _catalog[id].Weight).ThenBy(id => id, StringComparer.Ordinal).ToList())
        {
            if (!start.Contains(id))
            {
                continue;
            }

            foreach (var other in start.Where(o => o != id && _catalog.Conflicts(id, o)).ToList())
            {
                start = start.Remove(other);
                AddEvidence(other, new Evidence("conflict", null, $"Microsoft documents it as incompatible with {id}, which has a higher weight"));
                excluded.Add(other);
            }
        }

        return _catalog.DropUnsatisfied(start);
    }

    // Step 3: while the configuration fails, isolate a minimal failing subset with ddmin and remove it.
    private async Task EliminateAsync(ConfigurationEvaluator evaluator, List<string> excluded, CancellationToken cancellationToken)
    {
        while (true)
        {
            var verdict = await evaluator.EvaluateAsync(_current, "full configuration", cancellationToken).ConfigureAwait(false);
            if (verdict.Compatible)
            {
                return;
            }

            _phase = "delta debugging";
            var current = _current;
            var core = await DeltaDebugger.MinimizeAsync(
                current.ToList(),
                async (subset, ct) => !(await evaluator.EvaluateAsync(Close(subset, current), "delta debugging", ct).ConfigureAwait(false)).Compatible,
                cancellationToken).ConfigureAwait(false);

            var coreConfig = Close(core, current);
            evaluator.TryGetCached(coreConfig, out var coreVerdict);
            var victim = core.Count == 1
                ? core[0]
                : core.OrderBy(id => _catalog[id].Weight).ThenBy(id => id, StringComparer.Ordinal).First();

            var trial = LastRun(coreVerdict);
            if (core.Count == 1)
            {
                AddEvidence(victim, new Evidence("failed-trial", trial, $"minimal failing configuration {{{string.Join(", ", coreConfig)}}}: {coreVerdict?.Reason}", HardEventId(coreVerdict)));
            }
            else
            {
                var partners = core.Where(c => c != victim);
                AddEvidence(victim, new Evidence("interaction", trial,
                    $"fails only together with {string.Join(", ", partners)} (minimal failing subset {{{string.Join(", ", core)}}}); removed as the lowest-weight member: {coreVerdict?.Reason}",
                    HardEventId(coreVerdict)));
            }

            _proven.Add(victim);
            excluded.Add(victim);
            LogExcluded(_logger, victim, core.Count);

            var next = _catalog.DropUnsatisfied(current.Remove(victim));
            foreach (var dropped in current.Remove(victim).Except(next))
            {
                AddEvidence(dropped, new Evidence("dependency", null, $"requires {victim}, which is incompatible"));
                excluded.Add(dropped);
            }

            _current = next;
            _phase = "full configuration";
        }
    }

    // Step 4: try re-adding each exclusion on its own, strongest first, to undo over-exclusion.
    private async Task MinimizeAsync(ConfigurationEvaluator evaluator, List<string> excluded, CancellationToken cancellationToken)
    {
        foreach (var id in excluded.Distinct(StringComparer.Ordinal).OrderByDescending(id => _catalog[id].Weight).ThenBy(id => id, StringComparer.Ordinal).ToList())
        {
            var m = _catalog[id];
            if (m.Requires.Any(r => !_current.Contains(_catalog[r].Id)))
            {
                continue;
            }

            // A conflict with enabled mitigations is resolved in favor of the stronger side: if the ones
            // that would have to go (with their dependents) weigh less, try the swap. This matters when
            // audit prediction held out a strong mitigation (ACG) and its weaker conflict partner
            // (a ROP check) was enabled in its place.
            var conflicting = _current.Where(c => _catalog.Conflicts(id, c)).ToList();
            var kept = _catalog.DropUnsatisfied(_current.Except(conflicting));
            var evicted = _current.Except(kept);
            if (conflicting.Count > 0 && evicted.Sum(e => _catalog[e].Weight) >= m.Weight)
            {
                continue;
            }

            if (m.Requires.Any(r => !kept.Contains(_catalog[r].Id)))
            {
                continue;
            }

            var candidate = kept.Add(id);
            var purpose = evicted.IsEmpty ? $"minimization: re-add {id}" : $"minimization: re-add {id} in place of {string.Join(", ", evicted)}";
            var verdict = await evaluator.EvaluateAsync(candidate, purpose, cancellationToken).ConfigureAwait(false);
            if (verdict.Compatible)
            {
                _current = candidate;
                _proven.Remove(id);
                AddEvidence(id, new Evidence("minimization", LastRun(verdict), evicted.IsEmpty
                    ? $"re-added on its own and passed: {verdict.Reason}"
                    : $"re-added in place of the conflicting {string.Join(", ", evicted)} and passed: {verdict.Reason}"));
                foreach (var e in evicted)
                {
                    AddEvidence(e, new Evidence("conflict", LastRun(verdict), $"replaced by {id}, which Microsoft documents as incompatible with it and which has a higher weight"));
                }
            }
            else if (!await TryDisplaceWeakerPartnersAsync(evaluator, id, candidate, cancellationToken).ConfigureAwait(false))
            {
                _proven.Add(id);
                AddEvidence(id, new Evidence("minimization", LastRun(verdict), $"re-adding it alone to the passing configuration failed: {verdict.Reason}", HardEventId(verdict)));
            }
        }
    }

    // A failed re-add may be an interaction rather than the mitigation itself: for example enforced ACG
    // blocks the code that payload restrictions (EAF, IAF) generate. Delta debugging isolates the
    // minimal failing subset; if the partners weigh less than the mitigation being re-added, they are
    // excluded instead, as long as the result passes.
    private async Task<bool> TryDisplaceWeakerPartnersAsync(ConfigurationEvaluator evaluator, string id, ImmutableSortedSet<string> candidate, CancellationToken cancellationToken)
    {
        var weight = _catalog[id].Weight;
        var config = candidate;
        var displaced = new List<(string Id, string Detail, string? Trial)>();
        while (true)
        {
            var within = config;
            var core = await DeltaDebugger.MinimizeAsync(
                within.ToList(),
                async (subset, ct) => !(await evaluator.EvaluateAsync(Close(subset, within), "minimization: isolate interaction", ct).ConfigureAwait(false)).Compatible,
                cancellationToken).ConfigureAwait(false);
            if (!core.Contains(id) || core.Count == 1)
            {
                return false;
            }

            var partners = core.Where(c => c != id).ToList();
            var reduced = _catalog.DropUnsatisfied(config.Except(partners));
            var lost = config.Except(reduced);
            if (!reduced.Contains(id) || lost.Sum(l => _catalog[l].Weight) + displaced.Sum(d => _catalog[d.Id].Weight) >= weight)
            {
                return false;
            }

            evaluator.TryGetCached(Close(core, within), out var coreVerdict);
            foreach (var l in lost)
            {
                displaced.Add((l, $"fails together with {id} (minimal failing subset {{{string.Join(", ", core)}}}); excluded because {id} has a higher weight: {coreVerdict?.Reason}", LastRun(coreVerdict)));
            }

            var verdict = await evaluator.EvaluateAsync(reduced, $"minimization: re-add {id} without {string.Join(", ", lost)}", cancellationToken).ConfigureAwait(false);
            if (verdict.Compatible)
            {
                _current = reduced;
                _proven.Remove(id);
                AddEvidence(id, new Evidence("minimization", LastRun(verdict),
                    $"re-added after excluding {string.Join(", ", displaced.Select(d => d.Id))}, which only fail together with it; passed: {verdict.Reason}"));
                foreach (var (d, detail, trial) in displaced)
                {
                    _proven.Add(d);
                    AddEvidence(d, new Evidence("interaction", trial, detail, HardEventId(coreVerdict)));
                }

                return true;
            }

            config = reduced;
        }
    }

    private List<MitigationOutcome> BuildOutcomes(SearchPlan plan, ImmutableSortedSet<string> final, bool exhausted)
    {
        var outcomes = new List<MitigationOutcome>();
        foreach (var m in _catalog.All)
        {
            var method = plan.Methods.TryGetValue(m.Id, out var mt) && mt == TrialMethod.ImageSetting ? "per-image setting" : "creation attribute";
            var evidence = _evidence.TryGetValue(m.Id, out var list) ? list : [];
            MitigationStatus status;
            if (plan.Excluded.TryGetValue(m.Id, out var why))
            {
                status = MitigationStatus.Excluded;
                evidence = [new Evidence("excluded", null, why)];
            }
            else if (plan.NotApplicable.TryGetValue(m.Id, out var na))
            {
                status = MitigationStatus.NotApplicable;
                evidence = [new Evidence("not-applicable", null, na)];
            }
            else if (final.Contains(m.Id))
            {
                status = MitigationStatus.Enabled;
            }
            else if (_proven.Contains(m.Id))
            {
                status = MitigationStatus.Incompatible;
            }
            else if (m.Requires.Select(r => _catalog[r].Id).FirstOrDefault(r => _proven.Contains(r)) is { } blockedBy)
            {
                status = MitigationStatus.Blocked;
                if (evidence.Count == 0)
                {
                    evidence = [new Evidence("dependency", null, $"requires {blockedBy}, which is incompatible")];
                }
            }
            else if (exhausted)
            {
                status = MitigationStatus.Untested;
            }
            else if (final.FirstOrDefault(f => _catalog.Conflicts(m.Id, f)) is { } conflictWith)
            {
                status = MitigationStatus.Blocked;
                if (evidence.Count == 0)
                {
                    evidence = [new Evidence("conflict", null, $"conflicts with {conflictWith}, which is enabled")];
                }
            }
            else if (m.Requires.Any(r => !final.Contains(_catalog[r].Id)))
            {
                status = MitigationStatus.Blocked;
            }
            else
            {
                status = MitigationStatus.Untested;
            }

            outcomes.Add(new MitigationOutcome(m.Id, m.Name, status, m.Weight, method, evidence));
        }

        return outcomes;
    }

    private ImmutableSortedSet<string> Close(IEnumerable<string> subset, ImmutableSortedSet<string> within) =>
        _catalog.WithRequirements(subset).Intersect(within);

    private static string? LastRun(ConfigVerdict? verdict) =>
        verdict is { RunIds.Count: > 0 } v ? v.RunIds[^1] : null;

    private static int? HardEventId(ConfigVerdict? verdict) =>
        verdict is { HardEvidence: true } && verdict.Reason.StartsWith("enforcement event ", StringComparison.Ordinal)
            && int.TryParse(verdict.Reason.AsSpan(18, verdict.Reason.IndexOf(' ', 18) - 18), out var id)
            ? id
            : null;

    private void AddEvidence(string id, Evidence evidence)
    {
        if (!_evidence.TryGetValue(id, out var list))
        {
            _evidence[id] = list = [];
        }

        list.Add(evidence);
    }

    private void OnRun(TrialRun run, IReadOnlyList<string> config)
    {
        _runs.Add(run);
        _progress?.Report(new SearchProgress(_phase, _runs.Select(r => string.Join("+", r.Enforced)).Distinct(StringComparer.Ordinal).Count(),
            _runs.Count, config, _time.GetUtcNow() - _started, Max(_deadline - _time.GetUtcNow()), run));
    }

    // Only a full verdict, never a single passing run, makes a configuration "proven".
    private void RecordProven(ConfigVerdict verdict)
    {
        if (verdict.Compatible)
        {
            var set = verdict.Config.ToImmutableSortedSet(StringComparer.Ordinal);
            if (Weight(set) > Weight(_best))
            {
                _best = set;
            }
        }
    }

    private int Weight(ImmutableSortedSet<string> set) => set.Sum(id => _catalog[id].Weight);

    private static TimeSpan Max(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;

    [LoggerMessage(Level = LogLevel.Information, Message = "Audit prediction flagged {Count} mitigation(s): {Ids}")]
    private static partial void LogPredicted(ILogger logger, int count, string ids);

    [LoggerMessage(Level = LogLevel.Information, Message = "Excluding {Id} (minimal failing subset of {Size})")]
    private static partial void LogExcluded(ILogger logger, string id, int size);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Time budget exhausted; reporting the best proven configuration ({Count} mitigations)")]
    private static partial void LogBudgetExhausted(ILogger logger, int count);
}
