using Serra.Core.Catalog;
using Serra.Core.Results;

namespace Serra.Core.Scoring;

/// <summary>
/// Computes the hardening score: the sum of enabled mitigation weights against the maximum possible
/// for this build, image bitness and hardware. Mitigations that only lack elevation still count
/// toward the maximum, so an unelevated search cannot look stronger than it is.
/// </summary>
public static class Scorer
{
    /// <summary>True when the mitigation can exist for this image on this machine at all.</summary>
    public static bool PossibleOnThisMachine(Mitigation mitigation, int build, int imageBitness, bool shadowStackHardware)
    {
        ArgumentNullException.ThrowIfNull(mitigation);
        return mitigation.MinBuild <= build
            && mitigation.Bitness.Contains(imageBitness)
            && (mitigation.Hardware != "cet" || shadowStackHardware);
    }

    public static HardeningScore Score(MitigationCatalog catalog, IEnumerable<string> enabled, int build, int imageBitness, bool shadowStackHardware)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var on = catalog.Set(enabled);
        var lines = new List<ScoreLine>();
        int achieved = 0, maximum = 0;
        foreach (var m in catalog.All)
        {
            var counted = PossibleOnThisMachine(m, build, imageBitness, shadowStackHardware);
            var isOn = on.Contains(m.Id);
            if (counted)
            {
                maximum += m.Weight;
                if (isOn)
                {
                    achieved += m.Weight;
                }
            }

            lines.Add(new ScoreLine(m.Id, m.Weight, counted, isOn, m.Rationale));
        }

        return new HardeningScore(achieved, maximum, lines);
    }
}
