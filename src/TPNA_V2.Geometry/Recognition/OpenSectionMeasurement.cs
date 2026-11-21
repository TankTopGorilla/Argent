using System.Collections.Immutable;

namespace TPNA_V2.Geometry.Recognition;

/// <summary>
/// A measured OPEN profile section (a channel, an equal-leg angle) — what an open section IS, as opposed
/// to <see cref="ParametricSection"/>, which describes a BORE.
///
/// <para><b>Why this is a separate type and not four more fields on <see cref="ParametricSection"/>.</b>
/// <c>ParametricSection.D1Mm/D2Mm/Wall1Mm/Wall2Mm</c> are tube semantics: two walls around a void. An
/// open profile has no bore and no wall, so filling those four fields would be a fabricated part — and a
/// dangerous one, because <c>DomainMapper.ToOutcome</c> maps every non-ROUND family to
/// <c>SectionShape.RectangularTube</c>. A channel emitted through that record would become a CLOSED
/// rectangular tube in the domain. Keeping the measurement in its own type means the closed-tube
/// invariant is not loosened at all: for a tube this type does not exist, and every tube field keeps
/// meaning exactly what it meant before this phase.</para>
///
/// <para><b>Every value is measured on the outline, never read from a cutting list.</b> The outline is
/// expressed in its own minimum-area rectangle (long axis first) and the numbers below are material
/// extents along those two axes. Because the frame is derived from the outline, a rotated, mirrored or
/// u/v-transposed copy of the same section reports the SAME numbers — which is what makes the
/// classification usable on a real part whose pose in the section plane is arbitrary.</para>
///
/// <para><b>The real fixtures' flange is DRAFTED, so "thickness" is reported as a mid value plus a
/// measured taper.</b> On <c>C channel 80 X 8</c> the flange's inner faces are 6 deg planes: the flange
/// measures 1.823 mm at its toe and 14.376 mm at the root fillet, and 7.789 mm at mid-depth. A single
/// headline number is the mid-depth value (the number a saw operator works from); <see cref="TaperDeg"/>
/// states the measured draft so the range is not hidden. Neither is rounded to a nominal.</para>
/// </summary>
/// <param name="Family"><see cref="ContourSectionReader.FamilyChannel"/> or
/// <see cref="ContourSectionReader.FamilyAngle"/>.</param>
/// <param name="HeightMm">Long extent of the outline's minimum-area rectangle: a channel's mouth width,
/// an angle's leg length.</param>
/// <param name="WidthMm">Short extent of that rectangle: a channel's flange projection, an angle's
/// second leg length.</param>
/// <param name="WebThicknessMm">Material extent perpendicular to the web, measured adjacent to the web's
/// own outer face. <see cref="double.NaN"/> for an angle: an angle has no web, and NaN cannot be misread
/// as a measured zero.</param>
/// <param name="FlangeThicknessMm">Material extent of the leg adjacent to its own outer face, at
/// mid-depth. For an angle this is the MEAN of the two measured legs; each leg is named individually in
/// <paramref name="Evidence"/>, so an unequal-leg angle is visible there rather than being smoothed away.</param>
/// <param name="TaperDeg">Measured draft of the leg's inner face in degrees; 0 when the faces are
/// parallel (or when the draft is under the reader's own measurement noise).</param>
/// <param name="ClearSpanMm">The widest run of a bare side that carries no material — the clear opening.</param>
/// <param name="ClearSpanAtMidDepthMm">For a channel, the clear distance between the two legs at
/// mid-depth. NaN for an angle, which has no facing legs.</param>
/// <param name="WebSide">WHICH side carries the web, in words. This is the answer to the shape question
/// the bounding box cannot answer (an 80 x 45 bbox is equally consistent with an 80-wide web), so it is
/// reported as a finding, not left implicit.</param>
/// <param name="Evidence">The four side occupancies of the minimum-area frame, the per-side thicknesses
/// and the taper fit that produced these numbers. Greppable, so a wrong part can be traced.</param>
public sealed record OpenSectionMeasurement(
    string Family,
    double HeightMm,
    double WidthMm,
    double WebThicknessMm,
    double FlangeThicknessMm,
    double TaperDeg,
    double ClearSpanMm,
    double ClearSpanAtMidDepthMm,
    string WebSide,
    string Evidence)
{
    /// <summary>
    /// The outline's own minimum-area frame, as a rotation inside the section's (u, v) basis: the LONG
    /// axis is <c>(LongAxisU, LongAxisV)</c> and the SHORT axis is <c>(−LongAxisV, LongAxisU)</c>, the
    /// same handedness <c>ContourSectionReader</c> builds its ring with.
    ///
    /// <para><b>Why this is carried, and why it is NOT in <see cref="Evidence"/>.</b> Every number above
    /// is expressed in that frame, including the two occupancies that say which side is the web and
    /// which is the mouth — but the frame's own ORIENTATION was computed and discarded before this
    /// field existed. A consumer that orients the part (the STEP exporter) needs the rotation, not just
    /// the numbers: the same profile measured in four poses has four different rotations (the real angle
    /// fixture measures 0°, 90°, −90° and 90° on its four parts) and orienting with a constant would
    /// roll three of them.</para>
    ///
    /// <para><b>NaN by default, deliberately.</b> A measurement whose frame was never carried cannot
    /// present a fabricated <c>0</c> as "the frame happens to sit at zero". Init-only so every existing
    /// construction site keeps its arity.</para>
    /// </summary>
    public double LongAxisU { get; init; } = double.NaN;

    /// <summary>The long axis's V component; see <see cref="LongAxisU"/>.</summary>
    public double LongAxisV { get; init; } = double.NaN;

    /// <summary>
    /// The four side occupancies of the minimum-area frame, in the order
    /// <c>[short+, short−, long+, long−]</c>: outline arc length lying on that side as a fraction of the
    /// side's own length.
    ///
    /// <para><b>These are the FACING facts.</b> A channel is three full sides plus one BARE one (the
    /// mouth is the bare web/mouth side, the web the full one); an angle is two ADJACENT full sides
    /// with the opposite two bare. <see cref="WebSide"/> says this in prose; these numbers let a
    /// consumer act on it. Empty (never zeros) when the frame was not carried, so "not measured" and
    /// "measured as bare" cannot be confused.</para>
    /// </summary>
    public ImmutableArray<double> SideOccupancy { get; init; } = ImmutableArray<double>.Empty;
}
