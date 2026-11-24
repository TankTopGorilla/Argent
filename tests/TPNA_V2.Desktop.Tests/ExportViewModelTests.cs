using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.Tests;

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
