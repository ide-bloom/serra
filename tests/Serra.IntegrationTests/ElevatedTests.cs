using System.Collections.Immutable;
using System.Diagnostics;
using AwesomeAssertions;
using Serra.Core.Catalog;
using Serra.Observe.Etw;
using Serra.Policy;
using Serra.Search;
using Serra.Workload;
using Xunit;

namespace Serra.IntegrationTests;

/// <summary>
/// Tests that change machine settings: per-image audit and trial settings, policy apply and rollback,
/// and journal recovery. They skip unless the terminal is elevated, and they compare Image File
/// Execution Options before and after so they never leave anything behind.
/// </summary>
public class ElevatedTests
{
    private static readonly MitigationCatalog Catalog = TestEnvironment.Catalog;
    private static readonly string[] TestImages = ["ann-clean.exe", "ann-jit.exe", "ann-spawn.exe", "ann-loader.exe", "ann-gui.exe", "ann-remote.exe"];

    public static TheoryData<string> Apps => ["ann-jit", "ann-spawn", "ann-loader", "ann-gui", "ann-remote", "ann-clean"];

    [Theory]
    [MemberData(nameof(Apps))]
    public async Task Audit_prediction_flags_the_expected_mitigations(string app)
    {
        Assert.SkipUnless(TestEnvironment.Elevated, TestEnvironment.NeedsElevation);
        var apps = TestEnvironment.RequireTestApps();
        if (app == "ann-remote")
        {
            var plugin = TestEnvironment.RemotePluginPath(apps);
            Assert.SkipWhen(plugin is null, "No network path to ann-plugin.dll.");
            Environment.SetEnvironmentVariable("SERRA_ANN_REMOTE_PLUGIN", plugin);
        }

        var store = new RegistryImageSettingsStore();
        var before = store.Capture(app + ".exe");
        using var ws = TestEnvironment.CreateWorkspace(app);
        var workload = ws.Session.Workspace.LoadWorkload(app);
        var plan = ws.Session.Plan(workload, new SearchRequest { App = app }, SerraSession.DescribeMachine());
        var executor = new WorkloadTrialExecutor(workload, Catalog, null, plan.Methods, ws.Session.Journal);

        var run = await executor.RunAsync(new TrialRequest([], plan.AuditCandidates, "audit prediction"), TestContext.Current.CancellationToken);

        var flagged = run.Events.Where(e => e.IsAudit && e.MitigationId is not null).Select(e => e.MitigationId!).ToHashSet();
        var expected = TestEnvironment.Expected()[app];
        foreach (var id in expected.AuditPredicted)
        {
            flagged.Should().Contain(id, $"audit mode should predict that {id} breaks {app}");
        }

        // Audit can over-report: Windows writes ACG audit events (event 1) for every test application,
        // although only ann-jit fails under enforced ACG. The search re-tries every flagged mitigation in
        // enforce mode during minimization, so each extra flag must pass when actually enforced.
        foreach (var extra in flagged.Except(expected.Incompatible))
        {
            var enforced = await executor.RunAsync(new TrialRequest(Catalog.Set([extra]), [], $"confirm {extra}"), TestContext.Current.CancellationToken);
            enforced.Passed.Should().BeTrue($"{extra} was flagged by audit but {app} is compatible with it");
            enforced.Events.Should().NotContain(e => !e.IsAudit && e.MitigationId == extra);
        }

        store.Capture(app + ".exe").Should().BeEquivalentTo(before, "audit settings are temporary");
    }

    [Fact]
    public async Task Export_apply_rollback_leaves_per_image_settings_exactly_as_before()
    {
        Assert.SkipUnless(TestEnvironment.Elevated, TestEnvironment.NeedsElevation);
        var ct = TestContext.Current.CancellationToken;
        using var ws = TestEnvironment.CreateWorkspace();
        var store = new RegistryImageSettingsStore();
        var cmdlets = new ProcessMitigationCmdlets();
        var before = TestImages.Select(store.Capture).ToList();

        var expected = TestEnvironment.Expected();
        var allTestable = Catalog.All.Where(m => m.Bitness.Contains(64) && m.Hardware is null).Select(m => m.Id).ToList();
        var apps = TestImages.Select(exe => (exe, (IEnumerable<string>)Catalog.DropUnsatisfied(allTestable.Except(expected[Path.GetFileNameWithoutExtension(exe)].Incompatible)))).ToList();
        var policyPath = Path.Combine(ws.Root, "policy.xml");
        await File.WriteAllTextAsync(policyPath, ExploitProtectionXml.Write(ExploitProtectionXml.BuildDocument(apps, Catalog)), ct);

        var service = new PolicyService(ws.Session.Journal, store, cmdlets, Path.Combine(ws.Root, "backups"));
        var applied = await service.ApplyAsync(policyPath, ct);
        try
        {
            // Round trip through Windows: what the cmdlet imported must come back out of the registry export.
            var exportPath = Path.Combine(ws.Root, "after.xml");
            await cmdlets.ExportRegistryConfigAsync(exportPath, ct);
            var exported = ExploitProtectionXml.Parse(await File.ReadAllTextAsync(exportPath, ct));
            foreach (var (exe, enabled) in apps)
            {
                ExploitProtectionXml.ToMitigations(exported.Find(exe)!, Catalog).Should().BeEquivalentTo(enabled, $"{exe} after import");
            }

            File.Exists(Path.Combine(applied.BackupDirectory!, "before.xml")).Should().BeTrue();
            File.Exists(Path.Combine(applied.BackupDirectory!, "snapshots.json")).Should().BeTrue();
        }
        finally
        {
            service.Rollback(applied.Id);
        }

        TestImages.Select(store.Capture).Should().BeEquivalentTo(before, o => o.WithStrictOrdering());
        ws.Session.Journal.Get(applied.Id)!.State.Should().Be(JournalState.RolledBack);
    }

    [Fact]
    public async Task Interrupted_trial_is_recovered_by_the_journal_on_the_next_start()
    {
        Assert.SkipUnless(TestEnvironment.Elevated, TestEnvironment.NeedsElevation);
        var apps = TestEnvironment.RequireTestApps();
        var serra = TestEnvironment.SerraExe();
        var ct = TestContext.Current.CancellationToken;
        using var ws = TestEnvironment.CreateWorkspace("ann-clean");
        await ws.Session.BaselineAsync("ann-clean", 2, null, ct);
        var store = new RegistryImageSettingsStore();
        var before = store.Capture("ann-clean.exe");

        // Every mitigation as a per-image setting, so trials keep changing Image File Execution Options.
        var psi = new ProcessStartInfo(serra) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "search", "ann-clean", "--trial-mode", "image", "--no-audit", "--workspace", ws.Root })
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["SERRA_DATA_DIR"] = Environment.GetEnvironmentVariable("SERRA_DATA_DIR");
        psi.Environment["SERRA_TESTAPPS"] = apps;
        using (var process = Process.Start(psi)!)
        {
            _ = process.StandardOutput.ReadToEndAsync(ct);
            _ = process.StandardError.ReadToEndAsync(ct);
            var deadline = DateTime.UtcNow.AddMinutes(2);
            while (!ws.Session.Journal.Pending().Any(e => e.Operation == JournalOperation.ImageTrial) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, ct);
            }

            ws.Session.Journal.Pending().Should().Contain(e => e.Operation == JournalOperation.ImageTrial, "a trial should be in progress");
            await Task.Delay(1500, ct); // let Set-ProcessMitigation apply the setting
            process.Kill(entireProcessTree: true); // simulate a crash or power loss mid-trial
            await process.WaitForExitAsync(ct);
        }

        store.Capture("ann-clean.exe").Should().NotBeEquivalentTo(before, "the killed trial left its per-image settings behind");

        // The next start of serra replays the journal.
        var doctor = new ProcessStartInfo(serra, "doctor") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        doctor.Environment["SERRA_DATA_DIR"] = Environment.GetEnvironmentVariable("SERRA_DATA_DIR");
        using (var next = Process.Start(doctor)!)
        {
            var stderr = await next.StandardError.ReadToEndAsync(ct);
            await next.WaitForExitAsync(ct);
            stderr.Should().Contain("recovered");
        }

        store.Capture("ann-clean.exe").Should().BeEquivalentTo(before);
        ws.Session.Journal.Pending().Should().BeEmpty();
        ws.Session.Journal.List().Should().Contain(e => e.State == JournalState.Recovered);
    }

    [Fact]
    public async Task Etw_monitor_sees_enforcement_events_live()
    {
        Assert.SkipUnless(TestEnvironment.Elevated, "Real-time ETW sessions need elevation.");
        var apps = TestEnvironment.RequireTestApps();
        var ct = TestContext.Current.CancellationToken;
        using var monitor = EtwMitigationMonitor.TryStart(Catalog, processEvents: false)!;
        var seen = new TaskCompletionSource<int>();
        monitor.MitigationEventReceived += e =>
        {
            if (e.MitigationId == "ACG")
            {
                seen.TrySetResult(e.EventId);
            }
        };
        await Task.Delay(1000, ct); // session start-up

        using var process = Serra.Launch.TrialLauncher.Start(new Serra.Launch.LaunchSpec
        {
            Executable = Path.Combine(apps, "ann-jit.exe"),
            WorkingDirectory = apps,
            Attributes = CreationAttributes.Compose(Catalog, ["ACG"]),
            RedirectStdio = true,
            NoWindow = true,
        });
        process.StandardInput!.Dispose();
        await process.WaitForExitAsync(TimeSpan.FromSeconds(30), ct);

        (await seen.Task.WaitAsync(TimeSpan.FromSeconds(15), ct)).Should().Be(2);
    }

    [Fact]
    public async Task Per_image_trial_scope_restores_settings_after_use()
    {
        Assert.SkipUnless(TestEnvironment.Elevated, TestEnvironment.NeedsElevation);
        using var ws = TestEnvironment.CreateWorkspace();
        var store = new RegistryImageSettingsStore();
        var before = store.Capture("ann-clean.exe");
        await using (await ImageTrialScope.ApplyAsync(ws.Session.Journal, store, new ProcessMitigationCmdlets(), "ann-clean.exe",
            ImmutableArray.Create("BlockDynamicCode", "EnableExportAddressFilter"), TestContext.Current.CancellationToken))
        {
            store.Capture("ann-clean.exe").Should().NotBeEquivalentTo(before);
        }

        store.Capture("ann-clean.exe").Should().BeEquivalentTo(before);
    }
}
