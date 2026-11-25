using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Cli.Tests;

public sealed class DimensionSanityGuardTests
{
    [Fact]
    public void Normal_40x40x4_tube_of_860mm_passes_cleanly()
    {
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: 860.0,
            minSectionExtentMm: 40.0,
            nominalLengthMm: 860.0);

        Assert.False(result.IsBlockingUnitMismatch);
        Assert.Null(result.BlockingReason);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Inch_to_mm_mismatch_25_4x_blocks_when_measured_is_smaller()
    {
        // 860 mm tube exported as inches (33.858 in) read as mm
        double measured = 860.0 / 25.4;
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: measured,
            minSectionExtentMm: 40.0,
            nominalLengthMm: 860.0);

        Assert.True(result.IsBlockingUnitMismatch);
        Assert.NotNull(result.BlockingReason);
        Assert.Contains("25.4×", result.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("860", result.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("33.858", result.BlockingReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Inch_to_mm_mismatch_25_4x_blocks_when_measured_is_larger()
    {
        // Nominal 100 mm vs measured 2540 mm (25.4× larger)
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: 2540.0,
            minSectionExtentMm: 40.0,
            nominalLengthMm: 100.0);

        Assert.True(result.IsBlockingUnitMismatch);
        Assert.NotNull(result.BlockingReason);
        Assert.Contains("25.4×", result.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("2540", result.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("100", result.BlockingReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Inch_to_mm_mismatch_blocks_within_half_percent_tolerance()
    {
        double measured = 500.0 * 25.4 * 1.004; // +0.4% from 25.4×
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: measured,
            minSectionExtentMm: 40.0,
            nominalLengthMm: 500.0);

        Assert.True(result.IsBlockingUnitMismatch);
        Assert.Contains("25.4×", result.BlockingReason!, StringComparison.Ordinal);
    }

    [Fact]
    public void Metre_to_mm_mismatch_1000x_blocks_in_both_directions()
    {
        // Exported in metres (0.86 m read as 0.86 mm) vs nominal 860 mm
        SanityCheckResult smaller = DimensionSanityGuard.Check(
            measuredLengthMm: 0.86,
            minSectionExtentMm: 0.04,
            nominalLengthMm: 860.0);

        Assert.True(smaller.IsBlockingUnitMismatch);
        Assert.NotNull(smaller.BlockingReason);
        Assert.Contains("1000×", smaller.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("0.86", smaller.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("860", smaller.BlockingReason, StringComparison.Ordinal);
        // Also emits both non-blocking suspicious warnings
        Assert.Equal(2, smaller.Warnings.Length);

        // Opposite direction: measured 1000× larger than nominal
        SanityCheckResult larger = DimensionSanityGuard.Check(
            measuredLengthMm: 100000.0,
            minSectionExtentMm: 40.0,
            nominalLengthMm: 100.0);

        Assert.True(larger.IsBlockingUnitMismatch);
        Assert.NotNull(larger.BlockingReason);
        Assert.Contains("1000×", larger.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("100000", larger.BlockingReason, StringComparison.Ordinal);
        Assert.Contains("100", larger.BlockingReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Ratio_outside_tolerance_does_not_block_as_unit_mismatch()
    {
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: 500.0,
            minSectionExtentMm: 40.0,
            nominalLengthMm: 480.0);

        Assert.False(result.IsBlockingUnitMismatch);
        Assert.Null(result.BlockingReason);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Short_length_under_20mm_emits_non_blocking_warning()
    {
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: 12.5,
            minSectionExtentMm: 40.0);

        Assert.False(result.IsBlockingUnitMismatch);
        Assert.Null(result.BlockingReason);
        string warning = Assert.Single(result.Warnings);
        Assert.Contains("Suspiciously short length (12.5 mm)", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_length_over_20000mm_emits_non_blocking_warning()
    {
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: 25000.0,
            minSectionExtentMm: 40.0);

        Assert.False(result.IsBlockingUnitMismatch);
        Assert.Null(result.BlockingReason);
        string warning = Assert.Single(result.Warnings);
        Assert.Contains("Suspiciously long length (25000 mm)", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Small_section_extent_under_5mm_emits_non_blocking_warning()
    {
        SanityCheckResult result = DimensionSanityGuard.Check(
            measuredLengthMm: 860.0,
            minSectionExtentMm: 1.575);

        Assert.False(result.IsBlockingUnitMismatch);
        Assert.Null(result.BlockingReason);
        string warning = Assert.Single(result.Warnings);
        Assert.Contains("Suspiciously small cross-section (1.575 mm)", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void PrototypeRunner_and_PartInspectionService_wire_sanity_warnings()
    {
        var tinyTube = new ImportedPartDefinition(
            new PartDefinitionId("tiny-1"),
            "tiny-1",
            "tiny-1.step",
            new ProfileData(
                new MeasuredProfile(SectionShape.RectangularTube, new TubeProfileDimensions(3.0m, 3.0m, 0.5m)),
                correction: null,
                ProfileValidationStatus.Verified),
            new SquareEndCut(),
            new SquareEndCut(),
            contour: null,
            lengthMm: 12.0);

        // PrototypeRunner warning channel seam
        var warnings = ImmutableArray.CreateBuilder<string>();
        PrototypeRunner.AddDimensionSanityWarnings(warnings, new[] { tinyTube });
        Assert.Equal(2, warnings.Count);
        Assert.Contains("tiny-1", warnings[0], StringComparison.Ordinal);
        Assert.Contains("Suspiciously short length", warnings[0], StringComparison.Ordinal);
        Assert.Contains("Suspiciously small cross-section", warnings[1], StringComparison.Ordinal);

        // PartInspectionService.Summarize seam
        PartRecognitionInfo info = PartInspectionService.Summarize(
            new RecognitionOutcome(null!, tinyTube, null));
        Assert.Equal(2, info.Warnings.Length);
        Assert.Contains("Suspiciously short length", info.Warnings[0], StringComparison.Ordinal);
        Assert.Contains("Suspiciously small cross-section", info.Warnings[1], StringComparison.Ordinal);
    }
}
