using System.Globalization;
using Serra.Core;
using Serra.Core.Json;
using Serra.Core.Results;
using Serra.Core.Workloads;
using Serra.Workload.Uia;

// serra-uia replay --pid <pid> --workload <file.yaml> --out <result.json>
// serra-uia record --pid <pid> --name <app> --executable <exe> --out <file.yaml> [--arg <a>]...
try
{
    if (args.Length == 0)
    {
        Console.Error.WriteLine("usage: serra-uia replay|record --pid <pid> ...");
        return 2;
    }

    var options = ParseOptions(args.Skip(1).ToArray());
    var pid = int.Parse(Required(options, "pid")[0], CultureInfo.InvariantCulture);
    switch (args[0])
    {
        case "replay":
            {
                var workload = WorkloadYaml.Load(Required(options, "workload")[0]);
                using var replayer = new Replayer(workload, pid);
                GuiReplayResult result;
                try
                {
                    result = replayer.Run();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    result = new GuiReplayResult { Error = $"{ex.GetType().Name}: {ex.Message}" };
                }

                Workspace.WriteJson(Required(options, "out")[0], result, SerraJsonContext.Default.GuiReplayResult);
                return 0;
            }

        case "record":
            {
                using var recorder = new GuiRecorder(pid, Required(options, "name")[0], Required(options, "executable")[0],
                    options.GetValueOrDefault("arg") ?? []);
                var workload = recorder.Run(Console.In, line => Console.Out.WriteLine("STEP " + line));
                WorkloadYaml.Save(workload, Required(options, "out")[0]);
                return 0;
            }

        default:
            Console.Error.WriteLine($"unknown command '{args[0]}'");
            return 2;
    }
}
catch (Exception ex) when (ex is not OutOfMemoryException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static Dictionary<string, List<string>> ParseOptions(string[] args)
{
    var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    for (var i = 0; i + 1 < args.Length; i += 2)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"unexpected argument '{args[i]}'");
        }

        var key = args[i][2..];
        if (!result.TryGetValue(key, out var list))
        {
            result[key] = list = [];
        }

        list.Add(args[i + 1]);
    }

    return result;
}

static List<string> Required(Dictionary<string, List<string>> options, string key) =>
    options.TryGetValue(key, out var v) ? v : throw new ArgumentException($"--{key} is required");
