using System.Collections.Immutable;
using Argent.Recognition.Isolation.Export;

namespace Argent.Recognition.Isolation.Tests;

/// <summary>
/// Disk-truth tests for a "Written" export result: the parent must never trust a claimed
/// stock file that is missing, empty, or reported twice under the same name. These tests
/// use plain temp files — no CAD runtime is loaded here.
/// </summary>
public class ExportValidatorFileTests : IDisposable
{
    private static readonly string SourcePath =
        Path.Combine(Path.GetTempPath(), "argent-part.step");

    private readonly string dir =
        Path.Combine(Path.GetTempPath(), "argent-validator-" + Guid.NewGuid().ToString("N"));

    public ExportValidatorFileTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temp-only contents; never fail a test over cleanup.
        }
    }

    private static ExportRequest Request(params ExportStockDto[] stocks) =>
        new(ExportProtocol.ProtocolVersion, "corr-f2", Path.GetTempPath(), stocks);

    private static ExportStockDto Stock(int index, string jobId, params ExportItemDto[] items) =>
        new(index, jobId, 6000, items);

    private static ExportItemDto Item(string instanceId, double start, double length) =>
        new(instanceId, SourcePath, start, length);

    private static ExportStockResultDto Result(int index, string jobId, string path, int placed = 1, int solids = 1) =>
        new(index, jobId, ExportProtocol.WrittenStatus, null, path, placed, solids,
            0, 100, -20, 20, -20, 20, Array.Empty<string>());

    private string PathInOutputDir(string name) => Path.Combine(dir, name);

    [Fact]
    public void A_written_result_whose_file_is_missing_is_rejected()
    {
        var request = Request(Stock(1, "JOB", Item("A#1", 0, 260)));
        var response = new ExportResponse(ExportProtocol.ProtocolVersion, "corr-f2",
            new[] { Result(1, "JOB", PathInOutputDir("JOB_001.step")) });

        ImmutableArray<string> violations = ExportValidator.ValidateResponse(request, response);

        Assert.Contains(violations, v => v.Contains("does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void A_written_result_whose_file_is_empty_is_rejected()
    {
        string path = PathInOutputDir("JOB_001.step");
        File.WriteAllBytes(path, Array.Empty<byte>());

        var request = Request(Stock(1, "JOB", Item("A#1", 0, 260)));
        var response = new ExportResponse(ExportProtocol.ProtocolVersion, "corr-f2",
            new[] { Result(1, "JOB", path) });

        ImmutableArray<string> violations = ExportValidator.ValidateResponse(request, response);

        Assert.Contains(violations, v => v.Contains("empty", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_stocks_claiming_the_same_file_are_rejected()
    {
        string path = PathInOutputDir("SHARED_001.step");
        File.WriteAllText(path, "solid");

        var request = Request(
            Stock(1, "JOB", Item("A#1", 0, 260)),
            Stock(2, "JOB", Item("A#2", 0, 260)));
        var response = new ExportResponse(ExportProtocol.ProtocolVersion, "corr-f2",
            new[] { Result(1, "JOB", path), Result(2, "JOB", path) });

        ImmutableArray<string> violations = ExportValidator.ValidateResponse(request, response);

        Assert.Contains(violations, v => v.Contains("already reported", StringComparison.Ordinal));
    }

    [Fact]
    public void A_written_result_on_a_real_non_empty_file_is_accepted()
    {
        string path = PathInOutputDir("JOB_001.step");
        File.WriteAllText(path, "ISO-10303-21;");

        var request = Request(Stock(1, "JOB", Item("A#1", 0, 260), Item("A#2", 300, 260)));

        // A partial PlacedCount inside [1, expected] stays a sanity check, not a failure.
        var response = new ExportResponse(ExportProtocol.ProtocolVersion, "corr-f2",
            new[] { Result(1, "JOB", path, placed: 1, solids: 2) });

        Assert.Empty(ExportValidator.ValidateResponse(request, response));

        // ... but a count of zero (or above the request) is still a violation.
        var empty = new ExportResponse(ExportProtocol.ProtocolVersion, "corr-f2",
            new[] { Result(1, "JOB", path, placed: 0, solids: 2) });
        Assert.Contains(ExportValidator.ValidateResponse(request, empty),
            v => v.Contains("PlacedCount", StringComparison.Ordinal));
    }

    [Fact]
    public void Request_validator_allows_verified_miter_overlap_and_rejects_unclaimed_or_negative_overlap()
    {
        // Verified miter common cut: B starts 37.172 mm before A's end, allowed overlap is 40 mm.
        var miterRequest = Request(Stock(1, "JOB",
            new ExportItemDto("A#1", SourcePath, 0, 500),
            new ExportItemDto("A#2", SourcePath, 462.828, 500, IsReversed: true, AllowedOverlapBeforeMm: 40.0)));
        Assert.Empty(ExportValidator.Validate(miterRequest));

        // Same overlap without AllowedOverlapBeforeMm must be rejected.
        var illegalOverlap = Request(Stock(1, "JOB",
            new ExportItemDto("A#1", SourcePath, 0, 500),
            new ExportItemDto("A#2", SourcePath, 462.828, 500, IsReversed: true, AllowedOverlapBeforeMm: 0)));
        Assert.Contains(ExportValidator.Validate(illegalOverlap),
            v => v.Contains("overlaps", StringComparison.Ordinal));

        // Negative or non-finite AllowedOverlapBeforeMm must be rejected.
        var negativeOverlap = Request(Stock(1, "JOB",
            new ExportItemDto("A#1", SourcePath, 0, 500, AllowedOverlapBeforeMm: -5)));
        Assert.Contains(ExportValidator.Validate(negativeOverlap),
            v => v.Contains("allowed overlap", StringComparison.Ordinal));
    }

    [Fact]
    public void PreviewMeshJson_validates_kind_up_and_handedness_while_accepting_legacy_kind()
    {
        var body = new PreviewBodyMesh(
            "A#1", "A", 0, 0, 100,
            new[] { 0.0, 0.0, 0.0, 10.0, 0.0, 0.0, 0.0, 10.0, 0.0 },
            new[] { 0, 1, 2 });
        PreviewMeshFile valid = PreviewMeshFile.Create(
            new PreviewStockMesh("JOB", 1, "JOB_001.step", 6000, new[] { body }));

        Assert.True(PreviewMeshJson.Parse(PreviewMeshJson.Serialize(valid)).IsAvailable);

        PreviewMeshFile legacyKind = valid with { Kind = "tpna-preview-mesh" };
        Assert.True(PreviewMeshJson.Parse(PreviewMeshJson.Serialize(legacyKind)).IsAvailable);

        PreviewMeshFile badKind = valid with { Kind = "other-mesh-kind" };
        Assert.False(PreviewMeshJson.Parse(PreviewMeshJson.Serialize(badKind)).IsAvailable);

        PreviewMeshFile badUp = valid with { Up = "y" };
        Assert.False(PreviewMeshJson.Parse(PreviewMeshJson.Serialize(badUp)).IsAvailable);

        PreviewMeshFile badHandedness = valid with { Handedness = "left" };
        Assert.False(PreviewMeshJson.Parse(PreviewMeshJson.Serialize(badHandedness)).IsAvailable);
    }
}
