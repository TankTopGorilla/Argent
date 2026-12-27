using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.ViewModels;
using Argent.Domain;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

[Collection("WpfSta")]
public sealed class ShellViewModelTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "argent-desktop-shell-" + Guid.NewGuid().ToString("N"));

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
        var exportCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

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
            if (args.PropertyName == nameof(ShellViewModel.Export))
            {
                ExportViewModel createdExport = shell.Export;
                createdExport.Exported += (_, _) => exportCompleted.TrySetResult(true);
            }
            else if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Export)
            {
                navigatedToExport.TrySetResult(true);
                if (shell.Export.HasStocks && !shell.Export.IsExporting)
                {
                    exportCompleted.TrySetResult(true);
                }
            }
        };

        Assert.True(shell.Setup.RunAndExportCommand.CanExecute(null));
        shell.Setup.RunAndExportCommand.Execute(null);

        Task allDone = Task.WhenAll(navigatedToExport.Task, exportCompleted.Task);
        Task finished = await Task.WhenAny(allDone, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(allDone, finished);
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

    [Fact]
    public async Task Loading_recent_job_restores_setup_results_export_and_disk_outputs_across_shared_output_folder_and_restart()
    {
        string partsA = Path.Combine(_directory, "parts-a");
        string partsB = Path.Combine(_directory, "parts-b");
        string sharedOutDir = Path.Combine(_directory, "shared-out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsA);
        Directory.CreateDirectory(partsB);
        Directory.CreateDirectory(sharedOutDir);

        string partAFile = Path.Combine(partsA, "Alpha.igs");
        string partBFile = Path.Combine(partsB, "Beta.step");
        File.WriteAllText(partAFile, "stub-a");
        File.WriteAllText(partBFile, "stub-b");

        PrototypeResult resultA = new(
            new PrototypeRunSettings("best-fit", 6000, 5, 3, 250, "IGES", 1.5, HeadTrimMm: 10),
            ImmutableArray.Create(
                new DefinitionReport("Alpha", "Alpha", partAFile, 3, 900, true,
                    ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(
                new JobReport(
                    "job-alpha",
                    "RectangularTube 40x40x2",
                    ImmutableArray.Create(
                        new StockRow(1, ImmutableArray.Create(new PlacedRow("Alpha#1", "Alpha", 900, 16.5)), 4833.5, 0, 4833.5, 6000)),
                    ImmutableArray<UnplacedPart>.Empty,
                    0.45)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        PrototypeResult resultB = new(
            new PrototypeRunSettings("ffd", 12000, 0, 4, 0, "STEP", 0),
            ImmutableArray.Create(
                new DefinitionReport("Beta", "Beta", partBFile, 2, 2000, true,
                    ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(
                new JobReport(
                    "job-beta",
                    "RectangularTube 60x40x4",
                    ImmutableArray.Create(
                        new StockRow(1, ImmutableArray.Create(new PlacedRow("Beta#1", "Beta", 2000, 0)), 10000, 0, 10000, 12000),
                        new StockRow(2, ImmutableArray.Create(new PlacedRow("Beta#2", "Beta", 2000, 0)), 10000, 0, 10000, 12000)),
                    ImmutableArray<UnplacedPart>.Empty,
                    0.33)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsA,
            OutputDirectory: sharedOutDir,
            StockLengthMm: 6000,
            StartGapMm: 5,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 250,
            KerfMm: 1.5,
            Strategy: "best-fit",
            CommonCuts: true,
            HeadTrimMm: 10));

        int runIndex = 0;
        TaskCompletionSource<bool>? runDone = null;
        var shell = new ShellViewModel(
            () => null,
            runner: (options, _, _) =>
            {
                PrototypeResult res = runIndex++ == 0 ? resultA : resultB;
                ShellViewModel.WriteRunOutputs(res, options.OutputDirectory);
                return Task.FromResult(res);
            },
            settingsPath: settingsPath);

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Results)
            {
                runDone?.TrySetResult(true);
            }
        };

        // Run Job A into sharedOutDir.
        runDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.Setup.RunCommand.Execute(null);
        Assert.Same(runDone.Task, await Task.WhenAny(runDone.Task, Task.Delay(TimeSpan.FromSeconds(5))));

        // Change setup and run Job B into the SAME sharedOutDir (overwrites plan.json/report.html on disk).
        shell.ShowSetupCommand.Execute(null);
        shell.Setup.PartsDirectory = partsB;
        shell.Setup.StockLengthMm = 12000;
        shell.Setup.KerfMm = 0;
        shell.Setup.HeadTrimMm = 0;
        shell.Setup.Strategy = "ffd";
        shell.Setup.AllowCommonCuts = false;

        runDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.Setup.RunCommand.Execute(null);
        Assert.Same(runDone.Task, await Task.WhenAny(runDone.Task, Task.Delay(TimeSpan.FromSeconds(5))));

        // Return to Setup and load Job A from Recent jobs.
        shell.ShowSetupCommand.Execute(null);
        RecentJob recentA = shell.Setup.RecentJobItems.Single(j => j.PartsDirectory == partsA);
        shell.Setup.LoadRecentJobCommand.Execute(recentA);

        Assert.Equal(partsA, shell.Setup.PartsDirectory);
        Assert.Equal(sharedOutDir, shell.Setup.OutputDirectory);
        Assert.Equal(6000, shell.Setup.StockLengthMm);
        Assert.Equal(1.5, shell.Setup.KerfMm);
        Assert.Equal(10, shell.Setup.HeadTrimMm);
        Assert.Equal("best-fit", shell.Setup.Strategy);
        Assert.True(shell.Setup.AllowCommonCuts);
        Assert.True(shell.Setup.HasImportedParts);
        Assert.Contains("3 pieces", shell.Setup.PartsSummary);

        Assert.Same(shell.Results, shell.Current);
        Assert.True(shell.Results.HasResult);
        Assert.Equal("job-alpha", shell.Results.Stocks[0].JobId);
        Assert.Equal(sharedOutDir, shell.Export.OutputDirectory);
        Assert.Single(shell.Export.SelectableStocks);
        Assert.Equal("job-alpha", shell.Export.SelectableStocks[0].JobId);
        Assert.True(shell.Results.OpenHtmlReportCommand.CanExecute(null));
        Assert.True(RecentJobSnapshotStore.MatchesResult(Path.Combine(sharedOutDir, "plan.json"), resultA));

        // Simulate full application restart against the same settings.json and recent snapshots.
        int restartRunCalls = 0;
        var restarted = new ShellViewModel(
            () => null,
            runner: (_, _, _) =>
            {
                restartRunCalls++;
                return Task.FromResult(resultB);
            },
            settingsPath: settingsPath);

        RecentJob persistedA = restarted.Setup.RecentJobItems.Single(j => j.PartsDirectory == partsA);
        restarted.Setup.LoadRecentJobCommand.Execute(persistedA);

        Assert.Equal(0, restartRunCalls);
        Assert.Equal(partsA, restarted.Setup.PartsDirectory);
        Assert.Equal(1.5, restarted.Setup.KerfMm);
        Assert.True(restarted.Setup.HasImportedParts);
        Assert.Same(restarted.Results, restarted.Current);
        Assert.Equal("job-alpha", restarted.Results.Stocks[0].JobId);
        Assert.Single(restarted.Export.SelectableStocks);
        Assert.Equal("job-alpha", restarted.Export.SelectableStocks[0].JobId);
    }

    [Fact]
    public void Legacy_recent_job_fallback_loads_matching_plan_and_preview_but_rejects_mismatched_folder()
    {
        string partsDir = Path.Combine(_directory, "legacy-parts");
        string otherPartsDir = Path.Combine(_directory, "other-parts");
        string outDir = Path.Combine(_directory, "legacy-out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);
        Directory.CreateDirectory(otherPartsDir);
        Directory.CreateDirectory(outDir);

        string partFile = Path.Combine(partsDir, "Rail.igs");
        File.WriteAllText(partFile, "stub");

        PrototypeResult diskResult = new(
            new PrototypeRunSettings("best-fit", 6000, 3, 3, 250, "IGES", 0),
            ImmutableArray.Create(
                new DefinitionReport("Rail", "Rail", partFile, 2, 1200, true,
                    ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(
                new JobReport(
                    "job-legacy",
                    "RectangularTube 40x40x2",
                    ImmutableArray.Create(
                        new StockRow(1, ImmutableArray.Create(
                            new PlacedRow("Rail#1", "Rail", 1200, 3),
                            new PlacedRow("Rail#2", "Rail", 1200, 1206)),
                            3344, 0, 3344, 6000)),
                    ImmutableArray<UnplacedPart>.Empty,
                    0.4)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        ShellViewModel.WriteRunOutputs(diskResult, outDir);
        PreviewMeshFile meshFile = PreviewViewModelTests.BuildMeshForResult(diskResult);
        Assert.True(PreviewMeshJson.TryWriteAtomic(
            Path.Combine(outDir, PreviewMeshFormat.FileName),
            meshFile,
            out _,
            out _));

        var matchingLegacy = new RecentJob(DateTimeOffset.UtcNow, partsDir, StockCount: 1);
        var mismatchedLegacy = new RecentJob(DateTimeOffset.UtcNow.AddMinutes(-10), otherPartsDir, StockCount: 1);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: otherPartsDir,
            OutputDirectory: outDir)
            .WithRecentJob(mismatchedLegacy)
            .WithRecentJob(matchingLegacy));

        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => throw new InvalidOperationException("must not execute runner"),
            settingsPath: settingsPath);

        // Mismatched folder must NOT adopt outDir's plan.json as its Results.
        shell.Setup.LoadRecentJobCommand.Execute(mismatchedLegacy);
        Assert.Same(shell.Setup, shell.Current);
        Assert.False(shell.Results.HasResult);

        // Matching legacy job restores Setup parts, loads Results, and preserves matching 3D preview.
        shell.Setup.LoadRecentJobCommand.Execute(matchingLegacy);
        Assert.Equal(partsDir, shell.Setup.PartsDirectory);
        Assert.True(shell.Setup.HasImportedParts);
        Assert.Same(shell.Results, shell.Current);
        Assert.True(shell.Results.HasResult);
        Assert.Equal("job-legacy", shell.Results.Stocks[0].JobId);
        Assert.True(shell.Preview.HasScene);
    }

    [Fact]
    public async Task Shell_exposes_assembly_version_blocks_nav_during_export_and_resets_state_on_failure_or_open_job()
    {
        string settingsPath = Path.Combine(_directory, "settings-phase4.json");
        string outDir = Path.Combine(_directory, "out-phase4");
        var exportGate = new TaskCompletionSource<ExportRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exportEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        object? screenDuringExport = null;

        ShellViewModel? shellRef = null;
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromResult(ResultsFixture.Create()),
            exportRun: async (_, _) =>
            {
                screenDuringExport = shellRef?.Current;
                exportEntered.TrySetResult(true);
                return await exportGate.Task;
            },
            settingsPath: settingsPath);
        shellRef = shell;

        Version expectedVersion = typeof(ShellViewModel).Assembly.GetName().Version!;
        Assert.Equal($" · v{expectedVersion.Major}.{expectedVersion.Minor}.{Math.Max(0, expectedVersion.Build)}", shell.AppVersionLabel);

        shell.Setup.PartsDirectory = @"C:\parts";
        shell.Setup.OutputDirectory = outDir;
        Assert.Equal(outDir, shell.Export.OutputDirectory);

        // StartRunAndExportAsync navigates to Export BEFORE awaiting ExportAsync and disables nav while exporting.
        Task runAndExport = shell.StartRunAndExportAsync(shell.Setup.BuildOptions());
        Assert.Same(exportEntered.Task, await Task.WhenAny(exportEntered.Task, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.Same(shell.Export, shell.Current);
        Assert.Same(shell.Export, screenDuringExport);
        Assert.True(shell.Export.IsExporting);
        Assert.False(shell.ShowSetupCommand.CanExecute(null));

        exportGate.SetResult(new ExportRunResult(
            new ExportResponse(ExportProtocol.ProtocolVersion, "corr", Array.Empty<ExportStockResultDto>()),
            Path.Combine(outDir, "export.json")));
        await runAndExport;

        Assert.False(shell.Export.IsExporting);
        Assert.True(shell.ShowSetupCommand.CanExecute(null));
        Assert.True(shell.Results.HasResult);

        // Opening another JobDocument clears stale Results and syncs Export.OutputDirectory.
        string newOutDir = Path.Combine(_directory, "out-new-job");
        shell.Setup.ApplyJobDocument(new JobDocument(
            Version: JobDocument.CurrentVersion,
            PartsDirectory: @"C:\other-parts",
            OutputDirectory: newOutDir,
            Parts: default,
            AssemblyMultiplier: 1,
            StockLengthMm: 6000,
            StockBatches: default,
            RemnantThresholdMm: 300,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            KerfMm: 0,
            Strategy: "best-fit",
            CommonCuts: false,
            PreviewMesh: false));

        Assert.False(shell.Results.HasResult);
        Assert.Equal(newOutDir, shell.Export.OutputDirectory);

        // A failed run resets Setup.IsRunning and re-enables navigation.
        var failingShell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromException<PrototypeResult>(new InvalidOperationException("boom")),
            settingsPath: settingsPath);
        failingShell.Setup.PartsDirectory = @"C:\parts";
        failingShell.Setup.OutputDirectory = outDir;
        await failingShell.StartRunAndExportAsync(failingShell.Setup.BuildOptions());
        Assert.False(failingShell.Setup.IsRunning);
        Assert.True(failingShell.ShowSetupCommand.CanExecute(null));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
