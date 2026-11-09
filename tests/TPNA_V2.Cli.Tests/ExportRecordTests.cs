using TPNA_V2.Application;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// The record written beside the stock files must survive a partial batch: a failed stock
/// carries <c>double.NaN</c> bounds on the wire (PartExporter's fail-closed sentinel), and the
/// record write must not turn that into an exception that erases the exit-1 contract.
/// </summary>
public class ExportRecordTests
{
    private static ExportStockResultDto Failed(int index, string jobId) => new(
        index, jobId, ExportProtocol.FailedStatus, "placement 3 was not found in the written file",
        null, 0, 0,
        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
        Array.Empty<string>());

    private static ExportStockResultDto Written(int index, string jobId) => new(
        index, jobId, ExportProtocol.WrittenStatus, null,
        $"stock-{index}.step", 4, 4,
        -1.5, 259.5, 2.25, 42.75, 0, 40,
        new[] { "bbox tolerance 0.01 mm" });

    [Fact]
    public void A_failed_stock_record_serialises_with_null_bounds()
    {
        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion, "abc123", new[] { Failed(0, "job-a") });

        string json = ExportService.BuildRecordJson(response);

        Assert.DoesNotContain("NaN", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxXMin\": null", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxZMax\": null", json, StringComparison.Ordinal);
        Assert.Contains("\"placement 3 was not found in the written file\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_written_stock_record_keeps_its_bounds()
    {
        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion, "abc123", new[] { Written(0, "job-a") });

        string json = ExportService.BuildRecordJson(response);

        Assert.Contains("\"bBoxXMin\": -1.5", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxXMax\": 259.5", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxYMin\": 2.25", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxYMax\": 42.75", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxZMin\": 0", json, StringComparison.Ordinal);
        Assert.Contains("\"bBoxZMax\": 40", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"Written\"", json, StringComparison.Ordinal);
        Assert.Contains("\"solidCount\": 4", json, StringComparison.Ordinal);
    }

    [Fact]
    public void The_record_honours_the_camel_case_contract()
    {
        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion, "abc123",
            new[] { Written(0, "job-a"), Failed(1, "job-b") });

        string json = ExportService.BuildRecordJson(response);

        Assert.Contains($"\"protocolVersion\": \"{ExportProtocol.ProtocolVersion}\"", json, StringComparison.Ordinal);
        Assert.Contains("\"correlationId\": \"abc123\"", json, StringComparison.Ordinal);
        Assert.Contains("\"results\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"jobId\": \"job-b\"", json, StringComparison.Ordinal);
    }
}
