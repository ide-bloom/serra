using AwesomeAssertions;
using Serra.Core.Results;
using Serra.Workload;
using Xunit;

namespace Serra.IntegrationTests;

/// <summary>
/// Runs the real search against every test application and checks it infers exactly the expected
/// compatible set: the designed incompatibilities are found, and every other mitigation testable on
/// this machine ends up enabled. Unelevated, the testable set is the creation-attribute mitigations;
/// elevated, it also includes the per-image ones.
/// </summary>
public class TestAppSearchTests
{
    private static readonly Serra.Core.Catalog.MitigationCatalog Catalog = TestEnvironment.Catalog;

    public static TheoryData<string> Apps => ["ann-clean", "ann-jit", "ann-spawn", "ann-loader", "ann-gui", "ann-remote"];

    [Theory]
    [MemberData(nameof(Apps))]
    public async Task Search_infers_the_expected_compatible_set(string app)
    {
        var apps = TestEnvironment.RequireTestApps();
        if (app == "ann-remote")
        {
            var plugin = TestEnvironment.RemotePluginPath(apps);
            Assert.SkipWhen(plugin is null, "No network path to ann-plugin.dll: the loopback administrative share (\\\\localhost\\C$) is not reachable here and SERRA_ANN_REMOTE_PLUGIN is not set.");
            Environment.SetEnvironmentVariable("SERRA_ANN_REMOTE_PLUGIN", plugin);
        }

        var expected = TestEnvironment.Expected()[app];
        using var ws = TestEnvironment.CreateWorkspace(app);
        var ct = TestContext.Current.CancellationToken;

        var baseline = await ws.Session.BaselineAsync(app, 3, null, ct);
        baseline.Failures.Should().Be(0, "the unmitigated workload must be stable");

        var result = await ws.Session.SearchAsync(new SearchRequest { App = app, Budget = TimeSpan.FromMinutes(20), RunsPerConfig = 3 }, null, ct);

        result.BudgetExhausted.Should().BeFalse();
        var incompatible = result.Mitigations.Where(m => m.Status == MitigationStatus.Incompatible).ToList();

        // Anything else excluded must be an interaction with a stronger mitigation that stayed enabled. Elevated
        // searches find one that is independent of the application: with the per-image payload restrictions
        // applied, enforced ACG logs event 2, so the lower-weight payload restrictions go.
        foreach (var m in incompatible.Where(m => !expected.Incompatible.Contains(m.Id)))
        {
            m.Evidence.Should().Contain(e => e.Kind == "interaction", $"{m.Id} is not a designed incompatibility of {app}");
            Catalog.All.Should().Contain(other => result.FinalConfig.Contains(other.Id) && other.Weight > m.Weight
                && m.Evidence.Any(e => e.Kind == "interaction" && e.Detail.Contains(other.Id, StringComparison.Ordinal)),
                $"{m.Id} may only be excluded for a stronger, enabled interaction partner");
        }

        var designed = incompatible.Where(m => expected.Incompatible.Contains(m.Id)).Select(m => m.Id).ToList();
        designed.Should().BeEquivalentTo(expected.Incompatible);
        result.Mitigations.Should().NotContain(m => m.Status == MitigationStatus.Untested);

        // The only acceptable "blocked" outcome is losing a documented conflict to an enabled, stronger
        // mitigation (elevated searches test the ROP checks, which conflict with ACG).
        var blocked = result.Mitigations.Where(m => m.Status == MitigationStatus.Blocked).ToList();
        foreach (var m in blocked)
        {
            Catalog.All.Should().Contain(other => result.FinalConfig.Contains(other.Id) && Catalog.Conflicts(m.Id, other.Id) && other.Weight > m.Weight,
                $"{m.Id} may only be blocked by a stronger conflicting mitigation that is enabled");
        }

        var testable = result.Mitigations.Where(m => m.Status is not (MitigationStatus.NotApplicable or MitigationStatus.Excluded)).Select(m => m.Id);
        result.FinalConfig.Should().BeEquivalentTo(testable.Except(incompatible.Select(m => m.Id)).Except(blocked.Select(b => b.Id)));

        foreach (var id in expected.Incompatible)
        {
            result.Mitigations.Single(m => m.Id == id).Evidence.Should().Contain(e => e.TrialId != null, $"{id} needs a failing trial as evidence");
        }

        ws.Session.Workspace.LoadSearch(app).Should().NotBeNull("the result is saved for report and export");
    }
}
