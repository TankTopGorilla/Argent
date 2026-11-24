using System;
using System.IO;
using System.Threading.Tasks;
using TPNA_V2.Application;

namespace TPNA_V2.Desktop.Tests;

public sealed class ShellViewModelTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "tpna-desktop-shell-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void WriteRunOutputs_writes_plan_json_report_md_and_report_html()
    {
        string outDir = Path.Combine(_directory, "out");
        PrototypeResult result = ResultsFixture.Create();

        ShellViewModel.WriteRunOutputs(result, outDir);

        string planPath = Path.Combine(outDir, "plan.json");
        string mdPath = Path.Combine(outDir, "report.md");
        string htmlPath = Path.Combine(outDir, "report.html");

        Assert.True(File.Exists(planPath), "plan.json should be written");
        Assert.True(File.Exists(mdPath), "report.md should be written");
        Assert.True(File.Exists(htmlPath), "report.html should be written");
        Assert.True(new FileInfo(planPath).Length > 0);
        Assert.True(new FileInfo(mdPath).Length > 0);
        Assert.True(new FileInfo(htmlPath).Length > 0);
    }

    [Fact]
    public async Task Completed_run_passes_output_directory_to_results_so_html_report_can_open()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir));

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new ShellViewModel(
            () => null,
            runner: (options, _, _) =>
            {
                PrototypeResult result = ResultsFixture.Create();
                ShellViewModel.WriteRunOutputs(result, options.OutputDirectory);
                return Task.FromResult(result);
            },
            settingsPath: settingsPath);

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Results)
            {
                completion.TrySetResult(true);
            }
        };

        Assert.True(shell.Setup.RunCommand.CanExecute(null));
        shell.Setup.RunCommand.Execute(null);

        Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(completion.Task, finished);
        Assert.True(shell.Results.HasResult);
        Assert.True(shell.Results.OpenHtmlReportCommand.CanExecute(null));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
