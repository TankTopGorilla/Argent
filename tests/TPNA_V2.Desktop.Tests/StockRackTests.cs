using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Domain;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// The Setup screen as a rack editor. The hard requirement these tests exist for: an installation whose
/// settings file predates the rack must load, render and run exactly as it did — one length, unlimited —
/// while a workshop that has several bar lengths can describe what is actually on the rack.
/// </summary>
public sealed class StockRackTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "tpna-rack-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_directory, "settings.json");

    /// <summary>
    /// Every key an existing installation could have on disk before the rack existed. The
    /// <c>PartTablePath</c> key is still in it ON PURPOSE: a settings file written by the build that
    /// had a part-table field must load, and the loader must ignore a key this build no longer knows.
    /// </summary>
    private const string LegacySettingsJson = """
        {
          "PartsDirectory": "C:\\parts",
          "PartTablePath": "C:\\parts\\listing.csv",
          "OutputDirectory": "C:\\out",
          "StockLengthMm": 6500,
          "StartGapMm": 12,
          "InterPartGapMm": 4.5,
          "RightClampDeadzoneMm": 7,
          "KerfMm": 1.5,
          "Strategy": "ffd",
          "CommonCuts": true,
          "RecentJobs": []
        }
        """;

    private void WriteLegacyFile()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SettingsPath, LegacySettingsJson);
    }

    private static SetupViewModel Create(AppSettings settings, Action<AppSettings>? persist = null) =>
        new(() => null, settings, persist);

    private static SetupViewModel WithRack(params (double Length, int Count)[] rows)
    {
        AppSettings settings = new(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out");
        SetupViewModel vm = Create(settings);
        vm.StockRows.Clear();
        foreach ((double length, int count) in rows)
        {
            vm.StockRows.Add(new StockRowViewModel(length, count));
        }

        return vm;
    }

    // ---- 5: the old file keeps today's behaviour -------------------------------------------------

    [Fact]
    public void An_old_settings_file_shows_one_unlimited_row_and_keeps_the_default_run_path()
    {
        WriteLegacyFile();

        SetupViewModel vm = Create(AppSettingsStore.LoadFrom(SettingsPath));

        Assert.Single(vm.StockRows);
        Assert.Equal(6500, vm.StockRows[0].LengthMm);
        Assert.True(vm.StockRows[0].IsUnlimited);

        PrototypeOptions options = vm.BuildOptions();

        // The compatibility guarantee: no rack means the runner takes its pre-inventory path, so
        // JobSettings builds StockInventory.Unlimited(StockLengthMm) exactly as before this change.
        Assert.True(options.StockBatches.IsDefaultOrEmpty);
        Assert.Equal(6500, options.StockLengthMm);
    }

    // ---- 6: rows persist -------------------------------------------------------

    [Fact]
    public void Two_rows_persist_and_reload_with_the_same_lengths_and_counts()
    {
        Directory.CreateDirectory(_directory);

        AppSettings? saved = null;
        SetupViewModel saving = Create(
            new AppSettings(
                PartsDirectory: @"C:\parts",
                OutputDirectory: @"C:\out"),
            s => saved = s);
        saving.StockRows.Clear();
        saving.StockRows.Add(new StockRowViewModel(6000, 3));
        saving.StockRows.Add(new StockRowViewModel(12000, int.MaxValue));
        saving.RemnantThresholdMm = 450;

        Assert.True(saving.RunCommand.CanExecute(null));
        saving.RunCommand.Execute(null);

        Assert.NotNull(saved);
        AppSettingsStore.SaveTo(SettingsPath, saved);

        SetupViewModel reloaded = Create(AppSettingsStore.LoadFrom(SettingsPath));

        Assert.Equal(2, reloaded.StockRows.Count);
        Assert.Equal(6000, reloaded.StockRows[0].LengthMm);
        Assert.Equal(3, reloaded.StockRows[0].FiniteCount);
        Assert.Equal(3, reloaded.StockRows[0].Count);
        Assert.False(reloaded.StockRows[0].IsUnlimited);
        Assert.Equal(12000, reloaded.StockRows[1].LengthMm);
        Assert.True(reloaded.StockRows[1].IsUnlimited);

        // The box must not show int.MaxValue to an operator: an unlimited row keeps a finite number
        // in the editor and only the domain-facing Count is int.MaxValue.
        Assert.Equal(1, reloaded.StockRows[1].FiniteCount);
        Assert.Equal(int.MaxValue, reloaded.StockRows[1].Count);
        Assert.Equal(450, reloaded.RemnantThresholdMm);
    }

    // ---- 7: BuildOptions carries the rack and the remnant minimum --------------------------------

    [Fact]
    public void Build_options_carries_a_two_length_rack_and_the_remnant_minimum()
    {
        SetupViewModel vm = WithRack((6000, 3), (12000, 1));
        vm.RemnantThresholdMm = 450;

        PrototypeOptions options = vm.BuildOptions();

        Assert.Equal(2, options.StockBatches.Length);
        Assert.Equal(new StockBatch(6000, 3), options.StockBatches[0]);
        Assert.Equal(new StockBatch(12000, 1), options.StockBatches[1]);
        Assert.Equal(450, options.RemnantThresholdMm);

        // The CLI derives the run's reference length as the longest bar (Program.cs:146); a desktop job
        // must not disagree with the equivalent --stock-batch command.
        Assert.Equal(12000, options.StockLengthMm);
    }

    // ---- 8: unlimited is int.MaxValue -----------------------------------------------------------

    [Fact]
    public void An_unlimited_row_maps_to_int_max_value_not_zero_or_minus_one()
    {
        SetupViewModel vm = WithRack((6000, int.MaxValue), (12000, 2));

        PrototypeOptions options = vm.BuildOptions();

        Assert.Equal(int.MaxValue, options.StockBatches[0].Count);
        Assert.True(options.StockBatches[0].IsUnlimited);
        Assert.NotEqual(0, options.StockBatches[0].Count);
        Assert.NotEqual(-1, options.StockBatches[0].Count);
    }

    // ---- 9: a bad length is rejected by name ----------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_zero_or_negative_row_length_is_rejected(double badLength)
    {
        SetupViewModel vm = WithRack((6000, 3), (badLength, 1));

        Assert.False(vm.IsValid);
        Assert.Equal("Stock length (row 2) must be a finite number greater than 0.", vm.ValidationMessage);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    // ---- 10: a zero count is rejected -----------------------------------------------------------

    [Fact]
    public void A_zero_count_row_is_rejected()
    {
        SetupViewModel vm = WithRack((6000, 3), (12000, 0));

        Assert.False(vm.IsValid);
        Assert.Equal(
            "Stock count (row 2) must be at least 1 bar, or mark the row unlimited.",
            vm.ValidationMessage);
    }

    // ---- 11: a duplicate length is rejected -----------------------------------------------------

    [Fact]
    public void Two_rows_with_the_same_length_are_rejected()
    {
        SetupViewModel vm = WithRack((6000, 3), (6000, 1));

        Assert.False(vm.IsValid);
        Assert.Equal("The rack lists 6000 mm twice; combine them into one row.", vm.ValidationMessage);
    }

    /// <summary>
    /// The operator's typo-proof path: type a count, tick Unlimited, untick it — the number must come
    /// back, and the domain must see int.MaxValue only while the box is ticked.
    /// </summary>
    [Fact]
    public void An_unlimited_row_keeps_the_typed_count_and_only_reports_int_max_value_while_ticked()
    {
        var row = new StockRowViewModel(6000, 5);

        Assert.Equal(5, row.FiniteCount);
        Assert.Equal(5, row.Count);
        Assert.Equal(new StockBatch(6000, 5), row.ToBatch());

        row.IsUnlimited = true;

        Assert.Equal(5, row.FiniteCount);
        Assert.Equal(int.MaxValue, row.Count);
        Assert.Equal(new StockBatch(6000, int.MaxValue), row.ToBatch());

        row.IsUnlimited = false;

        Assert.Equal(5, row.FiniteCount);
        Assert.Equal(5, row.Count);
        Assert.Equal(new StockBatch(6000, 5), row.ToBatch());
    }

    // ---- 12: add/remove keep the legacy length consistent ---------------------------------------
    [Fact]
    public void Add_and_remove_change_the_row_count_and_keep_the_legacy_length_consistent()
    {
        SetupViewModel vm = Create(new AppSettings());

        Assert.Single(vm.StockRows);
        Assert.True(vm.StockRows[0].IsUnlimited);
        Assert.Equal(6000, vm.StockLengthMm);

        vm.AddStockRowCommand.Execute(null);

        Assert.Equal(2, vm.StockRows.Count);

        vm.RemoveStockRowCommand.Execute(vm.StockRows[1]);

        Assert.Single(vm.StockRows);
        Assert.Equal(6000, vm.StockLengthMm);

        vm.StockRows[0].LengthMm = 7200;

        Assert.Equal(7200, vm.StockLengthMm);
        PrototypeOptions options = vm.BuildOptions();
        Assert.Equal(7200, options.StockLengthMm);
        Assert.True(options.StockBatches.IsDefaultOrEmpty);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
