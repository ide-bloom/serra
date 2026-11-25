using System.Collections.Immutable;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Serra.Core;
using Serra.Core.Catalog;
using Serra.Core.Oracles;
using Serra.Core.Platform;
using Serra.Core.Results;
using Serra.Core.Scoring;
using Serra.Launch;
using Serra.Policy;
using Serra.Search;

namespace Serra.Workload;

/// <summary>Options for <see cref="SerraSession.SearchAsync"/>.</summary>
public sealed record SearchRequest
{
    public required string App { get; init; }

    public TimeSpan Budget { get; init; } = TimeSpan.FromMinutes(30);

    public int RunsPerConfig { get; init; } = 3;

    public IReadOnlySet<string>? Include { get; init; }

    public IReadOnlySet<string> Exclude { get; init; } = new HashSet<string>();

    /// <summary>Apply every mitigation as a per-image setting, so child processes of the same image are covered too.</summary>
    public bool PerImageOnly { get; init; }

    public bool AuditPrediction { get; init; } = true;
}

/// <summary>
/// The operations both front ends (the CLI and the desktop app) share: baselines, searches and reports
/// for the applications in a workspace.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SerraSession(Workspace workspace, MitigationCatalog catalog, ILoggerFactory loggerFactory)
{
    public Workspace Workspace => workspace;

    public MitigationCatalog Catalog => catalog;

    public Journal Journal { get; } = new(SerraPaths.JournalDirectory);

    public static MachineInfo DescribeMachine()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var revision = key?.GetValue("UBR") is int ubr ? ubr : 0;
        var display = key?.GetValue("DisplayVersion") as string ?? string.Empty;
        return new MachineInfo(Environment.MachineName, Environment.OSVersion.Version.Build, revision, display,
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            Elevation.IsElevated, ShadowStackSupport.Available);
    }

    /// <summary>Restores anything an interrupted Serra left behind. Called at every start.</summary>
    public RecoveryReport? RecoverJournal()
    {
        if (Journal.Pending().Count == 0)
        {
            return null;
        }

        return new JournalRecovery(Journal, new RegistryImageSettingsStore()).Recover();
    }

    public async Task<BaselineResult> BaselineAsync(string app, int runs, IProgress<TrialRun>? progress, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 1);
        var workload = workspace.LoadWorkload(app);
        var executor = new WorkloadTrialExecutor(workload, catalog, null, null, Journal, "b");
        var records = new List<TrialRun>();
        for (var i = 0; i < runs; i++)
        {
            var run = await executor.RunAsync(new TrialRequest([], [], "baseline"), cancellationToken).ConfigureAwait(false);
            records.Add(run);
            progress?.Report(run);
        }

        var (oracle, failures) = OracleEvaluator.BuildOracle(records);
        var baseline = new BaselineResult
        {
            App = app,
            Created = DateTimeOffset.UtcNow,
            Machine = DescribeMachine(),
            Oracle = oracle,
            Runs = runs,
            Failures = failures,
            RunRecords = records,
        };
        workspace.SaveBaseline(baseline);
        return baseline;
    }

    /// <summary>Probes each creation-attribute candidate alone against the target image without running it.</summary>
    public IReadOnlyDictionary<string, string> ProbeAttributes(string executable, IEnumerable<string> ids)
    {
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var m = catalog[id];
            if (m.Creation is null)
            {
                continue;
            }

            var attributes = CreationAttributes.Compose(catalog, catalog.WithRequirements([id]));
            if (TrialLauncher.Probe(executable, attributes) is { } error)
            {
                failures[id] = error;
            }
        }

        return failures;
    }

    public SearchPlan Plan(Core.Workloads.Workload workload, SearchRequest request, MachineInfo machine)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(machine);
        var image = PeImage.Read(workload.ResolvedExecutable);
        var preliminary = SearchPlanner.Plan(catalog, new PlanContext(machine.Build, image.Bitness, machine.ShadowStackHardware, machine.Elevated,
            request.PerImageOnly, request.Include, request.Exclude, new Dictionary<string, string>()));
        var probes = request.PerImageOnly
            ? new Dictionary<string, string>()
            : ProbeAttributes(workload.ResolvedExecutable, preliminary.Candidates);
        return SearchPlanner.Plan(catalog, new PlanContext(machine.Build, image.Bitness, machine.ShadowStackHardware, machine.Elevated,
            request.PerImageOnly, request.Include, request.Exclude, probes));
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request, IProgress<SearchProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var workload = workspace.LoadWorkload(request.App);
        var baseline = workspace.LoadBaseline(request.App)
            ?? throw new InvalidOperationException($"No baseline for '{request.App}'. Run 'serra baseline {request.App}' first.");
        if (baseline.Failures >= baseline.Runs)
        {
            throw new InvalidOperationException($"The unmitigated workload for '{request.App}' never passed its baseline; fix the workload before searching.");
        }

        var machine = DescribeMachine();
        var plan = Plan(workload, request, machine);
        var executor = new WorkloadTrialExecutor(workload, catalog, baseline.Oracle, plan.Methods, Journal);
        var options = new SearchOptions { Budget = request.Budget, RunsPerConfig = request.RunsPerConfig, AuditPrediction = request.AuditPrediction };
        var engine = new SearchEngine(catalog, executor, options, loggerFactory.CreateLogger<SearchEngine>(), progress);
        var started = DateTimeOffset.UtcNow;
        var outcome = await engine.RunAsync(plan, baseline.Runs, baseline.Failures, cancellationToken).ConfigureAwait(false);
        var bitness = PeImage.Read(workload.ResolvedExecutable).Bitness;

        var result = new SearchResult
        {
            App = request.App,
            Executable = workload.ImageName,
            Machine = machine,
            Started = started,
            Finished = DateTimeOffset.UtcNow,
            BudgetMinutes = request.Budget.TotalMinutes,
            BudgetExhausted = outcome.BudgetExhausted,
            RunsPerConfig = request.RunsPerConfig,
            BaselineRuns = baseline.Runs,
            BaselineFailures = baseline.Failures,
            TrialMode = request.PerImageOnly ? "image" : "auto",
            FinalConfig = [.. outcome.FinalConfig],
            AuditPredicted = [.. outcome.AuditPredicted],
            Mitigations = outcome.Mitigations,
            Score = Scorer.Score(catalog, outcome.FinalConfig, machine.Build, bitness, machine.ShadowStackHardware),
            Verdicts = outcome.Verdicts,
            Runs = outcome.Runs,
            Untested = [.. outcome.Untested],
        };
        workspace.SaveSearch(result);
        return result;
    }

    /// <summary>Enabled mitigations per app, from the saved search results.</summary>
    public IReadOnlyList<(string App, string Executable, ImmutableSortedSet<string> Enabled)> ProvenConfigurations(IEnumerable<string>? apps)
    {
        var list = new List<(string, string, ImmutableSortedSet<string>)>();
        foreach (var app in apps ?? workspace.ListApps())
        {
            if (workspace.LoadSearch(app) is { } result)
            {
                list.Add((app, result.Executable, catalog.Set(result.FinalConfig)));
            }
        }

        return list;
    }
}
