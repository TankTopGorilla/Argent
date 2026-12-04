using Argent.Recognition.Isolation.Export;

namespace Argent.Recognition.Isolation.Tests;

/// <summary>
/// Wire-contract validation tests for Phase 7A: CAM frame conventions on
/// <see cref="ExportRequest"/> and response validation on <see cref="IsolatedAssemblySplitter"/>.
/// </summary>
public sealed class AssemblySplitAndFrameProtocolTests : IDisposable
{
    private readonly string dir =
        Path.Combine(Path.GetTempPath(), "argent-p7a-iso-" + Guid.NewGuid().ToString("N"));

    public AssemblySplitAndFrameProtocolTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ExportProtocol.FramePlusXStart)]
    [InlineData(ExportProtocol.FramePlusXEnd)]
    [InlineData(ExportProtocol.FramePlusZStart)]
    public void ExportValidator_accepts_known_frame_conventions(string? frame)
    {
        var req = new ExportRequest(
            ExportProtocol.ProtocolVersion,
            "corr-frame",
            dir,
            new[]
            {
                new ExportStockDto(1, "JOB", 6000,
                    new[] { new ExportItemDto("A#1", Path.Combine(dir, "a.step"), 0, 500) }),
            },
            EmitPreviewMesh: false,
            FrameConvention: frame);

        Assert.Empty(ExportValidator.Validate(req));
    }

    [Fact]
    public void ExportValidator_rejects_unknown_frame_convention()
    {
        var req = new ExportRequest(
            ExportProtocol.ProtocolVersion,
            "corr-frame-bad",
            dir,
            new[]
            {
                new ExportStockDto(1, "JOB", 6000,
                    new[] { new ExportItemDto("A#1", Path.Combine(dir, "a.step"), 0, 500) }),
            },
            EmitPreviewMesh: false,
            FrameConvention: "plus-y-start");

        var violations = ExportValidator.Validate(req);
        Assert.Contains(violations, v => v.Contains("frame convention", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AssemblySplit_response_validation_enforces_containment_and_quantity_sum()
    {
        string part1 = Path.Combine(dir, "asm_Part_001.step");
        File.WriteAllText(part1, "ISO-10303-21;");

        var request = new AssemblySplitRequest(
            AssemblySplitProtocol.ProtocolVersion, "corr-split", Path.Combine(dir, "asm.step"), dir);

        var valid = new AssemblySplitResponse(
            AssemblySplitProtocol.ProtocolVersion, "corr-split", true, 2,
            new[] { new SplitPartDto("asm_Part_001", part1, 2, 10000, 5000, 503.2) },
            null);
        Assert.Null(IsolatedAssemblySplitter.ValidateResponse(request, valid));

        // Path outside outputDirectory must be rejected.
        string outside = Path.Combine(Path.GetTempPath(), "outside.step");
        var escaped = valid with
        {
            Parts = new[] { new SplitPartDto("asm_Part_001", outside, 2, 10000, 5000, 503.2) },
        };
        Assert.Contains("outside output directory",
            IsolatedAssemblySplitter.ValidateResponse(request, escaped), StringComparison.OrdinalIgnoreCase);

        // Quantity sum != TotalSolids must be rejected.
        var badCount = valid with { TotalSolids = 5 };
        Assert.Contains("TotalSolids",
            IsolatedAssemblySplitter.ValidateResponse(request, badCount), StringComparison.OrdinalIgnoreCase);

        // Correlation mismatch must be rejected.
        var badCorr = valid with { CorrelationId = "other" };
        Assert.Contains("correlation",
            IsolatedAssemblySplitter.ValidateResponse(request, badCorr), StringComparison.OrdinalIgnoreCase);
    }
}
