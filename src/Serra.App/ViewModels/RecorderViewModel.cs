using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Serra.Core;
using Serra.Core.Workloads;
using Serra.Workload;

namespace Serra.App.ViewModels;

/// <summary>Records a workload. GUI programs stream their steps live; console programs are run once.</summary>
public sealed class RecorderViewModel : ObservableObject
{
    private readonly AppServices _services;
    private Channel<string>? _commands;
    private string _executable = string.Empty;
    private string _name = string.Empty;
    private string _arguments = string.Empty;
    private string _status = "Choose a program to record.";
    private bool _recording;

    public RecorderViewModel(AppServices services)
    {
        _services = services;
        BrowseCommand = new RelayCommand(Browse, () => !Recording);
        StartCommand = new AsyncCommand(RecordAsync, () => !Recording && File.Exists(Executable));
        CheckpointCommand = new RelayCommand(() => Send("checkpoint"), () => Recording);
        TitleCommand = new RelayCommand(() => Send("title"), () => Recording);
        ScreenshotCommand = new RelayCommand(() => Send("screenshot"), () => Recording);
        StopCommand = new RelayCommand(() => Send("stop"), () => Recording);
    }

    public ObservableCollection<string> Steps { get; } = [];

    public string Executable
    {
        get => _executable;
        set
        {
            if (Set(ref _executable, value) && string.IsNullOrEmpty(Name))
            {
                Name = Path.GetFileNameWithoutExtension(value);
            }
        }
    }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string Arguments
    {
        get => _arguments;
        set => Set(ref _arguments, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool Recording
    {
        get => _recording;
        private set => Set(ref _recording, value);
    }

    public ICommand BrowseCommand { get; }

    public ICommand StartCommand { get; }

    public ICommand CheckpointCommand { get; }

    public ICommand TitleCommand { get; }

    public ICommand ScreenshotCommand { get; }

    public ICommand StopCommand { get; }

    private void Browse()
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Program to record" };
        if (dialog.ShowDialog() == true)
        {
            Executable = dialog.FileName;
        }
    }

    private void Send(string command) => _commands?.Writer.TryWrite(command);

    private async Task RecordAsync()
    {
        var app = Workspace.ValidateAppName(Name);
        var request = new RecordRequest
        {
            Name = app,
            Executable = Executable,
            Arguments = Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        };
        var target = _services.Session.Workspace.WorkloadPath(app);
        Steps.Clear();
        Recording = true;
        try
        {
            if (Recorder.IsGui(Executable))
            {
                _commands = Channel.CreateUnbounded<string>();
                Status = "Recording: use the application, add checkpoints here, then Stop (or close the application).";
                var dispatcher = Application.Current.Dispatcher;
                await Task.Run(() => Recorder.RecordGuiAsync(request, target, step => dispatcher.Invoke(() => Steps.Add(step)),
                    async ct => await _commands.Reader.ReadAsync(ct).ConfigureAwait(false), CancellationToken.None));
            }
            else
            {
                Status = "Running the console program…";
                var workload = await Task.Run(() => Recorder.RecordConsoleAsync(request, CancellationToken.None));
                WorkloadYaml.Save(workload, target);
                foreach (var pattern in workload.Console.StdoutPatterns)
                {
                    Steps.Add($"expect stdout {pattern}");
                }

                Steps.Add($"expect exit code {workload.Console.ExpectedExitCode}");
            }

            Status = $"Recording saved to {target}. Capturing the baseline…";
            var baseline = await Task.Run(() => _services.Session.BaselineAsync(app, _services.Settings.DefaultBaselineRuns, null, CancellationToken.None));
            Status = baseline.Failures == baseline.Runs
                ? "Saved, but the workload never completed unmitigated. Edit the YAML before searching."
                : $"Saved. Baseline flake rate {baseline.FlakeRate:P0}. The application is ready to search.";
        }
        finally
        {
            Recording = false;
            _commands = null;
        }
    }
}
