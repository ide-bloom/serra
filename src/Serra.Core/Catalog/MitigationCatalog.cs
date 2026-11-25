using System.Collections.Immutable;
using System.Text.Json;
using Serra.Core.Json;

namespace Serra.Core.Catalog;

/// <summary>
/// The set of mitigations Serra knows about, loaded from <c>catalog/mitigations.json</c>. The catalog
/// is data rather than code so that a new Windows mitigation can be added without touching the search.
/// </summary>
public sealed class MitigationCatalog
{
    private readonly Dictionary<string, Mitigation> _byId;

    public MitigationCatalog(IEnumerable<Mitigation> mitigations, int schemaVersion = 1)
    {
        ArgumentNullException.ThrowIfNull(mitigations);
        All = [.. mitigations];
        SchemaVersion = schemaVersion;
        _byId = new Dictionary<string, Mitigation>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in All)
        {
            if (!_byId.TryAdd(m.Id, m))
            {
                throw new InvalidDataException($"Duplicate mitigation id '{m.Id}' in catalog.");
            }
        }
    }

    /// <summary>Every mitigation, in catalog order.</summary>
    public IReadOnlyList<Mitigation> All { get; }

    public int SchemaVersion { get; }

    public Mitigation this[string id] =>
        _byId.TryGetValue(id, out var m) ? m : throw new KeyNotFoundException($"Unknown mitigation '{id}'.");

    public bool TryGet(string id, out Mitigation mitigation) => _byId.TryGetValue(id, out mitigation!);

    public bool Contains(string id) => _byId.ContainsKey(id);

    /// <summary>Loads the catalog compiled into Serra.Core.</summary>
    public static MitigationCatalog LoadEmbedded()
    {
        using var stream = typeof(MitigationCatalog).Assembly.GetManifestResourceStream("Serra.Core.mitigations.json")
            ?? throw new InvalidOperationException("The embedded mitigation catalog is missing.");
        return Load(stream);
    }

    /// <summary>Loads a catalog file, for example an edited copy passed with <c>--catalog</c>.</summary>
    public static MitigationCatalog LoadFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    public static MitigationCatalog Load(Stream stream)
    {
        var doc = JsonSerializer.Deserialize(stream, SerraJsonContext.Default.CatalogDocument)
            ?? throw new InvalidDataException("The mitigation catalog is empty.");
        return new MitigationCatalog(doc.Mitigations, doc.SchemaVersion);
    }

    /// <summary>Canonical, case-normalized, ordered set of ids.</summary>
    public ImmutableSortedSet<string> Set(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return ids.Select(id => this[id].Id).ToImmutableSortedSet(StringComparer.Ordinal);
    }

    /// <summary>The ids plus everything they transitively require.</summary>
    public ImmutableSortedSet<string> WithRequirements(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new SortedSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(ids.Select(id => this[id].Id));
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (result.Add(id))
            {
                foreach (var dep in this[id].Requires)
                {
                    stack.Push(this[dep].Id);
                }
            }
        }

        return result.ToImmutableSortedSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Drops every id whose requirements are not all present, repeating until stable, so a
    /// configuration never asks Windows for a sub-option without its parent mitigation.
    /// </summary>
    public ImmutableSortedSet<string> DropUnsatisfied(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var set = new SortedSet<string>(ids.Select(id => this[id].Id), StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var id in set.ToList())
            {
                if (this[id].Requires.Any(dep => !set.Contains(this[dep].Id)))
                {
                    set.Remove(id);
                    changed = true;
                }
            }
        }
        while (changed);

        return set.ToImmutableSortedSet(StringComparer.Ordinal);
    }

    /// <summary>True when the two mitigations are declared to conflict (in either direction).</summary>
    public bool Conflicts(string a, string b)
    {
        var ma = this[a];
        var mb = this[b];
        return ma.Conflicts.Contains(mb.Id, StringComparer.OrdinalIgnoreCase)
            || mb.Conflicts.Contains(ma.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Ids of mitigations that require <paramref name="id"/>, transitively.</summary>
    public ImmutableSortedSet<string> Dependents(string id)
    {
        var target = this[id].Id;
        var result = new SortedSet<string>(StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var m in All)
            {
                if (!result.Contains(m.Id) && m.Requires.Any(r => this[r].Id == target || result.Contains(this[r].Id)))
                {
                    result.Add(m.Id);
                    changed = true;
                }
            }
        }
        while (changed);

        return result.ToImmutableSortedSet(StringComparer.Ordinal);
    }
}
