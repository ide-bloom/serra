using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serra.Core;
using Serra.Core.Catalog;
using Serra.Core.Json;
using Serra.Core.Platform;
using Serra.Core.Reporting;
using Serra.Core.Results;
using Serra.Core.Workloads;
using Serra.Launch;
using Serra.Observe;
using Serra.Policy;
using Serra.Search;
using Serra.Workload;

namespace Serra.Cli;

/// <summary>The <c>serra</c> command line.</summary>
internal static class Cli
{
    private static readonly Option<string?> WorkspaceOption = new("--workspace", "-w")
    {
        Description = "Workspace folder (workloads/ and runs/). Defaults to SERRA_WORKSPACE or the current directory.",
        Recursive = true,
    };

    private static readonly Option<string?> CatalogOption = new("--catalog")
    {
        Description = "Use this mitigation catalog file instead of the built-in one.",
        Recursive = true,
    };

    private static readonly Option<bool> VerboseOption = new("--verbose", "-v")
    {
        Description = "Show detailed progress.",
        Recursive = true,
    };

    public static RootCommand Build()
    {
        var root = new RootCommand("Serra finds the strongest set of exploit protections each application can run with, proves it by replaying a workload, and exports a deployable Exploit Protection policy.");
        root.Options.Add(WorkspaceOption);
        root.Options.Add(CatalogOption);
        root.Options.Add(VerboseOption);
        root.Subcommands.Add(CatalogCommand());
        root.Subcommands.Add(RecordCommand());
        root.Subcommands.Add(EditCommand());
        root.Subcommands.Add(BaselineCommand());
        root.Subcommands.Add(SearchCommand());
        root.Subcommands.Add(ReportCommand());
        root.Subcommands.Add(ExportCommand());
        root.Subcommands.Add(ApplyCommand());
        root.Subcommands.Add(RollbackCommand());
        root.Subcommands.Add(FleetCommand());
        root.Subcommands.Add(DoctorCommand());
        return root;
    }

    private sealed record Context(Workspace Workspace, MitigationCatalog Catalog, SerraSession Session, ILoggerFactory Logging, bool Verbose);

    private static Context Open(ParseResult result, bool recover = true)
    {
        var catalogPath = result.GetValue(CatalogOption);
        var catalog = catalogPath is null ? MitigationCatalog.LoadEmbedded() : MitigationCatalog.LoadFile(catalogPath);
        var errors = CatalogValidator.Validate(catalog);
        if (errors.Count > 0)
        {
            throw new InvalidDataException("The mitigation catalog is invalid:\n  " + string.Join("\n  ", errors));
        }

        var verbose = result.GetValue(VerboseOption);
        var logging = LoggerFactory.Create(b => b
            .AddSimpleConsole(o => { o.SingleLine = true; o.IncludeScopes = false; })
            .SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Warning));
        var workspace = Workspace.Resolve(result.GetValue(WorkspaceOption));
        var session = new SerraSession(workspace, catalog, logging);
        if (recover)
        {
            RecoverJournal(session);
        }

        return new Context(workspace, catalog, session, logging, verbose);
    }

    // Every start replays unfinished journal entries, so an interrupted trial never leaves settings behind.
    private static void RecoverJournal(SerraSession session)
    {
        var pending = session.Journal.Pending();
        if (pending.Count == 0)
        {
            return;
        }

        if (!Elevation.IsElevated)
        {
            Console.Error.WriteLine($"warning: {pending.Count} unfinished journal entr{(pending.Count == 1 ? "y" : "ies")} in {session.Journal.Directory}. Run any serra command from an elevated terminal to restore the settings they protect.");
            return;
        }

        var report = session.RecoverJournal();
        foreach (var entry in report?.Recovered ?? [])
        {
            Console.Error.WriteLine($"recovered: restored settings for {string.Join(", ", entry.Restore.Select(s => s.Image))} from interrupted {entry.Operation} {entry.Id}");
        }

        foreach (var (entry, error) in report?.Failed ?? [])
        {
            Console.Error.WriteLine($"error: could not recover journal entry {entry.Id}: {error}");
        }
    }

    private static Command Handle(Command command, Func<ParseResult, CancellationToken, Task<int>> action)
    {
        command.SetAction(async (result, ct) =>
        {
            try
            {
                return await action(result, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("cancelled");
                return 130;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException
                or UnauthorizedAccessException or ElevationRequiredException or CmdletException or WorkloadFormatException
                or LaunchRejectedException or KeyNotFoundException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
                return 1;
            }
        });
        return command;
    }

    private static Command CatalogCommand()
    {
        var markdown = new Option<bool>("--markdown") { Description = "Print docs/catalog.md." };
        var json = new Option<bool>("--json") { Description = "Print the catalog as JSON." };
        var command = new Command("catalog", "List the mitigations Serra knows on this Windows build.") { markdown, json };
        return Handle(command, (result, _) =>
        {
            var ctx = Open(result, recover: false);
            if (result.GetValue(markdown))
            {
                Console.Write(CatalogMarkdown.Render(ctx.Catalog));
                return Task.FromResult(0);
            }

            if (result.GetValue(json))
            {
                Console.WriteLine(JsonSerializer.Serialize(new CatalogDocument(ctx.Catalog.SchemaVersion, null, ctx.Catalog.All), SerraJsonContext.Default.CatalogDocument));
                return Task.FromResult(0);
            }

            var machine = SerraSession.DescribeMachine();
            Console.WriteLine($"Windows build {machine.Build}.{machine.Revision} ({machine.DisplayVersion}, {machine.Architecture}); shadow stack hardware: {(machine.ShadowStackHardware ? "yes" : "no")}; elevated: {(machine.Elevated ? "yes" : "no")}");
            Console.WriteLine();
            Console.WriteLine($"{"Id",-24} {"Applied as",-19} {"Audit",-6} {"Weight",6} {"Build",6}  Name");
            foreach (var m in ctx.Catalog.All)
            {
                var available = m.MinBuild <= machine.Build && (m.Hardware != "cet" || machine.ShadowStackHardware);
                var applied = m.Creation is null ? "per-image setting" : "creation attribute";
                var audit = m.Audit is { Predictive: true } ? "yes" : m.Audit is { Supported: true } ? "mode" : "no";
                Console.WriteLine($"{m.Id,-24} {applied,-19} {audit,-6} {m.Weight,6} {m.MinBuild,6}  {m.Name}{(available ? string.Empty : "  [not available here]")}");
                if (ctx.Verbose)
                {
                    Console.WriteLine($"    {m.Sources[0]}");
                }
            }

            Console.WriteLine();
            Console.WriteLine("Audit: 'yes' = audit mode with a Security-Mitigations event Serra uses for prediction; 'mode' = audit mode without an event. Docs: serra catalog --verbose.");
            return Task.FromResult(0);
        });
    }

    private static Command RecordCommand()
    {
        var exe = new Argument<string>("exe") { Description = "The program to record." };
        var name = new Option<string?>("--name", "-n") { Description = "Application name (defaults to the file name)." };
        var argsOption = new Option<string[]>("--arg") { Description = "Argument passed to the program (repeat for several).", AllowMultipleArgumentsPerToken = false };
        var stdin = new Option<string?>("--stdin") { Description = "File fed to a console program's standard input." };
        var outputs = new Option<string[]>("--output-file") { Description = "Output file a console program writes; its hash becomes a checkpoint (repeatable)." };
        var cwd = new Option<string?>("--cwd") { Description = "Working directory for the program." };
        var timeout = new Option<int>("--timeout") { Description = "Seconds one run may take.", DefaultValueFactory = _ => 60 };
        var runs = new Option<int>("--baseline-runs") { Description = "Unmitigated runs to establish the baseline.", DefaultValueFactory = _ => 5 };
        var gui = new Option<bool>("--gui") { Description = "Record as a GUI workload even if the program is a console program." };
        var command = new Command("record", "Launch a program and record a workload, then capture a baseline.") { exe, name, argsOption, stdin, outputs, cwd, timeout, runs, gui };
        return Handle(command, async (result, ct) =>
        {
            var ctx = Open(result);
            var path = Path.GetFullPath(result.GetValue(exe)!);
            var app = Workspace.ValidateAppName(result.GetValue(name) ?? Path.GetFileNameWithoutExtension(path));
            var request = new RecordRequest
            {
                Name = app,
                Executable = path,
                Arguments = result.GetValue(argsOption) ?? [],
                WorkingDirectory = result.GetValue(cwd),
                StdinFile = result.GetValue(stdin),
                OutputFiles = result.GetValue(outputs) ?? [],
                TimeoutSeconds = result.GetValue(timeout),
            };
            var target = ctx.Workspace.WorkloadPath(app);
            Core.Workloads.Workload workload;
            if (result.GetValue(gui) || Recorder.IsGui(path))
            {
                Console.WriteLine($"Recording {Path.GetFileName(path)}. Use the application; commands: c = checkpoint the focused element, t = checkpoint the window title, s = screenshot checkpoint, q = finish (closing the app also finishes).");
                workload = await Recorder.RecordGuiAsync(request, target, step => Console.WriteLine($"  + {step}"), ReadCommandAsync, ct).ConfigureAwait(false);
            }
            else
            {
                workload = await Recorder.RecordConsoleAsync(request, ct).ConfigureAwait(false);
                WorkloadYaml.Save(workload, target);
            }

            Console.WriteLine($"Workload written to {target}");
            await RunBaselineAsync(ctx, app, result.GetValue(runs), ct).ConfigureAwait(false);
            return 0;
        });
    }

    private static async Task<string?> ReadCommandAsync(CancellationToken ct)
    {
        var line = await Task.Run(Console.ReadLine, ct).ConfigureAwait(false);
        return line?.Trim().ToLowerInvariant() switch
        {
            null or "q" or "quit" => "stop",
            "c" => "checkpoint",
            "t" => "title",
            "s" => "screenshot",
            _ => null,
        };
    }

    private static Command EditCommand()
    {
        var app = new Argument<string>("app");
        var command = new Command("edit", "Open the workload YAML in your editor (VISUAL, EDITOR, or Notepad), then validate it.") { app };
        return Handle(command, async (result, ct) =>
        {
            var ctx = Open(result, recover: false);
            var path = ctx.Workspace.WorkloadPath(result.GetValue(app)!);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"No workload at {path}.");
            }

            var editor = Environment.GetEnvironmentVariable("VISUAL") ?? Environment.GetEnvironmentVariable("EDITOR") ?? "notepad.exe";
            var psi = new ProcessStartInfo(editor) { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            using (var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {editor}."))
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }

            WorkloadYaml.Load(path);
            Console.WriteLine($"{path} is valid. Re-run 'serra baseline {result.GetValue(app)}' if you changed expectations.");
            return 0;
        });
    }

    private static Command BaselineCommand()
    {
        var app = new Argument<string>("app");
        var runs = new Option<int>("--runs") { Description = "Number of unmitigated runs.", DefaultValueFactory = _ => 5 };
        var command = new Command("baseline", "Run the workload unmitigated N times to establish the oracle and the flake rate.") { app, runs };
        return Handle(command, async (result, ct) =>
        {
            var ctx = Open(result);
            var baseline = await RunBaselineAsync(ctx, result.GetValue(app)!, result.GetValue(runs), ct).ConfigureAwait(false);
            return baseline.Failures == baseline.Runs ? 1 : 0;
        });
    }

    private static async Task<BaselineResult> RunBaselineAsync(Context ctx, string app, int runs, CancellationToken ct)
    {
        Console.WriteLine($"Baseline: {runs} unmitigated run(s) of {app}");
        var progress = new SyncProgress<TrialRun>(run =>
            Console.WriteLine($"  {run.Id}: {(run.Passed ? "completed" : "FAILED")} in {run.DurationMs:0} ms{(run.ExitCode is { } c ? $", exit {ExitCodes.Describe(c)}" : string.Empty)}{FirstFailure(run)}"));
        var baseline = await ctx.Session.BaselineAsync(app, runs, progress, ct).ConfigureAwait(false);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Flake rate {baseline.FlakeRate:P0} ({baseline.Failures}/{baseline.Runs}); oracle: exit {(baseline.Oracle.ExpectedExitCode is { } e ? ExitCodes.Describe(e) : "none")}, {baseline.Oracle.Checkpoints.Count} checkpoint(s), {baseline.Oracle.Screenshots.Count} screenshot(s)."));
        if (baseline.Failures == baseline.Runs)
        {
            Console.Error.WriteLine("error: the workload never completed unmitigated. Fix it with 'serra edit' before searching.");
        }

        return baseline;
    }

    private static string FirstFailure(TrialRun run) =>
        run.Steps.FirstOrDefault(s => !s.Passed) is { } s ? $" ({s.Step}: {s.Detail})" : run.LaunchError is { } e ? $" ({e})" : string.Empty;

    private static Command SearchCommand()
    {
        var app = new Argument<string>("app");
        var budget = new Option<double>("--budget") { Description = "Time budget in minutes.", DefaultValueFactory = _ => 30 };
        var runs = new Option<int>("--runs-per-config") { Description = "Passing runs a configuration needs.", DefaultValueFactory = _ => 3 };
        var include = new Option<string[]>("--include") { Description = "Only consider these mitigations (comma-separated ids).", AllowMultipleArgumentsPerToken = true };
        var exclude = new Option<string[]>("--exclude") { Description = "Never consider these mitigations (comma-separated ids).", AllowMultipleArgumentsPerToken = true };
        var mode = new Option<string>("--trial-mode") { Description = "auto: creation attributes where possible; image: per-image settings for everything (covers child processes of the same image, needs elevation).", DefaultValueFactory = _ => "auto" };
        mode.AcceptOnlyFromAmong("auto", "image");
        var noAudit = new Option<bool>("--no-audit") { Description = "Skip audit-mode prediction." };
        var command = new Command("search", "Find the strongest compatible mitigation configuration.") { app, budget, runs, include, exclude, mode, noAudit };
        return Handle(command, async (result, ct) =>
        {
            var ctx = Open(result);
            var name = result.GetValue(app)!;
            var includeIds = SplitIds(result.GetValue(include), ctx.Catalog);
            var request = new SearchRequest
            {
                App = name,
                Budget = TimeSpan.FromMinutes(result.GetValue(budget)),
                RunsPerConfig = result.GetValue(runs),
                Include = includeIds.Count == 0 ? null : includeIds,
                Exclude = SplitIds(result.GetValue(exclude), ctx.Catalog),
                PerImageOnly = result.GetValue(mode) == "image",
                AuditPrediction = !result.GetValue(noAudit),
            };
            var lastPhase = string.Empty;
            var progress = new SyncProgress<SearchProgress>(p =>
            {
                if (p.Phase != lastPhase)
                {
                    lastPhase = p.Phase;
                    Console.WriteLine($"[{p.Elapsed:mm\\:ss}] {p.Phase}");
                }

                if (p.LastRun is { } run)
                {
                    var config = run.Audited.Count > 0 ? $"audit {{{string.Join(", ", run.Audited)}}}" : $"{{{string.Join(", ", run.Enforced)}}}";
                    var why = run.Passed ? string.Empty : run.Violations is [var v, ..] ? $" ({v.Oracle}: {v.Actual})" : string.Empty;
                    Console.WriteLine($"  {run.Id} {(run.Passed ? "pass" : "FAIL")} {config}{why}  [{p.ConfigurationsTried} configs, {p.Remaining:mm\\:ss} left]");
                }
            });

            var searchResult = await ctx.Session.SearchAsync(request, progress, ct).ConfigureAwait(false);
            PrintSearchSummary(searchResult);
            WriteReports(ctx, searchResult);
            return 0;
        });
    }

    private static HashSet<string> SplitIds(string[]? values, MitigationCatalog catalog) =>
        (values ?? []).SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(id => catalog[id].Id).ToHashSet(StringComparer.Ordinal);

    private static void PrintSearchSummary(SearchResult result)
    {
        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Hardening score {result.Score.Percent:0.#}% ({result.Score.Achieved}/{result.Score.Maximum}) for {result.Executable}; {result.Runs.Count} runs, {result.Verdicts.Count} configurations."));
        if (result.BudgetExhausted)
        {
            Console.WriteLine($"Budget exhausted: reporting the best proven configuration. Untested: {string.Join(", ", result.Untested)}");
        }

        foreach (var group in result.Mitigations.GroupBy(m => m.Status).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {group.Key}: {string.Join(", ", group.Select(m => m.Id))}");
            if (group.Key is MitigationStatus.Incompatible or MitigationStatus.Blocked)
            {
                foreach (var m in group)
                {
                    var e = m.Evidence.Count > 0 ? m.Evidence[0] : null;
                    Console.WriteLine($"      {m.Id}: {e?.Detail}");
                }
            }
        }
    }

    private static void WriteReports(Context ctx, SearchResult result)
    {
        var now = DateTimeOffset.UtcNow;
        var html = ctx.Workspace.ReportHtmlPath(result.App);
        Directory.CreateDirectory(Path.GetDirectoryName(html)!);
        File.WriteAllText(html, ReportBuilder.BuildHtml(result, ctx.Catalog, now));
        Workspace.WriteJson(ctx.Workspace.ReportJsonPath(result.App), ReportBuilder.BuildDocument(result, ctx.Catalog, now), SerraJsonContext.Default.ReportDocument);
        Console.WriteLine($"Report: {html}");
    }

    private static Command ReportCommand()
    {
        var app = new Argument<string>("app");
        var command = new Command("report", "Build the HTML and JSON report from the last search.") { app };
        return Handle(command, (result, _) =>
        {
            var ctx = Open(result, recover: false);
            var name = result.GetValue(app)!;
            var search = ctx.Workspace.LoadSearch(name) ?? throw new InvalidOperationException($"No search result for '{name}'. Run 'serra search {name}' first.");
            WriteReports(ctx, search);
            Console.WriteLine($"JSON:   {ctx.Workspace.ReportJsonPath(name)}");
            return Task.FromResult(0);
        });
    }

    private static Command ExportCommand()
    {
        var apps = new Option<string[]>("--apps") { Description = "Applications to include (comma-separated; default: all with a search result).", AllowMultipleArgumentsPerToken = true };
        var output = new Option<string>("--out", "-o") { Description = "Policy file to write.", Required = true };
        var command = new Command("export", "Write the Exploit Protection XML for the proven configurations.") { apps, output };
        return Handle(command, (result, _) =>
        {
            var ctx = Open(result, recover: false);
            var names = (result.GetValue(apps) ?? []).SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
            var proven = ctx.Session.ProvenConfigurations(names.Count == 0 ? null : names);
            foreach (var missing in names.Except(proven.Select(p => p.App), StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"No search result for '{missing}'.");
            }

            var doc = ExploitProtectionXml.BuildDocument(proven.Select(p => (p.Executable, (IEnumerable<string>)p.Enabled)), ctx.Catalog);
            var path = Path.GetFullPath(result.GetValue(output)!);
            File.WriteAllText(path, ExploitProtectionXml.Write(doc));
            Console.WriteLine($"Wrote {doc.Apps.Count} application(s) to {path}");
            foreach (var (app, exe, enabled) in proven)
            {
                Console.WriteLine($"  {exe} ({app}): {(enabled.Count == 0 ? "nothing proven; omitted" : string.Join(", ", enabled))}");
            }

            Console.WriteLine("Deploy with: serra apply, Set-ProcessMitigation -PolicyFilePath, Intune (Endpoint security > Attack surface reduction > Exploit Protection), or Group Policy (Use a common set of exploit protection settings).");
            return Task.FromResult(0);
        });
    }

    private static Command ApplyCommand()
    {
        var policy = new Argument<string>("policy") { Description = "Exploit Protection XML file." };
        var command = new Command("apply", "Apply a policy to this machine, with a journal and a backup of the current settings.") { policy };
        return Handle(command, async (result, ct) =>
        {
            Open(result);
            var entry = await PolicyService.CreateDefault().ApplyAsync(result.GetValue(policy)!, ct).ConfigureAwait(false);
            Console.WriteLine($"Applied {entry.PolicyPath} to {entry.Note}. Backup: {entry.BackupDirectory}");
            Console.WriteLine($"Undo with: serra rollback   (journal entry {entry.Id})");
            return 0;
        });
    }

    private static Command RollbackCommand()
    {
        var id = new Option<string?>("--id") { Description = "Journal id of the apply to undo (default: the latest)." };
        var command = new Command("rollback", "Restore the per-image settings saved before the last apply, exactly.") { id };
        return Handle(command, (result, _) =>
        {
            Open(result);
            var entry = PolicyService.CreateDefault().Rollback(result.GetValue(id));
            Console.WriteLine($"Rolled back {entry.RollsBack}: restored {string.Join(", ", entry.Restore.Select(s => s.Image))}.");
            return Task.FromResult(0);
        });
    }

    private static Command FleetCommand()
    {
        var inputs = new Argument<string[]>("results") { Description = "search.json files from several machines.", Arity = ArgumentArity.OneOrMore };
        var output = new Option<string?>("--out", "-o") { Description = "Write the merged result as JSON." };
        var policy = new Option<string?>("--policy") { Description = "Also write the merged Exploit Protection XML." };
        var merge = new Command("merge", "Merge results from several machines, keeping only what is proven safe everywhere.") { inputs, output, policy };
        Handle(merge, (result, _) =>
        {
            var ctx = Open(result, recover: false);
            var results = result.GetValue(inputs)!.Select(path => Workspace.ReadJson(path, SerraJsonContext.Default.SearchResult)
                ?? throw new InvalidDataException($"{path} is not a search result.")).ToList();
            var merged = FleetMerger.Merge(results, ctx.Catalog, DateTimeOffset.UtcNow);
            foreach (var app in merged.Apps)
            {
                Console.WriteLine($"{app.Executable} ({app.Machines.Count} machine(s): {string.Join(", ", app.Machines)})");
                Console.WriteLine($"  enabled everywhere: {(app.Enabled.Count == 0 ? "none" : string.Join(", ", app.Enabled))}");
                foreach (var c in app.Constraints)
                {
                    Console.WriteLine($"  {c.Mitigation} held back by {c.Machine} ({c.Status}): {c.Detail}");
                }
            }

            if (result.GetValue(output) is { } outPath)
            {
                Workspace.WriteJson(outPath, merged, PolicyJsonContext.Default.FleetMergeResult);
                Console.WriteLine($"Merged result: {Path.GetFullPath(outPath)}");
            }

            if (result.GetValue(policy) is { } policyPath)
            {
                var doc = ExploitProtectionXml.BuildDocument(merged.Apps.Select(a => (a.Executable, (IEnumerable<string>)a.Enabled)), ctx.Catalog);
                File.WriteAllText(policyPath, ExploitProtectionXml.Write(doc));
                Console.WriteLine($"Merged policy: {Path.GetFullPath(policyPath)}");
            }

            return Task.FromResult(0);
        });
        return new Command("fleet", "Combine results from several machines.") { merge };
    }

    private static Command DoctorCommand()
    {
        var command = new Command("doctor", "Check build support, privileges and event provider access.");
        return Handle(command, (result, _) =>
        {
            var ctx = Open(result);
            var machine = SerraSession.DescribeMachine();
            var problems = 0;
            void Check(bool ok, string what, string detail, bool required = false)
            {
                Console.WriteLine($"  [{(ok ? " ok " : required ? "FAIL" : "warn")}] {what}: {detail}");
                if (!ok && required)
                {
                    problems++;
                }
            }

            Console.WriteLine("Serra doctor");
            Check(machine.Build >= 22000, "Windows build", $"{machine.Build}.{machine.Revision} {machine.DisplayVersion} ({machine.Architecture}); Serra targets Windows 11", required: true);
            Check(machine.Elevated, "Elevation", machine.Elevated ? "elevated" : "not elevated: per-image trials, audit prediction (except shadow stacks), apply and rollback are unavailable");
            Check(machine.ShadowStackHardware, "Shadow stacks", machine.ShadowStackHardware ? "user-mode shadow stacks available" : "not available; hardware-enforced stack protection will be skipped");
            Check(ProcessMitigationCmdlets.ModuleAvailable(), "ProcessMitigations module", ProcessMitigationCmdlets.ModuleAvailable() ? "present" : "missing", required: true);
            var kernel = EventLogReader.CanRead(MitigationEventParser.KernelChannel);
            Check(kernel, "Security-Mitigations events", kernel ? $"{MitigationEventParser.KernelChannel} readable" : "cannot read the Security-Mitigations log; enforcement events will not be observed", required: true);
            Check(EventLogReader.CanRead("Application"), "Application log", "used for Application Error and WER crash events");
            Check(GuiDriverClient.Locate() is not null, "UI Automation host", GuiDriverClient.Locate() ?? "serra-uia.exe not found; GUI workloads unavailable");
            var probe = Path.Combine(Environment.SystemDirectory, "whoami.exe");
            var attr = TrialLauncher.Probe(probe, CreationAttributes.Compose(ctx.Catalog, ["BottomUpASLR"]));
            Check(attr is null, "Creation attributes", attr ?? "CreateProcess accepts mitigation policy attributes", required: true);
            try
            {
                Directory.CreateDirectory(ctx.Session.Journal.Directory);
                var pending = ctx.Session.Journal.Pending().Count;
                Check(pending == 0, "Journal", $"{ctx.Session.Journal.Directory}; {pending} unfinished entr{(pending == 1 ? "y" : "ies")}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Check(false, "Journal", ex.Message, required: true);
            }

            Console.WriteLine(problems == 0 ? "No blocking problems." : $"{problems} blocking problem(s).");
            return Task.FromResult(problems == 0 ? 0 : 1);
        });
    }

    /// <summary>Invokes the handler on the reporting thread; Progress&lt;T&gt; would post to the thread pool and reorder output.</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
