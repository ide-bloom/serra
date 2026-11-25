using System.Collections.Immutable;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Serra.Core.Catalog;
using Serra.Core.Results;
using Serra.Search;
using Xunit;

namespace Serra.Tests;

public class SearchEngineTests
{
    private static readonly MitigationCatalog Catalog = MitigationCatalog.LoadEmbedded();

    /// <summary>A synthetic workload whose compatibility is a predicate over the enforced set.</summary>
    private sealed class SyntheticExecutor(Func<IReadOnlySet<string>, bool> passes, Func<IReadOnlySet<string>, IEnumerable<MitigationEventRecord>>? events = null,
        Func<int, bool>? flake = null, TimeProvider? clock = null, TimeSpan? runCost = null) : ITrialExecutor
    {
        public int Runs { get; private set; }

        public List<TrialRequest> Requests { get; } = [];

        public Task<TrialRun> RunAsync(TrialRequest request, CancellationToken cancellationToken)
        {
            Runs++;
            Requests.Add(request);
            (clock as ManualClock)?.Advance(runCost ?? TimeSpan.FromSeconds(1));
            var ok = passes(request.Enforce) && !(flake?.Invoke(Runs) ?? false);
            var evts = events?.Invoke(request.Audit.IsEmpty ? request.Enforce : request.Audit).ToList() ?? [];
            return Task.FromResult(new TrialRun
            {
                Id = $"t{Runs:0000}",
                Purpose = request.Purpose,
                Enforced = [.. request.Enforce],
                Audited = [.. request.Audit],
                Launched = true,
                Completed = ok,
                Passed = ok,
                Events = evts,
                Violations = ok ? [] : [new OracleViolation("completion", "workload completes", "synthetic failure")],
            });
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static SearchPlan Plan(params string[] candidates) => Plan(candidates, []);

    private static SearchPlan Plan(string[] candidates, string[] audit) => new(
        Catalog.Set(candidates), Catalog.Set(audit),
        Catalog.All.ToDictionary(m => m.Id, m => m.PreferredMethod),
        new Dictionary<string, string>(), new Dictionary<string, string>());

    private static async Task<SearchOutcome> Search(SearchPlan plan, SyntheticExecutor executor, SearchOptions? options = null, TimeProvider? clock = null)
    {
        var engine = new SearchEngine(Catalog, executor, options ?? new SearchOptions { RunsPerConfig = 2 }, NullLogger.Instance, null, clock);
        return await engine.RunAsync(plan, baselineRuns: 5, baselineFailures: 0, CancellationToken.None);
    }

    private static MitigationStatus Status(SearchOutcome o, string id) => o.Mitigations.Single(m => m.Id == id).Status;

    private static readonly string[] Common = ["ACG", "CIG", "ChildProcess", "Win32kSystemCalls", "CFG", "StrictCFG", "ExtensionPoints", "BottomUpASLR", "HighEntropyASLR"];

    [Fact]
    public async Task Everything_compatible_needs_one_configuration()
    {
        var executor = new SyntheticExecutor(_ => true);
        var outcome = await Search(Plan(Common), executor);
        outcome.FinalConfig.Should().BeEquivalentTo(Common);
        outcome.Verdicts.Should().ContainSingle();
        executor.Runs.Should().Be(2);
    }

    [Fact]
    public async Task Single_incompatibility_is_isolated_with_evidence()
    {
        var outcome = await Search(Plan(Common), new SyntheticExecutor(s => !s.Contains("ACG")));
        outcome.FinalConfig.Should().BeEquivalentTo(Common.Except(["ACG"]));
        Status(outcome, "ACG").Should().Be(MitigationStatus.Incompatible);
        var evidence = outcome.Mitigations.Single(m => m.Id == "ACG").Evidence;
        evidence.Should().Contain(e => e.Kind == "failed-trial" && e.TrialId != null);
        evidence.Should().Contain(e => e.Kind == "minimization");
    }

    [Fact]
    public async Task Several_independent_incompatibilities_are_all_found()
    {
        var outcome = await Search(Plan(Common), new SyntheticExecutor(s => !s.Contains("CIG") && !s.Contains("Win32kSystemCalls") && !s.Contains("ExtensionPoints")));
        outcome.FinalConfig.Should().BeEquivalentTo(Common.Except(["CIG", "Win32kSystemCalls", "ExtensionPoints"]));
    }

    [Fact]
    public async Task Interaction_removes_only_the_lower_weight_member()
    {
        // ACG (weight 10) and ExtensionPoints (weight 5) each work alone but not together.
        var outcome = await Search(Plan(Common), new SyntheticExecutor(s => !(s.Contains("ACG") && s.Contains("ExtensionPoints"))));
        outcome.FinalConfig.Should().Contain("ACG").And.NotContain("ExtensionPoints");
        Status(outcome, "ExtensionPoints").Should().Be(MitigationStatus.Incompatible);
        outcome.Mitigations.Single(m => m.Id == "ExtensionPoints").Evidence.Should().Contain(e => e.Kind == "interaction" && e.Detail.Contains("ACG", StringComparison.Ordinal));
        outcome.FinalConfig.Should().HaveCount(Common.Length - 1);
    }

    [Fact]
    public async Task Removing_a_parent_blocks_its_sub_options()
    {
        var outcome = await Search(Plan(Common), new SyntheticExecutor(s => !s.Contains("CFG")));
        Status(outcome, "CFG").Should().Be(MitigationStatus.Incompatible);
        Status(outcome, "StrictCFG").Should().Be(MitigationStatus.Blocked);
        outcome.FinalConfig.Should().NotContain("StrictCFG");
    }

    [Fact]
    public async Task Sub_option_incompatibility_keeps_the_parent()
    {
        var outcome = await Search(Plan(Common), new SyntheticExecutor(s => !s.Contains("HighEntropyASLR")));
        outcome.FinalConfig.Should().Contain("BottomUpASLR").And.NotContain("HighEntropyASLR");
    }

    [Fact]
    public async Task Conflicts_keep_the_higher_weight_side()
    {
        var executor = new SyntheticExecutor(_ => true);
        var outcome = await Search(Plan("ACG", "RopStackPivot", "CIG"), executor);
        outcome.FinalConfig.Should().BeEquivalentTo("ACG", "CIG");
        Status(outcome, "RopStackPivot").Should().Be(MitigationStatus.Blocked);
        executor.Requests.Should().NotContain(r => r.Enforce.Contains("ACG") && r.Enforce.Contains("RopStackPivot"));
    }

    [Fact]
    public async Task Audit_prediction_removes_flagged_mitigations_before_the_first_full_run()
    {
        static IEnumerable<MitigationEventRecord> Events(IReadOnlySet<string> audited) =>
            audited.Contains("ACG") ? [new MitigationEventRecord(1, DateTimeOffset.UtcNow, 42, "app.exe", "ACG", true, "ACG would have blocked app.exe")] : [];

        var executor = new SyntheticExecutor(s => !s.Contains("ACG"), Events);
        var outcome = await Search(Plan(Common, ["ACG", "CIG"]), executor);
        outcome.AuditPredicted.Should().BeEquivalentTo("ACG");
        executor.Requests[0].Purpose.Should().Be("audit prediction");
        executor.Requests[1].Enforce.Should().NotContain("ACG");
        Status(outcome, "ACG").Should().Be(MitigationStatus.Incompatible);
        outcome.Mitigations.Single(m => m.Id == "ACG").Evidence.Select(e => e.Kind).Should().ContainInOrder("audit-event", "minimization");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Audit_flagged_mitigation_displaces_a_weaker_conflicting_one_when_it_works(bool acgWorks)
    {
        static IEnumerable<MitigationEventRecord> Events(IReadOnlySet<string> audited) =>
            audited.Contains("ACG") ? [new MitigationEventRecord(1, DateTimeOffset.UtcNow, 42, "app.exe", "ACG", true, "would have blocked")] : [];

        var outcome = await Search(Plan(["ACG", "RopStackPivot", "CIG"], ["ACG"]), new SyntheticExecutor(s => acgWorks || !s.Contains("ACG"), Events));
        if (acgWorks)
        {
            outcome.FinalConfig.Should().BeEquivalentTo("ACG", "CIG");
            Status(outcome, "RopStackPivot").Should().Be(MitigationStatus.Blocked);
            outcome.Mitigations.Single(m => m.Id == "RopStackPivot").Evidence.Should().Contain(e => e.Kind == "conflict" && e.Detail.Contains("ACG", StringComparison.Ordinal));
        }
        else
        {
            outcome.FinalConfig.Should().BeEquivalentTo("RopStackPivot", "CIG");
            Status(outcome, "ACG").Should().Be(MitigationStatus.Incompatible);
        }
    }

    [Fact]
    public async Task Minimization_displaces_weaker_interaction_partners_of_an_audit_flagged_mitigation()
    {
        // Audit flags ACG; enforced ACG only fails together with EAF (as with payload restrictions on Windows).
        static IEnumerable<MitigationEventRecord> Events(IReadOnlySet<string> audited) =>
            audited.Contains("ACG") ? [new MitigationEventRecord(1, DateTimeOffset.UtcNow, 42, "app.exe", "ACG", true, "would have blocked")] : [];

        var outcome = await Search(Plan(["ACG", "EAF", "EAFPlus", "IAF", "CIG"], ["ACG"]), new SyntheticExecutor(s => !(s.Contains("ACG") && s.Contains("EAF")), Events));
        outcome.FinalConfig.Should().BeEquivalentTo("ACG", "IAF", "CIG");
        Status(outcome, "EAF").Should().Be(MitigationStatus.Incompatible);
        Status(outcome, "EAFPlus").Should().Be(MitigationStatus.Incompatible);
        outcome.Mitigations.Single(m => m.Id == "EAF").Evidence.Should().Contain(e => e.Kind == "interaction" && e.Detail.Contains("ACG", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Audit_false_positive_is_re_added_by_minimization()
    {
        static IEnumerable<MitigationEventRecord> Events(IReadOnlySet<string> audited) =>
            audited.Contains("CIG") ? [new MitigationEventRecord(11, DateTimeOffset.UtcNow, 42, "app.exe", "CIG", true, "would have blocked")] : [];

        var outcome = await Search(Plan(Common, ["CIG"]), new SyntheticExecutor(_ => true, Events));
        outcome.FinalConfig.Should().Contain("CIG");
    }

    [Fact]
    public async Task Enforcement_event_is_hard_evidence_even_when_the_run_passes()
    {
        static IEnumerable<MitigationEventRecord> Events(IReadOnlySet<string> enforced) =>
            enforced.Contains("ChildProcess") ? [new MitigationEventRecord(4, DateTimeOffset.UtcNow, 42, "app.exe", "ChildProcess", false, "ChildProcess blocked app.exe")] : [];

        var outcome = await Search(Plan(Common), new SyntheticExecutor(_ => true, Events));
        Status(outcome, "ChildProcess").Should().Be(MitigationStatus.Incompatible);
        outcome.Mitigations.Single(m => m.Id == "ChildProcess").Evidence.Should().Contain(e => e.EventId == 4);
    }

    [Fact]
    public async Task Occasional_flakes_do_not_cause_exclusions()
    {
        // Every fifth run fails regardless of configuration, like a flaky workload.
        var executor = new SyntheticExecutor(_ => true, flake: n => n % 5 == 0);
        var engine = new SearchEngine(Catalog, executor, new SearchOptions { RunsPerConfig = 3 }, NullLogger.Instance);
        var outcome = await engine.RunAsync(Plan(Common), baselineRuns: 10, baselineFailures: 2, CancellationToken.None);
        outcome.FinalConfig.Should().BeEquivalentTo(Common);
    }

    [Fact]
    public async Task Budget_exhaustion_reports_the_best_proven_configuration()
    {
        var clock = new ManualClock();
        var executor = new SyntheticExecutor(s => !s.Contains("ACG") && !s.Contains("CIG"), clock: clock, runCost: TimeSpan.FromMinutes(1));
        var outcome = await Search(Plan(Common), executor, new SearchOptions { RunsPerConfig = 2, Budget = TimeSpan.FromMinutes(9) }, clock);
        outcome.BudgetExhausted.Should().BeTrue();
        outcome.Untested.Should().NotBeEmpty();
        outcome.FinalConfig.Should().NotContain("ACG").And.NotContain("CIG");
        foreach (var id in outcome.FinalConfig)
        {
            Status(outcome, id).Should().Be(MitigationStatus.Enabled);
        }
    }

    [Fact]
    public async Task Planner_marks_untestable_mitigations()
    {
        var plan = SearchPlanner.Plan(Catalog, new PlanContext(22631, 64, ShadowStackHardware: false, Elevated: false, PerImageOnly: false,
            Include: null, Exclude: new HashSet<string> { "CFG" }, ProbeFailures: new Dictionary<string, string> { ["StrictHandle"] = "error 87" }));
        plan.NotApplicable.Keys.Should().Contain(["DEP", "ShadowStack", "ShadowStackStrict", "EAF", "StrictHandle", "SEHOP"]);
        plan.Excluded.Keys.Should().BeEquivalentTo("CFG", "StrictCFG", "CFGExportSuppression");
        plan.Candidates.Should().Contain("ACG").And.NotContain("EAF");
        plan.AuditCandidates.Should().BeEmpty("unelevated audit needs a creation audit attribute, which only shadow stacks have");
        await Task.CompletedTask;
    }

    [Fact]
    public void Planner_with_elevation_uses_cmdlet_audit_and_per_image_trials()
    {
        var plan = SearchPlanner.Plan(Catalog, new PlanContext(26100, 64, true, true, false, null, new HashSet<string>(), new Dictionary<string, string>()));
        plan.Candidates.Should().Contain(["EAF", "ModuleDependencySigning", "ShadowStack"]);
        plan.Methods["EAF"].Should().Be(TrialMethod.ImageSetting);
        plan.Methods["ACG"].Should().Be(TrialMethod.CreationAttribute);
        plan.AuditCandidates.Should().Contain(["ACG", "CIG", "ChildProcess", "Win32kSystemCalls", "ShadowStack"]).And.NotContain("NonSystemFonts");

        var include = SearchPlanner.Plan(Catalog, new PlanContext(26100, 64, true, true, true, new HashSet<string> { "ACG" }, new HashSet<string>(), new Dictionary<string, string>()));
        include.Candidates.Should().Equal("ACG");
        include.Methods["ACG"].Should().Be(TrialMethod.ImageSetting);
    }

    [Fact]
    public async Task Every_configuration_tried_is_recorded()
    {
        var outcome = await Search(Plan(Common), new SyntheticExecutor(s => !s.Contains("ACG")));
        outcome.Verdicts.Select(v => v.Key).Should().OnlyHaveUniqueItems();
        outcome.Runs.Should().HaveCount(outcome.Verdicts.Sum(v => v.RunIds.Count));
        outcome.Verdicts.Should().OnlyContain(v => v.Reason.Length > 0);
        ImmutableSortedSet.CreateRange(outcome.Runs.Select(r => r.Id)).Should().HaveCount(outcome.Runs.Count);
    }
}
