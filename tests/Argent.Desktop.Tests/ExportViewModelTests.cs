using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.ViewModels;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

[Collection("WpfSta")]
public sealed class ExportViewModelTests
{
    [Fact]
    public async Task Success_lists_every_written_stock()
    {
        ExportViewModel vm = Create(
            _ => Response(
                Written(1, "job-1", 5, @"C:\out\job-1_001.step"),
                Written(2, "job-1", 5, @"C:\out\job-1_002.step")),
            @"C:\out");

        await vm.ExportCommand.ExecuteAsync();

        Assert.Equal(2, vm.Stocks.Count);
        Assert.All(vm.Stocks, s => Assert.True(s.Written));
        Assert.Equal("Stock 1 · job-1", vm.Stocks[0].Title);
        Assert.Equal("Written", vm.Stocks[0].Status);
        Assert.Contains("job-1_001.step", vm.Stocks[0].Detail);
        Assert.Equal("All 2 stock bars written.", vm.Banner);
        Assert.False(vm.IsWarning);
    }

    [Fact]
    public async Task Failed_stock_reports_the_parts_not_written()
    {
        ExportViewModel vm = Create(
            _ => Response(
                Written(1, "job-1", 5, @"C:\out\job-1_001.step"),
                Failed(2, "job-1", "no solid")),
            @"C:\out",
            ResultsFixture.Create());

        await vm.ExportCommand.ExecuteAsync();

        Assert.Equal("Failed", vm.Stocks[1].Status);
        Assert.Equal("no solid", vm.Stocks[1].Detail);
        Assert.Equal("5 parts not written", vm.Banner);
        Assert.True(vm.IsWarning);
    }

    [Fact]
    public void Export_is_disabled_when_the_output_folder_is_empty()
    {
        ExportViewModel vm = Create(_ => Response(), string.Empty);

        Assert.False(vm.ExportCommand.CanExecute(null));
        Assert.False(vm.OpenFolderCommand.CanExecute(null));

        vm.OutputDirectory = @"C:\out";

        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_thrown_exchange_becomes_a_banner_instead_of_an_exception()
    {
        ExportViewModel vm = Create(
            _ => throw new ExportProtocolException("worker died", Array.Empty<string>()),
            @"C:\out");

        await vm.ExportAsync();

        Assert.True(vm.IsWarning);
        Assert.True(vm.HasBanner);
        Assert.StartsWith("Export failed:", vm.Banner);
        Assert.Empty(vm.Stocks);
    }

    [Fact]
    public void BrowseOutputCommand_updates_output_directory_when_folder_is_picked()
    {
        var withoutPicker = Create(_ => Response(), @"C:\initial");
        Assert.False(withoutPicker.BrowseOutputCommand.CanExecute(null));

        string? nextPick = @"C:\picked\export";
        var vm = new ExportViewModel(
            (_, _) => Task.FromResult(new ExportRunResult(Response(), @"C:\out\export.json")),
            @"C:\initial",
            pickFolder: () => nextPick);

        Assert.True(vm.BrowseOutputCommand.CanExecute(null));
        vm.BrowseOutputCommand.Execute(null);
        Assert.Equal(@"C:\picked\export", vm.OutputDirectory);

        nextPick = null;
        vm.BrowseOutputCommand.Execute(null);
        Assert.Equal(@"C:\picked\export", vm.OutputDirectory);
    }

    [Fact]
    public void FrameConventionOptions_covers_all_three_conventions_and_defaults_to_plus_x_start()
    {
        ExportViewModel vm = Create(_ => Response(), @"C:\out");

        Assert.Equal(ExportProtocol.FramePlusXStart, vm.SelectedFrameConvention);
        Assert.Equal(3, vm.FrameConventionOptions.Count);
        Assert.Equal(ExportProtocol.FramePlusXStart, vm.FrameConventionOptions[0].Key);
        Assert.Equal(ExportProtocol.FramePlusXEnd, vm.FrameConventionOptions[1].Key);
        Assert.Equal(ExportProtocol.FramePlusZStart, vm.FrameConventionOptions[2].Key);
    }

    [Fact]
    public async Task Configured_exporter_receives_selected_frame_and_selective_stock_filter()
    {
        string? capturedFrame = null;
        IReadOnlySet<(string JobId, int StockIndex)>? capturedStocks = null;

        var vm = new ExportViewModel(
            (_, _) => throw new InvalidOperationException("legacy exporter should not be called"),
            @"C:\out",
            ResultsFixture.Create(),
            configuredExporter: (dir, frame, selectedStocks, _) =>
            {
                Assert.Equal(@"C:\out", dir);
                capturedFrame = frame;
                capturedStocks = selectedStocks;
                return Task.FromResult(new ExportRunResult(
                    Response(Written(1, "job-1", 5, @"C:\out\job-1_001.step")),
                    @"C:\out\export.json"));
            });

        Assert.True(vm.HasSelectableStocks);
        Assert.Equal(4, vm.SelectableStocks.Count);
        Assert.All(vm.SelectableStocks, s => Assert.True(s.IsSelected));

        // With all stocks checked, selectedStocks is passed as null (export all).
        vm.SelectedFrameConvention = ExportProtocol.FramePlusZStart;
        await vm.ExportCommand.ExecuteAsync();
        Assert.Equal(ExportProtocol.FramePlusZStart, capturedFrame);
        Assert.Null(capturedStocks);

        // Unchecking stocks forwards only the checked subset with the chosen CAM frame.
        vm.SelectNoStocksCommand.Execute(null);
        vm.SelectableStocks[0].IsSelected = true;
        vm.SelectableStocks[2].IsSelected = true;
        vm.SelectedFrameConvention = ExportProtocol.FramePlusXEnd;

        await vm.ExportCommand.ExecuteAsync();
        Assert.Equal(ExportProtocol.FramePlusXEnd, capturedFrame);
        Assert.NotNull(capturedStocks);
        Assert.Equal(2, capturedStocks.Count);
        Assert.Contains(("job-1", 1), capturedStocks);
        Assert.Contains(("job-1", 3), capturedStocks);
    }

    [Fact]
    public void SelectNoStocks_disables_ExportCommand_and_SelectAllStocks_reenables_it()
    {
        ExportViewModel vm = Create(_ => Response(), @"C:\out", ResultsFixture.Create());

        Assert.True(vm.HasSelectableStocks);
        Assert.True(vm.ExportCommand.CanExecute(null));

        vm.SelectNoStocksCommand.Execute(null);
        Assert.All(vm.SelectableStocks, s => Assert.False(s.IsSelected));
        Assert.False(vm.CanExport);
        Assert.False(vm.ExportCommand.CanExecute(null));

        vm.SelectAllStocksCommand.Execute(null);
        Assert.All(vm.SelectableStocks, s => Assert.True(s.IsSelected));
        Assert.True(vm.CanExport);
        Assert.True(vm.ExportCommand.CanExecute(null));
    }

    private static ExportViewModel Create(
        Func<string, ExportResponse> respond,
        string outputDirectory,
        PrototypeResult? result = null)
    {
        return new ExportViewModel(
            (folder, _) =>
            {
                Assert.Equal(outputDirectory, folder);
                return Task.FromResult(new ExportRunResult(respond(folder), @"C:\out\export.json"));
            },
            outputDirectory,
            result);
    }

    private static ExportResponse Response(params ExportStockResultDto[] results) =>
        new(ExportProtocol.ProtocolVersion, "correlation", results);

    private static ExportStockResultDto Written(int index, string jobId, int parts, string path) =>
        new(
            index, jobId, ExportProtocol.WrittenStatus, null, path,
            parts, parts,
            0, 6000, 0, 40, 0, 40,
            Array.Empty<string>());

    private static ExportStockResultDto Failed(int index, string jobId, string reason) =>
        new(
            index, jobId, ExportProtocol.FailedStatus, reason, null,
            0, 0,
            double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
            Array.Empty<string>());
}
