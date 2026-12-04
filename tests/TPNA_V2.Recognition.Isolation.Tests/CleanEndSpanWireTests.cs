using System.Text.Json;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Isolation.Tests;

public class CleanEndSpanWireTests
{
    private static SectionWireDto SampleSection() => new(
        "SQUARE", 40, 40, 4, 4, 0,
        Enumerable.Repeat(40.0, RecognitionProtocol.ContourSampleCount).ToArray(),
        Enumerable.Repeat(32.0, RecognitionProtocol.ContourSampleCount).ToArray(),
        500);

    private static EndWireDto SquareEnd() => new("SQUARE", null, Array.Empty<CutFaceRegionWireDto>(), string.Empty, ProfileKind: "CONSTANT");

    [Fact]
    public void WireRoundTrip_PreservesCleanEndSpans_IntoDomainDefinition()
    {
        var result = new PartRecognitionResult(
            "P1", "Part1", @"C:\parts\P1.step", "Observed", null, "STEP",
            1000.0, SampleSection(), SquareEnd(), SquareEnd(), true, Array.Empty<string>())
        {
            LeftEndCleanSpanMm = 320.5,
            RightEndCleanSpanMm = 1000.0,
        };

        var response = new RecognitionResponse(RecognitionProtocol.ProtocolVersion, "corr-1", new[] { result });
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);

        ProtocolValidationResult verdict = ResponseValidator.Validate(bytes, "corr-1", new[] { "P1" });
        Assert.True(verdict.IsSuccess);

        RecognitionResponse parsed = JsonSerializer.Deserialize<RecognitionResponse>(bytes, RecognitionProtocol.SharedOptions)!;
        PartObservation obs = WireObservations.ToObservation(parsed.Results[0]);
        Assert.Equal(320.5, obs.LeftEndCleanSpanMm);
        Assert.Equal(1000.0, obs.RightEndCleanSpanMm);

        RecognitionOutcome outcome = DomainMapper.ToOutcome(obs, new PartDefinitionId("P1"), "Part1");
        Assert.NotNull(outcome.Definition);
        Assert.Equal(320.5, outcome.Definition!.LeftEndCleanSpanMm);
        Assert.Equal(1000.0, outcome.Definition!.RightEndCleanSpanMm);

        ImportedPartDefinition repaired = outcome.Definition.WithProfile(outcome.Definition.Profile);
        Assert.Equal(320.5, repaired.LeftEndCleanSpanMm);
        Assert.Equal(1000.0, repaired.RightEndCleanSpanMm);
    }

    [Theory]
    [InlineData(-1.0, 500.0)]
    [InlineData(500.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 500.0)]
    public void ResponseValidator_RejectsInvalidCleanEndSpans(double left, double right)
    {
        var result = new PartRecognitionResult(
            "P1", "Part1", @"C:\parts\P1.step", "Observed", null, "STEP",
            1000.0, SampleSection(), SquareEnd(), SquareEnd(), true, Array.Empty<string>())
        {
            LeftEndCleanSpanMm = left,
            RightEndCleanSpanMm = right,
        };

        var response = new RecognitionResponse(RecognitionProtocol.ProtocolVersion, "corr-2", new[] { result });
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);

        ProtocolValidationResult verdict = ResponseValidator.Validate(bytes, "corr-2", new[] { "P1" });
        Assert.False(verdict.IsSuccess);
        Assert.Contains(verdict.Failures, f => f.Code == ProtocolViolationCode.InvalidLengthPayload);
    }

    [Fact]
    public void ResponseValidator_RejectsCleanEndSpans_OnNonObservedResult()
    {
        var result = new PartRecognitionResult(
            "P1", "Part1", @"C:\parts\P1.step", "LoadFailed", "missing", "STEP",
            null, null, null, null, false, Array.Empty<string>())
        {
            LeftEndCleanSpanMm = 100.0,
        };

        var response = new RecognitionResponse(RecognitionProtocol.ProtocolVersion, "corr-3", new[] { result });
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);

        ProtocolValidationResult verdict = ResponseValidator.Validate(bytes, "corr-3", new[] { "P1" });
        Assert.False(verdict.IsSuccess);
        Assert.Contains(verdict.Failures, f => f.Code == ProtocolViolationCode.IncoherentStatusPayload);
    }
}
