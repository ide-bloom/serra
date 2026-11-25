using System.CommandLine;
using Serra.Cli;

return await Cli.Build().Parse(args).InvokeAsync().ConfigureAwait(false);
