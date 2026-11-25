using AwesomeAssertions;
using Serra.Core.Catalog;
using Serra.Core.Scoring;
using Serra.Core.Stats;
using Xunit;

namespace Serra.Tests;

public class FlakeStatisticsTests
{
    [Fact]
    public void Fisher_matches_hand_computed_values()
    {
        // Trial 2/2 failures vs baseline 0/5: C(2,2)C(5,0)/C(7,2) = 1/21.
        FlakeStatistics.FisherOneSided(2, 2, 0, 5).Should().BeApproximately(1.0 / 21, 1e-12);
        // Trial 1/4 vs baseline 0/10: 4/14.
        FlakeStatistics.FisherOneSided(1, 4, 0, 10).Should().BeApproximately(4.0 / 14, 1e-12);
        FlakeStatistics.FisherOneSided(0, 3, 1, 5).Should().Be(1.0);
    }

    [Fact]
    public void Fisher_is_one_when_nothing_failed()
    {
        FlakeStatistics.FisherOneSided(0, 0, 0, 0).Should().Be(1.0);
        FlakeStatistics.FisherOneSided(0, 5, 0, 5).Should().Be(1.0);
    }

    [Fact]
    public void Fisher_rejects_impossible_counts()
    {
        var act = () => FlakeStatistics.FisherOneSided(3, 2, 0, 5);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Deterministic_failure_is_incompatible_after_two_runs_against_a_clean_baseline()
    {
        FlakeStatistics.Decide(0, 1, 3, 7, 0, 5, 0.05, false).Decision.Should().Be(ConfigDecision.NeedMoreRuns);
        FlakeStatistics.Decide(0, 2, 3, 7, 0, 5, 0.05, false).Decision.Should().Be(ConfigDecision.Incompatible);
    }

    [Fact]
    public void Occasional_failure_within_baseline_flake_rate_is_compatible()
    {
        // Baseline failed 2 of 10; the trial failed once in four runs: not significant.
        var (decision, p) = FlakeStatistics.Decide(3, 1, 3, 7, 2, 10, 0.05, false);
        decision.Should().Be(ConfigDecision.Compatible);
        p.Should().BeGreaterThan(0.05);
    }

    [Fact]
    public void Needs_the_required_number_of_passes()
    {
        FlakeStatistics.Decide(2, 0, 3, 7, 0, 5, 0.05, false).Decision.Should().Be(ConfigDecision.NeedMoreRuns);
        FlakeStatistics.Decide(3, 0, 3, 7, 0, 5, 0.05, false).Decision.Should().Be(ConfigDecision.Compatible);
    }

    [Fact]
    public void Hard_evidence_is_incompatible_immediately()
    {
        FlakeStatistics.Decide(5, 0, 3, 7, 0, 5, 0.05, true).Decision.Should().Be(ConfigDecision.Incompatible);
    }

    [Fact]
    public void Reaching_the_run_cap_without_a_decision_is_incompatible()
    {
        // Baseline is very flaky, so failures are never significant, but passes never reach 3.
        FlakeStatistics.Decide(2, 3, 3, 5, 5, 10, 0.05, false).Decision.Should().Be(ConfigDecision.Incompatible);
    }
}

public class ScorerTests
{
    private static readonly MitigationCatalog Catalog = MitigationCatalog.LoadEmbedded();

    [Fact]
    public void Maximum_excludes_mitigations_impossible_for_the_image()
    {
        var score = Scorer.Score(Catalog, [], 22631, 64, shadowStackHardware: false);
        var line = score.Lines.Single(l => l.Id == "DEP");
        line.Counted.Should().BeFalse("DEP is always on for 64-bit images");
        score.Lines.Single(l => l.Id == "ShadowStack").Counted.Should().BeFalse();
        score.Lines.Single(l => l.Id == "ACG").Counted.Should().BeTrue();
        score.Achieved.Should().Be(0);
        score.Maximum.Should().Be(score.Lines.Where(l => l.Counted).Sum(l => l.Weight));
    }

    [Fact]
    public void Achieved_sums_enabled_weights()
    {
        var score = Scorer.Score(Catalog, ["ACG", "CIG"], 22631, 64, true);
        score.Achieved.Should().Be(Catalog["ACG"].Weight + Catalog["CIG"].Weight);
        score.Percent.Should().BeApproximately(100.0 * score.Achieved / score.Maximum, 0.05);
    }

    [Fact]
    public void Build_limits_the_maximum()
    {
        var old = Scorer.Score(Catalog, [], 18363, 64, true);
        old.Lines.Single(l => l.Id == "ShadowStack").Counted.Should().BeFalse();
        Scorer.Score(Catalog, [], 26100, 64, true).Maximum.Should().BeGreaterThan(old.Maximum);
    }

    [Fact]
    public void Thirty_two_bit_images_count_dep_and_sehop_but_not_high_entropy()
    {
        var score = Scorer.Score(Catalog, [], 26100, 32, false);
        score.Lines.Single(l => l.Id == "DEP").Counted.Should().BeTrue();
        score.Lines.Single(l => l.Id == "SEHOP").Counted.Should().BeTrue();
        score.Lines.Single(l => l.Id == "HighEntropyASLR").Counted.Should().BeFalse();
    }
}
