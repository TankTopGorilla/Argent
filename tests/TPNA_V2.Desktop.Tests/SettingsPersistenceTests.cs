using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// Persistence is exercised through injected paths only: the real settings file under %APPDATA%
/// is never read or written by a test.
/// </summary>
public sealed class SettingsPersistenceTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "tpna-desktop-settings-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_directory, "settings.json");

    [Fact]
    public void Settings_and_history_round_trip_through_the_injected_path()
    {
        var job = new RecentJob(
            new DateTimeOffset(2026, 11, 9, 14, 30, 0, TimeSpan.FromHours(3)),
            @"C:\parts",
            @"C:\parts\list.csv",
            4);
        AppSettings settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\parts\list.csv",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6500,
            StartGapMm: 12,
            InterPartGapMm: 4.5,
            RightClampDeadzoneMm: 7,
            KerfMm: 1.5,
            Strategy: "ffd",
            CommonCuts: true).WithRecentJob(job);

        AppSettingsStore.SaveTo(SettingsPath, settings);
        AppSettings loaded = AppSettingsStore.LoadFrom(SettingsPath);

        Assert.Equal(settings, loaded);
        RecentJob loadedJob = Assert.Single(loaded.RecentJobs);
        Assert.Equal(job, loadedJob);
        Assert.Equal(6500, loaded.StockLengthMm);
    }

    [Fact]
    public void The_history_keeps_the_newest_five_jobs_oldest_first()
    {
        AppSettings settings = new();

        for (int i = 0; i < 7; i++)
        {
            settings = settings.WithRecentJob(new RecentJob(
                DateTimeOffset.UnixEpoch.AddMinutes(i), $@"C:\p{i}", $@"C:\p{i}.csv", i));
        }

        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, settings.RecentJobs.Select(j => j.StockCount));
        Assert.True(settings.RecentJobs
            .Zip(settings.RecentJobs.Skip(1))
            .All(pair => pair.First.Timestamp < pair.Second.Timestamp));
    }

    [Fact]
    public void A_run_start_saves_the_setup_and_keeps_the_history()
    {
        var saved = new List<AppSettings>();
        AppSettings initial = new AppSettings(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\parts.csv",
            OutputDirectory: @"C:\out").WithRecentJob(new RecentJob(
                DateTimeOffset.UnixEpoch, @"C:\old", @"C:\old.csv", 2));

        var vm = new SetupViewModel(() => null, () => null, initial, saved.Add);
        vm.StockLengthMm = 6500;
        vm.KerfMm = 1.5;

        Assert.True(vm.RunCommand.CanExecute(null));
        vm.RunCommand.Execute(null);

        AppSettings written = Assert.Single(saved);
        Assert.Equal(6500, written.StockLengthMm);
        Assert.Equal(1.5, written.KerfMm);
        Assert.Equal(@"C:\out", written.OutputDirectory);
        Assert.Single(written.RecentJobs);
        Assert.Equal(@"C:\old", written.RecentJobs[0].PartsDirectory);
    }

    [Fact]
    public void A_completed_run_appends_its_stock_count_to_the_persisted_history()
    {
        AppSettings initial = new(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\parts.csv",
            OutputDirectory: @"C:\out");
        AppSettingsStore.SaveTo(SettingsPath, initial);

        var saved = new List<AppSettings>();
        var vm = new SetupViewModel(() => null, () => null, AppSettingsStore.LoadFrom(SettingsPath), saved.Add);

        vm.RecordCompletedRun(4);

        AppSettings written = Assert.Single(saved);
        RecentJob job = Assert.Single(written.RecentJobs);
        Assert.Equal(4, job.StockCount);
        Assert.Equal(@"C:\parts", job.PartsDirectory);
        Assert.Equal(@"C:\parts.csv", job.CuttingListPath);
        Assert.True(job.Timestamp > DateTimeOffset.Now.AddMinutes(-1));

        AppSettingsStore.SaveTo(SettingsPath, written);
        Assert.Equal(4, Assert.Single(AppSettingsStore.LoadFrom(SettingsPath).RecentJobs).StockCount);
    }

    [Fact]
    public void Shell_startup_populates_setup_from_the_injected_settings_file()
    {
        AppSettingsStore.SaveTo(SettingsPath, new AppSettings(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\parts.csv",
            OutputDirectory: @"C:\out",
            StockLengthMm: 7200,
            KerfMm: 2));

        var shell = new ShellViewModel(
            () => null,
            () => null,
            runner: (_, _, _) => throw new InvalidOperationException("selftest never runs a job"),
            settingsPath: SettingsPath);

        Assert.Equal(7200, shell.Setup.StockLengthMm);
        Assert.Equal(2, shell.Setup.KerfMm);
        Assert.Equal(@"C:\parts", shell.Setup.PartsDirectory);
        Assert.Equal(@"C:\out", shell.Setup.OutputDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
