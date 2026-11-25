using AwesomeAssertions;
using Serra.Core.Catalog;
using Serra.Core.Platform;
using Serra.Launch;
using Serra.Observe;
using Serra.Policy;
using Xunit;

namespace Serra.IntegrationTests;

/// <summary>Checks against real Windows behavior that do not need elevation.</summary>
public class WindowsInteropTests
{
    private static readonly MitigationCatalog Catalog = TestEnvironment.Catalog;

    [Fact]
    public async Task Exported_policy_is_accepted_by_set_processmitigation_isvalid()
    {
        var doc = ExploitProtectionXml.BuildDocument([("ann-clean.exe", Catalog.All.Select(m => m.Id)), ("ann-jit.exe", ["CIG", "CFG"])], Catalog);
        var path = Path.Combine(Path.GetTempPath(), $"serra-policy-{Guid.NewGuid():N}.xml");
        await File.WriteAllTextAsync(path, ExploitProtectionXml.Write(doc), TestContext.Current.CancellationToken);
        try
        {
            (await new ProcessMitigationCmdlets().IsValidAsync(path, TestContext.Current.CancellationToken)).Should().BeTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Parses_and_rewrites_this_machines_registry_export()
    {
        var path = Path.Combine(Path.GetTempPath(), $"serra-export-{Guid.NewGuid():N}.xml");
        try
        {
            await new ProcessMitigationCmdlets().ExportRegistryConfigAsync(path, TestContext.Current.CancellationToken);
            var doc = ExploitProtectionXml.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            doc.HasSystemConfig = false;
            var again = ExploitProtectionXml.Parse(ExploitProtectionXml.Write(doc));
            again.Apps.Should().HaveSameCount(doc.Apps);
            foreach (var app in doc.Apps)
            {
                ExploitProtectionXml.ToMitigations(again.Find(app.Executable)!, Catalog).Should().BeEquivalentTo(ExploitProtectionXml.ToMitigations(app, Catalog));
                again.Find(app.Executable)!.Settings.Should().BeEquivalentTo(app.Settings);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void This_build_accepts_the_creation_attributes_in_the_catalog()
    {
        var target = Path.Combine(Environment.SystemDirectory, "whoami.exe");
        var build = Environment.OSVersion.Version.Build;
        foreach (var m in Catalog.All.Where(m => m.Creation is not null && m.MinBuild <= build && m.Bitness.Contains(64)))
        {
            if (m.Hardware == "cet" && !ShadowStackSupport.Available)
            {
                continue;
            }

            TrialLauncher.Probe(target, CreationAttributes.Compose(Catalog, Catalog.WithRequirements([m.Id]))).Should().BeNull($"{m.Id} should be accepted by CreateProcess");
        }
    }

    [Fact]
    public async Task Acg_blocks_ann_jit_and_the_observer_attributes_the_enforcement_event()
    {
        var apps = TestEnvironment.RequireTestApps();
        var ct = TestContext.Current.CancellationToken;
        using var process = TrialLauncher.Start(new LaunchSpec
        {
            Executable = Path.Combine(apps, "ann-jit.exe"),
            WorkingDirectory = apps,
            Attributes = CreationAttributes.Compose(Catalog, ["ACG"]),
            RedirectStdio = true,
            NoWindow = true,
        });
        process.StandardInput!.Dispose();
        var output = await new StreamReader(process.StandardOutput!).ReadToEndAsync(ct);
        (await process.WaitForExitAsync(TimeSpan.FromSeconds(30), ct)).Should().BeTrue();
        process.ExitCode.Should().Be(3u, output);
        output.Should().Contain("blocked");

        var observation = await new TrialObserver(Catalog).CollectAsync(process.Started, DateTimeOffset.UtcNow, process.Processes, process.ProcessIds, anomalous: true, ct);
        observation.Events.Should().Contain(e => e.EventId == 2 && e.MitigationId == "ACG" && !e.IsAudit);
    }

    [Fact]
    public async Task Job_tracks_the_whole_process_tree()
    {
        var apps = TestEnvironment.RequireTestApps();
        var ct = TestContext.Current.CancellationToken;
        using var process = TrialLauncher.Start(new LaunchSpec { Executable = Path.Combine(apps, "ann-spawn.exe"), WorkingDirectory = apps, RedirectStdio = true, NoWindow = true });
        process.StandardInput!.Dispose();
        _ = await new StreamReader(process.StandardOutput!).ReadToEndAsync(ct);
        await process.WaitForTreeAsync(TimeSpan.FromSeconds(30), ct);
        var tree = process.Processes;
        tree.Should().HaveCount(2);
        tree[1].ParentProcessId.Should().Be(tree[0].ProcessId);
        tree.Should().OnlyContain(p => p.ExitCode == 0u && p.ImagePath.EndsWith("ann-spawn.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Event_parser_reads_real_security_mitigations_events()
    {
        var events = EventLogReader.Query(MitigationEventParser.KernelChannel, "*", max: 20);
        Assert.SkipWhen(events.Count == 0, "This machine's Security-Mitigations log is empty.");
        foreach (var xml in events)
        {
            var raw = MitigationEventParser.ParseXml(xml);
            raw.EventId.Should().BePositive();
            var record = MitigationEventParser.ToRecord(raw, Catalog);
            record.Detail.Should().NotBeNullOrEmpty();
        }
    }

    [Fact]
    public void Exit_status_of_a_mitigation_kill_is_classified_as_a_crash()
    {
        ExitCodes.IsCrash(0xC0000142).Should().BeTrue();
    }
}
