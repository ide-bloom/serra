using AwesomeAssertions;
using Serra.Core;
using Serra.Core.Catalog;
using Serra.Core.Imaging;
using Serra.Core.Oracles;
using Serra.Core.Platform;
using Serra.Core.Reporting;
using Serra.Core.Results;
using Serra.Core.Scoring;
using Serra.Core.Workloads;
using Serra.Policy;
using Xunit;

namespace Serra.Tests;

public class CommandLineTests
{
    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("with space", "\"with space\"")]
    [InlineData("", "\"\"")]
    [InlineData("quote\"inside", "\"quote\\\"inside\"")]
    [InlineData(@"C:\dir\", @"C:\dir\")]
    [InlineData(@"C:\my dir\", "\"C:\\my dir\\\\\"")]
    [InlineData(@"a\\""b", "\"a\\\\\\\\\\\"b\"")]
    public void Quotes_like_the_c_runtime_expects(string input, string expected)
    {
        CommandLine.Quote(input).Should().Be(expected);
    }

    [Fact]
    public void Always_quotes_the_executable()
    {
        CommandLine.Build(@"C:\a.exe", ["x", "y z"]).Should().Be("\"C:\\a.exe\" x \"y z\"");
    }
}

public class ExitCodeTests
{
    [Theory]
    [InlineData(0u, false)]
    [InlineData(3u, false)]
    [InlineData(0xC0000409u, true)]
    [InlineData(0xC0000142u, true)]
    [InlineData(0xC000013Au, false)]
    [InlineData(0x80000003u, true)]
    public void Classifies_crashes(uint code, bool crash) => ExitCodes.IsCrash(code).Should().Be(crash);

    [Fact]
    public void Describes_known_statuses() => ExitCodes.Describe(0xC0000409).Should().Contain("STATUS_STACK_BUFFER_OVERRUN");
}

public class PerceptualHashTests
{
    private static byte[] Gradient(int w, int h, bool reverse) =>
        [.. Enumerable.Range(0, w * h).Select(i => (byte)((reverse ? w - 1 - (i % w) : i % w) * 255 / (w - 1)))];

    [Fact]
    public void Identical_images_hash_identically_and_inverted_ones_are_far()
    {
        var a = PerceptualHash.Compute(Gradient(64, 48, false), 64, 48);
        var b = PerceptualHash.Compute(Gradient(64, 48, false), 64, 48);
        var c = PerceptualHash.Compute(Gradient(64, 48, true), 64, 48);
        PerceptualHash.Distance(a, b).Should().Be(0);
        PerceptualHash.Distance(a, c).Should().BeGreaterThan(48);
    }

    [Fact]
    public void Small_noise_moves_the_hash_little()
    {
        var img = Gradient(90, 80, false);
        var noisy = img.ToArray();
        noisy[100] = 0;
        noisy[2000] = 255;
        PerceptualHash.Distance(PerceptualHash.Compute(img, 90, 80), PerceptualHash.Compute(noisy, 90, 80)).Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public void Converts_bgra_to_luminance()
    {
        PerceptualHash.LuminanceFromBgra([255, 255, 255, 255, 0, 0, 0, 255], 2, 1, 8).Should().Equal(255, 0);
    }
}

public class PeImageTests
{
    private static MemoryStream Pe(ushort machine, ushort magic, ushort subsystem)
    {
        var bytes = new byte[0x200];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(bytes, 0x80);
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        BitConverter.GetBytes(magic).CopyTo(bytes, 0x98);
        BitConverter.GetBytes(subsystem).CopyTo(bytes, 0x98 + 68);
        return new MemoryStream(bytes);
    }

    [Fact]
    public void Reads_bitness_machine_and_subsystem()
    {
        var gui64 = PeImage.Read(Pe(0x8664, 0x20B, 2));
        gui64.Is64Bit.Should().BeTrue();
        gui64.IsGui.Should().BeTrue();
        gui64.MachineName.Should().Be("x64");
        var cui32 = PeImage.Read(Pe(0x14C, 0x10B, 3));
        cui32.Bitness.Should().Be(32);
        cui32.IsGui.Should().BeFalse();
    }

    [Fact]
    public void Rejects_non_pe_files()
    {
        var act = () => PeImage.Read(new MemoryStream(new byte[128]));
        act.Should().Throw<InvalidDataException>();
    }
}

public class OracleTests
{
    private static readonly MitigationCatalog Catalog = MitigationCatalog.LoadEmbedded();

    private static Workload Workload() => new() { Name = "w", Target = new TargetSpec { Executable = "w.exe" }, Oracles = { ScreenshotTolerance = 4 } };

    private static TrialRun Run(uint exit = 0, bool completed = true, string? value = "ok", ulong shot = 0, params MitigationEventRecord[] events) => new()
    {
        Id = "t",
        Purpose = "test",
        Launched = true,
        Completed = completed,
        ExitCode = exit,
        Enforced = ["ACG"],
        Events = events,
        Checkpoints = value is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["step1:value"] = value },
        Screenshots = new Dictionary<string, ulong> { ["main"] = shot },
    };

    [Fact]
    public void Builds_the_oracle_from_the_majority_and_counts_flakes()
    {
        var (oracle, failures) = OracleEvaluator.BuildOracle([Run(), Run(), Run(value: "other"), Run(completed: false)]);
        oracle.ExpectedExitCode.Should().Be(0u);
        oracle.Checkpoints["step1:value"].Should().Be("ok");
        failures.Should().Be(2);
    }

    [Fact]
    public void Matching_run_has_no_violations()
    {
        var (oracle, _) = OracleEvaluator.BuildOracle([Run()]);
        OracleEvaluator.Evaluate(Workload(), oracle, Run(shot: 0b11), Catalog).Should().BeEmpty("a 2-bit screenshot difference is within tolerance 4");
    }

    [Fact]
    public void Every_broken_oracle_is_reported()
    {
        var (oracle, _) = OracleEvaluator.BuildOracle([Run()]);
        var bad = Run(exit: 0xC0000409, value: "nope", shot: ulong.MaxValue,
            events: new MitigationEventRecord(2, DateTimeOffset.UtcNow, 1, "w.exe", "ACG", false, "ACG blocked w.exe")) with
        {
            Crashes = [new CrashSignal("exit status", 1, "w.exe", "fail fast")],
        };
        OracleEvaluator.Evaluate(Workload(), oracle, bad, Catalog).Select(v => v.Oracle)
            .Should().BeEquivalentTo("exit-code", "no-crash", "no-enforcement-event", "checkpoint", "screenshot");
    }

    [Fact]
    public void Events_for_mitigations_not_under_test_are_ignored_and_audit_events_never_fail()
    {
        var (oracle, _) = OracleEvaluator.BuildOracle([Run()]);
        var run = Run(events:
        [
            new MitigationEventRecord(12, DateTimeOffset.UtcNow, 1, "w.exe", "CIG", false, "CIG blocked"),
            new MitigationEventRecord(1, DateTimeOffset.UtcNow, 1, "w.exe", "ACG", true, "ACG would have blocked"),
        ]);
        OracleEvaluator.Evaluate(Workload(), oracle, run, Catalog).Should().BeEmpty();
    }

    [Fact]
    public void Launch_failure_is_a_single_violation()
    {
        var run = Run() with { Launched = false, LaunchError = "rejected" };
        OracleEvaluator.Evaluate(Workload(), new Oracle(), run, Catalog).Should().ContainSingle(v => v.Oracle == "launch");
    }
}

public class FleetAndReportTests
{
    private static readonly MitigationCatalog Catalog = MitigationCatalog.LoadEmbedded();

    private static SearchResult Result(string machine, params string[] enabled) => new()
    {
        App = "app",
        Executable = "app.exe",
        Machine = new MachineInfo(machine, 26100, 1, "24H2", "x64", true, true),
        FinalConfig = enabled,
        Mitigations = [.. Catalog.All.Select(m => new MitigationOutcome(m.Id, m.Name,
            enabled.Contains(m.Id) ? MitigationStatus.Enabled : MitigationStatus.Incompatible, m.Weight, "creation attribute",
            enabled.Contains(m.Id) ? [] : [new Evidence("failed-trial", "t0001", $"{m.Id} broke on {machine}")]))],
        Score = Scorer.Score(Catalog, enabled, 26100, 64, true),
    };

    [Fact]
    public void Merge_keeps_only_what_every_machine_proved()
    {
        var merged = FleetMerger.Merge([Result("m1", "ACG", "CIG", "CFG", "StrictCFG"), Result("m2", "ACG", "StrictCFG", "CIG")], Catalog, DateTimeOffset.UtcNow);
        var app = merged.Apps.Should().ContainSingle().Subject;
        app.Enabled.Should().BeEquivalentTo("ACG", "CIG");
        app.Constraints.Should().Contain(c => c.Mitigation == "CFG" && c.Machine == "m2" && c.Status == MitigationStatus.Incompatible);
        app.Constraints.Should().Contain(c => c.Mitigation == "StrictCFG" && c.Machine == "(all)" && c.Detail.Contains("CFG", StringComparison.Ordinal));
        app.Machines.Should().Equal("m1", "m2");
    }

    [Fact]
    public void Report_contains_status_evidence_and_score()
    {
        var result = Result("m1", "ACG");
        var html = ReportBuilder.BuildHtml(result, Catalog, DateTimeOffset.UnixEpoch);
        html.Should().Contain("<title>Serra report: app</title>").And.Contain("CIG broke on m1").And.Contain("Score breakdown");
        html.Should().Contain("prefers-color-scheme:dark");
        var doc = ReportBuilder.BuildDocument(result, Catalog, DateTimeOffset.UnixEpoch);
        doc.Mitigations.Single(m => m.Id == "ACG").Sources.Should().NotBeEmpty();
    }

    [Fact]
    public void Report_html_encodes_untrusted_text()
    {
        var result = Result("<script>alert(1)</script>", "ACG");
        ReportBuilder.BuildHtml(result, Catalog, DateTimeOffset.UnixEpoch).Should().NotContain("<script>alert(1)</script>");
    }

    [Fact]
    public void Workspace_rejects_unsafe_app_names_and_round_trips_results()
    {
        var act = () => Workspace.ValidateAppName("../evil");
        act.Should().Throw<ArgumentException>();

        var root = Path.Combine(Path.GetTempPath(), "serra-ws-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = new Workspace(root);
            ws.SaveSearch(Result("m1", "ACG"));
            ws.LoadSearch("app")!.FinalConfig.Should().Equal("ACG");
            ws.LoadBaseline("app").Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
