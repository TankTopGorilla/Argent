using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Models;
using TPNA_V2.Desktop.ViewModels;

namespace TPNA_V2.Desktop.Tests;

public sealed class SetupViewModelTests
{
    [Fact]
    public void Defaults_come_from_the_supplied_app_settings()
    {
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6500,
            StartGapMm: 12,
            InterPartGapMm: 4,
            RightClampDeadzoneMm: 25,
            KerfMm: 2,
            Strategy: "ffd",
            CommonCuts: true);

        SetupViewModel vm = Create(settings);

        Assert.Equal(@"C:\parts", vm.PartsDirectory);
        Assert.Equal(@"C:\out", vm.OutputDirectory);
        Assert.Equal(6500, vm.StockLengthMm);
        Assert.Equal(12, vm.StartGapMm);
        Assert.Equal(4, vm.InterPartGapMm);
        Assert.Equal(25, vm.RightClampDeadzoneMm);
        Assert.Equal(2, vm.KerfMm);
        Assert.Equal("ffd", vm.Strategy);
        Assert.True(vm.AllowCommonCuts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Invalid_stock_disables_run(double stock)
    {
        SetupViewModel vm = Create();

        vm.StockLengthMm = stock;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Non_finite_stock_disables_run()
    {
        SetupViewModel vm = Create();

        vm.StockLengthMm = double.NaN;

        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Start_gap_plus_clamp_at_or_above_stock_disables_run()
    {
        SetupViewModel vm = Create();
        vm.StockLengthMm = 6000;
        vm.StartGapMm = 5000;
        vm.RightClampDeadzoneMm = 1000;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));

        vm.RightClampDeadzoneMm = 999;

        Assert.True(vm.IsValid);
        Assert.True(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Negative_gap_disables_run()
    {
        SetupViewModel vm = Create();

        vm.InterPartGapMm = -0.5;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Valid_configuration_produces_the_exact_prototype_options()
    {
        SetupViewModel vm = Create();
        vm.PartsDirectory = @"C:\work\parts";
        vm.OutputDirectory = @"C:\work\out";
        vm.StockLengthMm = 4200;
        vm.StartGapMm = 7;
        vm.InterPartGapMm = 2.5;
        vm.RightClampDeadzoneMm = 33;
        vm.KerfMm = 1.2;
        vm.Strategy = "ffd";
        vm.AllowCommonCuts = true;

        PrototypeOptions? captured = null;
        vm.RunRequested += (_, options) => captured = options;

        Assert.True(vm.RunCommand.CanExecute(null));
        vm.RunCommand.Execute(null);

        Assert.NotNull(captured);
        Assert.Equal(@"C:\work\parts", captured.PartsDirectory);
        Assert.Equal(@"C:\work\out", captured.OutputDirectory);
        Assert.Equal(4200, captured.StockLengthMm);
        Assert.Equal(7, captured.StartGapMm);
        Assert.Equal(2.5, captured.InterPartGapMm);
        Assert.Equal(33, captured.RightClampDeadzoneMm);
        Assert.Equal(1.2, captured.KerfMm);
        Assert.Equal("ffd", captured.Strategy);
        Assert.Equal("STEP", captured.Format);
        Assert.Equal(TimeSpan.FromMinutes(15), captured.Timeout);
        Assert.True(captured.AllowCommonCuts);
    }

    [Fact]
    public void Picker_delegates_fill_the_fields()
    {
        var folders = new Queue<string?>(new[] { @"C:\picked\parts", @"C:\picked\out" });
        var vm = new SetupViewModel(() => folders.Dequeue(), new AppSettings());

        vm.BrowsePartsCommand.Execute(null);
        vm.BrowseOutputCommand.Execute(null);

        Assert.Equal(@"C:\picked\parts", vm.PartsDirectory);
        Assert.Equal(@"C:\picked\out", vm.OutputDirectory);
    }

    [Fact]
    public void Missing_paths_disable_run_even_when_settings_are_valid()
    {
        SetupViewModel vm = Create();
        vm.OutputDirectory = "";

        Assert.True(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Run_is_disabled_while_a_job_is_running()
    {
        SetupViewModel vm = Create();

        Assert.True(vm.RunCommand.CanExecute(null));
        vm.IsRunning = true;

        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Validation_message_names_the_first_blocking_reason()
    {
        SetupViewModel vm = Create();
        vm.PartsDirectory = "";

        Assert.Equal("Import parts and select an output folder.", vm.ValidationMessage);

        vm.PartsDirectory = @"C:\parts";
        vm.StockLengthMm = 0;

        Assert.Equal("Stock length must be a finite number greater than 0.", vm.ValidationMessage);

        vm.StockLengthMm = 6500;

        Assert.Equal(string.Empty, vm.ValidationMessage);
    }

    [Fact]
    public void Per_bar_rack_validation_rejects_short_bar_when_start_gap_plus_clamp_exhausts_it()
    {
        SetupViewModel vm = Create();
        vm.StockRows.Clear();
        vm.StockRows.Add(new StockRowViewModel(6000, 1));
        vm.StockRows.Add(new StockRowViewModel(12000, 1));
        vm.StartGapMm = 0;
        vm.RightClampDeadzoneMm = 6000;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Contains("row 1", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("6000", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);

        vm.RightClampDeadzoneMm = 5999;

        Assert.True(vm.IsValid);
        Assert.True(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void RecentJobItems_are_newest_first_and_LoadRecentJob_sets_folder_and_clears_imported_parts()
    {
        var older = new RecentJob(new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), @"C:\jobs\older", 2);
        var newer = new RecentJob(new DateTimeOffset(2026, 11, 2, 10, 30, 0, TimeSpan.Zero), @"C:\jobs\newer", 5);
        AppSettings settings = new AppSettings(OutputDirectory: @"C:\out")
            .WithRecentJob(older)
            .WithRecentJob(newer);

        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(
            new[] { @"C:\cad\A.step" },
            ImmutableArray.Create(new PartQuantity("A", 2)));
        var imported = new ImportPartsResult(
            selected,
            ImmutableArray.Create(new PartImportRowSnapshot(@"C:\cad\A.step", "A", PartRowStatus.Ready, "Tube", 500, null, 2)));

        var vm = new SetupViewModel(() => null, settings, importParts: _ => imported);

        Assert.True(vm.HasRecentJobs);
        Assert.Equal(2, vm.RecentJobItems.Count);
        Assert.Equal(newer, vm.RecentJobItems[0]);
        Assert.Equal(older, vm.RecentJobItems[1]);

        vm.ImportPartsCommand.Execute(null);
        Assert.True(vm.HasImportedParts);

        Assert.True(vm.LoadRecentJobCommand.CanExecute(older));
        vm.LoadRecentJobCommand.Execute(older);

        Assert.False(vm.HasImportedParts);
        Assert.Equal(@"C:\jobs\older", vm.PartsDirectory);
        Assert.Equal(@"Folder: C:\jobs\older", vm.PartsSummary);
    }

    [Fact]
    public void Save_and_open_job_commands_invoke_delegates_and_events()
    {
        int saved = 0;
        int opened = 0;
        int saveEvents = 0;
        int openEvents = 0;

        var vm = new SetupViewModel(
            () => null,
            new AppSettings(PartsDirectory: @"C:\parts", OutputDirectory: @"C:\out"),
            saveJob: () => saved++,
            openJob: () => opened++);
        vm.SaveJobRequested += (_, _) => saveEvents++;
        vm.OpenJobRequested += (_, _) => openEvents++;

        Assert.True(vm.SaveJobCommand.CanExecute(null));
        Assert.True(vm.OpenJobCommand.CanExecute(null));

        vm.SaveJobCommand.Execute(null);
        vm.OpenJobCommand.Execute(null);

        Assert.Equal(1, saved);
        Assert.Equal(1, opened);
        Assert.Equal(1, saveEvents);
        Assert.Equal(1, openEvents);
    }

    [Fact]
    public void Job_document_and_saved_parts_round_trip_through_setup()
    {
        var saved = new System.Collections.Generic.List<AppSettings>();
        var defaults = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6000,
            KerfMm: 1.5,
            CommonCuts: true,
            StockBatches: System.Collections.Immutable.ImmutableArray.Create(
                new TPNA_V2.Domain.StockBatch(3000, 2),
                new TPNA_V2.Domain.StockBatch(6000, int.MaxValue)),
            SavedParts: System.Collections.Immutable.ImmutableArray.Create(
                new SavedPartEntry(@"C:\parts\P1.step", 4),
                new SavedPartEntry(@"C:\parts\P2.step", 0)),
            AssemblyMultiplier: 3);

        var vm = new SetupViewModel(() => null, defaults, saved.Add);

        Assert.True(vm.HasImportedParts);
        Assert.Contains("12 pieces", vm.PartsSummary);
        Assert.Contains("×3", vm.PartsSummary);
        Assert.Contains("1 skipped", vm.PartsSummary);

        JobDocument doc = vm.ToJobDocument();
        var other = Create();
        other.ApplyJobDocument(doc);

        Assert.Equal(vm.OutputDirectory, other.OutputDirectory);
        Assert.Equal(1.5, other.KerfMm);
        Assert.True(other.AllowCommonCuts);
        Assert.Equal(2, other.StockRows.Count);
        Assert.True(other.HasImportedParts);
        Assert.Contains("12 pieces", other.PartsSummary);
    }

    private static SetupViewModel Create(AppSettings? settings = null) =>
        new(() => null, settings ?? new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out"));
}
