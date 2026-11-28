namespace TPNA_V2.Domain;

/// <summary>
/// PRD §3: the fixed 0.05 mm tolerance applies ONLY to the specified section
/// dimensions (width/height/wall for tube families; outside diameter/wall for round
/// pipe) when screening cross-sections. It is NOT a solid-to-solid clearance or
/// cut-face planarity tolerance (PRD §7 defers those) and must never be reused as one.
/// Decimal so the product rule is exact: a difference of exactly 0.05 mm is inside
/// the tolerance, anything beyond is outside — regardless of binary floating point.
/// </summary>
public static class ProfileDimensionTolerance
{
    public const decimal Mm = 0.05m;
}

/// <summary>Profile family of the cross-section. Unlike shapes never group together.</summary>
public enum SectionShape
{
    RectangularTube,
    SigmaProfile,
    RoundPipe,

    /// <summary>
    /// Open C-channel (UNP / U profile). Unlike every member above this section is NOT closed: it has
    /// no bore, so it has no wall and no inner width, and it cannot be described by two support-width
    /// arrays. It is a separate member rather than an "open profile" flag because the invariant this
    /// enum exists to state is that unlike shapes never group together — and a channel must never nest
    /// onto a stock shared with an angle.
    /// <para>Evidence: `TubesT_Extraction/FREEFORM_NESTING.md` §1 — the vendor's own nester restricts
    /// rather than extends for these sections (no mirror pairing, no reversal, one admissible
    /// rotation), so the kernel needs no new packer; what it needs is for the domain to hold them.</para>
    /// </summary>
    Channel,

    /// <summary>
    /// Open equal- or unequal-leg angle (L profile). See <see cref="Channel"/> for why open profiles
    /// are their own members.
    /// </summary>
    Angle,

    /// <summary>
    /// Open I-beam / H-beam structural profile (IPE, HEA, HEB, HEM, INP): two symmetric opposite
    /// flanges joined by one centered web, presenting two open mouths. Like <see cref="Channel"/> and
    /// <see cref="Angle"/> it has no closed bore, so it carries <see cref="OpenProfileDimensions"/>
    /// (with a required web thickness) and an outline contour proof.
    /// </summary>
    IBeam,
}

/// <summary>
/// Section-specific dimension data. Subtypes carry the dimensions meaningful for
/// their section family (PRD §3: measured width/height/wall for tube profiles;
/// outside diameter/wall for round pipe).
/// </summary>
public abstract record ProfileDimensions;

/// <summary>
/// As-measured dimensions of a tube-family section (rectangular or sigma) in the
/// measurement frame: Width/Height are the measured axes with NO orientation claim.
/// Canonical stock orientation is a separate contract (see <see cref="StockOrientationContract"/>);
/// comparing sections must therefore not assume a side ordering.
/// </summary>
public sealed record TubeProfileDimensions : ProfileDimensions
{
    public decimal WidthMm { get; }
    public decimal HeightMm { get; }
    public decimal WallThicknessMm { get; }

    public TubeProfileDimensions(decimal widthMm, decimal heightMm, decimal wallThicknessMm)
    {
        ValidatePositive(widthMm, nameof(widthMm));
        ValidatePositive(heightMm, nameof(heightMm));
        ValidatePositive(wallThicknessMm, nameof(wallThicknessMm));
        WidthMm = widthMm;
        HeightMm = heightMm;
        WallThicknessMm = wallThicknessMm;
    }

    internal static void ValidatePositive(decimal value, string paramName)
    {
        if (value <= 0)
            throw new ArgumentException("Section dimensions must be positive.", paramName);
    }
}

/// <summary>Dimensions of a round pipe section: outside diameter and wall thickness.</summary>
public sealed record PipeProfileDimensions : ProfileDimensions
{
    public decimal OutsideDiameterMm { get; }
    public decimal WallThicknessMm { get; }

    public PipeProfileDimensions(decimal outsideDiameterMm, decimal wallThicknessMm)
    {
        TubeProfileDimensions.ValidatePositive(outsideDiameterMm, nameof(outsideDiameterMm));
        TubeProfileDimensions.ValidatePositive(wallThicknessMm, nameof(wallThicknessMm));
        OutsideDiameterMm = outsideDiameterMm;
        WallThicknessMm = wallThicknessMm;
    }
}

/// <summary>
/// As-measured dimensions of an OPEN profile (channel or angle) in the measurement frame.
///
/// <para><b>There is no wall and no inner width, and that is deliberate.</b> An open section has no
/// bore, so a wall thickness is not merely unknown — it does not exist. A type that carried one would
/// invite a consumer to read a fabricated value, which is why this is a separate subtype rather than
/// <see cref="TubeProfileDimensions"/> with a nullable wall.</para>
///
/// <para><b>The flange is not one number for a real profile.</b> The C80x8 fixture in `TestFiles/` has a
/// DRAFTED flange: measured, its V coordinates ramp continuously (-22.499, -22.496, -22.490 …) and its
/// toe is chamfered (U 40.000 → 38.177). So <see cref="FlangeThicknessMm"/> is the value at mid-depth
/// and <see cref="TaperDeg"/> states how far the faces are drafted away from parallel; a consumer that
/// needs the true extent must use both. This mirrors what recognition measured rather than inventing a
/// single "plate thickness" the geometry does not have.</para>
/// </summary>
public sealed record OpenProfileDimensions : ProfileDimensions
{
    /// <summary>Overall extent along the profile's long axis (a channel's mouth width, an angle's leg).</summary>
    public decimal HeightMm { get; }

    /// <summary>Overall extent along the short axis (a channel's flange projection, an angle's leg).</summary>
    public decimal WidthMm { get; }

    /// <summary>
    /// The web thickness — a channel's member joining its two flanges. <b>Null for an angle</b>, which
    /// has no web at all. Nullable rather than zero so a consumer cannot mistake "no web" for "a web
    /// measured as nothing".
    /// </summary>
    public decimal? WebThicknessMm { get; }

    /// <summary>Flange (or leg) thickness at mid-depth. See the type's note: real flanges are drafted.</summary>
    public decimal FlangeThicknessMm { get; }

    /// <summary>Measured draft of the flange/leg faces away from parallel, in degrees. 0 when parallel.</summary>
    public decimal TaperDeg { get; }

    /// <summary>The clear span between the two members — the opening the profile actually presents.</summary>
    public decimal ClearSpanMm { get; }

    public OpenProfileDimensions(
        decimal heightMm,
        decimal widthMm,
        decimal? webThicknessMm,
        decimal flangeThicknessMm,
        decimal taperDeg,
        decimal clearSpanMm)
    {
        TubeProfileDimensions.ValidatePositive(heightMm, nameof(heightMm));
        TubeProfileDimensions.ValidatePositive(widthMm, nameof(widthMm));
        TubeProfileDimensions.ValidatePositive(flangeThicknessMm, nameof(flangeThicknessMm));
        if (webThicknessMm is { } web)
        {
            TubeProfileDimensions.ValidatePositive(web, nameof(webThicknessMm));
        }

        // A taper of exactly 0 degrees is the common, correct answer for a hot-rolled profile, and a
        // negative taper is a draft in the other direction, so neither ValidatePositive nor a sign test
        // is right here. `decimal` cannot represent NaN or infinity, so there is nothing left to guard.

        // A clear span of 0 is geometrically impossible for a section that has an opening at all, so it
        // stays strictly positive.
        TubeProfileDimensions.ValidatePositive(clearSpanMm, nameof(clearSpanMm));

        HeightMm = heightMm;
        WidthMm = widthMm;
        WebThicknessMm = webThicknessMm;
        FlangeThicknessMm = flangeThicknessMm;
        TaperDeg = taperDeg;
        ClearSpanMm = clearSpanMm;
    }
}

/// <summary>Shape family and its dimension kind must agree.</summary>
public static class SectionShapeRules
{
    public static bool Accepts(SectionShape shape, ProfileDimensions dimensions) =>
        shape switch
        {
            SectionShape.RoundPipe => dimensions is PipeProfileDimensions,
            SectionShape.RectangularTube or SectionShape.SigmaProfile => dimensions is TubeProfileDimensions,
            // An open profile is the one pair where the tolerant arm would be a lie: a channel carrying
            // tube dimensions would hand a wall to a market that has none.
            SectionShape.Channel or SectionShape.Angle => dimensions is OpenProfileDimensions,
            SectionShape.IBeam => dimensions is OpenProfileDimensions { WebThicknessMm: not null },
            _ => false,
        };

    /// <summary>
    /// True for section families that have no bore. A consumer that computes a wall, an inner width or a
    /// closed contour identity must consult this and refuse rather than receive a fabricated value.
    /// </summary>
    public static bool IsOpen(SectionShape shape) =>
        shape is SectionShape.Channel or SectionShape.Angle or SectionShape.IBeam;
}

/// <summary>What recognition measured from the solid (distinct from any correction).</summary>
public sealed record MeasuredProfile
{
    public SectionShape Shape { get; }
    public ProfileDimensions Dimensions { get; }

    public MeasuredProfile(SectionShape shape, ProfileDimensions dimensions)
    {
        Dimensions = dimensions ?? throw new ArgumentException("Dimensions are required.", nameof(dimensions));
        if (!SectionShapeRules.Accepts(shape, dimensions))
        {
            throw new ArgumentException(
                $"Dimension kind '{dimensions.GetType().Name}' does not fit section shape '{shape}'.");
        }

        Shape = shape;
    }
}

/// <summary>
/// Optional user/agent correction of descriptive data (PRD §3). A correction never
/// changes the underlying CAD geometry and never bypasses geometric validation.
/// </summary>
public sealed record ProfileCorrection
{
    public SectionShape? Shape { get; }
    public ProfileDimensions? Dimensions { get; }
    public string Reason { get; }

    public ProfileCorrection(SectionShape? shape, ProfileDimensions? dimensions, string reason)
    {
        if (shape is null && dimensions is null)
            throw new ArgumentException("A correction must change the shape, the dimensions, or both.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A correction requires a non-empty reason.", nameof(reason));
        if (shape is not null && dimensions is not null && !SectionShapeRules.Accepts(shape.Value, dimensions))
        {
            throw new ArgumentException(
                $"Dimension kind '{dimensions.GetType().Name}' does not fit section shape '{shape}'.");
        }

        Shape = shape;
        Dimensions = dimensions;
        Reason = reason;
    }
}

/// <summary>
/// Validation state of the descriptive profile data. "Cannot verify" is distinct
/// from "verified contradiction" (PRD §3).
/// </summary>
public enum ProfileValidationStatus
{
    /// <summary>Measured (and possibly corrected) data awaiting verification.</summary>
    Pending,

    /// <summary>Descriptive data verified against the actual solid.</summary>
    Verified,

    /// <summary>Cross-section or wall thickness could not be reliably determined.</summary>
    CannotVerify,

    /// <summary>Data verified against the solid and found contradicting it.</summary>
    VerifiedContradiction,
}

/// <summary>
/// The three distinct concepts together: measured data, optional user correction,
/// and validation status. Only <see cref="ProfileValidationStatus.Verified"/> data
/// may participate in cross-section grouping or nesting.
/// </summary>
public sealed record ProfileData
{
    public MeasuredProfile Measured { get; }
    public ProfileCorrection? Correction { get; }
    public ProfileValidationStatus Status { get; }

    public ProfileData(MeasuredProfile measured, ProfileCorrection? correction, ProfileValidationStatus status)
    {
        Measured = measured ?? throw new ArgumentException("Measured profile is required.", nameof(measured));
        Correction = correction;
        Status = status;
    }

    /// <summary>Correction applied over measurement where present.</summary>
    public MeasuredProfile Effective =>
        Correction is null
            ? Measured
            : new MeasuredProfile(Correction.Shape ?? Measured.Shape, Correction.Dimensions ?? Measured.Dimensions);

    /// <summary>
    /// Applying a correction returns the profile to <see cref="ProfileValidationStatus.Pending"/>:
    /// corrected data must be re-verified (PRD §3, "manual correction does not ... bypass
    /// geometric validation").
    /// </summary>
    public ProfileData ApplyCorrection(ProfileCorrection correction)
    {
        ArgumentNullException.ThrowIfNull(correction);
        return new ProfileData(Measured, correction, ProfileValidationStatus.Pending);
    }

    public ProfileData WithStatus(ProfileValidationStatus status) => new(Measured, Correction, status);

    /// <summary>Yields the effective profile only when the data is verified.</summary>
    public bool TryGetVerified(out MeasuredProfile verified)
    {
        verified = Status == ProfileValidationStatus.Verified ? Effective : null!;
        return Status == ProfileValidationStatus.Verified;
    }
}
