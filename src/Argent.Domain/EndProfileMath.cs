namespace Argent.Domain;

/// <summary>
/// Axial orientation applied to a placed part inside the canonical stock frame:
/// right-handed axial roll <see cref="RollDegrees"/> about <c>+X</c> followed by optional 180°
/// turn-around about stock <c>+Z</c> (<see cref="IsReversed"/>).
/// </summary>
public readonly record struct PartAxialOrientation(bool IsReversed, double RollDegrees = 0)
{
    public static PartAxialOrientation Identity => new(false, 0);

    /// <summary>Normalized roll angle in [0, 360).</summary>
    public double NormalizedRollDegrees
    {
        get
        {
            double n = ((RollDegrees % 360.0) + 360.0) % 360.0;
            return Math.Abs(n - 360.0) <= 1e-9 || Math.Abs(n) <= 1e-9 ? 0.0 : n;
        }
    }

    /// <summary>
    /// Shop-floor effort rank: 0 = as-measured, 1 = 180° Z-flip only,
    /// 2 = axial roll only, 3 = axial roll + 180° Z-flip.
    /// </summary>
    public int EffortPenalty => (NormalizedRollDegrees > 1e-9 ? 2 : 0) + (IsReversed ? 1 : 0);
}

/// <summary>
/// Verdict of checking whether two facing simple miter ends are parallel and flush enough to
/// share one saw cut.
/// </summary>
public readonly record struct MiterMatingResult(
    bool CanMate,
    double ProfileAdvanceMm,
    double AxialKerfMm,
    double FlatnessErrorMm);

/// <summary>
/// Verdict of searching legal orientations for the right-hand part of a miter boundary.
/// </summary>
public readonly record struct MiterMatingSearchResult(
    MiterMatingResult Mating,
    PartAxialOrientation RightOrientation);

/// <summary>
/// Verdict of searching legal orientations of the right-hand part of a NON-shared boundary for the
/// tightest profile interlock ("tuck"): the orientation that minimizes
/// <see cref="EndProfileMath.RequiredProfileAdvance"/> so the right part's ears enter the left
/// part's troughs. The two ends keep two separate cuts; the boundary separation is
/// <c>ProfileAdvanceMm + InterPartGap + Kerf</c>, which may be negative.
/// </summary>
public readonly record struct ProfileInterlockResult(
    bool Found,
    PartAxialOrientation RightOrientation,
    double ProfileAdvanceMm)
{
    /// <summary>Axial length recovered by the tuck versus a square-face separation (mm, >= 0).</summary>
    public double RecoveredMm => Found ? Math.Max(0, -ProfileAdvanceMm) : 0;
}

/// <summary>
/// The pure arithmetic of <see cref="EndProfile"/>: what one profile costs against another,
/// and what a profile costs against a square stock end. No CAD, no bounding boxes — every
/// term is derived from the material offsets themselves.
/// </summary>
public static class EndProfileMath
{
    /// <summary>Tolerance within which a rectangular tube's width and height count as square (mm).</summary>
    public const double SquareAspectToleranceMm = 0.05;

    private static readonly PartAxialOrientation[] ChiralOrientations =
    {
        new(false, 0),
    };

    private static readonly PartAxialOrientation[] ChannelOrientations =
    {
        new(false, 0),
        new(true, 0),
    };

    private static readonly PartAxialOrientation[] RectangularOrientations =
    {
        new(false, 0),
        new(true, 0),
        new(false, 180),
        new(true, 180),
    };

    private static readonly PartAxialOrientation[] SquareOrientations =
    {
        new(false, 0),
        new(true, 0),
        new(false, 90),
        new(false, 180),
        new(false, 270),
        new(true, 90),
        new(true, 180),
        new(true, 270),
    };

    private static readonly PartAxialOrientation[] RoundOrientations = BuildRoundOrientations();

    private static PartAxialOrientation[] BuildRoundOrientations()
    {
        var list = new List<PartAxialOrientation>(720)
        {
            new(false, 0),
            new(true, 0),
        };
        for (int deg = 1; deg < 360; deg++)
            list.Add(new(false, deg));
        for (int deg = 1; deg < 360; deg++)
            list.Add(new(true, deg));
        return list.ToArray();
    }
    /// <summary>
    /// Shop-floor effort tie-break window for profile interlocks (mm): two orientations whose
    /// recovered tuck lengths differ by less than this are treated as equal, and the one with the
    /// lower <see cref="PartAxialOrientation.EffortPenalty"/> (fewer flips / rolls) wins.
    /// </summary>
    public const double InterlockEffortEpsilonMm = 0.05;

    /// <summary>Maximum allowed angle difference between two mating miter ends (degrees).</summary>
    public const double MiterAngleToleranceDeg = 0.5;

    /// <summary>Maximum allowed perimeter flatness error between two facing miter planes (mm).</summary>
    public const double MiterFlatnessToleranceMm = 0.5;

    /// <summary>Maximum allowed perimeter flatness error between two facing complementary cope/saddle profiles (mm).</summary>
    public const double CopeFlatnessToleranceMm = 0.5;

    /// <summary>Required sample count for a measured 360-bin <c>BOUNDARY</c> cope/saddle profile.</summary>
    public const int ExpectedProfileSamples = 360;
    /// <summary>
    /// Profile offset below which a difference between two facing ends is treated as measurement
    /// resolution rather than a protrusion (mm). A saw trim removes material, so residue this small
    /// is not a cut: contour-cut profiles carry ~1E-04 mm of tessellation noise, while a real
    /// protrusion (cope, weld bevel) is millimetres. Well above <c>LengthMath.EpsilonMm</c> (1E-06)
    /// so the kernel's fit test cannot be tripped by noise, and far below any real feature.
    /// </summary>
    public const double ResolutionMm = 1e-3;

    /// <summary>
    /// <c>max_θ [ right(θ) − left(θ) ]</c> — the extra advance the two facing ends demand, with
    /// no clearance added. This is the exact non-overlap condition: the next part may start
    /// <c>span</c> plus this term after the previous one, and the clearance policy is on top.
    ///
    /// <para>A constant side contributes 0 at every θ, so the term is the OTHER profile's
    /// extreme: <c>max(0 − L) = −L.Min</c> against a square neighbour, and
    /// <c>max(R − 0) = R.Max</c> when the next end is square. Both are 0 for the usual
    /// inward profiles; a protruding cut (L.Min &lt; 0 or R.Max &gt; 0) demands its overhang.</para>
    /// </summary>
    /// <param name="leftNeighbourRight">The right end profile of the part on the left.</param>
    /// <param name="nextLeft">The left end profile of the next part to the right.</param>
    public static double RequiredProfileAdvance(EndProfile leftNeighbourRight, EndProfile nextLeft)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRight);
        ArgumentNullException.ThrowIfNull(nextLeft);

        if (leftNeighbourRight.IsConstant && nextLeft.IsConstant)
            return 0;
        if (leftNeighbourRight.IsConstant)
            return -nextLeft.Min;
        if (nextLeft.IsConstant)
            return leftNeighbourRight.Max;

        if (leftNeighbourRight.Count != nextLeft.Count)
        {
            throw new ArgumentException(
                "Profiles must be sampled on the same θ basis: the facing ends have " +
                $"{leftNeighbourRight.Count} and {nextLeft.Count} samples.",
                nameof(nextLeft));
        }

        double advance = double.NegativeInfinity;
        for (int sample = 0; sample < leftNeighbourRight.Count; sample++)
        {
            double difference = leftNeighbourRight.At(sample) - nextLeft.At(sample);
            if (difference > advance)
                advance = difference;
        }

        // A saw trim REMOVES material, so an offset inside the measurement resolution is not a
        // protrusion. A contour-cut end carries sub-micron tessellation residue (the IGES 45x45x2
        // fixture measures L.Min = -5.61E-05 mm on a 45 degree miter), and the raw max returned
        // +8.6E-05 mm for a part against its own twin. That is above LengthMath's 1E-06 epsilon, so
        // the validator rejected a 3.000 mm gap as a violation of a 3.000 mm requirement and the
        // whole job wrote no plan. Clamp the residue to zero; a real protrusion (a cope, a weld
        // bevel) is millimetres and is still paid in full.
        return advance > 0 && advance < ResolutionMm ? 0 : advance;
    }

    /// <summary>
    /// Start clearance a left profile demands: <c>leftMaterial = start + Min</c> must stay at or
    /// right of the start gap, so the placement needs <c>start ≥ startGap − Min</c>. 0 for a
    /// square end, and 0 for sub-micron residue (see <see cref="ResolutionMm"/>): a saw trim removes
    /// material, so a contour-cut profile's −5.6E-05 mm is the resolution of the cut, not a
    /// protrusion before the start datum.
    /// </summary>
    public static double LeftStockClearance(EndProfile left)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Min > -ResolutionMm ? 0 : left.Min;
    }

    /// <summary>
    /// Right overshoot a right profile demands: <c>rightMaterial = start + span + Max</c> must
    /// stay at or left of the right clamp boundary. 0 for a square end, and 0 for sub-micron
    /// residue (see <see cref="ResolutionMm"/>).
    /// </summary>
    public static double RightStockOvershoot(EndProfile right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return right.Max < ResolutionMm ? 0 : right.Max;
    }

    /// <summary>
    /// Maps an end profile under a 180° axial turn-around about the vertical stock (+Z) axis:
    /// <c>(x, y, z) -&gt; (-x, -y, +z)</c>.
    ///
    /// <para><b>Convention (<c>ReverseForZFlip</c>).</b> With section basis <c>u = +Y</c>,
    /// <c>v = +Z</c>, sample index <c>i</c> at angle <c>θ</c> maps to
    /// <c>j = (half - i + count) % count</c> (angle <c>180° - θ</c>, which negates <c>cos θ</c>
    /// and preserves <c>sin θ</c>), and axial offsets negate (<c>sample -&gt; -sample</c>). Thus
    /// an old Right end (<c>R(θ) &lt;= 0</c> inward from <c>tMax</c>) becomes the new Left end
    /// (<c>-R(180° - θ) &gt;= 0</c> inward from the new <c>tMin</c>), and an old Left end becomes
    /// the new Right end. A constant profile stays <see cref="EndProfile.Constant"/>.</para>
    /// </summary>
    public static EndProfile ReverseAxial(EndProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.IsConstant)
            return EndProfile.Constant;

        int count = profile.Count;
        int half = count / 2;
        var reversed = new double[count];
        for (int i = 0; i < count; i++)
        {
            int sourceIndex = (half - i + count) % count;
            reversed[i] = -profile.At(sourceIndex);
        }

        return EndProfile.FromSamples(reversed);
    }

    /// <summary>
    /// Checks whether two facing simple miter ends are parallel and flush across the whole
    /// perimeter and can therefore share a single saw cut of blade thickness
    /// <paramref name="kerfMm"/>.
    ///
    /// <para>Requires both cuts to be <see cref="SimpleEndCut"/> within
    /// <see cref="MiterAngleToleranceDeg"/> (0.5°), both profiles non-constant with matching
    /// sample counts, and <c>flatness = max(d) - min(d) &lt;= 0.5 mm</c> where
    /// <c>d[i] = leftNeighbourRightProfile.At(i) - rightNeighbourLeftProfile.At(i)</c>. When
    /// parallel, <c>ProfileAdvanceMm = max(d)</c> (typically negative, recovering the triangular
    /// miter overlap) and <c>AxialKerfMm = kerfMm / cos(avgAngle)</c>.</para>
    /// </summary>
    public static MiterMatingResult TryCheckMiterMating(
        EndCut leftNeighbourRightCut,
        EndProfile leftNeighbourRightProfile,
        EndCut rightNeighbourLeftCut,
        EndProfile rightNeighbourLeftProfile,
        double kerfMm)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRightCut);
        ArgumentNullException.ThrowIfNull(leftNeighbourRightProfile);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftCut);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftProfile);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        if (leftNeighbourRightCut is not SimpleEndCut leftSimple
            || rightNeighbourLeftCut is not SimpleEndCut rightSimple)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        if (Math.Abs(leftSimple.NormalAngleDeg - rightSimple.NormalAngleDeg) > MiterAngleToleranceDeg)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        if (leftNeighbourRightProfile.IsConstant
            || rightNeighbourLeftProfile.IsConstant
            || leftNeighbourRightProfile.Count != rightNeighbourLeftProfile.Count)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        int count = leftNeighbourRightProfile.Count;
        double minD = double.PositiveInfinity;
        double maxD = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            double d = leftNeighbourRightProfile.At(i) - rightNeighbourLeftProfile.At(i);
            if (d < minD) minD = d;
            if (d > maxD) maxD = d;
        }

        double flatness = maxD - minD;
        if (!double.IsFinite(flatness) || flatness > MiterFlatnessToleranceMm)
        {
            return new MiterMatingResult(false, 0, 0, flatness);
        }

        double avgAngleRad = 0.5 * (leftSimple.NormalAngleDeg + rightSimple.NormalAngleDeg) * Math.PI / 180.0;
        double cosAngle = Math.Cos(avgAngleRad);
        if (!double.IsFinite(cosAngle) || cosAngle <= 1e-6)
        {
            return new MiterMatingResult(false, 0, 0, flatness);
        }

        double axialKerf = kerfMm / cosAngle;
        double advance = maxD > 0 && maxD < ResolutionMm ? 0 : maxD;
        return new MiterMatingResult(true, advance, axialKerf, flatness);
    }

    /// <summary>
    /// Checks whether two facing <see cref="ComplexEndCut"/> ends (copes / saddles) have
    /// complementary measured 360-sample <c>BOUNDARY</c> profiles across the whole perimeter and
    /// can therefore share a single radial cut of width <paramref name="kerfMm"/>.
    ///
    /// <para>Requires both cuts to be <see cref="ComplexEndCut"/>, both profiles non-constant with
    /// exactly <see cref="ExpectedProfileSamples"/> (360) measured samples (so unmeasured or
    /// constant complex ends are strictly rejected), and
    /// <c>flatness = max(d) - min(d) &lt;= CopeFlatnessToleranceMm</c> where
    /// <c>d[i] = leftNeighbourRightProfile.At(i) - rightNeighbourLeftProfile.At(i)</c>. When
    /// complementary, <c>ProfileAdvanceMm = max(d)</c> (typically negative, recovering the
    /// interlocked cope reach with zero protrusion at every θ) and <c>AxialKerfMm = kerfMm</c>.</para>
    /// </summary>
    public static MiterMatingResult TryCheckCopeMating(
        EndCut leftNeighbourRightCut,
        EndProfile leftNeighbourRightProfile,
        EndCut rightNeighbourLeftCut,
        EndProfile rightNeighbourLeftProfile,
        double kerfMm)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRightCut);
        ArgumentNullException.ThrowIfNull(leftNeighbourRightProfile);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftCut);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftProfile);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        if (leftNeighbourRightCut is not ComplexEndCut
            || rightNeighbourLeftCut is not ComplexEndCut)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        if (leftNeighbourRightProfile.IsConstant
            || rightNeighbourLeftProfile.IsConstant
            || leftNeighbourRightProfile.Count != ExpectedProfileSamples
            || rightNeighbourLeftProfile.Count != ExpectedProfileSamples)
        {
            return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
        }

        int count = leftNeighbourRightProfile.Count;
        double minD = double.PositiveInfinity;
        double maxD = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            double d = leftNeighbourRightProfile.At(i) - rightNeighbourLeftProfile.At(i);
            if (d < minD) minD = d;
            if (d > maxD) maxD = d;
        }

        double flatness = maxD - minD;
        if (!double.IsFinite(flatness) || flatness > CopeFlatnessToleranceMm)
        {
            return new MiterMatingResult(false, 0, 0, flatness);
        }

        double profileAdvance = maxD > 0 && maxD < ResolutionMm ? 0 : maxD;
        return new MiterMatingResult(true, profileAdvance, kerfMm, flatness);
    }

    /// <summary>
    /// Unified shared-cut mating check for non-square facing ends: dispatches planar miter/miter
    /// pairs to <see cref="TryCheckMiterMating"/> and measured cope/saddle pairs to
    /// <see cref="TryCheckCopeMating"/>. Rejects mismatched end kinds (e.g. square+cope or
    /// miter+cope) and unmeasured/constant profiles.
    /// </summary>
    public static MiterMatingResult TryCheckSharedCutMating(
        EndCut leftNeighbourRightCut,
        EndProfile leftNeighbourRightProfile,
        EndCut rightNeighbourLeftCut,
        EndProfile rightNeighbourLeftProfile,
        double kerfMm)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourRightCut);
        ArgumentNullException.ThrowIfNull(leftNeighbourRightProfile);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftCut);
        ArgumentNullException.ThrowIfNull(rightNeighbourLeftProfile);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        if (leftNeighbourRightCut is SimpleEndCut && rightNeighbourLeftCut is SimpleEndCut)
        {
            return TryCheckMiterMating(
                leftNeighbourRightCut, leftNeighbourRightProfile,
                rightNeighbourLeftCut, rightNeighbourLeftProfile,
                kerfMm);
        }

        if (leftNeighbourRightCut is ComplexEndCut && rightNeighbourLeftCut is ComplexEndCut)
        {
            return TryCheckCopeMating(
                leftNeighbourRightCut, leftNeighbourRightProfile,
                rightNeighbourLeftCut, rightNeighbourLeftProfile,
                kerfMm);
        }

        return new MiterMatingResult(false, 0, 0, double.PositiveInfinity);
    }

    /// <summary>
    /// Returns the legal rigid orientations inside the canonical stock frame for
    /// <paramref name="identity"/>, ordered by increasing shop-floor effort (identity, Z-flip,
    /// roll, roll+Z-flip).
    /// </summary>
    public static IReadOnlyList<PartAxialOrientation> AllowedOrientations(CrossSectionIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return AllowedOrientations(identity.Shape, identity.Dimensions);
    }

    /// <summary>
    /// Returns the legal rigid orientations inside the canonical stock frame for
    /// (<paramref name="shape"/>, <paramref name="dimensions"/>).
    /// </summary>
    public static IReadOnlyList<PartAxialOrientation> AllowedOrientations(
        SectionShape shape,
        ProfileDimensions dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);

        return shape switch
        {
            SectionShape.Angle => ChiralOrientations,
            SectionShape.Channel => ChannelOrientations,
            SectionShape.IBeam => RectangularOrientations,
            SectionShape.RoundPipe => RoundOrientations,
            SectionShape.RectangularTube when dimensions is TubeProfileDimensions tube &&
                Math.Abs((double)(tube.WidthMm - tube.HeightMm)) <= SquareAspectToleranceMm => SquareOrientations,
            SectionShape.RectangularTube => RectangularOrientations,
            _ => ChiralOrientations,
        };
    }

    /// <summary>
    /// Rolls an end profile about stock <c>+X</c> by <paramref name="rollDegrees"/> (right-hand rule:
    /// <c>+Y</c> at 0° rotates toward <c>+Z</c> at 90°). Material now at stock angle α came from
    /// original angle <c>α − rollDegrees</c>.
    /// </summary>
    public static EndProfile RollAxial(EndProfile profile, double rollDegrees)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!double.IsFinite(rollDegrees))
            throw new ArgumentException("Roll angle must be finite.", nameof(rollDegrees));

        if (profile.IsConstant)
            return EndProfile.Constant;

        double normalized = ((rollDegrees % 360.0) + 360.0) % 360.0;
        if (Math.Abs(normalized) <= 1e-9 || Math.Abs(normalized - 360.0) <= 1e-9)
            return profile;

        int count = profile.Count;
        double stepShift = normalized * count / 360.0;
        var rolled = new double[count];
        for (int i = 0; i < count; i++)
        {
            double pos = (((i - stepShift) % count) + count) % count;
            int lo = (int)Math.Floor(pos);
            double frac = pos - lo;
            if (frac <= 1e-9)
            {
                rolled[i] = profile.At(lo % count);
            }
            else if (frac >= 1.0 - 1e-9)
            {
                rolled[i] = profile.At((lo + 1) % count);
            }
            else
            {
                double a = profile.At(lo % count);
                double b = profile.At((lo + 1) % count);
                rolled[i] = a + frac * (b - a);
            }
        }

        return EndProfile.FromSamples(rolled);
    }

    /// <summary>
    /// Converts a profile sampled in <c>SolidMeasurement.SectionBasis(axis)</c> <c>(u, v)</c>
    /// coordinates into the canonical stock <c>(Y_wide, Z_thin)</c> frame defined by
    /// <paramref name="thinDirectionAngleDeg"/> (<c>Z = cos(φ)·u + sin(φ)·v</c>,
    /// <c>Y = sin(φ)·u − cos(φ)·v</c>).
    /// </summary>
    public static EndProfile ToCanonicalStockBasis(EndProfile sectionBasisProfile, double thinDirectionAngleDeg)
    {
        ArgumentNullException.ThrowIfNull(sectionBasisProfile);
        if (!double.IsFinite(thinDirectionAngleDeg))
            throw new ArgumentException("Thin direction angle must be finite.", nameof(thinDirectionAngleDeg));

        if (sectionBasisProfile.IsConstant)
            return EndProfile.Constant;

        return RollAxial(sectionBasisProfile, 90.0 - thinDirectionAngleDeg);
    }

    /// <summary>
    /// Computes the effective left-to-right <c>(LeftCut, RightCut, LeftProfile, RightProfile)</c>
    /// after applying <paramref name="rollDegrees"/> about <c>+X</c> followed by optional 180° flip
    /// about <c>+Z</c> (<paramref name="isReversed"/>).
    /// </summary>
    public static (EndCut LeftCut, EndCut RightCut, EndProfile LeftProfile, EndProfile RightProfile) TransformEnds(
        EndCut leftCut,
        EndCut rightCut,
        EndProfile leftProfile,
        EndProfile rightProfile,
        bool isReversed,
        double rollDegrees)
    {
        ArgumentNullException.ThrowIfNull(leftCut);
        ArgumentNullException.ThrowIfNull(rightCut);
        ArgumentNullException.ThrowIfNull(leftProfile);
        ArgumentNullException.ThrowIfNull(rightProfile);
        if (!double.IsFinite(rollDegrees))
            throw new ArgumentException("Roll angle must be finite.", nameof(rollDegrees));

        EndProfile rolledLeft = RollAxial(leftProfile, rollDegrees);
        EndProfile rolledRight = RollAxial(rightProfile, rollDegrees);

        if (!isReversed)
            return (leftCut, rightCut, rolledLeft, rolledRight);

        return (rightCut, leftCut, ReverseAxial(rolledRight), ReverseAxial(rolledLeft));
    }

    /// <summary>
    /// Searches <paramref name="candidateRightOrientations"/> for an orientation of the right-hand
    /// part that mates its effective Left end flush with
    /// (<paramref name="leftNeighbourEffectiveRightCut"/>, <paramref name="leftNeighbourEffectiveRightProfile"/>).
    /// Prefers lowest shop-floor effort rank, breaking ties by lowest flatness error.
    /// </summary>
    public static MiterMatingSearchResult FindBestMiterMating(
        EndCut leftNeighbourEffectiveRightCut,
        EndProfile leftNeighbourEffectiveRightProfile,
        EndCut rightRawLeftCut,
        EndProfile rightRawLeftProfile,
        EndCut rightRawRightCut,
        EndProfile rightRawRightProfile,
        IReadOnlyList<PartAxialOrientation> candidateRightOrientations,
        double kerfMm) =>
        FindBestMating(
            leftNeighbourEffectiveRightCut,
            leftNeighbourEffectiveRightProfile,
            rightRawLeftCut,
            rightRawLeftProfile,
            rightRawRightCut,
            rightRawRightProfile,
            candidateRightOrientations,
            kerfMm,
            TryCheckMiterMating);

    /// <summary>
    /// Searches <paramref name="candidateRightOrientations"/> for an orientation of the right-hand
    /// part that mates its effective Left <see cref="ComplexEndCut"/> end complementarily with
    /// (<paramref name="leftNeighbourEffectiveRightCut"/>, <paramref name="leftNeighbourEffectiveRightProfile"/>).
    /// Prefers lowest shop-floor effort rank, breaking ties by lowest flatness error.
    /// </summary>
    public static MiterMatingSearchResult FindBestCopeMating(
        EndCut leftNeighbourEffectiveRightCut,
        EndProfile leftNeighbourEffectiveRightProfile,
        EndCut rightRawLeftCut,
        EndProfile rightRawLeftProfile,
        EndCut rightRawRightCut,
        EndProfile rightRawRightProfile,
        IReadOnlyList<PartAxialOrientation> candidateRightOrientations,
        double kerfMm) =>
        FindBestMating(
            leftNeighbourEffectiveRightCut,
            leftNeighbourEffectiveRightProfile,
            rightRawLeftCut,
            rightRawLeftProfile,
            rightRawRightCut,
            rightRawRightProfile,
            candidateRightOrientations,
            kerfMm,
            TryCheckCopeMating);

    /// <summary>
    /// Searches <paramref name="candidateRightOrientations"/> for an orientation of the right-hand
    /// part that mates its effective Left end with
    /// (<paramref name="leftNeighbourEffectiveRightCut"/>, <paramref name="leftNeighbourEffectiveRightProfile"/>)
    /// under either miter/miter or complementary cope/cope mating.
    /// </summary>
    public static MiterMatingSearchResult FindBestSharedCutMating(
        EndCut leftNeighbourEffectiveRightCut,
        EndProfile leftNeighbourEffectiveRightProfile,
        EndCut rightRawLeftCut,
        EndProfile rightRawLeftProfile,
        EndCut rightRawRightCut,
        EndProfile rightRawRightProfile,
        IReadOnlyList<PartAxialOrientation> candidateRightOrientations,
        double kerfMm) =>
        FindBestMating(
            leftNeighbourEffectiveRightCut,
            leftNeighbourEffectiveRightProfile,
            rightRawLeftCut,
            rightRawLeftProfile,
            rightRawRightCut,
            rightRawRightProfile,
            candidateRightOrientations,
            kerfMm,
            TryCheckSharedCutMating);

    /// <summary>
    /// Searches <paramref name="candidateRightOrientations"/> for the orientation of the right-hand
    /// part that minimizes <see cref="RequiredProfileAdvance"/> against
    /// <paramref name="leftNeighbourEffectiveRightProfile"/> — the non-common-cut profile interlock
    /// ("tuck"). Candidates whose advance is within <paramref name="effortEpsilonMm"/> of the best
    /// are tie-broken by lowest <see cref="PartAxialOrientation.EffortPenalty"/>, then by the
    /// smallest absolute roll, then by the smaller advance, then by candidate order. Candidates whose
    /// profiles are sampled on a different θ basis are skipped. Returns <c>Found = false</c> when no
    /// candidate can be evaluated.
    /// </summary>
    public static ProfileInterlockResult FindBestProfileInterlock(
        EndProfile leftNeighbourEffectiveRightProfile,
        EndCut rightRawLeftCut,
        EndProfile rightRawLeftProfile,
        EndCut rightRawRightCut,
        EndProfile rightRawRightProfile,
        IReadOnlyList<PartAxialOrientation> candidateRightOrientations,
        double effortEpsilonMm = InterlockEffortEpsilonMm)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourEffectiveRightProfile);
        ArgumentNullException.ThrowIfNull(rightRawLeftCut);
        ArgumentNullException.ThrowIfNull(rightRawLeftProfile);
        ArgumentNullException.ThrowIfNull(rightRawRightCut);
        ArgumentNullException.ThrowIfNull(rightRawRightProfile);
        ArgumentNullException.ThrowIfNull(candidateRightOrientations);
        if (!double.IsFinite(effortEpsilonMm) || effortEpsilonMm < 0)
            throw new ArgumentException("Effort epsilon must be finite and non-negative.", nameof(effortEpsilonMm));

        var evaluated = new List<(PartAxialOrientation Orientation, double Advance, int Order)>(candidateRightOrientations.Count);
        for (int k = 0; k < candidateRightOrientations.Count; k++)
        {
            PartAxialOrientation orientation = candidateRightOrientations[k];
            if (!TryEvaluateInterlockAdvance(
                    leftNeighbourEffectiveRightProfile,
                    rightRawLeftCut, rightRawLeftProfile,
                    rightRawRightCut, rightRawRightProfile,
                    orientation,
                    out double advance))
            {
                continue;
            }

            if (double.IsFinite(advance))
                evaluated.Add((orientation, advance, k));
        }

        if (evaluated.Count == 0)
            return new ProfileInterlockResult(false, PartAxialOrientation.Identity, 0);

        double bestAdvance = evaluated.Min(e => e.Advance);
        (PartAxialOrientation Orientation, double Advance, int Order) winner = evaluated
            .Where(e => e.Advance <= bestAdvance + effortEpsilonMm)
            .OrderBy(e => e.Orientation.EffortPenalty)
            .ThenBy(e => RollMagnitude(e.Orientation))
            .ThenBy(e => e.Advance)
            .ThenBy(e => e.Order)
            .First();

        return new ProfileInterlockResult(true, winner.Orientation, winner.Advance);
    }

    private static bool TryEvaluateInterlockAdvance(
        EndProfile leftNeighbourEffectiveRightProfile,
        EndCut rightRawLeftCut,
        EndProfile rightRawLeftProfile,
        EndCut rightRawRightCut,
        EndProfile rightRawRightProfile,
        PartAxialOrientation orientation,
        out double advance)
    {
        EndProfile facingRaw = orientation.IsReversed ? rightRawRightProfile : rightRawLeftProfile;
        double normRoll = orientation.NormalizedRollDegrees;
        double roundedRoll = Math.Round(normRoll);
        bool isIntegerRoll = Math.Abs(normRoll - roundedRoll) <= 1e-9;

        if (leftNeighbourEffectiveRightProfile.IsConstant && facingRaw.IsConstant)
        {
            advance = 0;
            return true;
        }

        if (facingRaw.IsConstant)
        {
            advance = leftNeighbourEffectiveRightProfile.Max;
            return true;
        }

        if (leftNeighbourEffectiveRightProfile.IsConstant && isIntegerRoll && facingRaw.Count == ExpectedProfileSamples)
        {
            advance = orientation.IsReversed ? facingRaw.Max : -facingRaw.Min;
            return true;
        }

        // Fast zero-allocation exact cyclic evaluation for integer-degree 360-sample profiles.
        if (isIntegerRoll
            && leftNeighbourEffectiveRightProfile.Count == ExpectedProfileSamples
            && facingRaw.Count == ExpectedProfileSamples)
        {
            int shift = ((int)roundedRoll) % ExpectedProfileSamples;
            const int count = ExpectedProfileSamples;
            const int half = count / 2;
            double maxDiff = double.NegativeInfinity;

            if (!orientation.IsReversed)
            {
                for (int i = 0; i < count; i++)
                {
                    int src = i - shift;
                    if (src < 0) src += count;
                    double diff = leftNeighbourEffectiveRightProfile.At(i) - facingRaw.At(src);
                    if (diff > maxDiff) maxDiff = diff;
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    int src = half - i - shift;
                    while (src < 0) src += count;
                    while (src >= count) src -= count;
                    double diff = leftNeighbourEffectiveRightProfile.At(i) + facingRaw.At(src);
                    if (diff > maxDiff) maxDiff = diff;
                }
            }

            advance = maxDiff > 0 && maxDiff < ResolutionMm ? 0 : maxDiff;
            return true;
        }

        (_, _, EndProfile effLeftProfile, _) = TransformEnds(
            rightRawLeftCut, rightRawRightCut,
            rightRawLeftProfile, rightRawRightProfile,
            orientation.IsReversed, orientation.RollDegrees);

        try
        {
            advance = RequiredProfileAdvance(leftNeighbourEffectiveRightProfile, effLeftProfile);
            return true;
        }
        catch (ArgumentException)
        {
            advance = 0;
            return false;
        }
    }

    /// <summary>Absolute axial roll in [0, 180] degrees (0 = no roll).</summary>
    internal static double RollMagnitude(PartAxialOrientation orientation)
    {
        double n = orientation.NormalizedRollDegrees;
        return Math.Min(n, 360.0 - n);
    }

    private static MiterMatingSearchResult FindBestMating(
        EndCut leftNeighbourEffectiveRightCut,
        EndProfile leftNeighbourEffectiveRightProfile,
        EndCut rightRawLeftCut,
        EndProfile rightRawLeftProfile,
        EndCut rightRawRightCut,
        EndProfile rightRawRightProfile,
        IReadOnlyList<PartAxialOrientation> candidateRightOrientations,
        double kerfMm,
        Func<EndCut, EndProfile, EndCut, EndProfile, double, MiterMatingResult> checker)
    {
        ArgumentNullException.ThrowIfNull(leftNeighbourEffectiveRightCut);
        ArgumentNullException.ThrowIfNull(leftNeighbourEffectiveRightProfile);
        ArgumentNullException.ThrowIfNull(rightRawLeftCut);
        ArgumentNullException.ThrowIfNull(rightRawLeftProfile);
        ArgumentNullException.ThrowIfNull(rightRawRightCut);
        ArgumentNullException.ThrowIfNull(rightRawRightProfile);
        ArgumentNullException.ThrowIfNull(candidateRightOrientations);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        MiterMatingResult bestMating = new(false, 0, 0, double.PositiveInfinity);
        PartAxialOrientation bestOrientation = PartAxialOrientation.Identity;
        int bestPenalty = int.MaxValue;

        if (leftNeighbourEffectiveRightProfile.IsConstant)
            return new MiterMatingSearchResult(bestMating, bestOrientation);

        foreach (PartAxialOrientation orientation in candidateRightOrientations)
        {
            EndCut candidateFacingCut = orientation.IsReversed ? rightRawRightCut : rightRawLeftCut;
            if (candidateFacingCut.Kind != leftNeighbourEffectiveRightCut.Kind)
                continue;

            EndProfile candidateFacingRaw = orientation.IsReversed ? rightRawRightProfile : rightRawLeftProfile;
            if (candidateFacingRaw.IsConstant)
                continue;

            (EndCut effLeftCut, _, EndProfile effLeftProfile, _) = TransformEnds(
                rightRawLeftCut, rightRawRightCut,
                rightRawLeftProfile, rightRawRightProfile,
                orientation.IsReversed, orientation.RollDegrees);

            MiterMatingResult result = checker(
                leftNeighbourEffectiveRightCut, leftNeighbourEffectiveRightProfile,
                effLeftCut, effLeftProfile, kerfMm);

            if (!result.CanMate)
                continue;

            int penalty = orientation.EffortPenalty;
            if (!bestMating.CanMate
                || penalty < bestPenalty
                || (penalty == bestPenalty && result.FlatnessErrorMm < bestMating.FlatnessErrorMm - 1e-6))
            {
                bestMating = result;
                bestOrientation = orientation;
                bestPenalty = penalty;
            }
        }

        return new MiterMatingSearchResult(bestMating, bestOrientation);
    }
}
