using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// The one comparison that decides whether swapping a part's two ends can change what the saw is
/// asked to cut. A part whose ends are swappable has no usable handedness, so its export
/// orientation is not a risk; anything else is asymmetric and must be disclosed (HD-1).
///
/// <para>Every literal here is a real fixture value: 45 is the SQ 45/45 miter, and
/// 54.138 / 35.862 with areas 537.84 / 317.84 are the P6 two-region end of the 60×40 stair set
/// (normal-vs-axis = 90 − saw).</para>
/// </summary>
public class EndCutSymmetryTests
{
    [Fact]
    public void Two_square_ends_are_swappable()
    {
        Assert.True(EndCutSymmetry.AreSwappable(new SquareEndCut(), new SquareEndCut(), out string? why));
        Assert.Null(why);
    }

    [Fact]
    public void Two_equal_45_degree_miters_are_swappable()
    {
        Assert.True(EndCutSymmetry.AreSwappable(new SimpleEndCut(45), new SimpleEndCut(45), out string? why));
        Assert.Null(why);
    }

    [Fact]
    public void A_square_end_and_a_45_degree_miter_are_not_swappable()
    {
        Assert.False(EndCutSymmetry.AreSwappable(new SquareEndCut(), new SimpleEndCut(45), out string? why));

        Assert.NotNull(why);
        Assert.Contains("square end", why, StringComparison.Ordinal);
        Assert.Contains("45.000° miter", why, StringComparison.Ordinal);
    }

    [Fact]
    public void Angles_inside_the_tolerance_are_swappable()
    {
        // 0.009° is measurement residue on one cut; 0.011° is a different saw setting.
        Assert.True(EndCutSymmetry.AreSwappable(new SimpleEndCut(45), new SimpleEndCut(45.009), out _));
        Assert.False(EndCutSymmetry.AreSwappable(new SimpleEndCut(45), new SimpleEndCut(45.011), out _));
    }

    [Fact]
    public void Two_complex_ends_are_swappable_in_either_region_order()
    {
        var p6 = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 537.84),
            new CutFaceRegion(35.862, 317.84),
        });
        var sameRegionsReversed = new ComplexEndCut(new[]
        {
            new CutFaceRegion(35.862, 317.84),
            new CutFaceRegion(54.138, 537.84),
        });

        Assert.True(EndCutSymmetry.AreSwappable(p6, sameRegionsReversed, out string? why));
        Assert.Null(why);
    }

    [Fact]
    public void Complex_ends_with_a_different_region_area_are_not_swappable()
    {
        var p6 = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 537.84),
            new CutFaceRegion(35.862, 317.84),
        });
        // 0.84 mm² apart on the 537.84 region: beyond the 0.2 mm² region agreement, so the two
        // ends cut different amounts of material and swapping them is a real change.
        var wider = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 537.00),
            new CutFaceRegion(35.862, 317.84),
        });

        Assert.False(EndCutSymmetry.AreSwappable(p6, wider, out string? why));
        Assert.NotNull(why);
    }

    [Fact]
    public void A_review_required_end_is_never_swappable()
    {
        // An unclassified end carries no measured shape, so its interchangeability can never be
        // proven — not even against itself (PRD §4: equal values alone never prove a valid cut).
        var review = new ReviewRequiredEndCut("two faces with no fit");

        Assert.False(EndCutSymmetry.AreSwappable(review, review, out string? why));
        Assert.NotNull(why);
        Assert.Contains("review", why, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_square_end_and_a_complex_end_are_not_swappable()
    {
        var complex = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 537.84),
            new CutFaceRegion(35.862, 317.84),
        });

        Assert.False(EndCutSymmetry.AreSwappable(new SquareEndCut(), complex, out string? why));
        Assert.NotNull(why);
    }

    [Fact]
    public void Null_ends_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(
            () => EndCutSymmetry.AreSwappable(null!, new SquareEndCut(), out _));
        Assert.Throws<ArgumentNullException>(
            () => EndCutSymmetry.AreSwappable(new SquareEndCut(), null!, out _));
    }
}
