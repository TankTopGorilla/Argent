using System.Collections.Immutable;
using Argent.Recognition.Isolation.Export;

namespace Argent.Recognition.Isolation.Tests;

/// <summary>
/// Regression tests for Cluster D <see cref="ExportValidator"/> remediations:
/// <list type="bullet">
///   <item>Rejecting length-swallowing <see cref="ExportItemDto.AllowedOverlapBeforeMm"/>.</item>
///   <item>Rejecting index-0 and mismatched <see cref="ExportItemDto.CommonCutPartnerId"/>.</item>
///   <item>Rejecting non-last <see cref="ExportItemDto.IsTailPiece"/>.</item>
///   <item>Rejecting inverted Y or Z bounding boxes in <see cref="ExportValidator.ValidateResponse"/>.</item>
/// </list>
/// </summary>
public sealed class ExportValidatorRemediationTests : IDisposable
{
    private static readonly string SourcePath =
        Path.Combine(Path.GetTempPath(), "argent-remed-part.step");

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "argent-validator-remed-" + Guid.NewGuid().ToString("N"));

    public ExportValidatorRemediationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private ExportRequest BuildRequest(params ExportItemDto[] items) =>
        new(
            ExportProtocol.ProtocolVersion,
            "corr-remed-d",
            _dir,
            new[] { new ExportStockDto(1, "JOB", 6000, items) });

    [Theory]
    [InlineData(500.0, 500.0, 500.0)] // == min(prev, curr)
    [InlineData(500.0, 500.0, 550.0)] // > both
    [InlineData(500.0, 200.0, 200.0)] // == curr.ExpectedLengthMm
    [InlineData(200.0, 500.0, 250.0)] // > prev.ExpectedLengthMm
    public void Validate_rejects_AllowedOverlapBeforeMm_that_swallows_either_part(
        double prevLen, double currLen, double allowedOverlap)
    {
        double secondStart = Math.Max(0, prevLen - allowedOverlap + 1.0);
        ExportRequest request = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, prevLen),
            new ExportItemDto("A#2", SourcePath, secondStart, currLen, AllowedOverlapBeforeMm: allowedOverlap));

        ImmutableArray<string> violations = ExportValidator.Validate(request);

        Assert.Contains(violations, v => v.Contains("allowed overlap", StringComparison.OrdinalIgnoreCase)
                                         && v.Contains("A#2", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_CommonCutPartnerId_on_index_zero_for_single_and_multi_item_stocks()
    {
        // Single-item stock with partner at index 0.
        ExportRequest single = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, 500, CommonCutPartnerId: "GHOST#0"));
        Assert.Contains(
            ExportValidator.Validate(single),
            v => v.Contains("first item", StringComparison.OrdinalIgnoreCase) && v.Contains("GHOST#0", StringComparison.Ordinal));

        // Multi-item stock provided out of StartMm order: B#1 is index 0 after sorting.
        ExportRequest unsorted = BuildRequest(
            new ExportItemDto("A#2", SourcePath, 600, 500),
            new ExportItemDto("B#1", SourcePath, 0, 500, CommonCutPartnerId: "A#2"));
        Assert.Contains(
            ExportValidator.Validate(unsorted),
            v => v.Contains("B#1", StringComparison.Ordinal) && v.Contains("first item", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_rejects_mismatched_CommonCutPartnerId_on_subsequent_items_and_accepts_left_neighbour()
    {
        ExportRequest mismatched = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, 500),
            new ExportItemDto("A#2", SourcePath, 505, 500),
            new ExportItemDto("A#3", SourcePath, 1007, 500, CommonCutPartnerId: "A#1"));

        ImmutableArray<string> violations = ExportValidator.Validate(mismatched);
        Assert.Contains(violations, v => v.Contains("A#3", StringComparison.Ordinal)
                                         && v.Contains("A#1", StringComparison.Ordinal)
                                         && v.Contains("A#2", StringComparison.Ordinal));

        ExportRequest valid = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, 500),
            new ExportItemDto("A#2", SourcePath, 502, 500, CommonCutPartnerId: "A#1"));
        Assert.Empty(ExportValidator.Validate(valid));
    }

    [Fact]
    public void Validate_rejects_IsTailPiece_when_not_last_placement_and_accepts_when_last()
    {
        ExportRequest nonLast = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, 500, IsTailPiece: true),
            new ExportItemDto("A#2", SourcePath, 600, 500));

        Assert.Contains(
            ExportValidator.Validate(nonLast),
            v => v.Contains("tail piece", StringComparison.OrdinalIgnoreCase) && v.Contains("A#1", StringComparison.Ordinal));

        ExportRequest middle = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, 500),
            new ExportItemDto("A#2", SourcePath, 600, 500, IsTailPiece: true),
            new ExportItemDto("A#3", SourcePath, 1200, 500));

        Assert.Contains(
            ExportValidator.Validate(middle),
            v => v.Contains("tail piece", StringComparison.OrdinalIgnoreCase) && v.Contains("A#2", StringComparison.Ordinal));

        // Valid last tail piece (multi-item and single-item).
        ExportRequest validLast = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 0, 500),
            new ExportItemDto("A#2", SourcePath, 5500, 500, IsTailPiece: true));
        Assert.Empty(ExportValidator.Validate(validLast));

        ExportRequest validSingle = BuildRequest(
            new ExportItemDto("A#1", SourcePath, 5500, 500, IsTailPiece: true));
        Assert.Empty(ExportValidator.Validate(validSingle));
    }

    [Fact]
    public void ValidateResponse_rejects_inverted_Y_or_Z_bounding_box_and_accepts_non_inverted()
    {
        string stepPath = Path.Combine(_dir, "JOB_001.step");
        File.WriteAllText(stepPath, "ISO-10303-21;");

        ExportRequest request = BuildRequest(new ExportItemDto("A#1", SourcePath, 0, 500));

        ExportResponse invertedY = new(
            ExportProtocol.ProtocolVersion,
            request.CorrelationId,
            new[]
            {
                new ExportStockResultDto(
                    1, "JOB", ExportProtocol.WrittenStatus, null, stepPath, 1, 1,
                    BBoxXMin: 0, BBoxXMax: 500,
                    BBoxYMin: 20, BBoxYMax: -20,
                    BBoxZMin: -20, BBoxZMax: 20,
                    Array.Empty<string>()),
            });
        Assert.Contains(
            ExportValidator.ValidateResponse(request, invertedY),
            v => v.Contains("inverted", StringComparison.OrdinalIgnoreCase));

        ExportResponse invertedZ = new(
            ExportProtocol.ProtocolVersion,
            request.CorrelationId,
            new[]
            {
                new ExportStockResultDto(
                    1, "JOB", ExportProtocol.WrittenStatus, null, stepPath, 1, 1,
                    BBoxXMin: 0, BBoxXMax: 500,
                    BBoxYMin: -20, BBoxYMax: 20,
                    BBoxZMin: 15, BBoxZMax: -15,
                    Array.Empty<string>()),
            });
        Assert.Contains(
            ExportValidator.ValidateResponse(request, invertedZ),
            v => v.Contains("inverted", StringComparison.OrdinalIgnoreCase));

        // Equal Y/Z bounds (planar/zero-thickness) remain valid; only strictly inverted (<) is rejected.
        ExportResponse flatYZ = new(
            ExportProtocol.ProtocolVersion,
            request.CorrelationId,
            new[]
            {
                new ExportStockResultDto(
                    1, "JOB", ExportProtocol.WrittenStatus, null, stepPath, 1, 1,
                    BBoxXMin: 0, BBoxXMax: 500,
                    BBoxYMin: 0, BBoxYMax: 0,
                    BBoxZMin: 0, BBoxZMax: 0,
                    Array.Empty<string>()),
            });
        Assert.Empty(ExportValidator.ValidateResponse(request, flatYZ));
    }
}
