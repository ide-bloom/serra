using Serra.Core.Catalog;
using Serra.Core.Results;

namespace Serra.Policy;

/// <summary>A mitigation one machine kept out of the merged policy.</summary>
public sealed record FleetConstraint(string Mitigation, string Machine, MitigationStatus Status, string Detail);

/// <summary>The merged result for one application.</summary>
public sealed record FleetApp(string App, string Executable, IReadOnlyList<string> Machines, IReadOnlyList<string> Enabled, IReadOnlyList<FleetConstraint> Constraints);

/// <summary>The merged result for every application in the inputs.</summary>
public sealed record FleetMergeResult(DateTimeOffset Created, IReadOnlyList<FleetApp> Apps);

/// <summary>
/// Merges search results from several machines. A mitigation is kept only if every machine that
/// searched the application proved it compatible; everything else is recorded with the machine that constrained it.
/// </summary>
public static class FleetMerger
{
    public static FleetMergeResult Merge(IEnumerable<SearchResult> results, MitigationCatalog catalog, DateTimeOffset created)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(catalog);
        var apps = new List<FleetApp>();
        foreach (var group in results.GroupBy(r => r.Executable, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            var enabled = members
                .Select(r => r.FinalConfig.ToHashSet(StringComparer.OrdinalIgnoreCase))
                .Aggregate((a, b) => { a.IntersectWith(b); return a; });
            var keep = catalog.DropUnsatisfied(enabled);

            var constraints = new List<FleetConstraint>();
            var union = members.SelectMany(r => r.FinalConfig).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in union.Where(id => !keep.Contains(id)).Order(StringComparer.Ordinal))
            {
                foreach (var r in members)
                {
                    var outcome = r.Mitigations.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (outcome is null || outcome.Status != MitigationStatus.Enabled)
                    {
                        var status = outcome?.Status ?? MitigationStatus.Untested;
                        var detail = outcome is { Evidence.Count: > 0 } o ? o.Evidence[^1].Detail : "no result for this mitigation";
                        constraints.Add(new FleetConstraint(id, r.Machine.Name, status, detail));
                    }
                }

                if (enabled.Contains(id))
                {
                    var dep = catalog[id].Requires.FirstOrDefault(d => !keep.Contains(catalog[d].Id)) ?? "a requirement";
                    constraints.Add(new FleetConstraint(id, "(all)", MitigationStatus.Blocked, $"requires {dep}, which is not proven on every machine"));
                }
            }

            apps.Add(new FleetApp(members[0].App, group.Key, [.. members.Select(r => r.Machine.Name)], [.. keep], constraints));
        }

        return new FleetMergeResult(created, apps);
    }
}
