using TPNA_V2.Application;
using TPNA_V2.Cli;

namespace TPNA_V2.Cli.Tests;

public class PrototypeRunnerTests
{
    [Fact]
    public async Task An_invalid_stock_length_fails_before_the_cutting_list_or_the_worker_is_touched()
    {
        // Every path is deliberately absent and the worker does not exist: the only way this can
        // report the stock length is if the settings check runs before file resolution.
        string missing = Path.Combine(Path.GetTempPath(), "tpna-f11-" + Guid.NewGuid().ToString("N"));
        var options = new PrototypeOptions(
            PartsDirectory: Path.Combine(missing, "parts"),
            CuttingListPath: Path.Combine(missing, "cutting-list.csv"),
            StockLengthMm: 0,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: Path.Combine(missing, "worker.exe"),
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: Path.Combine(missing, "out"));

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => PrototypeRunner.RunAsync(options, CancellationToken.None));

        Assert.Contains("Stock length", error.Message, StringComparison.Ordinal);
        Assert.Equal("stockLengthMm", error.ParamName);
    }
}
