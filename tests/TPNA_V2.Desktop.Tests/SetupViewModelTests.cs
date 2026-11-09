using System.Collections.Generic;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;

namespace TPNA_V2.Desktop.Tests;

public sealed class SetupViewModelTests
{
    [Fact]
    public void Defaults_come_from_the_supplied_app_settings()
    {
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\lists\parts.csv",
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
        Assert.Equal(@"C:\lists\parts.csv", vm.CuttingListPath);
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
        vm.CuttingListPath = @"C:\work\parts.csv";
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
        Assert.Equal(@"C:\work\parts.csv", captured.CuttingListPath);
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
        var vm = new SetupViewModel(() => folders.Dequeue(), () => @"C:\picked\parts.csv", new AppSettings());

        vm.BrowsePartsCommand.Execute(null);
        vm.BrowseCuttingListCommand.Execute(null);
        vm.BrowseOutputCommand.Execute(null);

        Assert.Equal(@"C:\picked\parts", vm.PartsDirectory);
        Assert.Equal(@"C:\picked\parts.csv", vm.CuttingListPath);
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

        Assert.Equal("Select the parts folder, cutting list and output folder.", vm.ValidationMessage);

        vm.PartsDirectory = @"C:\parts";
        vm.StockLengthMm = 0;

        Assert.Equal("Stock length must be a finite number greater than 0.", vm.ValidationMessage);

        vm.StockLengthMm = 6500;

        Assert.Equal(string.Empty, vm.ValidationMessage);
    }

    private static SetupViewModel Create(AppSettings? settings = null) =>
        new(() => null, () => null, settings ?? new AppSettings(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\parts.csv",
            OutputDirectory: @"C:\out"));
}
