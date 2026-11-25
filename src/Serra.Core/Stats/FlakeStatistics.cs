namespace Serra.Core.Stats;

/// <summary>What the flake controller concludes after the runs so far.</summary>
public enum ConfigDecision
{
    Compatible,
    Incompatible,
    NeedMoreRuns,
}

/// <summary>
/// Separates real incompatibility from ordinary flakiness. A configuration is compatible only after
/// it has passed the required number of runs and its failures, if any, are not significantly more
/// frequent than the baseline's (one-sided Fisher exact test).
/// </summary>
public static class FlakeStatistics
{
    /// <summary>
    /// One-sided Fisher exact test p-value: the probability, under the hypothesis that the trial and
    /// the baseline share one failure rate, of seeing at least <paramref name="trialFailures"/>
    /// failures among the trial's runs.
    /// </summary>
    public static double FisherOneSided(int trialFailures, int trialRuns, int baselineFailures, int baselineRuns)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(trialFailures);
        ArgumentOutOfRangeException.ThrowIfNegative(baselineFailures);
        ArgumentOutOfRangeException.ThrowIfLessThan(trialRuns, trialFailures);
        ArgumentOutOfRangeException.ThrowIfLessThan(baselineRuns, baselineFailures);

        var total = trialRuns + baselineRuns;
        var failures = trialFailures + baselineFailures;
        if (trialRuns == 0 || failures == 0 || trialFailures == 0)
        {
            return 1.0;
        }

        // X ~ Hypergeometric(population=total, successes=failures, draws=trialRuns); p = P(X >= observed).
        var max = Math.Min(failures, trialRuns);
        double p = 0;
        for (var k = trialFailures; k <= max; k++)
        {
            p += Math.Exp(LogChoose(failures, k) + LogChoose(total - failures, trialRuns - k) - LogChoose(total, trialRuns));
        }

        return Math.Clamp(p, 0, 1);
    }

    /// <summary>Decides a configuration's status from its runs so far.</summary>
    /// <param name="passes">Runs that matched the oracle.</param>
    /// <param name="failures">Runs that did not.</param>
    /// <param name="requiredPasses">The --runs-per-config value.</param>
    /// <param name="maxRuns">Cap on runs; reaching it without a decision is treated as incompatible.</param>
    /// <param name="baselineFailures">Failures in the unmitigated baseline.</param>
    /// <param name="baselineRuns">Runs in the unmitigated baseline.</param>
    /// <param name="alpha">Significance level.</param>
    /// <param name="hardEvidence">A deterministic signal, such as an enforcement event for a mitigation under test.</param>
    public static (ConfigDecision Decision, double? PValue) Decide(
        int passes, int failures, int requiredPasses, int maxRuns, int baselineFailures, int baselineRuns, double alpha, bool hardEvidence)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(requiredPasses, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRuns, requiredPasses);
        if (hardEvidence)
        {
            return (ConfigDecision.Incompatible, null);
        }

        double? p = null;
        if (failures > 0)
        {
            p = FisherOneSided(failures, passes + failures, baselineFailures, baselineRuns);
            if (p < alpha)
            {
                return (ConfigDecision.Incompatible, p);
            }
        }

        if (passes >= requiredPasses)
        {
            return (ConfigDecision.Compatible, p);
        }

        if (passes + failures >= maxRuns)
        {
            return (ConfigDecision.Incompatible, p);
        }

        return (ConfigDecision.NeedMoreRuns, p);
    }

    private static double LogChoose(int n, int k)
    {
        if (k < 0 || k > n)
        {
            return double.NegativeInfinity;
        }

        return LogFactorial(n) - LogFactorial(k) - LogFactorial(n - k);
    }

    private static double LogFactorial(int n)
    {
        double sum = 0;
        for (var i = 2; i <= n; i++)
        {
            sum += Math.Log(i);
        }

        return sum;
    }
}
