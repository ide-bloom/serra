using System.Collections.Immutable;
using Serra.Core.Catalog;

namespace Serra.Search;

/// <summary>Decides which catalog mitigations a search can test on this machine, and how.</summary>
public static class SearchPlanner
{
    public static SearchPlan Plan(MitigationCatalog catalog, PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(context);
        var methods = new Dictionary<string, TrialMethod>(StringComparer.Ordinal);
        var notApplicable = new Dictionary<string, string>(StringComparer.Ordinal);
        var excluded = new Dictionary<string, string>(StringComparer.Ordinal);
        var include = context.Include?.Select(id => catalog[id].Id).ToHashSet(StringComparer.Ordinal);
        var exclude = context.Exclude.Select(id => catalog[id].Id).ToHashSet(StringComparer.Ordinal);

        foreach (var m in catalog.All)
        {
            var method = context.PerImageOnly || m.Creation is null ? TrialMethod.ImageSetting : TrialMethod.CreationAttribute;
            methods[m.Id] = method;

            if (include is not null && !include.Contains(m.Id))
            {
                excluded[m.Id] = "not named in --include";
            }
            else if (exclude.Contains(m.Id))
            {
                excluded[m.Id] = "removed with --exclude";
            }
            else if (m.MinBuild > context.Build)
            {
                notApplicable[m.Id] = $"requires Windows build {m.MinBuild} or later (this is {context.Build})";
            }
            else if (!m.Bitness.Contains(context.ImageBitness))
            {
                notApplicable[m.Id] = $"applies to {string.Join("/", m.Bitness)}-bit images; this image is {context.ImageBitness}-bit";
            }
            else if (m.Hardware == "cet" && !context.ShadowStackHardware)
            {
                notApplicable[m.Id] = "this CPU or Windows configuration does not provide user-mode shadow stacks";
            }
            else if (method == TrialMethod.ImageSetting && !context.Elevated)
            {
                notApplicable[m.Id] = "trial needs a temporary per-image setting, which requires an elevated terminal";
            }
            else if (method == TrialMethod.CreationAttribute && context.ProbeFailures.TryGetValue(m.Id, out var probe))
            {
                notApplicable[m.Id] = $"this build rejected the creation attribute ({probe})";
            }
        }

        // A sub-option is only testable if its parent is.
        bool changed;
        do
        {
            changed = false;
            foreach (var m in catalog.All)
            {
                if (notApplicable.ContainsKey(m.Id) || excluded.ContainsKey(m.Id))
                {
                    continue;
                }

                var missing = m.Requires.Select(r => catalog[r].Id).FirstOrDefault(r => notApplicable.ContainsKey(r) || excluded.ContainsKey(r));
                if (missing is not null)
                {
                    if (excluded.ContainsKey(missing))
                    {
                        excluded[m.Id] = $"requires {missing}, which is excluded";
                    }
                    else
                    {
                        notApplicable[m.Id] = $"requires {missing}, which cannot be tested here";
                    }

                    changed = true;
                }
            }
        }
        while (changed);

        var candidates = catalog.All.Select(m => m.Id)
            .Where(id => !notApplicable.ContainsKey(id) && !excluded.ContainsKey(id))
            .ToImmutableSortedSet(StringComparer.Ordinal);

        var audit = candidates.Where(id =>
        {
            var a = catalog[id].Audit;
            if (a is null || !a.Predictive)
            {
                return false;
            }

            // Creation-attribute audit works unelevated; cmdlet audit needs a per-image setting.
            return (a.Creation is not null && !context.PerImageOnly) || (a.Cmdlet is not null && context.Elevated);
        }).ToImmutableSortedSet(StringComparer.Ordinal);

        return new SearchPlan(candidates, audit, methods, notApplicable, excluded);
    }
}
