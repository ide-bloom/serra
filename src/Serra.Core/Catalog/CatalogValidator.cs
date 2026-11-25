namespace Serra.Core.Catalog;

/// <summary>Checks the catalog's internal consistency. A catalog that fails validation is never used.</summary>
public static class CatalogValidator
{
    private static readonly HashSet<string> KnownElements = new(StringComparer.Ordinal)
    {
        "DEP", "ASLR", "StrictHandle", "SystemCalls", "ExtensionPoints", "DynamicCode", "ControlFlowGuard",
        "SignedBinaries", "Fonts", "ImageLoad", "Payload", "SEHOP", "Heap", "ChildProcess", "UserShadowStack",
    };

    /// <summary>Returns every problem found; an empty list means the catalog is valid.</summary>
    public static IReadOnlyList<string> Validate(MitigationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var errors = new List<string>();
        var locations = new Dictionary<(string, string), string>();
        var cmdlets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in catalog.All)
        {
            void Error(string message) => errors.Add($"{m.Id}: {message}");

            if (string.IsNullOrWhiteSpace(m.Name) || string.IsNullOrWhiteSpace(m.Summary))
            {
                Error("name and summary are required.");
            }

            if (m.Sources.Count == 0)
            {
                Error("at least one source URL is required.");
            }

            foreach (var source in m.Sources)
            {
                if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    Error($"source '{source}' is not an absolute https URL.");
                }
                else if (!uri.Host.EndsWith("microsoft.com", StringComparison.OrdinalIgnoreCase))
                {
                    Error($"source '{source}' is not Microsoft documentation.");
                }
            }

            if (m.Weight is < 1 or > 10)
            {
                Error("weight must be between 1 and 10.");
            }

            if (string.IsNullOrWhiteSpace(m.Rationale))
            {
                Error("a weight rationale is required.");
            }

            if (string.IsNullOrWhiteSpace(m.Compatibility))
            {
                Error("Microsoft's compatibility notes are required.");
            }

            if (m.MinBuild < 10240)
            {
                Error("minBuild must be a Windows 10 or later build number.");
            }

            if (m.Bitness.Count == 0 || m.Bitness.Any(b => b is not (32 or 64)))
            {
                Error("bitness must list 32 and/or 64.");
            }

            if (!KnownElements.Contains(m.Policy.Element))
            {
                Error($"unknown Exploit Protection XML element '{m.Policy.Element}'.");
            }

            if (!locations.TryAdd((m.Policy.Element, m.Policy.Attribute), m.Id))
            {
                Error($"XML location {m.Policy.Element}/@{m.Policy.Attribute} is already used by {locations[(m.Policy.Element, m.Policy.Attribute)]}.");
            }

            if (!cmdlets.TryAdd(m.Cmdlet, m.Id))
            {
                Error($"cmdlet option '{m.Cmdlet}' is already used by {cmdlets[m.Cmdlet]}.");
            }

            if (m.Creation is { } creation)
            {
                ValidateBits(creation, CreationAttributeKind.MitigationPolicy, CreationAttributeKind.ChildProcessPolicy, Error);
            }

            if (m.Audit is { } audit)
            {
                if (audit.Creation is { } auditBits)
                {
                    ValidateBits(auditBits, CreationAttributeKind.MitigationAuditPolicy, CreationAttributeKind.MitigationAuditPolicy, Error);
                }

                if (audit.Cmdlet is not null && audit.PolicyAttribute is null)
                {
                    Error("an audit cmdlet option needs the matching XML audit attribute.");
                }

                if (audit.AuditEvents.Intersect(audit.EnforceEvents).Any())
                {
                    Error("an event cannot be both an audit and an enforcement event.");
                }
            }

            foreach (var dep in m.Requires)
            {
                if (!catalog.Contains(dep))
                {
                    Error($"requires unknown mitigation '{dep}'.");
                }
                else if (catalog[dep].Requires.Contains(m.Id, StringComparer.OrdinalIgnoreCase))
                {
                    Error($"requires '{dep}', which requires it back.");
                }
                else if (!catalog[dep].Bitness.ToHashSet().IsSupersetOf(m.Bitness))
                {
                    Error($"applies to bitness its requirement '{dep}' does not.");
                }
            }

            foreach (var other in m.Conflicts)
            {
                if (!catalog.Contains(other))
                {
                    Error($"conflicts with unknown mitigation '{other}'.");
                }
                else if (m.Requires.Contains(other, StringComparer.OrdinalIgnoreCase))
                {
                    Error($"both requires and conflicts with '{other}'.");
                }
            }
        }

        ValidateSharedFields(catalog, errors);
        ValidateNoCycles(catalog, errors);
        return errors;
    }

    private static void ValidateBits(CreationBits bits, CreationAttributeKind allowedA, CreationAttributeKind allowedB, Action<string> error)
    {
        if (bits.Attribute != allowedA && bits.Attribute != allowedB)
        {
            error($"creation attribute {bits.Attribute} is not valid here.");
        }

        if (bits.Word is < 0 or > 1 || (bits.Attribute == CreationAttributeKind.ChildProcessPolicy && bits.Word != 0))
        {
            error($"creation attribute word {bits.Word} is out of range.");
        }

        ulong mask, value;
        try
        {
            mask = bits.MaskValue;
            value = bits.BitsValue;
        }
        catch (FormatException)
        {
            error("creation mask and bits must be hexadecimal.");
            return;
        }

        if (mask == 0 || value == 0 || (value & ~mask) != 0)
        {
            error("creation bits must be non-zero and inside the mask.");
        }
    }

    // Two mitigations may share an attribute field only when one requires the other, because the
    // composer resolves the field to the most specific option and nothing else is well defined.
    private static void ValidateSharedFields(MitigationCatalog catalog, List<string> errors)
    {
        if (catalog.All.Any(m => m.Requires.Any(d => !catalog.Contains(d))))
        {
            return; // Requirement closures are undefined until unknown references are fixed; already reported.
        }

        var groups = catalog.All
            .Where(m => m.Creation is not null)
            .GroupBy(m => (m.Creation!.Attribute, m.Creation.Word, m.Creation.MaskValue));
        foreach (var group in groups)
        {
            var members = group.ToList();
            for (var i = 0; i < members.Count; i++)
            {
                for (var j = i + 1; j < members.Count; j++)
                {
                    var a = members[i];
                    var b = members[j];
                    var related = catalog.WithRequirements([a.Id]).Contains(b.Id) || catalog.WithRequirements([b.Id]).Contains(a.Id);
                    if (!related)
                    {
                        errors.Add($"{a.Id}: shares a creation-attribute field with {b.Id} but neither requires the other.");
                    }

                    if (a.Creation!.BitsValue == b.Creation!.BitsValue)
                    {
                        errors.Add($"{a.Id}: has the same creation bits as {b.Id}.");
                    }
                }
            }
        }
    }

    private static void ValidateNoCycles(MitigationCatalog catalog, List<string> errors)
    {
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        bool Visit(string id)
        {
            if (!catalog.Contains(id))
            {
                return false;
            }

            state.TryGetValue(id, out var s);
            if (s == 1)
            {
                return true;
            }

            if (s == 2)
            {
                return false;
            }

            state[id] = 1;
            var cyclic = catalog[id].Requires.Any(Visit);
            state[id] = 2;
            return cyclic;
        }

        foreach (var m in catalog.All)
        {
            if (Visit(m.Id))
            {
                errors.Add($"{m.Id}: is part of a requirement cycle.");
                return;
            }
        }
    }
}
