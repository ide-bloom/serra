using AwesomeAssertions;
using Serra.Core.Catalog;
using Serra.Policy;
using Xunit;

namespace Serra.Tests;

public class PolicyXmlTests
{
    private static readonly MitigationCatalog Catalog = MitigationCatalog.LoadEmbedded();

    [Fact]
    public void Writes_the_windows_schema()
    {
        var doc = ExploitProtectionXml.BuildDocument([("app.exe", ["ACG", "CFG", "StrictCFG", "ChildProcess"])], Catalog);
        var xml = ExploitProtectionXml.Write(doc);
        xml.Should().StartWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<MitigationPolicy>");
        xml.Should().Contain("<AppConfig Executable=\"app.exe\">");
        xml.Should().Contain("<DynamicCode AllowThreadsToOptOut=\"false\" Audit=\"false\" BlockDynamicCode=\"true\" />");
        xml.Should().Contain("<ControlFlowGuard Enable=\"true\" StrictControlFlowGuard=\"true\" SuppressExports=\"false\" />");
        xml.Should().Contain("<ChildProcess Audit=\"false\" DisallowChildProcessCreation=\"true\" />");
        xml.Should().NotContain("SystemConfig");
        xml.IndexOf("<DynamicCode", StringComparison.Ordinal).Should().BeLessThan(xml.IndexOf("<ControlFlowGuard", StringComparison.Ordinal));
    }

    [Fact]
    public void Round_trips_every_catalog_mitigation()
    {
        var all = Catalog.All.Select(m => m.Id).ToList();
        var doc = ExploitProtectionXml.BuildDocument([("a.exe", all), ("b.exe", ["CIG"])], Catalog);
        var parsed = ExploitProtectionXml.Parse(ExploitProtectionXml.Write(doc));
        ExploitProtectionXml.ToMitigations(parsed.Find("a.exe")!, Catalog).Should().BeEquivalentTo(all);
        ExploitProtectionXml.ToMitigations(parsed.Find("B.EXE")!, Catalog).Should().BeEquivalentTo("CIG");
    }

    [Fact]
    public void Parses_the_format_exported_by_get_processmitigation()
    {
        var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "windows-export.xml"));
        var doc = ExploitProtectionXml.Parse(xml);
        doc.HasSystemConfig.Should().BeTrue();
        ExploitProtectionXml.ToMitigations(doc.Find("ExtExport.exe")!, Catalog).Should().BeEquivalentTo("MandatoryASLR");
        ExploitProtectionXml.ToMitigations(doc.Find("svchost.exe")!, Catalog).Should().BeEquivalentTo("ExtensionPoints", "CFG", "CIG", "StrictCFG");
        doc.Find("svchost.exe")!.Get("SignedBinaries", "AllowStoreSignedBinaries").Should().BeFalse();
    }

    [Fact]
    public void Writing_a_parsed_export_keeps_unknown_attributes()
    {
        var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "windows-export.xml"));
        var doc = ExploitProtectionXml.Parse(xml);
        doc.HasSystemConfig = false;
        var again = ExploitProtectionXml.Parse(ExploitProtectionXml.Write(doc));
        again.Apps.Select(a => a.Executable).Should().BeEquivalentTo(doc.Apps.Select(a => a.Executable));
        again.Find("svchost.exe")!.Settings.Should().BeEquivalentTo(doc.Find("svchost.exe")!.Settings);
    }

    [Theory]
    [InlineData("<Policy />", "root element")]
    [InlineData("<MitigationPolicy><AppConfig /></MitigationPolicy>", "Executable")]
    [InlineData("<MitigationPolicy><AppConfig Executable=\"a.exe\"><DEP Enable=\"maybe\" /></AppConfig></MitigationPolicy>", "true or false")]
    [InlineData("<MitigationPolicy><Other /></MitigationPolicy>", "unexpected element")]
    [InlineData("<MitigationPolicy>", "Not valid XML")]
    public void Rejects_malformed_policies(string xml, string message)
    {
        var act = () => ExploitProtectionXml.Parse(xml);
        act.Should().Throw<InvalidDataException>().WithMessage($"*{message}*");
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\apps\app.exe")]
    [InlineData("app.dll")]
    [InlineData("..\\x.exe")]
    public void Rejects_anything_but_image_names(string name)
    {
        var act = () => ExploitProtectionXml.ValidateExecutable(name);
        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Refuses_to_write_system_settings()
    {
        var act = () => ExploitProtectionXml.Write(new PolicyDocument { HasSystemConfig = true });
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Apps_without_proven_mitigations_are_omitted()
    {
        ExploitProtectionXml.BuildDocument([("a.exe", []), ("b.exe", ["ACG"])], Catalog).Apps.Should().ContainSingle(a => a.Executable == "b.exe");
    }
}
