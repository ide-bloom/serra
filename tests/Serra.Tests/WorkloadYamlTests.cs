using AwesomeAssertions;
using Serra.Core.Workloads;
using Xunit;

namespace Serra.Tests;

public class WorkloadYamlTests
{
    private const string Console = """
        name: tool
        kind: console
        target:
          executable: bin\tool.exe
          arguments: ["--fast", "a b"]
          environment: { MODE: test }
        timeoutSeconds: 15
        console:
          stdin: "line\n"
          expect:
            exitCode: 0
            stdout: ['^ok$']
            files:
            - { path: out.txt, sha256: abc }
            - { path: log.txt }
        oracles:
          exitCode: false
          screenshotTolerance: 8
        """;

    private const string Gui = """
        name: editor
        kind: gui
        target:
          executable: C:\apps\editor.exe
        steps:
        - waitWindow: { title: "Editor", timeout: 20 }
        - setValue: { automationId: text, value: "hello" }
        - invoke: { name: Save, controlType: Button }
        - select: { automationId: list, item: two }
        - keys: { press: [CONTROL, S] }
        - wait: { seconds: 0.5 }
        - expectValue: { automationId: status }
        - expectTitle: {}
        - expectFile: { path: out.txt }
        - screenshot: { name: main }
        - close:
        """;

    [Fact]
    public void Parses_console_workloads()
    {
        var w = WorkloadYaml.Parse(Console);
        w.Name.Should().Be("tool");
        w.Kind.Should().Be(WorkloadKind.Console);
        w.Target.Arguments.Should().Equal("--fast", "a b");
        w.Target.Environment["MODE"].Should().Be("test");
        w.TimeoutSeconds.Should().Be(15);
        w.Console.Stdin.Should().Be("line\n");
        w.Console.ExpectedExitCode.Should().Be(0);
        w.Console.StdoutPatterns.Should().Equal("^ok$");
        w.Console.Files.Should().HaveCount(2);
        w.Console.Files[0].Sha256.Should().Be("abc");
        w.Console.Files[1].Sha256.Should().BeNull();
        w.Oracles.ExitCode.Should().BeFalse();
        w.Oracles.NoCrash.Should().BeTrue();
        w.Oracles.ScreenshotTolerance.Should().Be(8);
        w.ImageName.Should().Be("tool.exe");
    }

    [Fact]
    public void Parses_every_gui_step_kind()
    {
        var w = WorkloadYaml.Parse(Gui);
        w.Steps.Select(s => s.Kind).Should().Equal(
            GuiStepKind.WaitWindow, GuiStepKind.SetValue, GuiStepKind.Invoke, GuiStepKind.Select, GuiStepKind.Keys, GuiStepKind.Wait,
            GuiStepKind.ExpectValue, GuiStepKind.ExpectTitle, GuiStepKind.ExpectFile, GuiStepKind.Screenshot, GuiStepKind.Close);
        w.Steps[0].Title.Should().Be("Editor");
        w.Steps[0].TimeoutSeconds.Should().Be(20);
        w.Steps[1].Value.Should().Be("hello");
        w.Steps[2].Element.Name.Should().Be("Save");
        w.Steps[2].Element.ControlType.Should().Be("Button");
        w.Steps[3].Value.Should().Be("two");
        w.Steps[4].Keys.Should().Equal("CONTROL", "S");
        w.Steps[5].Seconds.Should().Be(0.5);
        w.Steps[6].Value.Should().BeNull("an expectation without a value is a baseline checkpoint");
        w.Steps[9].Name.Should().Be("main");
        w.Steps.Count(s => s.IsCheckpoint).Should().Be(4);
    }

    [Theory]
    [InlineData(Console)]
    [InlineData(Gui)]
    public void Serialize_round_trips(string yaml)
    {
        var first = WorkloadYaml.Parse(yaml);
        var text = WorkloadYaml.Serialize(first);
        var second = WorkloadYaml.Parse(text);
        second.Should().BeEquivalentTo(first, o => o.Excluding(w => w.SourcePath));
        text.Should().NotContain("...");
    }

    [Theory]
    [InlineData("kind: console\ntarget: { executable: a.exe }", "'name' is required")]
    [InlineData("name: a\nkind: web\ntarget: { executable: a.exe }", "kind must be")]
    [InlineData("name: a\nkind: gui\ntarget: { executable: a.exe }", "at least one step")]
    [InlineData("name: a\nkind: gui\ntarget: { executable: a.exe }\nsteps:\n- click: {}", "unknown step 'click'")]
    [InlineData("name: a\nkind: gui\ntarget: { executable: a.exe }\nsteps:\n- invoke: {}", "element selector")]
    [InlineData("name: a\nkind: gui\ntarget: { executable: a.exe }\nsteps:\n- setValue: { automationId: x }", "needs a value")]
    [InlineData("name: a\ntarget: { executable: a.exe }\ntimeoutSeconds: soon", "must be an integer")]
    [InlineData("name: a\ntarget: { executable: a.exe }\nconsole: { expect: { stdout: ['('] } }", "invalid output pattern")]
    [InlineData("name: a\ntarget: [x]", "must be a mapping")]
    [InlineData("name: [a", "invalid YAML")]
    public void Reports_errors_with_location(string yaml, string message)
    {
        var act = () => WorkloadYaml.Parse(yaml, "w.yaml");
        act.Should().Throw<WorkloadFormatException>().WithMessage($"w.yaml*{message}*");
    }

    [Fact]
    public void Relative_paths_resolve_against_the_workload_file()
    {
        var w = WorkloadYaml.Parse(Console);
        w.SourcePath = Path.Combine(Path.GetTempPath(), "ws", "workloads", "tool.yaml");
        w.ResolvedExecutable.Should().Be(Path.Combine(Path.GetTempPath(), "ws", "workloads", "bin", "tool.exe"));
    }
}
