using AwesomeAssertions;
using Serra.Core.Catalog;
using Xunit;

namespace Serra.Tests;

public class CatalogTests
{
    private static readonly MitigationCatalog Catalog = MitigationCatalog.LoadEmbedded();

    [Fact]
    public void Embedded_catalog_is_valid()
    {
        CatalogValidator.Validate(Catalog).Should().BeEmpty();
    }

    [Fact]
    public void Every_entry_has_a_microsoft_source()
    {
        Catalog.All.Should().OnlyContain(m => m.Sources.Count > 0 && m.Sources.All(s => s.StartsWith("https://learn.microsoft.com/", StringComparison.Ordinal)));
    }

    [Fact]
    public void Entry_without_source_fails_validation()
    {
        var broken = Catalog.All.Select(m => m.Id == "ACG" ? m with { Sources = [] } : m);
        CatalogValidator.Validate(new MitigationCatalog(broken)).Should().ContainSingle(e => e.StartsWith("ACG:", StringComparison.Ordinal) && e.Contains("source", StringComparison.Ordinal));
    }

    [Fact]
    public void Dependencies_reference_known_entries_and_share_bitness()
    {
        foreach (var m in Catalog.All)
        {
            foreach (var dep in m.Requires)
            {
                Catalog.Contains(dep).Should().BeTrue($"{m.Id} requires {dep}");
                Catalog[dep].Bitness.Should().Contain(m.Bitness);
            }
        }
    }

    [Fact]
    public void Unknown_dependency_and_cycles_are_reported()
    {
        var withUnknown = Catalog.All.Select(m => m.Id == "CFG" ? m with { Requires = ["Nope"] } : m);
        CatalogValidator.Validate(new MitigationCatalog(withUnknown)).Should().Contain(e => e.Contains("unknown mitigation 'Nope'", StringComparison.Ordinal));

        var cyclic = Catalog.All.Select(m => m.Id == "CFG" ? m with { Requires = ["StrictCFG"] } : m);
        CatalogValidator.Validate(new MitigationCatalog(cyclic)).Should().Contain(e => e.Contains("requires it back", StringComparison.Ordinal) || e.Contains("cycle", StringComparison.Ordinal));
    }

    [Fact]
    public void Shared_attribute_fields_must_be_related_by_requirements()
    {
        var unrelated = Catalog.All.Select(m => m.Id == "CFGExportSuppression" ? m with { Requires = [] } : m);
        CatalogValidator.Validate(new MitigationCatalog(unrelated)).Should().Contain(e => e.Contains("shares a creation-attribute field", StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_ids_are_rejected()
    {
        var act = () => new MitigationCatalog(Catalog.All.Append(Catalog["ACG"]));
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Creation_attribute_bits_match_winbase_h()
    {
        // Values from Windows SDK 10.0.26100.0 winbase.h.
        CreationAttributes.Compose(Catalog, ["ACG"]).Policy0.Should().Be(0x1UL << 36);
        CreationAttributes.Compose(Catalog, ["CIG"]).Policy0.Should().Be(0x1UL << 44);
        CreationAttributes.Compose(Catalog, ["Win32kSystemCalls"]).Policy0.Should().Be(0x1UL << 28);
        CreationAttributes.Compose(Catalog, ["StrictCFG", "CFG"]).Should().Be(new CreationAttributes(0x1UL << 40, 0x1UL << 8, 0, 0, 0));
        CreationAttributes.Compose(Catalog, ["ChildProcess"]).ChildProcess.Should().Be(1u);
    }

    [Fact]
    public void Shared_fields_resolve_to_the_most_specific_option()
    {
        CreationAttributes.Compose(Catalog, ["CFG", "CFGExportSuppression"]).Policy0.Should().Be(0x3UL << 40);
        CreationAttributes.Compose(Catalog, ["MandatoryASLR", "RequireRelocations"]).Policy0.Should().Be(0x3UL << 8);
        CreationAttributes.Compose(Catalog, ["ShadowStack", "ShadowStackStrict"]).Policy1.Should().Be(0x3UL << 28);
        CreationAttributes.Compose(Catalog, ["ShadowStack"]).Policy1.Should().Be(0x1UL << 28);
    }

    [Fact]
    public void Audit_attributes_go_to_the_audit_words_and_per_image_mitigations_are_ignored()
    {
        var attrs = CreationAttributes.Compose(Catalog, ["EAF", "IAF"], ["ShadowStack", "ACG"]);
        attrs.HasMitigationPolicy.Should().BeFalse();
        attrs.Audit1.Should().Be(0x1UL << 28);
        attrs.Audit0.Should().Be(0);
    }

    [Fact]
    public void Requirement_helpers_close_and_prune_sets()
    {
        Catalog.WithRequirements(["HighEntropyASLR"]).Should().BeEquivalentTo("HighEntropyASLR", "BottomUpASLR");
        Catalog.DropUnsatisfied(["HighEntropyASLR", "StrictCFG", "CFGExportSuppression", "CFG"]).Should().BeEquivalentTo("StrictCFG", "CFGExportSuppression", "CFG");
        Catalog.DropUnsatisfied(["StrictCFG", "CFGExportSuppression"]).Should().BeEmpty();
        Catalog.Dependents("CFG").Should().BeEquivalentTo("StrictCFG", "CFGExportSuppression");
        Catalog.Conflicts("ACG", "RopStackPivot").Should().BeTrue();
        Catalog.Conflicts("RopStackPivot", "ACG").Should().BeTrue();
    }

    [Fact]
    public void Security_mitigations_events_are_mapped_once()
    {
        var audit = Catalog.All.SelectMany(m => m.AuditEvents).ToList();
        audit.Should().OnlyHaveUniqueItems();
        Catalog["ACG"].AuditEvents.Should().Equal(1);
        Catalog["ACG"].EnforceEvents.Should().Equal(2);
        Catalog["ChildProcess"].EnforceEvents.Should().Equal(4);
    }

    [Fact]
    public void Docs_catalog_md_is_generated_from_the_catalog()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "catalog.md");
        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(CatalogMarkdown.Render(Catalog),
            "docs/catalog.md must be regenerated with 'serra catalog --markdown > docs/catalog.md'");
    }
}
