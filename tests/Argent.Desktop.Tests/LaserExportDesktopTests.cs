using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

[Collection("WpfSta")]
public sealed class LaserExportDesktopTests : IDisposable
{
    private const int RenderWidth = 1200;
    private const int RenderHeight = 800;

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "argent-desktop-laser-export-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Default_format_is_step_with_laser_settings_hidden_and_gcode_or_both_reveals_panel()
    {
        Loc.Current.Language = Loc.English;
        var vm = new ExportViewModel(
            (_, _) => throw new InvalidOperationException("unused"),
            @"C:\out");

        Assert.Equal(ExportProtocol.FormatStep, vm.SelectedExportFormat);
        Assert.False(vm.IsLaserSettingsVisible);
        Assert.False(vm.IsFiveAxisSelected);
        Assert.Equal(3, vm.ExportFormatOptions.Count);
        Assert.Equal(ExportProtocol.FormatStep, vm.ExportFormatOptions[0].Key);
        Assert.Equal(ExportProtocol.FormatGCode, vm.ExportFormatOptions[1].Key);
        Assert.Equal(ExportProtocol.FormatBoth, vm.ExportFormatOptions[2].Key);
        Assert.Equal("Export STEP files", vm.ExportButtonLabel);

        var changed = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changed.Add(args.PropertyName);
            }
        };

        vm.SelectedExportFormat = ExportProtocol.FormatGCode;
        Assert.True(vm.IsLaserSettingsVisible);
        Assert.Contains(nameof(ExportViewModel.IsLaserSettingsVisible), changed);
        Assert.Equal("Export Laser G-Code", vm.ExportButtonLabel);

        vm.SelectedExportFormat = ExportProtocol.FormatBoth;
        Assert.True(vm.IsLaserSettingsVisible);
        Assert.Equal("Export STEP & Laser G-Code", vm.ExportButtonLabel);

        vm.SelectedExportFormat = ExportProtocol.FormatStep;
        Assert.False(vm.IsLaserSettingsVisible);
        Assert.Equal("Export STEP files", vm.ExportButtonLabel);
    }

    [Fact]
    public async Task Laser_configured_exporter_receives_exact_format_and_all_laser_options()
    {
        string? capturedDir = null;
        string? capturedFrame = null;
        IReadOnlySet<(string JobId, int StockIndex)>? capturedStocks = null;
        string? capturedFormat = null;
        LaserExportOptions? capturedLaser = null;

        var vm = new ExportViewModel(
            (_, _) => throw new InvalidOperationException("legacy exporter must not run"),
            @"C:\out",
            ResultsFixture.Create(),
            laserConfiguredExporter: (dir, frame, stocks, format, laser, _) =>
            {
                capturedDir = dir;
                capturedFrame = frame;
                capturedStocks = stocks;
                capturedFormat = format;
                capturedLaser = laser;
                return Task.FromResult(new ExportRunResult(
                    new ExportResponse(ExportProtocol.ProtocolVersion, "corr", Array.Empty<ExportStockResultDto>()),
                    @"C:\out\export.json"));
            });

        // STEP mode passes format="step" and laserOptions=null.
        await vm.ExportCommand.ExecuteAsync();
        Assert.Equal(@"C:\out", capturedDir);
        Assert.Equal(ExportProtocol.FramePlusXStart, capturedFrame);
        Assert.Null(capturedStocks);
        Assert.Equal(ExportProtocol.FormatStep, capturedFormat);
        Assert.Null(capturedLaser);

        // Configure full 5-axis Siemens 840D laser settings and export BOTH.
        vm.SelectedExportFormat = ExportProtocol.FormatBoth;
        vm.SelectedFrameConvention = ExportProtocol.FramePlusZStart;
        vm.SelectedPostProcessor = LaserExportOptions.PostSiemens840DKey;
        vm.SelectedKinematics = LaserExportOptions.Kinematics5AxisKey;
        vm.SelectedRotaryAxis = LaserExportOptions.RotaryAxisAKey;
        vm.FeedRateText = "4250.5";
        vm.LeadInLengthText = "3.5";
        vm.LeadOutLengthText = "1.25";
        vm.PierceDelayText = "350";
        vm.ZSafeText = "42";
        vm.MaxBevelAngleText = "35.5";
        vm.EmitToolpathJson = false;

        Assert.True(vm.IsFiveAxisSelected);
        Assert.Null(vm.LaserValidationError);
        Assert.True(vm.CanExport);

        vm.SelectNoStocksCommand.Execute(null);
        vm.SelectableStocks[1].IsSelected = true;

        await vm.ExportCommand.ExecuteAsync();

        Assert.Equal(ExportProtocol.FramePlusZStart, capturedFrame);
        Assert.Equal(ExportProtocol.FormatBoth, capturedFormat);
        Assert.NotNull(capturedStocks);
        Assert.Single(capturedStocks);
        Assert.Contains(("job-1", 2), capturedStocks);

        Assert.NotNull(capturedLaser);
        Assert.Equal(PostProcessorKind.Siemens840D, capturedLaser.PostProcessor);
        Assert.Equal(LaserKinematicsMode.FiveAxisBevel, capturedLaser.Kinematics);
        Assert.Equal(LaserRotaryAxis.A, capturedLaser.RotaryAxis);
        Assert.Equal(4250.5, capturedLaser.FeedRateMmPerMin);
        Assert.Equal(3.5, capturedLaser.LeadInLengthMm);
        Assert.Equal(1.25, capturedLaser.LeadOutLengthMm);
        Assert.Equal(350, capturedLaser.PierceDelayMs);
        Assert.Equal(42.0, capturedLaser.ZSafeMm);
        Assert.Equal(35.5, capturedLaser.MaxBevelAngleDeg);
        Assert.False(capturedLaser.EmitToolpathJson);

        // Verify Bochu FSCUT + 4-axis C + G-Code only mode.
        vm.SelectedExportFormat = ExportProtocol.FormatGCode;
        vm.SelectedPostProcessor = LaserExportOptions.PostBochuFscutKey;
        vm.SelectedKinematics = LaserExportOptions.Kinematics4AxisKey;
        vm.SelectedRotaryAxis = LaserExportOptions.RotaryAxisCKey;
        vm.EmitToolpathJson = true;

        Assert.False(vm.IsFiveAxisSelected);

        await vm.ExportCommand.ExecuteAsync();

        Assert.Equal(ExportProtocol.FormatGCode, capturedFormat);
        Assert.NotNull(capturedLaser);
        Assert.Equal(PostProcessorKind.BochuFscut, capturedLaser.PostProcessor);
        Assert.Equal(LaserKinematicsMode.FourAxis, capturedLaser.Kinematics);
        Assert.Equal(LaserRotaryAxis.C, capturedLaser.RotaryAxis);
        Assert.True(capturedLaser.EmitToolpathJson);
    }

    [Fact]
    public void Invalid_laser_numeric_inputs_disable_gcode_export_with_clean_localized_error_without_blocking_step()
    {
        try
        {
            Loc.Current.Language = Loc.English;
            var vm = new ExportViewModel(
                (_, _) => throw new InvalidOperationException("unused"),
                @"C:\out");
            vm.SelectedExportFormat = ExportProtocol.FormatGCode;

            Assert.True(vm.CanExport);
            Assert.False(vm.HasLaserValidationError);

            // Non-numeric text does not throw and cleanly disables export.
            vm.FeedRateText = "abc";
            Assert.False(vm.CanExport);
            Assert.False(vm.ExportCommand.CanExecute(null));
            Assert.True(vm.HasLaserValidationError);
            Assert.Contains("Feedrate", vm.LaserValidationError, StringComparison.OrdinalIgnoreCase);

            // Switching back to STEP format allows export even while hidden laser field is invalid.
            vm.SelectedExportFormat = ExportProtocol.FormatStep;
            Assert.True(vm.CanExport);
            Assert.False(vm.HasLaserValidationError);

            // Switch back to G-Code, test negative lead-in, negative pierce delay, and out-of-range bevel angle.
            vm.SelectedExportFormat = ExportProtocol.FormatGCode;
            vm.FeedRateText = "3000";
            Assert.True(vm.CanExport);

            vm.LeadInLengthText = "-1";
            Assert.False(vm.CanExport);
            Assert.Contains("Lead-in", vm.LaserValidationError, StringComparison.OrdinalIgnoreCase);
            vm.LeadInLengthText = "2";

            vm.PierceDelayText = "-50";
            Assert.False(vm.CanExport);
            Assert.Contains("Pierce delay", vm.LaserValidationError, StringComparison.OrdinalIgnoreCase);
            vm.PierceDelayText = "200";

            vm.MaxBevelAngleText = "92";
            Assert.False(vm.CanExport);
            Assert.Contains("bevel", vm.LaserValidationError, StringComparison.OrdinalIgnoreCase);

            // Verify Turkish validation text updates live.
            Loc.Current.Language = Loc.Turkish;
            Assert.Contains("bevel", vm.LaserValidationError, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("89°", vm.LaserValidationError, StringComparison.Ordinal);

            vm.MaxBevelAngleText = "45";
            Assert.Null(vm.LaserValidationError);
            Assert.True(vm.CanExport);
            Assert.True(vm.ExportCommand.CanExecute(null));
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public async Task Per_stock_results_display_paths_metrics_common_cuts_and_warnings_in_both_english_and_turkish()
    {
        try
        {
            Loc.Current.Language = Loc.English;

            var stockWithCommonCutAndWarning = new ExportStockResultDto(
                Index: 1,
                JobId: "job-1",
                Status: ExportProtocol.WrittenStatus,
                FailureReason: null,
                Path: @"C:\out\job-1_001.step",
                PlacedCount: 4,
                SolidCount: 4,
                BBoxXMin: 0, BBoxXMax: 6000, BBoxYMin: 0, BBoxYMax: 40, BBoxZMin: 0, BBoxZMax: 40,
                Warnings: new[] { "bevel angle clamped to 45 deg on contour 3" },
                GCodePath: @"C:\out\job-1_001.nc",
                ToolpathJsonPath: @"C:\out\job-1_001.toolpath.json",
                ToolpathSummary: new ExportToolpathSummaryDto(
                    ContourCount: 8,
                    PierceCount: 7,
                    CutLengthMm: 1425.5,
                    RapidLengthMm: 2800.0,
                    EstimatedTimeSec: 52.4,
                    CommonCutSavedCount: 2,
                    MaxBevelAngleDeg: 45.0,
                    PostProcessor: LaserExportOptions.PostBochuFscutKey,
                    Kinematics: LaserExportOptions.Kinematics5AxisKey,
                    RotaryAxis: LaserExportOptions.RotaryAxisCKey));

            var stockWithoutCommonCutOrWarning = new ExportStockResultDto(
                Index: 2,
                JobId: "job-1",
                Status: ExportProtocol.WrittenStatus,
                FailureReason: null,
                Path: null,
                PlacedCount: 3,
                SolidCount: 3,
                BBoxXMin: 0, BBoxXMax: 6000, BBoxYMin: 0, BBoxYMax: 40, BBoxZMin: 0, BBoxZMax: 40,
                Warnings: Array.Empty<string>(),
                GCodePath: @"C:\out\job-1_002.nc",
                ToolpathJsonPath: null,
                ToolpathSummary: new ExportToolpathSummaryDto(
                    ContourCount: 5,
                    PierceCount: 5,
                    CutLengthMm: 910.0,
                    RapidLengthMm: 1500.0,
                    EstimatedTimeSec: 31.0,
                    CommonCutSavedCount: 0,
                    MaxBevelAngleDeg: 0.0,
                    PostProcessor: LaserExportOptions.PostGenericIsoKey,
                    Kinematics: LaserExportOptions.Kinematics4AxisKey,
                    RotaryAxis: LaserExportOptions.RotaryAxisCKey));

            var vm = new ExportViewModel(
                (_, _) => throw new InvalidOperationException("unused"),
                @"C:\out",
                laserConfiguredExporter: (_, _, _, _, _, _) => Task.FromResult(new ExportRunResult(
                    new ExportResponse(
                        ExportProtocol.ProtocolVersion,
                        "corr-1",
                        new[] { stockWithCommonCutAndWarning, stockWithoutCommonCutOrWarning }),
                    @"C:\out\export.json")));
            vm.SelectedExportFormat = ExportProtocol.FormatBoth;

            await vm.ExportCommand.ExecuteAsync();

            // English verification
            Assert.Equal(2, vm.Stocks.Count);
            Assert.True(vm.IsWarning);
            Assert.Contains("1 warning", vm.Banner, StringComparison.OrdinalIgnoreCase);

            ExportStockItem s1 = vm.Stocks[0];
            Assert.Equal("Stock 1 · job-1", s1.Title);
            Assert.Equal("Written", s1.Status);
            Assert.Contains("job-1_001.step", s1.Detail, StringComparison.Ordinal);
            Assert.Contains("job-1_001.nc", s1.Detail, StringComparison.Ordinal);
            Assert.Contains("job-1_001.toolpath.json", s1.Detail, StringComparison.Ordinal);
            Assert.True(s1.HasMetrics);
            Assert.Contains("8 contours", s1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("7 pierces", s1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("1425.5 mm", s1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("2 common-cut saved", s1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("52.4 s", s1.MetricsSummary, StringComparison.Ordinal);
            Assert.True(s1.HasWarnings);
            Assert.Contains("Warning:", s1.WarningsSummary, StringComparison.Ordinal);
            Assert.Contains("bevel angle clamped to 45 deg", s1.WarningsSummary, StringComparison.Ordinal);

            ExportStockItem s2 = vm.Stocks[1];
            Assert.Contains("job-1_002.nc", s2.Detail, StringComparison.Ordinal);
            Assert.True(s2.HasMetrics);
            Assert.Contains("5 contours", s2.MetricsSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("common-cut", s2.MetricsSummary!, StringComparison.OrdinalIgnoreCase);
            Assert.False(s2.HasWarnings);

            // Live toggle to Turkish updates every stock row, metrics label, warning header, and banner.
            Loc.Current.Language = Loc.Turkish;

            ExportStockItem tr1 = vm.Stocks[0];
            Assert.Equal("Stok 1 · job-1", tr1.Title);
            Assert.Equal("Yazıldı", tr1.Status);
            Assert.Contains("4 parça", tr1.Detail, StringComparison.Ordinal);
            Assert.Contains("job-1_001.step", tr1.Detail, StringComparison.Ordinal);
            Assert.Contains("job-1_001.nc", tr1.Detail, StringComparison.Ordinal);
            Assert.Contains("job-1_001.toolpath.json", tr1.Detail, StringComparison.Ordinal);
            Assert.Contains("8 kontur", tr1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("7 delme", tr1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("kesim 1425.5 mm", tr1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("2 ortak kesim tasarrufu", tr1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("52.4 sn", tr1.MetricsSummary, StringComparison.Ordinal);
            Assert.Contains("Uyarı:", tr1.WarningsSummary, StringComparison.Ordinal);
            Assert.Contains("bevel angle clamped to 45 deg", tr1.WarningsSummary, StringComparison.Ordinal);
            Assert.Contains("1 uyarı", vm.Banner, StringComparison.OrdinalIgnoreCase);

            ExportStockItem tr2 = vm.Stocks[1];
            Assert.DoesNotContain("ortak kesim", tr2.MetricsSummary!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public void Live_language_toggle_preserves_all_export_selections_and_updates_display_names()
    {
        try
        {
            Loc.Current.Language = Loc.English;
            var vm = new ExportViewModel(
                (_, _) => throw new InvalidOperationException("unused"),
                @"C:\out",
                ResultsFixture.Create());

            vm.SelectedExportFormat = ExportProtocol.FormatBoth;
            vm.SelectedFrameConvention = ExportProtocol.FramePlusXEnd;
            vm.SelectedPostProcessor = LaserExportOptions.PostSiemens840DKey;
            vm.SelectedKinematics = LaserExportOptions.Kinematics5AxisKey;
            vm.SelectedRotaryAxis = LaserExportOptions.RotaryAxisAKey;

            Assert.Equal("STEP + Laser G-Code", vm.ExportFormatOptions[2].DisplayName);
            Assert.Equal("5-Axis Bevel (X, Y, Z, C/A + B)", vm.KinematicsOptions[1].DisplayName);
            Assert.Equal("A-axis", vm.RotaryAxisOptions[1].DisplayName);
            Assert.Equal("Export STEP & Laser G-Code", vm.ExportButtonLabel);

            // Switch EN -> TR
            Loc.Current.Language = Loc.Turkish;

            Assert.Equal(ExportProtocol.FormatBoth, vm.SelectedExportFormat);
            Assert.Equal(ExportProtocol.FramePlusXEnd, vm.SelectedFrameConvention);
            Assert.Equal(LaserExportOptions.PostSiemens840DKey, vm.SelectedPostProcessor);
            Assert.Equal(LaserExportOptions.Kinematics5AxisKey, vm.SelectedKinematics);
            Assert.Equal(LaserExportOptions.RotaryAxisAKey, vm.SelectedRotaryAxis);
            Assert.True(vm.IsLaserSettingsVisible);
            Assert.True(vm.IsFiveAxisSelected);
            Assert.Equal("STEP + Lazer G-Kodu", vm.ExportFormatOptions[2].DisplayName);
            Assert.Equal("5 Eksen Açılı / Bevel (X, Y, Z, C/A + B)", vm.KinematicsOptions[1].DisplayName);
            Assert.Equal("A ekseni", vm.RotaryAxisOptions[1].DisplayName);
            Assert.Equal("STEP ve Lazer G-Kodu Dışa Aktar", vm.ExportButtonLabel);

            // Switch TR -> EN
            Loc.Current.Language = Loc.English;

            Assert.Equal(ExportProtocol.FormatBoth, vm.SelectedExportFormat);
            Assert.Equal(ExportProtocol.FramePlusXEnd, vm.SelectedFrameConvention);
            Assert.Equal(LaserExportOptions.PostSiemens840DKey, vm.SelectedPostProcessor);
            Assert.Equal(LaserExportOptions.Kinematics5AxisKey, vm.SelectedKinematics);
            Assert.Equal(LaserExportOptions.RotaryAxisAKey, vm.SelectedRotaryAxis);
            Assert.Equal("STEP + Laser G-Code", vm.ExportFormatOptions[2].DisplayName);
            Assert.Equal("Export STEP & Laser G-Code", vm.ExportButtonLabel);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public async Task ShellViewModel_persists_and_restores_laser_export_preferences_across_setup_runs_and_restarts()
    {
        string partsDir = Path.Combine(_directory, "parts");
        string outDir = Path.Combine(_directory, "out");
        string settingsPath = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(partsDir);
        Directory.CreateDirectory(outDir);

        AppSettingsStore.SaveTo(settingsPath, new AppSettings(
            PartsDirectory: partsDir,
            OutputDirectory: outDir,
            ExportFormat: ExportProtocol.FormatGCode,
            LaserPostProcessor: LaserExportOptions.PostBochuFscutKey,
            LaserKinematics: LaserExportOptions.Kinematics5AxisKey,
            LaserRotaryAxis: LaserExportOptions.RotaryAxisAKey,
            LaserFeedRateMmPerMin: 3600,
            LaserLeadInLengthMm: 2.5,
            LaserLeadOutLengthMm: 1.5,
            LaserPierceDelayMs: 280,
            LaserZSafeMm: 35,
            LaserMaxBevelAngleDeg: 38,
            LaserEmitToolpathJson: false));

        string? capturedFormat = null;
        LaserExportOptions? capturedLaser = null;
        var runDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => Task.FromResult(ResultsFixture.Create()),
            settingsPath: settingsPath,
            laserExportRun: (_, _, _, format, laser, _) =>
            {
                capturedFormat = format;
                capturedLaser = laser;
                return Task.FromResult(new ExportRunResult(
                    new ExportResponse(ExportProtocol.ProtocolVersion, "corr", Array.Empty<ExportStockResultDto>()),
                    Path.Combine(outDir, "export.json")));
            });

        shell.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShellViewModel.Current) && shell.Current == shell.Results)
            {
                runDone.TrySetResult(true);
            }
        };

        // Startup restores persisted laser export preferences into ExportViewModel.
        Assert.Equal(ExportProtocol.FormatGCode, shell.Export.SelectedExportFormat);
        Assert.True(shell.Export.IsLaserSettingsVisible);
        Assert.Equal(LaserExportOptions.PostBochuFscutKey, shell.Export.SelectedPostProcessor);
        Assert.Equal(LaserExportOptions.Kinematics5AxisKey, shell.Export.SelectedKinematics);
        Assert.Equal(LaserExportOptions.RotaryAxisAKey, shell.Export.SelectedRotaryAxis);
        Assert.Equal(3600, shell.Export.FeedRateMmPerMin);
        Assert.Equal(2.5, shell.Export.LeadInLengthMm);
        Assert.Equal(1.5, shell.Export.LeadOutLengthMm);
        Assert.Equal(280, shell.Export.PierceDelayMs);
        Assert.Equal(35, shell.Export.ZSafeMm);
        Assert.Equal(38, shell.Export.MaxBevelAngleDeg);
        Assert.False(shell.Export.EmitToolpathJson);

        // Mutating preferences on Export persists immediately to settings.json.
        shell.Export.SelectedExportFormat = ExportProtocol.FormatBoth;
        shell.Export.SelectedPostProcessor = LaserExportOptions.PostSiemens840DKey;
        shell.Export.FeedRateMmPerMin = 4800;
        shell.Export.EmitToolpathJson = true;

        AppSettings afterExportEdit = AppSettingsStore.LoadFrom(settingsPath);
        Assert.Equal(ExportProtocol.FormatBoth, afterExportEdit.ExportFormat);
        Assert.Equal(LaserExportOptions.PostSiemens840DKey, afterExportEdit.LaserPostProcessor);
        Assert.Equal(4800, afterExportEdit.LaserFeedRateMmPerMin);
        Assert.True(afterExportEdit.LaserEmitToolpathJson);

        // Running a Setup job saves Setup snapshot and recreates ExportViewModel without losing laser settings.
        shell.Setup.RunCommand.Execute(null);
        Assert.Same(runDone.Task, await Task.WhenAny(runDone.Task, Task.Delay(TimeSpan.FromSeconds(5))));

        Assert.Equal(ExportProtocol.FormatBoth, shell.Export.SelectedExportFormat);
        Assert.Equal(LaserExportOptions.PostSiemens840DKey, shell.Export.SelectedPostProcessor);
        Assert.Equal(4800, shell.Export.FeedRateMmPerMin);
        Assert.Equal(LaserExportOptions.Kinematics5AxisKey, shell.Export.SelectedKinematics);

        AppSettings afterSetupRun = AppSettingsStore.LoadFrom(settingsPath);
        Assert.Equal(ExportProtocol.FormatBoth, afterSetupRun.ExportFormat);
        Assert.Equal(LaserExportOptions.PostSiemens840DKey, afterSetupRun.LaserPostProcessor);
        Assert.Equal(4800, afterSetupRun.LaserFeedRateMmPerMin);

        // Exporting forwards persisted format + LaserExportOptions to the laser export delegate.
        await shell.Export.ExportAsync();
        Assert.Equal(ExportProtocol.FormatBoth, capturedFormat);
        Assert.NotNull(capturedLaser);
        Assert.Equal(PostProcessorKind.Siemens840D, capturedLaser.PostProcessor);
        Assert.Equal(LaserKinematicsMode.FiveAxisBevel, capturedLaser.Kinematics);
        Assert.Equal(4800, capturedLaser.FeedRateMmPerMin);
        Assert.True(capturedLaser.EmitToolpathJson);

        // Full restart loads back the exact saved settings.
        var restarted = new ShellViewModel(
            () => null,
            runner: (_, _, _) => throw new InvalidOperationException("unused"),
            settingsPath: settingsPath);
        Assert.Equal(ExportProtocol.FormatBoth, restarted.Export.SelectedExportFormat);
        Assert.Equal(LaserExportOptions.PostSiemens840DKey, restarted.Export.SelectedPostProcessor);
        Assert.Equal(LaserExportOptions.Kinematics5AxisKey, restarted.Export.SelectedKinematics);
        Assert.Equal(LaserExportOptions.RotaryAxisAKey, restarted.Export.SelectedRotaryAxis);
        Assert.Equal(4800, restarted.Export.FeedRateMmPerMin);
        Assert.Equal(280, restarted.Export.PierceDelayMs);
        Assert.True(restarted.Export.EmitToolpathJson);
    }

    [Fact]
    public void ExportView_renders_offscreen_cleanly_in_both_step_and_gcode_modes()
    {
        Exception? failure = null;
        int stepPngBytes = 0;
        int gcodePngBytes = 0;
        int stepNonWhitePixels = 0;
        int gcodeNonWhitePixels = 0;
        Visibility stepPanelVisibility = Visibility.Visible;
        Visibility gcodePanelVisibility = Visibility.Collapsed;
        Visibility gcodeMetricsVisibility = Visibility.Collapsed;
        Visibility gcodeWarningsVisibility = Visibility.Collapsed;

        var thread = new Thread(() =>
        {
            string prevLang = Loc.Current.Language;
            try
            {
                Loc.Current.Language = Loc.English;

                // 1. STEP mode render
                var stepVm = new ExportViewModel(
                    (_, _) => throw new InvalidOperationException("never"),
                    @"C:\out",
                    ResultsFixture.Create());
                var stepView = new ExportView { DataContext = stepVm };
                (stepPngBytes, stepNonWhitePixels) = RenderOffscreen(stepView);
                Border stepLaserPanel = Assert.Single(
                    Descendants<Border>(stepView),
                    b => string.Equals(b.Tag as string, "laser-settings-panel", StringComparison.Ordinal));
                stepPanelVisibility = stepLaserPanel.Visibility;

                // 2. G-Code + results mode render
                var gcodeVm = new ExportViewModel(
                    (_, _) => throw new InvalidOperationException("never"),
                    @"C:\out",
                    ResultsFixture.Create(),
                    laserConfiguredExporter: (_, _, _, _, _, _) => Task.FromResult(new ExportRunResult(
                        new ExportResponse(
                            ExportProtocol.ProtocolVersion,
                            "corr-render",
                            new[]
                            {
                                new ExportStockResultDto(
                                    1, "job-1", ExportProtocol.WrittenStatus, null, @"C:\out\job-1_001.step",
                                    4, 4, 0, 6000, 0, 40, 0, 40,
                                    new[] { "bevel angle clamped to 45 deg" },
                                    GCodePath: @"C:\out\job-1_001.nc",
                                    ToolpathJsonPath: @"C:\out\job-1_001.toolpath.json",
                                    ToolpathSummary: new ExportToolpathSummaryDto(
                                        6, 6, 1120.5, 2200.0, 41.2, 1, 30.0,
                                        LaserExportOptions.PostBochuFscutKey,
                                        LaserExportOptions.Kinematics5AxisKey,
                                        LaserExportOptions.RotaryAxisCKey)),
                            }),
                        @"C:\out\export.json")));
                gcodeVm.SelectedExportFormat = ExportProtocol.FormatBoth;
                gcodeVm.SelectedKinematics = LaserExportOptions.Kinematics5AxisKey;
                gcodeVm.ExportAsync().GetAwaiter().GetResult();

                var gcodeView = new ExportView { DataContext = gcodeVm };
                (gcodePngBytes, gcodeNonWhitePixels) = RenderOffscreen(gcodeView);

                Border gcodeLaserPanel = Assert.Single(
                    Descendants<Border>(gcodeView),
                    b => string.Equals(b.Tag as string, "laser-settings-panel", StringComparison.Ordinal));
                gcodePanelVisibility = gcodeLaserPanel.Visibility;

                TextBlock metricsBlock = Assert.Single(
                    Descendants<TextBlock>(gcodeView),
                    t => string.Equals(t.Tag as string, "stock-metrics", StringComparison.Ordinal));
                gcodeMetricsVisibility = metricsBlock.Visibility;

                Border warningsBorder = Assert.Single(
                    Descendants<Border>(gcodeView),
                    b => string.Equals(b.Tag as string, "stock-warnings", StringComparison.Ordinal));
                gcodeWarningsVisibility = warningsBorder.Visibility;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Loc.Current.Language = prevLang;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(stepPngBytes > 1024, $"STEP render produced only {stepPngBytes} bytes");
        Assert.True(stepNonWhitePixels > 0, "STEP render was blank");
        Assert.Equal(Visibility.Collapsed, stepPanelVisibility);

        Assert.True(gcodePngBytes > 1024, $"G-Code render produced only {gcodePngBytes} bytes");
        Assert.True(gcodeNonWhitePixels > 0, "G-Code render was blank");
        Assert.Equal(Visibility.Visible, gcodePanelVisibility);
        Assert.Equal(Visibility.Visible, gcodeMetricsVisibility);
        Assert.Equal(Visibility.Visible, gcodeWarningsVisibility);
    }

    private static (int PngBytes, int NonWhitePixels) RenderOffscreen(FrameworkElement view)
    {
        var host = new Border
        {
            Width = RenderWidth,
            Height = RenderHeight,
            Background = Brushes.White,
            Child = view,
        };

        host.Measure(new Size(RenderWidth, RenderHeight));
        host.Arrange(new Rect(0, 0, RenderWidth, RenderHeight));
        host.UpdateLayout();

        var bitmap = new RenderTargetBitmap(RenderWidth, RenderHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);

        byte[] pixels = new byte[RenderWidth * RenderHeight * 4];
        bitmap.CopyPixels(pixels, RenderWidth * 4, 0);
        int nonWhite = 0;
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            if (pixels[offset] != 0xFF || pixels[offset + 1] != 0xFF || pixels[offset + 2] != 0xFF)
            {
                nonWhite++;
            }
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ((int)ms.Length, nonWhite);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    public void Dispose()
    {
        Loc.Current.Language = Loc.English;
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
