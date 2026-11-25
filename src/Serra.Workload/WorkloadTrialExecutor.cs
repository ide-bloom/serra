using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Serra.Core.Catalog;
using Serra.Core.Oracles;
using Serra.Core.Results;
using Serra.Core.Workloads;
using Serra.Launch;
using Serra.Observe;
using Serra.Policy;
using Serra.Search;

namespace Serra.Workload;

/// <summary>
/// Runs one workload trial for real: applies per-image settings (journaled) when needed, launches the
/// process with creation attributes in a job object, drives the console or GUI workload, collects
/// events and crash signals, and evaluates the oracles.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WorkloadTrialExecutor : ITrialExecutor
{
    private readonly Core.Workloads.Workload _workload;
    private readonly MitigationCatalog _catalog;
    private readonly Oracle? _oracle;
    private readonly IReadOnlyDictionary<string, TrialMethod> _methods;
    private readonly TrialObserver _observer;
    private readonly Journal _journal;
    private readonly IImageSettingsStore _store;
    private readonly ProcessMitigationCmdlets _cmdlets;
    private int _counter;

    /// <param name="workload">The workload to run.</param>
    /// <param name="catalog">The mitigation catalog.</param>
    /// <param name="oracle">The baseline oracle; null while establishing the baseline itself.</param>
    /// <param name="methods">How each mitigation is applied; mitigations missing here use their preferred method.</param>
    /// <param name="journal">Journal for per-image trial settings.</param>
    /// <param name="idPrefix">Prefix for run ids, for example "b" for baseline runs.</param>
    public WorkloadTrialExecutor(Core.Workloads.Workload workload, MitigationCatalog catalog, Oracle? oracle,
        IReadOnlyDictionary<string, TrialMethod>? methods, Journal journal, string idPrefix = "t")
    {
        _workload = workload ?? throw new ArgumentNullException(nameof(workload));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _oracle = oracle;
        _methods = methods ?? new Dictionary<string, TrialMethod>();
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _observer = new TrialObserver(catalog);
        _store = new RegistryImageSettingsStore();
        _cmdlets = new ProcessMitigationCmdlets();
        IdPrefix = idPrefix;
    }

    public string IdPrefix { get; }

    private TrialMethod MethodOf(string id) => _methods.TryGetValue(id, out var m) ? m : _catalog[id].PreferredMethod;

    public async Task<TrialRun> RunAsync(TrialRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = string.Create(CultureInfo.InvariantCulture, $"{IdPrefix}{Interlocked.Increment(ref _counter):0000}");
        var creationEnforce = request.Enforce.Where(m => MethodOf(m) == TrialMethod.CreationAttribute).ToList();
        var imageEnforce = request.Enforce.Where(m => MethodOf(m) == TrialMethod.ImageSetting).ToList();
        var creationAudit = request.Audit.Where(m => _catalog[m].Audit?.Creation is not null && MethodOf(m) == TrialMethod.CreationAttribute).ToList();
        var imageAudit = request.Audit.Except(creationAudit).Where(m => _catalog[m].Audit?.Cmdlet is not null).ToList();

        var cmdletOptions = imageEnforce.Select(m => _catalog[m].Cmdlet).Concat(imageAudit.Select(m => _catalog[m].Audit!.Cmdlet!)).ToList();
        var started = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();

        await using var scope = await ImageTrialScope.ApplyAsync(_journal, _store, _cmdlets, _workload.ImageName, cmdletOptions, cancellationToken).ConfigureAwait(false);
        var attributes = CreationAttributes.Compose(_catalog, creationEnforce, creationAudit);

        var raw = await ExecuteAsync(attributes, cancellationToken).ConfigureAwait(false);
        var anomalous = raw.LaunchError is null && (!raw.Completed || raw.ExitCode is not (null or 0) || !request.Audit.IsEmpty);
        var observation = await _observer.CollectAsync(started, DateTimeOffset.UtcNow, raw.Processes, raw.ProcessIds, anomalous, cancellationToken).ConfigureAwait(false);

        var run = new TrialRun
        {
            Id = id,
            Purpose = request.Purpose,
            Started = started,
            DurationMs = clock.Elapsed.TotalMilliseconds,
            Enforced = [.. request.Enforce],
            Audited = [.. request.Audit],
            AppliedPerImage = [.. imageEnforce.Concat(imageAudit)],
            Launched = raw.LaunchError is null,
            LaunchError = raw.LaunchError,
            ExitCode = raw.ExitCode,
            TimedOut = raw.TimedOut,
            Completed = raw.Completed,
            Processes = raw.Processes,
            Events = observation.Events,
            Crashes = observation.Crashes,
            Steps = raw.Steps,
            Checkpoints = raw.Checkpoints,
            Screenshots = raw.Screenshots,
        };

        if (_oracle is null)
        {
            return run with { Passed = run.Launched && run.Completed && run.Crashes.Count == 0 };
        }

        var violations = OracleEvaluator.Evaluate(_workload, _oracle, run, _catalog);
        return run with { Violations = violations, Passed = violations.Count == 0 };
    }

    private async Task<RawRun> ExecuteAsync(CreationAttributes attributes, CancellationToken cancellationToken)
    {
        var isConsole = _workload.Kind == WorkloadKind.Console;
        TrialProcess process;
        try
        {
            process = TrialLauncher.Start(new LaunchSpec
            {
                Executable = _workload.ResolvedExecutable,
                Arguments = _workload.ResolvedArguments,
                WorkingDirectory = _workload.ResolvedWorkingDirectory,
                Environment = _workload.Target.Environment,
                Attributes = attributes,
                RedirectStdio = isConsole,
                NoWindow = isConsole,
            });
        }
        catch (LaunchRejectedException ex)
        {
            return new RawRun { LaunchError = ex.Message };
        }

        using (process)
        {
            var timeout = TimeSpan.FromSeconds(_workload.TimeoutSeconds);
            RawRun result = isConsole
                ? await ConsoleDriver.DriveAsync(_workload, process, timeout, cancellationToken).ConfigureAwait(false)
                : await DriveGuiAsync(process, timeout, cancellationToken).ConfigureAwait(false);

            // Give children a moment to finish on their own, then make sure nothing outlives the trial.
            if (!await process.WaitForTreeAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false))
            {
                process.TerminateTree();
                await process.WaitForTreeAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            }

            return result with { ExitCode = process.ExitCode, Processes = process.Processes, ProcessIds = process.ProcessIds };
        }
    }

    private async Task<RawRun> DriveGuiAsync(TrialProcess process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        GuiReplayResult replay;
        var timedOut = false;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            cts.CancelAfter(timeout);
            try
            {
                replay = await GuiDriverClient.ReplayAsync(_workload, process.ProcessId, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
                replay = new GuiReplayResult { Error = "workload timed out" };
            }
        }

        if (replay.ClosedApplication)
        {
            await process.WaitForExitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }

        if (!process.HasExited)
        {
            process.TerminateTree();
            await process.WaitForExitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }

        var steps = replay.Steps.ToList();
        if (replay.Error is not null && steps.TrueForAll(s => s.Passed))
        {
            steps.Add(new StepResult(steps.Count, "driver", false, replay.Error));
        }

        return new RawRun
        {
            Completed = replay.Completed && !timedOut,
            TimedOut = timedOut,
            Steps = steps,
            Checkpoints = replay.Checkpoints,
            Screenshots = replay.Screenshots,
        };
    }
}

/// <summary>Driver output before observation and oracles.</summary>
internal sealed record RawRun
{
    public string? LaunchError { get; init; }

    public uint? ExitCode { get; init; }

    public bool TimedOut { get; init; }

    public bool Completed { get; init; }

    public IReadOnlyList<ProcessRecord> Processes { get; init; } = [];

    public IReadOnlyCollection<int> ProcessIds { get; init; } = [];

    public IReadOnlyList<StepResult> Steps { get; init; } = [];

    public IReadOnlyDictionary<string, string> Checkpoints { get; init; } = ImmutableDictionary<string, string>.Empty;

    public IReadOnlyDictionary<string, ulong> Screenshots { get; init; } = ImmutableDictionary<string, ulong>.Empty;
}
