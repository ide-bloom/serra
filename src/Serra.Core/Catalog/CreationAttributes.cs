namespace Serra.Core.Catalog;

/// <summary>
/// The process-creation attribute values for one trial: the two mitigation policy words, the two
/// audit policy words and the child process policy.
/// </summary>
public readonly record struct CreationAttributes(ulong Policy0, ulong Policy1, ulong Audit0, ulong Audit1, uint ChildProcess)
{
    public bool HasMitigationPolicy => Policy0 != 0 || Policy1 != 0;

    public bool HasAuditPolicy => Audit0 != 0 || Audit1 != 0;

    public bool IsEmpty => !HasMitigationPolicy && !HasAuditPolicy && ChildProcess == 0;

    /// <summary>
    /// Builds attribute values for the mitigations to enforce and the mitigations to audit through
    /// creation attributes. Mitigations without creation bits are ignored here; the caller applies
    /// those as per-image settings.
    /// </summary>
    public static CreationAttributes Compose(MitigationCatalog catalog, IEnumerable<string> enforce, IEnumerable<string>? audit = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(enforce);
        var enforced = catalog.Set(enforce);
        var entries = new List<(Mitigation Owner, CreationBits Bits)>();
        foreach (var id in enforced)
        {
            if (catalog[id].Creation is { } bits)
            {
                entries.Add((catalog[id], bits));
            }
        }

        foreach (var id in catalog.Set(audit ?? []))
        {
            if (catalog[id].Audit?.Creation is { } bits)
            {
                entries.Add((catalog[id], bits));
            }
        }

        ulong p0 = 0, p1 = 0, a0 = 0, a1 = 0;
        uint child = 0;
        foreach (var group in entries.GroupBy(e => (e.Bits.Attribute, e.Bits.Word, e.Bits.MaskValue)))
        {
            var chosen = ChooseMostSpecific(catalog, [.. group]);
            var value = chosen.Bits.BitsValue;
            switch (group.Key.Attribute, group.Key.Word)
            {
                case (CreationAttributeKind.MitigationPolicy, 0): p0 |= value; break;
                case (CreationAttributeKind.MitigationPolicy, 1): p1 |= value; break;
                case (CreationAttributeKind.MitigationAuditPolicy, 0): a0 |= value; break;
                case (CreationAttributeKind.MitigationAuditPolicy, 1): a1 |= value; break;
                case (CreationAttributeKind.ChildProcessPolicy, _): child |= checked((uint)value); break;
                default: throw new InvalidDataException($"Unsupported creation attribute {group.Key.Attribute} word {group.Key.Word}.");
            }
        }

        return new CreationAttributes(p0, p1, a0, a1, child);
    }

    // When several enabled mitigations share one field, the field takes the value of the one that
    // requires all the others (for example "strict mode" over plain shadow stacks).
    private static (Mitigation Owner, CreationBits Bits) ChooseMostSpecific(MitigationCatalog catalog, List<(Mitigation Owner, CreationBits Bits)> group)
    {
        if (group.Count == 1)
        {
            return group[0];
        }

        foreach (var candidate in group)
        {
            var closure = catalog.WithRequirements([candidate.Owner.Id]);
            if (group.All(other => closure.Contains(other.Owner.Id)))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            $"Mitigations {string.Join(", ", group.Select(g => g.Owner.Id))} share a creation-attribute field but none requires the others.");
    }
}
