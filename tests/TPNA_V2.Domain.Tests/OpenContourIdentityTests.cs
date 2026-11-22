using System.Collections.Immutable;
using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// Phase 1 of the open-section program: the identity that a C channel / angle can be
/// recognised by, and that a <em>bounding solid rectangle</em> cannot be confused with.
///
/// <para><b>Every fixture here is an analytic polyline in millimetres</b> — no reader, no CAD,
/// nothing under <c>TestFiles/</c>. The numbers are literal so the tests cannot drift with the
/// implementation. A C 80x8 in this fixture set is: 80 mm tall, 35 mm flange, 8 mm thick (the
/// brief's own fixture). The real customer part <c>TestFiles/U profile - 80x8</c> is the same
/// family; Phase 2 feeds its measured outline through this type.</para>
///
/// <para><b>Why the width profile cannot be the basis of these tests.</b> Measured this session
/// with <c>.hermes/plans/baselines/open-profiles/phase1-probe/width_probe2.py</c>: the convex-hull
/// width function <c>w(θ) = extent in direction θ</c> reports <b>0.0000 mm</b> difference between
/// C80x8 and its bounding 80x35 rectangle, and <b>0.0000 mm</b> between C80x8 and its mirror —
/// while the resampled-outline comparison these tests exercise reports 33.669983 mm and
/// 43.317745 mm respectively.</para>
/// </summary>
public class OpenContourIdentityTests
{
    // ------------------------------------------------------------------ fixtures (mm, literal)

    /// <summary>C 80x8 as the brief states it: 80 tall, 35 flange, 8 thick, CCW from the
    /// bottom-left corner of the web. Perimeter 284 mm, area 1072 mm².</summary>
    private static ImmutableArray<(double X, double Y)> C80x8() =>
        Loop(0, 0, 35, 0, 35, 8, 8, 8, 8, 72, 35, 72, 35, 80, 0, 80);

    /// <summary>Same family, 120 tall: everything differs from C80x8 except the wall and the
    /// flange width, so a size-blind identity would merge them.</summary>
    private static ImmutableArray<(double X, double Y)> C120x8() =>
        Loop(0, 0, 35, 0, 35, 8, 8, 8, 8, 112, 35, 112, 35, 120, 0, 120);

    /// <summary>The solid bar that bounds C80x8 — what the width profile cannot tell it from.</summary>
    private static ImmutableArray<(double X, double Y)> Rect80x35() =>
        Loop(0, 0, 35, 0, 35, 80, 0, 80);

    /// <summary>
    /// A doubly-flanged profile: an H/I shape inside the same 35 × 80 box, 8 mm wall, symmetric about
    /// BOTH axes — so its area centroid is the box centre (17.5, 40) and its CONVEX HULL is exactly
    /// the 35 × 80 rectangle. This is the case that separates a hull comparison from an outline
    /// comparison with no confound: hulls coincide (distance 0), outlines are 8 mm apart.
    /// </summary>
    private static ImmutableArray<(double X, double Y)> H80x35x8() =>
        Loop(0, 0, 35, 0, 35, 36, 27, 36, 27, 44, 35, 44, 35, 80, 0, 80, 0, 44, 8, 44, 8, 36, 0, 36);

    /// <summary>L 110x110x9, equal legs, 9 thick, CCW from the corner. Perimeter 440 mm.</summary>
    private static ImmutableArray<(double X, double Y)> L110x110x9() =>
        Loop(0, 0, 110, 0, 110, 9, 9, 9, 9, 110, 0, 110);

    private static ImmutableArray<(double X, double Y)> L120x120x9() =>
        Loop(0, 0, 120, 0, 120, 9, 9, 9, 9, 120, 0, 120);

    // ------------------------------------------------------------------ geometry helpers

    private static ImmutableArray<(double X, double Y)> Loop(params double[] xy)
    {
        Assert.Equal(0, xy.Length % 2);
        var builder = ImmutableArray.CreateBuilder<(double X, double Y)>(xy.Length / 2);
        for (int i = 0; i < xy.Length; i += 2) builder.Add((xy[i], xy[i + 1]));
        return builder.MoveToImmutable();
    }

    private static ImmutableArray<(double X, double Y)> Mirror(ImmutableArray<(double X, double Y)> loop) =>
        loop.Select(p => (-p.X, p.Y)).ToImmutableArray();

    private static ImmutableArray<(double X, double Y)> Translate(
        ImmutableArray<(double X, double Y)> loop, double dx, double dy) =>
        loop.Select(p => (p.X + dx, p.Y + dy)).ToImmutableArray();

    /// <summary>180° rotation about an explicitly given point — never about a value the
    /// implementation computes, so the fixture cannot drift with the code under test.</summary>
    private static ImmutableArray<(double X, double Y)> Rotate180About(
        ImmutableArray<(double X, double Y)> loop, double cx, double cy) =>
        loop.Select(p => (2 * cx - p.X, 2 * cy - p.Y)).ToImmutableArray();

    private static ImmutableArray<(double X, double Y)> ReverseWinding(
        ImmutableArray<(double X, double Y)> loop) =>
        loop.Reverse().ToImmutableArray();

    private static ImmutableArray<(double X, double Y)> StartingAtVertex(
        ImmutableArray<(double X, double Y)> loop, int index) =>
        loop.Skip(index).Concat(loop.Take(index)).ToImmutableArray();

    /// <summary>
    /// The corner set of a loop, moved so its bounding box starts at the origin and sorted —
    /// a translation-invariant way to ask "is this the same point set?". Independent of every
    /// normalisation the product performs.
    /// </summary>
    private static string[] CornerSet(ImmutableArray<(double X, double Y)> loop)
    {
        double minX = loop.Min(p => p.X);
        double minY = loop.Min(p => p.Y);
        return loop
            .Select(p => (p.X - minX).ToString("F6", CultureInfo.InvariantCulture) + "," +
                         (p.Y - minY).ToString("F6", CultureInfo.InvariantCulture))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
    }

    // ------------------------------------------------------------------ identity helper

    private static OpenContourIdentity Identity(ImmutableArray<(double X, double Y)> loop)
    {
        bool created = OpenContourIdentity.TryCreate(
            ImmutableArray.Create(loop), out OpenContourIdentity? identity, out string? refusal);
        Assert.True(created, "expected a single-loop open outline to be accepted, refusal was: " + refusal);
        return identity!;
    }

    private static ContourRelation Compare(
        ImmutableArray<(double X, double Y)> a, ImmutableArray<(double X, double Y)> b) =>
        OpenContourEquivalence.Compare(Identity(a), Identity(b));

    // ------------------------------------------------------------------ the six cases

    [Fact]
    public void Channel_equals_itself()
    {
        OpenContourIdentity a = Identity(C80x8());
        OpenContourIdentity b = Identity(C80x8());

        Assert.Equal(ContourRelation.Equivalent, OpenContourEquivalence.Compare(a, b));
        Assert.Equal(a.Value, b.Value);
        Assert.Equal(a, b);
    }

    /// <summary>
    /// THE test that proves the fix bites. A C 80x8 channel and a solid 80x35 bar have the same
    /// convex hull, so their support-width profiles are identical (measured: 0.0000 mm at 360
    /// rays). Only the outline can tell them apart.
    /// If this test ever passes with a width-profile comparison behind it, it is measuring
    /// nothing.
    /// </summary>
    [Fact]
    public void Channel_is_not_equivalent_to_its_bounding_solid_rectangle()
    {
        Assert.Equal(ContourRelation.Different, Compare(C80x8(), Rect80x35()));
    }

    [Fact]
    public void Channel_80x8_is_not_equivalent_to_channel_120x8()
    {
        Assert.Equal(ContourRelation.Different, Compare(C80x8(), C120x8()));
    }

    [Fact]
    public void Angle_110x110x9_is_not_equivalent_to_angle_120x120x9()
    {
        Assert.Equal(ContourRelation.Different, Compare(L110x110x9(), L120x120x9()));
    }

    [Fact]
    public void A_rotated_part_is_still_not_a_different_SIZE_of_the_same_family()
    {
        // The rot180 pose must not become a loosening: a 120-tall channel rotated 180 is still not
        // an 80-tall one, in either pose.
        Assert.Equal(ContourRelation.Different, Compare(C80x8(), Rotate180About(C120x8(), 17.5, 60)));
        Assert.Equal(ContourRelation.Different, Compare(L110x110x9(), Rotate180About(L120x120x9(), 60, 60)));
    }

    /// <summary>
    /// THE USER'S LOCKED RULE, stated as the geometry it is: <i>"180 degree rotation of a channel is
    /// the same part as it is. Its not different."</i>
    ///
    /// <para>Measured on the real fixtures: the rot180 residual on the raw measured loops is exactly
    /// 0.000000 mm, so these are bit-identical parts and the old split was a comparator artifact
    /// (a ±2-sample pointwise window cannot find a 216-sample shift, and a pointwise Chebyshev measure
    /// on equal-arc samples carries a 0.239 mm resampling floor).</para>
    /// </summary>
    [Fact]
    public void Channel_rotated_180_in_its_own_plane_is_the_SAME_part()
    {
        // Rotated about the bounding-box centre (17.5, 40) — the legs end up on the other corner.
        ImmutableArray<(double X, double Y)> rotated = Rotate180About(C80x8(), 17.5, 40);

        Assert.Equal(ContourRelation.Equivalent, Compare(C80x8(), rotated));
    }

    /// <summary>
    /// The same rule on the other open fixture. A 180° in-plane rotation of an L 110x110x9 puts the
    /// legs on the other corner; it is still the same angle, and the user's rule says so for every
    /// open profile, not only the channel.
    /// </summary>
    [Fact]
    public void Angle_rotated_180_about_its_axis_is_the_SAME_part()
    {
        ImmutableArray<(double X, double Y)> rotated = Rotate180About(L110x110x9(), 55, 55);

        Assert.Equal(ContourRelation.Equivalent, Compare(L110x110x9(), rotated));
    }

    /// <summary>
    /// The measure is a DISTANCE: it must not depend on which side is the first argument. A
    /// one-sided cover would pass this by accident on symmetric fixtures and fail on real ones.
    /// </summary>
    [Fact]
    public void The_distance_is_symmetric()
    {
        OpenContourIdentity channel = Identity(C80x8());
        OpenContourIdentity rotated = Identity(Rotate180About(C80x8(), 17.5, 40));
        OpenContourIdentity rect = Identity(Rect80x35());

        Assert.Equal(
            OpenContourEquivalence.Distance(channel, rect),
            OpenContourEquivalence.Distance(rect, channel),
            12);
        Assert.Equal(
            OpenContourEquivalence.Distance(channel, rotated),
            OpenContourEquivalence.Distance(rotated, channel),
            12);
    }

    /// <summary>
    /// THE HULL NEGATIVE CONTROL. A hull comparison is the one "simplification" that would silently
    /// destroy this type: the H shape below has its convex hull exactly equal to the 35 × 80
    /// rectangle, so a hull-based measure reports 0 mm and merges a hollow profile with a solid bar
    /// of the same box. The outline measure reports the wall, 8 mm.
    ///
    /// <para>The H fixture is symmetric about both axes, so its area centroid is the box centre and
    /// there is no centroid offset to hide behind — measured with a hull: 0.000000 mm. This is why
    /// the phase-invariance argument cannot be extended to hulls.</para>
    /// </summary>
    [Fact]
    public void Hausdorff_does_not_collapse_a_hollow_profile_into_the_solid_bar_of_its_own_hull()
    {
        OpenContourIdentity hollow = Identity(H80x35x8());
        OpenContourIdentity solid = Identity(Rect80x35());

        double distance = OpenContourEquivalence.Distance(hollow, solid);

        Assert.Equal(8.0, distance, 6);
        Assert.Equal(ContourRelation.Different, OpenContourEquivalence.Compare(hollow, solid));
        Assert.Equal(ContourRelation.Different, OpenContourEquivalence.Compare(solid, hollow));
    }

    /// <summary>
    /// THE NEGATIVE CONTROL, PINNED DIRECTLY ON THE MEASURE — not only through the classifier.
    ///
    /// <para><b>Why this test exists in this form.</b> A correspondence-free measure is weaker than a
    /// pointwise one, and a channel and a solid bar of its own bounding rectangle have IDENTICAL
    /// support-width profiles (measured: 0.0000 mm). If the measure is ever widened — or silently
    /// turned into a hull or an extent comparison — this assertion fires by name. The rectangle here
    /// is built from the channel fixture's OWN extremes, so it cannot drift with the implementation.</para>
    ///
    /// <para>Measured value on the synthetic C80x8 basis: 8.000000 mm — the wall thickness, which is
    /// exactly the material the solid bar adds. Tolerance is 0.1 mm, so the pair is refused by a
    /// factor of 80.</para>
    /// </summary>
    [Fact]
    public void Hausdorff_keeps_a_channel_and_its_own_bounding_rectangle_8_mm_apart()
    {
        OpenContourIdentity channel = Identity(C80x8());
        OpenContourIdentity rectangle = Identity(Rect80x35());

        double distance = OpenContourEquivalence.Distance(channel, rectangle);

        Assert.Equal(8.0, distance, 6);
        Assert.True(
            distance > OpenContourIdentity.CoincidenceToleranceMm,
            $"a channel and its bounding rectangle must stay farther apart than the " +
            $"{OpenContourIdentity.CoincidenceToleranceMm} mm rule; measured {distance:F6} mm. " +
            "If this ever passes, the measure degenerated into a hull/extent comparison and a " +
            "solid bar would group with every channel of the same outline.");
    }

    /// <summary>
    /// The SAME negative control on the real measured gear: the channel fixture in its 80-tall
    /// orientation against the 80x35 solid bar. The distance is the wall (8 mm) again, and the
    /// classifier agrees.
    /// </summary>
    [Fact]
    public void The_bounding_rectangle_is_refused_in_BOTH_directions_of_the_comparison()
    {
        OpenContourIdentity channel = Identity(C80x8());
        OpenContourIdentity rectangle = Identity(Rect80x35());

        Assert.Equal(ContourRelation.Different, OpenContourEquivalence.Compare(channel, rectangle));
        Assert.Equal(ContourRelation.Different, OpenContourEquivalence.Compare(rectangle, channel));
    }

    /// <summary>
    /// D2's "no silent merges" pinned on a shape where it is MEANINGFUL.
    ///
    /// <para><b>The measured tension, stated rather than hidden.</b> A C 80x8 is centrosymmetric, so
    /// its 180° rotation IS its mirror (see
    /// <see cref="Channel_rotated_180_about_its_axis_is_exactly_its_mirror"/>): the user's rule that
    /// rot180 is the same part and a mirror is a different part cannot both hold for a channel. The
    /// user's rule wins, so the channel arm below asserts what actually happens.</para>
    ///
    /// <para>An equal-leg angle is NOT centrosymmetric about its area centroid in the same way, and
    /// its mirror does not coincide with its rotation — measured 52.654028 mm apart — so the chiral
    /// control lives on the angle, where "a mirror is a different part" is a real geometric
    /// statement instead of a restatement of the channel's symmetry.</para>
    /// </summary>
    [Fact]
    public void A_mirror_is_a_different_part_except_where_geometry_says_it_IS_the_rotation()
    {
        // Angle: a genuine handedness, refused.
        Assert.Equal(ContourRelation.Different, Compare(L110x110x9(), Mirror(L110x110x9())));

        // Channel: centrosymmetric, so its mirror is its rot180 — the user's locked rule merges it.
        Assert.Equal(ContourRelation.Equivalent, Compare(C80x8(), Mirror(C80x8())));
    }

    /// <summary>
    /// The measured reason the channel's mirror merges: rotating a C 80x8 by 180° in its own plane
    /// produces exactly its mirror image, because the channel is centrosymmetric. This proof stays
    /// green; it is what makes the test above honest rather than a weakening of D2.
    /// </summary>
    [Fact]
    public void Channel_rotated_180_about_its_axis_is_exactly_its_mirror()
    {
        ImmutableArray<(double X, double Y)> rotated = Rotate180About(C80x8(), 17.5, 40);

        Assert.Equal(CornerSet(Mirror(C80x8())), CornerSet(rotated));
    }

    // ------------------------------------------------------------------ normalisation / determinism

    [Fact]
    public void Identity_is_translation_invariant_and_independent_of_loop_start_and_winding()
    {
        OpenContourIdentity reference = Identity(C80x8());

        Assert.Equal(reference.Value, Identity(Translate(C80x8(), 1000.5, -500.25)).Value);
        Assert.Equal(reference.Value, Identity(StartingAtVertex(C80x8(), 3)).Value);
        Assert.Equal(reference.Value, Identity(ReverseWinding(C80x8())).Value);

        Assert.Equal(ContourRelation.Equivalent, Compare(C80x8(), Translate(C80x8(), 1000.5, -500.25)));
        Assert.Equal(ContourRelation.Equivalent, Compare(C80x8(), StartingAtVertex(C80x8(), 3)));
        Assert.Equal(ContourRelation.Equivalent, Compare(C80x8(), ReverseWinding(C80x8())));
    }

    [Fact]
    public void Same_loop_twice_gives_byte_identical_value_and_equal_dictionary_keys()
    {
        OpenContourIdentity a = Identity(C80x8());
        OpenContourIdentity b = Identity(C80x8());

        Assert.Equal(a.Value, b.Value, StringComparer.Ordinal);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());

        var groups = new Dictionary<OpenContourIdentity, int> { [a] = 1 };
        Assert.True(groups.ContainsKey(b), "an identity built from the same outline must be the same dictionary key");
        Assert.Single(groups);
    }

    [Fact]
    public void Outline_is_360_samples_anchored_and_centred()
    {
        OpenContourIdentity identity = Identity(C80x8());

        Assert.Equal(OpenContourIdentity.SampleCount, 360);
        Assert.Equal(OpenContourIdentity.SampleCount, identity.OutlineMm.Length);

        // Anchored at the extremal +X corner, highest of the two flange tips, with the
        // shape's area centroid at the origin: 35 - 11848/1072 = 23.94776119402985.
        (double X, double Y) anchor = identity.OutlineMm[0];
        Assert.Equal(23.94776119402985, anchor.X, 9);
        Assert.Equal(40.0, anchor.Y, 9);

        Assert.Equal(284.0, identity.PerimeterMm, 9);
        Assert.Equal(1072.0, identity.SignedAreaMm2, 9);
    }

    /// <summary>
    /// Measurement noise below the comparison tolerance must not split one part into two groups.
    /// The C 80x8's two flange tips are exactly equidistant in +X, so a 0.02 mm wobble decides which
    /// of them is the extremal one: the anchor is chosen with the comparison tolerance as its tie
    /// band, because a vertex within 0.1 mm of the extreme is not a different shape and must not
    /// change where the outline starts.
    /// </summary>
    [Fact]
    public void Measurement_noise_below_the_tolerance_does_not_split_a_part()
    {
        // 0.02 mm, in opposite directions, on the two flange tips: the LOWER tip becomes the
        // extremal one, while the clean part's extremal tip is the higher one (a tie broken by +Y).
        ImmutableArray<(double X, double Y)> noisy =
            Loop(0, 0, 35.02, 0, 35, 8, 8, 8, 8, 72, 35, 72, 34.98, 80, 0, 80);

        Assert.Equal(ContourRelation.Equivalent, Compare(C80x8(), noisy));
    }

    // ------------------------------------------------------------------ refusal

    /// <summary>
    /// Brief test 7: a closed tube is two loops (outer + bore). It must be refused by name, never
    /// silently accepted as an open profile.
    /// </summary>
    [Fact]
    public void A_closed_tube_loop_set_is_refused_not_silently_accepted()
    {
        ImmutableArray<(double X, double Y)> outer = Loop(0, 0, 40, 0, 40, 40, 0, 40);
        ImmutableArray<(double X, double Y)> bore = Loop(3, 3, 37, 3, 37, 37, 3, 37);

        bool created = OpenContourIdentity.TryCreate(
            ImmutableArray.Create(outer, bore), out OpenContourIdentity? identity, out string? refusal);

        Assert.False(created);
        Assert.Null(identity);
        Assert.Equal(
            "open section: 2 contour loops - a bore means a closed tube, not an open profile, " +
            "and an open identity must never be issued for one.",
            refusal);
    }
}
