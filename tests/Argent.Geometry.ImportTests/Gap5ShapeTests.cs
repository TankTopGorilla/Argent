using OcctSharp;
using Argent.Domain;
using Argent.Geometry.Cad;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// Gap 5 — the shapes the tool had never seen. Each test builds its OWN synthetic solid (see
/// <see cref="Gap5Solids"/>), writes it to a temp STEP file, and pushes it through the real
/// recognition path, so the verdict asserted here is the one a machinist would get.
///
/// <para><b>The rule under test.</b> Classify correctly, or refuse with a reason a machinist
/// understands. Silent mis-measurement is the only unacceptable outcome — and before this file,
/// three of these shapes were silently mis-measured into VERIFIED profiles: a hexagon tube as a
/// 38.971 x 44.138 mm rectangular tube, a 50x30 elliptical tube as 29.982 x 49.876 mm, and a
/// 90-degree D32x2 elbow as a straight 32 mm pipe 164.049 mm long.</para>
///
/// <para><b>Why the expensive shapes are asserted at the contour stage.</b> A shape that the
/// contour path refuses falls through to the 360-ray fallback, which costs 6-153 s per part on
/// these solids (measured). The create-able claim — "the cut refuses it BY NAME" — is what this
/// file pins for those, in milliseconds; the ray path's own refusals are already pinned by the
/// isolation/integration suites.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class Gap5ShapeTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    // ------------------------------------------------------------------ helpers

    /// <summary>Writes the solid as a STEP file the recogniser can read back.</summary>
    private string Step(string name, Shape solid)
    {
        string path = files.At(name + ".step");
        using (solid)
        {
            ShapeExchange.WriteStep(solid, path);
        }

        return path;
    }

    /// <summary>The one-file recognition batch — the production entry point.</summary>
    private static RecognitionOutcome Recognize(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        return PartRecognizer.RecognizeBatch(new[] { (new PartDefinitionId(stem), stem, path) })[0];
    }

    /// <summary>What the CONTOUR path says about an already-built solid, without the ray fallback.</summary>
    private static (bool Accepted, ParametricSection? Section, string? Reason,
        ContourSectionReader.ContourRefusal Refusal) Cut(string path)
    {
        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.True(solid is not null, $"import failed: {failure}");

        Shape shape = solid!.Shape;
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        double span = tMax - tMin;

        bool read = ContourSectionReader.TryRead(shape, axis, tMin + 0.5 * span, out SectionContour? contour,
                                                 out string? readWhy);
        Assert.True(read && contour is not null, $"the mid-span cut failed: {readWhy}");

        bool ok = ContourSectionReader.TryClassify(
            contour!, axis, bodyFaceCount: 0, axisExtentMm: span,
            out ParametricSection? section, out string? why, out ContourSectionReader.ContourRefusal refusal);
        return (ok, section, why, refusal);
    }

    // ------------------------------------------------------------------ FIXED: silently mis-measured before Gap 5

    [Fact]
    public void Hexagon_tube_is_refused_by_name_instead_of_being_measured_as_a_rectangle()
    {
        // Before the rectangle screen this exact solid came back Observed with a VERIFIED
        // RectangularTube 38.971 x 44.138, wall 2.770 -- a profile no saw can produce from a
        // hexagonal tube, and one the nester would happily place.
        RecognitionOutcome outcome = Recognize(Step("hexagon-45-3", Gap5Solids.HexagonTube()));

        Assert.Equal(RecognitionStatus.MeasurementFailed, outcome.Observation.Status);
        Assert.Null(outcome.Definition);

        string reason = outcome.Observation.FailureReason!;
        Assert.Contains("not a rectangular tube", reason, StringComparison.Ordinal);
        Assert.Contains("3 maximum(s) per half turn", reason, StringComparison.Ordinal);
        Assert.Contains("hexagonal", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Elliptical_tube_is_refused_by_name_instead_of_being_measured_as_a_rectangle()
    {
        // Before the rectangle screen: Observed, RectangularTube 29.982 x 49.876, wall 2.000.
        RecognitionOutcome outcome = Recognize(Step("oval-50x30-2", Gap5Solids.OvalTube()));

        Assert.Equal(RecognitionStatus.MeasurementFailed, outcome.Observation.Status);
        Assert.Null(outcome.Definition);

        string reason = outcome.Observation.FailureReason!;
        Assert.Contains("not a rectangular tube", reason, StringComparison.Ordinal);
        Assert.Contains("curved", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Bent_tube_is_refused_as_non_prismatic_instead_of_becoming_a_straight_pipe()
    {
        // Before the prismatic gate this exact elbow came back Observed RoundPipe OD 31.973,
        // wall 1.998, length 164.049 mm -- the chord of the bend read as a straight bar. The
        // mid-span cut of a symmetric 90-degree bend IS perpendicular to the tube, so the section
        // alone can never tell: only a second station can.
        RecognitionOutcome outcome = Recognize(Step("bent-90-32x2", Gap5Solids.BentTube()));

        Assert.Equal(RecognitionStatus.MeasurementFailed, outcome.Observation.Status);
        Assert.Null(outcome.Definition);

        string reason = outcome.Observation.FailureReason!;
        Assert.Contains("not the same along the part", reason, StringComparison.Ordinal);
        Assert.Contains("bent or tapered", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Tube_with_a_cross_hole_is_measured_as_a_round_pipe()
    {
        // A D12 hole through both walls at mid-span made the mid-span cut report "1 loop and no
        // bore" -- a tube refused as if it were a solid bar, then 380 s in the ray fallback. The
        // section is a plain D32x2 everywhere else, so the cut is retaken clear of mid-span.
        RecognitionOutcome outcome = Recognize(Step("pipe32-hole12", Gap5Solids.SideHolePipe()));

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);

        var pipe = Assert.IsType<PipeProfileDimensions>(outcome.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(SectionShape.RoundPipe, outcome.Definition.Profile.Measured.Shape);
        Assert.Equal(31.97, (double)pipe.OutsideDiameterMm, 0.05);
        Assert.Equal(2.0, (double)pipe.WallThicknessMm, 0.02);
        Assert.Equal(300.0, outcome.Definition.LengthMm!.Value, 0.01);
    }

    // ------------------------------------------------------------------ ALREADY CORRECT: pinned, not "fixed"

    [Fact]
    public void Square_tube_with_a_bevelled_end_reports_the_bevel_and_never_a_square_end()
    {
        // A bevel must not be treated as a square end: that would export a part the saw cannot
        // make. Measured: the bevel resolves to a 30.000-degree MITER end with a PLANAR profile
        // 23.094 mm deep (40 mm x tan30), and the square end stays SQUARE.
        RecognitionOutcome outcome = Recognize(Step("sq40-bevel30", Gap5Solids.BevelledSquareTube()));

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);

        var tube = Assert.IsType<TubeProfileDimensions>(outcome.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(40.0m, tube.WidthMm);
        Assert.Equal(40.0m, tube.HeightMm);
        Assert.Equal(4.0m, tube.WallThicknessMm);
        Assert.Equal(200.0, outcome.Definition.LengthMm!.Value, 0.01);

        EndCut[] ends = { outcome.Definition.LeftEnd, outcome.Definition.RightEnd };
        int square = ends.Count(e => e is SquareEndCut);
        Assert.Equal(1, square);

        SimpleEndCut miter = Assert.Single(ends.OfType<SimpleEndCut>());
        Assert.Equal(30.0, (double)miter.NormalAngleDeg, 0.01);

        // The end is not merely LABELLED: its measured profile is the inclined plane.
        EndProfile bevelled = outcome.Definition.LeftEnd is SimpleEndCut
            ? outcome.Definition.LeftProfile
            : outcome.Definition.RightProfile;
        Assert.False(bevelled.IsConstant);
        double deepest = bevelled.IsConstant ? 0 : bevelled.Samples.Min();
        Assert.Equal(-23.094, deepest, 0.01);
    }

    [Fact]
    public void Half_millimetre_wall_is_measured_as_a_pipe_and_never_as_a_solid_bar()
    {
        // 0.5 mm is thinner than the ray march's 1 mm step, so the ray path cannot see this wall
        // (it reports a solid section). The face census refuses it too (one cylinder face per
        // radius), so the contour cut is what measures it -- correctly, and cheaply.
        RecognitionOutcome outcome = Recognize(Step("pipe32-thin0.5", Gap5Solids.ThinWallPipe()));

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);

        var pipe = Assert.IsType<PipeProfileDimensions>(outcome.Definition!.Profile.Measured.Dimensions);
        Assert.Equal(31.97, (double)pipe.OutsideDiameterMm, 0.05);
        Assert.Equal(0.5, (double)pipe.WallThicknessMm, 0.02);
        Assert.Equal(200.0, outcome.Definition.LengthMm!.Value, 0.01);
    }

    [Fact]
    public void Solid_bar_is_refused_by_the_cut_and_not_measured_as_a_tube()
    {
        // Already correct before Gap 5 (the ray path agrees, at the cost of 74 s). Pinned at the
        // stage that decides it, so the pinning test costs milliseconds.
        (bool accepted, ParametricSection? section, string? reason, ContourSectionReader.ContourRefusal refusal) =
            Cut(Step("bar32-solid", Gap5Solids.SolidBar()));

        Assert.False(accepted);
        Assert.Null(section);
        Assert.Equal(ContourSectionReader.ContourRefusal.NoBore, refusal);
        Assert.Contains("1 loop and no bore", reason, StringComparison.Ordinal);
        Assert.Contains("solid", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_channel_is_refused_by_the_cut_and_not_measured_as_a_tube()
    {
        // Already correct before Gap 5 (the ray path agrees, at the cost of 153 s). An open
        // section has a closed OUTLINE with no bore, which is exactly what "1 loop" means.
        // The cut now names it OpenSection rather than NoBore: one loop whose outline is CONCAVE is
        // an open profile, not a solid bar, and that distinction is what lets the recogniser end the
        // part on this measurement instead of re-deriving it with the 360-ray scan (313 s measured).
        (bool accepted, ParametricSection? section, string? reason, ContourSectionReader.ContourRefusal refusal) =
            Cut(Step("channel-100x50", Gap5Solids.Channel()));

        Assert.False(accepted);
        Assert.Null(section);
        Assert.Equal(ContourSectionReader.ContourRefusal.OpenSection, refusal);
        Assert.Contains("no bore", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_bore_extrusion_is_refused_as_a_multi_interval_section()
    {
        // Already correct before Gap 5. Loop COUNT is the multi-interval verdict, and the caller
        // deliberately keeps falling through so the face-count screen can speak for sigma.
        (bool accepted, ParametricSection? section, string? reason, ContourSectionReader.ContourRefusal refusal) =
            Cut(Step("twobore-80x40", Gap5Solids.TwoBore()));

        Assert.False(accepted);
        Assert.Null(section);
        Assert.Equal(ContourSectionReader.ContourRefusal.MultiInterval, refusal);
        Assert.Contains("multi-interval section: 3 loops", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Square_tube_with_interior_hole_in_outer_25_percent_keeps_square_end_and_clamps_clean_span()
    {
        RecognitionOutcome outcome = Recognize(Step("sq40-endzone-hole", Gap5Solids.SquareTubeWithEndZoneHole()));

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
        ImportedPartDefinition def = outcome.Definition!;

        // Both physical ends are square — the D8 hole at z=30 mm must NOT turn the end into COMPLEX.
        Assert.IsType<SquareEndCut>(def.LeftEnd);
        Assert.IsType<SquareEndCut>(def.RightEnd);
        Assert.NotNull(def.LeftEndCleanSpanMm);
        Assert.NotNull(def.RightEndCleanSpanMm);

        // One end is ~26 mm from the D8 hole edge (30 - 4), the opposite end is ~166 mm (200 - 34).
        double shortSpan = Math.Min(def.LeftEndCleanSpanMm!.Value, def.RightEndCleanSpanMm!.Value);
        double longSpan = Math.Max(def.LeftEndCleanSpanMm!.Value, def.RightEndCleanSpanMm!.Value);
        Assert.InRange(shortSpan, 24.0, 27.5);
        Assert.InRange(longSpan, 164.0, 167.5);
    }

    [Fact]
    public void Square_tube_with_parallel_stepped_end_is_classified_as_complex_not_square()
    {
        RecognitionOutcome outcome = Recognize(Step("sq40-stepped-end", Gap5Solids.SteppedEndSquareTube()));

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
        ImportedPartDefinition def = outcome.Definition!;

        EndCut[] ends = { def.LeftEnd, def.RightEnd };
        Assert.Equal(1, ends.Count(e => e is SquareEndCut));
        Assert.Equal(1, ends.Count(e => e is ComplexEndCut));

        double steppedCleanSpan = def.LeftEnd is ComplexEndCut
            ? def.LeftEndCleanSpanMm!.Value
            : def.RightEndCleanSpanMm!.Value;
        Assert.Equal(0.0, steppedCleanSpan, 6);
    }
}
