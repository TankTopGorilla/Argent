using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>
/// Pure-domain 3D tube laser toolpath orchestrator:
/// validates options and input finiteness, deduplicates common cuts and tail ends,
/// sequences inner/outer contours head-to-tail, generates scrap-side lead-in/out and overcut,
/// solves continuous 4-axis / 5-axis tube kinematics, and runs fail-closed pre-export checks.
/// </summary>
public static class LaserToolpathPipeline
{
    public static ToolpathGenerationResult Generate(
        StockContourInput input,
        LaserExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        LaserExportOptions effectiveOptions = options ?? LaserExportOptions.Default;

        // 1. Validate export options fail-closed.
        var optionErrors = effectiveOptions.Validate();
        if (!optionErrors.IsEmpty)
        {
            return new ToolpathGenerationResult(
                Toolpath: null,
                Errors: optionErrors,
                Warnings: ImmutableArray<string>.Empty);
        }

        // 2. Validate raw stock & contour inputs for finiteness before geometry processing.
        var inputErrors = ValidateInput(input);
        if (!inputErrors.IsEmpty)
        {
            return new ToolpathGenerationResult(
                Toolpath: null,
                Errors: inputErrors,
                Warnings: ImmutableArray<string>.Empty);
        }

        // Collect upstream per-part warnings in deterministic bar order.
        var accumulatedWarnings = new List<string>();
        if (!input.Parts.IsDefaultOrEmpty)
        {
            foreach (var part in input.Parts.OrderBy(p => p.StartMm))
            {
                if (!part.Warnings.IsDefaultOrEmpty)
                {
                    foreach (var w in part.Warnings)
                    {
                        if (!string.IsNullOrWhiteSpace(w))
                            accumulatedWarnings.Add(w);
                    }
                }
            }
        }

        // 3. Stage 1: Common-cut deduplication, head-trim synthesis, tail-piece rear suppression.
        DeduplicationResult deduplicated = CommonCutDeduplicator.Deduplicate(input);
        accumulatedWarnings.AddRange(deduplicated.Warnings);

        // 4. Stage 2: Head-to-tail sequencing (inner before outer, nearest-neighbor, start vertex rotation).
        ImmutableArray<SequencedContour> sequenced = ToolpathSequencer.Sequence(deduplicated);

        // 5. Stage 3: Scrap-side lead-in/out (linear or arc), small-hole clamping, overcut.
        LeadGenerationResult leadResult = LeadInOutGenerator.Generate(sequenced, input, effectiveOptions);
        accumulatedWarnings.AddRange(leadResult.Warnings);

        // 6. Stage 4: 4-axis / 5-axis kinematics solving & continuous rotary unwrapping.
        StockToolpath solved = TubeKinematicsSolver.Solve(
            leadResult.Contours,
            deduplicated,
            input,
            effectiveOptions,
            accumulatedWarnings);

        // 7. Stage 5: Fail-closed pre-export validation (including per-azimuth neighbour-gouge gate).
        ToolpathValidationResult validation = BeforeExportValidator.Validate(solved, input);
        if (!validation.IsValid)
        {
            return new ToolpathGenerationResult(
                Toolpath: null,
                Errors: validation.Errors,
                Warnings: validation.Warnings);
        }

        StockToolpath validatedToolpath = solved with { Warnings = validation.Warnings };
        return new ToolpathGenerationResult(
            Toolpath: validatedToolpath,
            Errors: ImmutableArray<string>.Empty,
            Warnings: validation.Warnings);
    }

    private static ImmutableArray<string> ValidateInput(StockContourInput input)
    {
        var errors = ImmutableArray.CreateBuilder<string>();

        if (!double.IsFinite(input.StockLengthMm) || input.StockLengthMm <= 0.0)
            errors.Add(FormattableString.Invariant($"Stock length must be finite and positive (got {input.StockLengthMm})."));
        if (!double.IsFinite(input.StartGapMm) || input.StartGapMm < 0.0)
            errors.Add(FormattableString.Invariant($"Start gap must be finite and non-negative (got {input.StartGapMm})."));
        if (!double.IsFinite(input.HeadTrimMm) || input.HeadTrimMm < 0.0)
            errors.Add(FormattableString.Invariant($"Head trim must be finite and non-negative (got {input.HeadTrimMm})."));
        if (!double.IsFinite(input.KerfMm) || input.KerfMm < 0.0)
            errors.Add(FormattableString.Invariant($"Kerf must be finite and non-negative (got {input.KerfMm})."));
        if (!double.IsFinite(input.RightClampDeadzoneMm) || input.RightClampDeadzoneMm < 0.0)
            errors.Add(FormattableString.Invariant($"Right clamp deadzone must be finite and non-negative (got {input.RightClampDeadzoneMm})."));

        if (!string.IsNullOrWhiteSpace(input.FrameConvention)
            && !BeforeExportValidator.IsKnownFrameConvention(input.FrameConvention.Trim()))
        {
            errors.Add($"Unknown frame convention '{input.FrameConvention}'.");
        }

        if (!input.Parts.IsDefaultOrEmpty)
        {
            for (int pIdx = 0; pIdx < input.Parts.Length; pIdx++)
            {
                ExtractedPartContours part = input.Parts[pIdx];
                string partLabel = $"Part #{pIdx + 1} ('{part.InstanceId}')";

                if (!double.IsFinite(part.StartMm))
                    errors.Add($"{partLabel}: StartMm is not finite.");
                if (!double.IsFinite(part.LengthMm) || part.LengthMm < 0.0)
                    errors.Add($"{partLabel}: LengthMm must be finite and non-negative.");
                if (!double.IsFinite(part.SectionWidthMm) || part.SectionWidthMm < 0.0)
                    errors.Add($"{partLabel}: SectionWidthMm must be finite and non-negative.");
                if (!double.IsFinite(part.SectionHeightMm) || part.SectionHeightMm < 0.0)
                    errors.Add($"{partLabel}: SectionHeightMm must be finite and non-negative.");
                if (!double.IsFinite(part.WallThicknessMm) || part.WallThicknessMm < 0.0)
                    errors.Add($"{partLabel}: WallThicknessMm must be finite and non-negative.");
                if (!double.IsFinite(part.RollDegrees))
                    errors.Add($"{partLabel}: RollDegrees is not finite.");
                if (!double.IsFinite(part.AllowedOverlapBeforeMm) || part.AllowedOverlapBeforeMm < 0.0)
                    errors.Add($"{partLabel}: AllowedOverlapBeforeMm must be finite and non-negative.");

                if (part.Contours.IsDefaultOrEmpty)
                    continue;

                for (int cIdx = 0; cIdx < part.Contours.Length; cIdx++)
                {
                    ExtractedContour contour = part.Contours[cIdx];
                    string cLabel = $"{partLabel} contour '{contour.ContourId}'";

                    if (!double.IsFinite(contour.MinXMm) || !double.IsFinite(contour.MaxXMm) || !double.IsFinite(contour.PerimeterMm))
                        errors.Add($"{cLabel}: contour bounds or perimeter is not finite.");

                    if (contour.Points.IsDefaultOrEmpty)
                        continue;

                    for (int ptIdx = 0; ptIdx < contour.Points.Length; ptIdx++)
                    {
                        ContourSamplePoint pt = contour.Points[ptIdx];
                        if (!pt.PositionMm.IsFinite
                            || !pt.SurfaceNormal.IsFinite
                            || !pt.CutFaceNormal.IsFinite
                            || !double.IsFinite(pt.BevelAngleDeg))
                        {
                            errors.Add($"{cLabel} point #{ptIdx}: contains non-finite (NaN/Infinity) position, normal, or bevel angle.");
                            break;
                        }
                    }
                }
            }
        }

        return errors.ToImmutable();
    }
}
