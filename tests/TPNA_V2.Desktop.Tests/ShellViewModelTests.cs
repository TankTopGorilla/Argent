using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading.Tasks;
using TPNA_V2.Application;
using TPNA_V2.Domain;
using TPNA_V2.Recognition.Isolation.Export;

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

    [Fact]
    public async Task InspectStockIn3D_switches_to_preview_generates_on_demand_and_selects_requested_stock()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);
        Directory.CreateDirectory(outDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir));

        int generateCalls = 0;
        var runCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromResult(ResultsFixture.Create()),
            settingsPath: settingsPath,
            generatePreview: ct =>
            {
                _ = ct;
                generateCalls++;
                PreviewBodyMesh sample = PreviewMeshSynthetic.CreateMesh().Stocks[0].Bodies[0];
                var mesh = PreviewMeshFile.Create(new[]
                {
                    new PreviewStockMesh("job-1", 1, "job-1_001.step", 6000, new[] { sample }),
                    new PreviewStockMesh("job-1", 2, "job-1_002.step", 6000, new[] { sample }),
                });
                PreviewMeshJson.TryWriteAtomic(
                    Path.Combine(outDir, PreviewMeshFormat.FileName),
                    mesh,
                    out _,
                    out string? error);
                if (error is not null) throw new InvalidOperationException(error);
                return Task.CompletedTask;
            });

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Results)
            {
                runCompleted.TrySetResult(true);
            }
        };

        shell.Setup.RunCommand.Execute(null);
        Task finished = await Task.WhenAny(runCompleted.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(runCompleted.Task, finished);
        Assert.False(shell.Preview.HasScene);

        await shell.InspectStockIn3DAsync("job-1", 2);

        Assert.Same(shell.Preview, shell.Current);
        Assert.Equal(1, generateCalls);
        Assert.True(shell.Preview.HasScene);
        Assert.Equal(2, shell.Preview.SelectedStock!.Index);
        Assert.Equal(2, shell.Preview.Scene!.Index);
    }

    [Fact]
    public void Active_nav_rail_flags_track_current_screen_and_notify_changes()
    {
        string settingsPath = Path.Combine(_directory, "settings.json");
        var shell = new ShellViewModel(
            () => @"C:\picked\export",
            runner: (_, _, _) => throw new InvalidOperationException("unused"),
            settingsPath: settingsPath);

        var changed = new System.Collections.Generic.List<string>();
        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changed.Add(args.PropertyName);
            }
        };

        Assert.True(shell.IsSetupActive);
        Assert.False(shell.IsResultsActive);
        Assert.False(shell.IsPreviewActive);
        Assert.False(shell.IsExportActive);

        shell.ShowResultsCommand.Execute(null);
        Assert.False(shell.IsSetupActive);
        Assert.True(shell.IsResultsActive);
        Assert.False(shell.IsPreviewActive);
        Assert.False(shell.IsExportActive);
        Assert.Contains(nameof(ShellViewModel.IsResultsActive), changed);

        shell.ShowPreviewCommand.Execute(null);
        Assert.False(shell.IsSetupActive);
        Assert.False(shell.IsResultsActive);
        Assert.True(shell.IsPreviewActive);
        Assert.False(shell.IsExportActive);

        shell.ShowExportCommand.Execute(null);
        Assert.False(shell.IsSetupActive);
        Assert.False(shell.IsResultsActive);
        Assert.False(shell.IsPreviewActive);
        Assert.True(shell.IsExportActive);

        Assert.True(shell.Export.BrowseOutputCommand.CanExecute(null));
        shell.Export.BrowseOutputCommand.Execute(null);
        Assert.Equal(@"C:\picked\export", shell.Export.OutputDirectory);

        shell.ShowSetupCommand.Execute(null);
        Assert.True(shell.IsSetupActive);
        Assert.False(shell.IsExportActive);
    }

    [Fact]
    public async Task Saving_remnants_from_results_immediately_refreshes_setup_remnant_count()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        string remnantsPath = Path.Combine(_directory, "remnants.json");
        Directory.CreateDirectory(partsDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir));

        var resultWithRemnants = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 0, 0, "STEP", 0, RemnantThresholdMm: 300),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-1",
                "40x40x4",
                ImmutableArray.Create(
                    new StockRow(1, ImmutableArray.Create(new PlacedRow("p1", "d1", 4500, 0)), WasteMm: 1500, CommonCutCount: 0, RemnantMm: 1500, StockLengthMm: 6000)),
                ImmutableArray<UnplacedPart>.Empty,
                0.75)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromResult(resultWithRemnants),
            settingsPath: settingsPath,
            remnantsStorePath: remnantsPath);

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Results)
            {
                completion.TrySetResult(true);
            }
        };

        Assert.Equal(0, shell.Setup.SavedRemnantCount);
        Assert.False(shell.Setup.HasSavedRemnants);

        shell.Setup.RunCommand.Execute(null);
        Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(completion.Task, finished);

        Assert.True(shell.Results.SaveRemnantsCommand.CanExecute(null));
        shell.Results.SaveRemnantsCommand.Execute(null);

        Assert.Equal(1, shell.Setup.SavedRemnantCount);
        Assert.True(shell.Setup.HasSavedRemnants);
        Assert.Contains("1 saved remnant", shell.Setup.SavedRemnantsSummary);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
