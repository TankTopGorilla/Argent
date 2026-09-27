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

/// <summary>Shape family and its dimension kind must agree.</summary>
public static class SectionShapeRules
{
    public static bool Accepts(SectionShape shape, ProfileDimensions dimensions) =>
        shape switch
        {
            SectionShape.RoundPipe => dimensions is PipeProfileDimensions,
            SectionShape.RectangularTube or SectionShape.SigmaProfile => dimensions is TubeProfileDimensions,
            _ => false,
        };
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
