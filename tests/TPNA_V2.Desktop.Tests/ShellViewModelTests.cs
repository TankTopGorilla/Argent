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
    public void WriteRunOutputs_writes_plan_json_report_md_report_html_labels_html_and_cutlist_csv()
    {
        string outDir = Path.Combine(_directory, "out");
        PrototypeResult result = ResultsFixture.Create();

        ShellViewModel.WriteRunOutputs(result, outDir);

        string planPath = Path.Combine(outDir, "plan.json");
        string mdPath = Path.Combine(outDir, "report.md");
        string htmlPath = Path.Combine(outDir, "report.html");
        string labelsPath = Path.Combine(outDir, "labels.html");
        string cutListPath = Path.Combine(outDir, "cutlist.csv");

        Assert.True(File.Exists(planPath), "plan.json should be written");
        Assert.True(File.Exists(mdPath), "report.md should be written");
        Assert.True(File.Exists(htmlPath), "report.html should be written");
        Assert.True(File.Exists(labelsPath), "labels.html should be written");
        Assert.True(File.Exists(cutListPath), "cutlist.csv should be written");
        Assert.True(new FileInfo(planPath).Length > 0);
        Assert.True(new FileInfo(mdPath).Length > 0);
        Assert.True(new FileInfo(htmlPath).Length > 0);
        Assert.True(new FileInfo(labelsPath).Length > 0);
        Assert.True(new FileInfo(cutListPath).Length > 0);
    }

    [Fact]
    public void WriteRunOutputs_deletes_stale_preview_json_from_previous_nest()
    {
        string outDir = Path.Combine(_directory, "out-stale");
        Directory.CreateDirectory(outDir);
        string previewPath = Path.Combine(outDir, PreviewMeshFormat.FileName);
        PreviewMeshJson.TryWriteAtomic(previewPath, PreviewMeshSynthetic.CreateMesh(), out _, out string? error);
        Assert.Null(error);
        Assert.True(File.Exists(previewPath));

        ShellViewModel.WriteRunOutputs(ResultsFixture.Create(), outDir);

        Assert.False(File.Exists(previewPath), "WriteRunOutputs must clear any previous nest's preview.json");
        Assert.True(File.Exists(Path.Combine(outDir, "plan.json")));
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

        PrototypeResult result = ResultsFixture.Create();
        int generateCalls = 0;
        var runCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromResult(result),
            settingsPath: settingsPath,
            generatePreview: ct =>
            {
                _ = ct;
                generateCalls++;
                PreviewMeshFile mesh = PreviewViewModelTests.BuildMeshForResult(result);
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
    public async Task ShowPreview_auto_generates_mesh_when_new_nest_has_no_preview_yet()
    {
        string partsDir = Path.Combine(_directory, "parts-auto");
        string outDir = Path.Combine(_directory, "out-auto");
        string settingsPath = Path.Combine(_directory, "settings-auto.json");
        Directory.CreateDirectory(partsDir);
        Directory.CreateDirectory(outDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir));

        PrototypeResult result = ResultsFixture.Create();
        var runCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewLoaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int generateCalls = 0;

        var shell = new ShellViewModel(
            () => null,
            runner: (options, _, _) =>
            {
                ShellViewModel.WriteRunOutputs(result, options.OutputDirectory);
                return Task.FromResult(result);
            },
            settingsPath: settingsPath,
            generatePreview: ct =>
            {
                _ = ct;
                generateCalls++;
                PreviewMeshJson.TryWriteAtomic(
                    Path.Combine(outDir, PreviewMeshFormat.FileName),
                    PreviewViewModelTests.BuildMeshForResult(result),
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
        shell.Preview.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModels.PreviewViewModel.HasScene) && shell.Preview.HasScene)
            {
                previewLoaded.TrySetResult(true);
            }
        };

        shell.Setup.RunCommand.Execute(null);
        Assert.Same(runCompleted.Task, await Task.WhenAny(runCompleted.Task, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.False(shell.Preview.HasScene);

        shell.ShowPreviewCommand.Execute(null);
        Assert.Same(previewLoaded.Task, await Task.WhenAny(previewLoaded.Task, Task.Delay(TimeSpan.FromSeconds(5))));

        Assert.Same(shell.Preview, shell.Current);
        Assert.Equal(1, generateCalls);
        Assert.True(shell.Preview.HasScene);
        Assert.Equal(ResultsFixture.StockCount, shell.Preview.Stocks.Length);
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

    [Fact]
    public async Task Material_and_angle_preferences_survive_setup_snapshot_and_persist_from_results()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir,
            CutAngleDisplay: CutAngleDisplayMode.SawSetting,
            MaterialKey: "al6061",
            MaterialDensityKgPerM3: 2700,
            PricingMode: MaterialPricingMode.PerMeter,
            MaterialUnitPrice: 14.5,
            CurrencySymbol: "€"));

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromResult(ResultsFixture.Create()),
            settingsPath: settingsPath);

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Results)
            {
                completion.TrySetResult(true);
            }
        };

        // Initial load restores preferences.
        Assert.Equal(CutAngleDisplayMode.SawSetting, shell.Results.AngleDisplayMode);
        Assert.Equal("al6061", shell.Results.SelectedMaterialKey);
        Assert.Equal(2700, shell.Results.DensityKgPerM3);
        Assert.Equal(MaterialPricingMode.PerMeter, shell.Results.PricingMode);
        Assert.Equal(14.5, shell.Results.UnitPrice);
        Assert.Equal("€", shell.Results.CurrencySymbol);

        // Running from Setup triggers Snapshot() and RecordCompletedRun() without wiping saved preferences.
        shell.Setup.KerfMm = 2.0;
        shell.Setup.RunCommand.Execute(null);
        Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(completion.Task, finished);

        AppSettings afterRun = AppSettingsStore.LoadFrom(settingsPath);
        Assert.Equal(CutAngleDisplayMode.SawSetting, afterRun.CutAngleDisplay);
        Assert.Equal("al6061", afterRun.MaterialKey);
        Assert.Equal(2700, afterRun.MaterialDensityKgPerM3);
        Assert.Equal(MaterialPricingMode.PerMeter, afterRun.PricingMode);
        Assert.Equal(14.5, afterRun.MaterialUnitPrice);
        Assert.Equal("€", afterRun.CurrencySymbol);

        // Changing preferences on Results persists them to settings.json.
        shell.Results.AngleDisplayMode = CutAngleDisplayMode.Both;
        shell.Results.SelectedMaterialKey = "ss304";
        shell.Results.UnitPrice = 6.25;

        AppSettings afterResultsEdit = AppSettingsStore.LoadFrom(settingsPath);
        Assert.Equal(CutAngleDisplayMode.Both, afterResultsEdit.CutAngleDisplay);
        Assert.Equal("ss304", afterResultsEdit.MaterialKey);
        Assert.Equal(7930, afterResultsEdit.MaterialDensityKgPerM3);
        Assert.Equal(6.25, afterResultsEdit.MaterialUnitPrice);
    }

    [Fact]
    public async Task RunAndExportCommand_runs_job_automatically_exports_and_navigates_to_export()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir));

        int runCalls = 0;
        int exportCalls = 0;
        string? exportedDir = null;
        var navigatedToExport = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) =>
            {
                runCalls++;
                return Task.FromResult(ResultsFixture.Create());
            },
            exportRun: (dir, _) =>
            {
                exportCalls++;
                exportedDir = dir;
                var response = new ExportResponse(
                    ExportProtocol.ProtocolVersion,
                    "corr-1",
                    new[]
                    {
                        new ExportStockResultDto(
                            1, "job-1", ExportProtocol.WrittenStatus, null, Path.Combine(dir, "job-1_001.step"),
                            5, 5, 0, 6000, 0, 40, 0, 40, Array.Empty<string>()),
                        new ExportStockResultDto(
                            2, "job-1", ExportProtocol.WrittenStatus, null, Path.Combine(dir, "job-1_002.step"),
                            5, 5, 0, 6000, 0, 40, 0, 40, Array.Empty<string>()),
                    });
                return Task.FromResult(new ExportRunResult(response, Path.Combine(dir, "export.json")));
            },
            settingsPath: settingsPath);

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Export)
            {
                navigatedToExport.TrySetResult(true);
            }
        };

        Assert.True(shell.Setup.RunAndExportCommand.CanExecute(null));
        shell.Setup.RunAndExportCommand.Execute(null);

        Task finished = await Task.WhenAny(navigatedToExport.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(navigatedToExport.Task, finished);
        Assert.Equal(1, runCalls);
        Assert.Equal(1, exportCalls);
        Assert.Equal(outDir, exportedDir);
        Assert.Same(shell.Export, shell.Current);
        Assert.True(shell.IsExportActive);
        Assert.True(shell.Results.HasResult);
        Assert.Equal(2, shell.Export.Stocks.Count);
        Assert.Equal("All 2 stock bars written.", shell.Export.Banner);
        Assert.False(shell.Export.IsWarning);
    }

    [Fact]
    public async Task RunAndExport_does_not_export_when_nesting_run_fails()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir));

        int exportCalls = 0;
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => throw new InvalidOperationException("simulated nest failure"),
            exportRun: (_, _) =>
            {
                exportCalls++;
                throw new InvalidOperationException("should not export");
            },
            settingsPath: settingsPath);

        await shell.StartRunAndExportAsync(shell.Setup.BuildOptions());

        Assert.Equal(0, exportCalls);
        Assert.NotSame(shell.Export, shell.Current);
        var runVm = Assert.IsType<ViewModels.RunViewModel>(shell.Current);
        Assert.True(runVm.HasError);
    }

    [Fact]
    public void ResolveExportPlanPath_materializes_plan_into_new_empty_folder_when_run_result_is_in_memory()
    {
        string chosenExportDir = Path.Combine(_directory, "fresh-export-folder");
        PrototypeResult result = ResultsFixture.Create();

        string resolvedPlan = ShellViewModel.ResolveExportPlanPath(
            chosenExportDir,
            result,
            setupOutputDirectory: Path.Combine(_directory, "setup-out"));

        string expectedPlanPath = Path.Combine(chosenExportDir, "plan.json");
        Assert.Equal(expectedPlanPath, resolvedPlan);
        Assert.True(File.Exists(expectedPlanPath), "Exporting to a new folder after a run must materialize plan.json there.");
        Assert.True(File.Exists(Path.Combine(chosenExportDir, "report.md")));
    }

    [Fact]
    public void ResolveExportPlanPath_falls_back_to_setup_plan_when_no_in_memory_result_exists_and_reports_missing_otherwise()
    {
        string setupOutDir = Path.Combine(_directory, "setup-out-with-plan");
        string emptyChosenDir = Path.Combine(_directory, "chosen-empty");
        Directory.CreateDirectory(emptyChosenDir);

        ShellViewModel.WriteRunOutputs(ResultsFixture.Create(), setupOutDir);
        string setupPlanPath = Path.Combine(setupOutDir, "plan.json");

        string resolvedFromSetup = ShellViewModel.ResolveExportPlanPath(
            emptyChosenDir,
            currentResult: null,
            setupOutputDirectory: setupOutDir);

        Assert.Equal(setupPlanPath, resolvedFromSetup);
        Assert.False(File.Exists(Path.Combine(emptyChosenDir, "plan.json")));

        string missingSetupDir = Path.Combine(_directory, "setup-out-missing");
        string unresolved = ShellViewModel.ResolveExportPlanPath(
            emptyChosenDir,
            currentResult: null,
            setupOutputDirectory: missingSetupDir);

        Assert.Equal(Path.Combine(emptyChosenDir, "plan.json"), unresolved);
        Assert.False(File.Exists(unresolved));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
