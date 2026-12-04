using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// Explicit 3D rigid transform data: row-major rotation matrix plus translation
/// (millimeters). Pure data — applying transforms to solids and numerically
/// validating rigidity belong to TPNA_V2.Geometry (architecture §2), whose
/// tolerances are deferred product decisions (PRD §7).
/// </summary>
public sealed record RigidTransform3D
{
    public double M11 { get; }
    public double M12 { get; }
    public double M13 { get; }
    public double M21 { get; }
    public double M22 { get; }
    public double M23 { get; }
    public double M31 { get; }
    public double M32 { get; }
    public double M33 { get; }
    public double TxMm { get; }
    public double TyMm { get; }
    public double TzMm { get; }

    public static RigidTransform3D Identity { get; } = new(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0);

    public RigidTransform3D(
        double m11, double m12, double m13,
        double m21, double m22, double m23,
        double m31, double m32, double m33,
        double txMm, double tyMm, double tzMm)
    {
        double[] values =
        {
            m11, m12, m13, m21, m22, m23, m31, m32, m33, txMm, tyMm, tzMm,
        };
        if (values.Any(v => !double.IsFinite(v)))
            throw new ArgumentException("Transform components must be finite.");

        M11 = m11; M12 = m12; M13 = m13;
        M21 = m21; M22 = m22; M23 = m23;
        M31 = m31; M32 = m32; M33 = m33;
        TxMm = txMm; TyMm = tyMm; TzMm = tzMm;
    }

    /// <summary>Applies p' = R·p + t.</summary>
    public (double X, double Y, double Z) ApplyTo(double x, double y, double z) =>
        (
            M11 * x + M12 * y + M13 * z + TxMm,
            M21 * x + M22 * y + M23 * z + TyMm,
            M31 * x + M32 * y + M33 * z + TzMm);
}

/// <summary>
/// Pairing decision for a common cut (architecture §3, "Placements (… pairing
/// decision)"). Data only: whether the cut ends actually mate is decided and
/// validated by TPNA_V2.Geometry — equal angle values alone never prove a valid
/// mating cut (PRD §4).
///
/// <para>One shared-cut link, recorded once per boundary on the RIGHT-hand placement:
/// <see cref="ThisEnd"/> is that placement's Left end and <see cref="PartnerEnd"/> is the
/// partner's Right end. A part in the middle of a run shares two cuts and therefore carries
/// only the link for its own left boundary; the next part carries the other.</para>
/// </summary>
public sealed record CommonCutPair
{
    public PartInstanceId PartnerId { get; }
    public PartEnd ThisEnd { get; }
    public PartEnd PartnerEnd { get; }

    public CommonCutPair(PartInstanceId partnerId, PartEnd thisEnd, PartEnd partnerEnd)
    {
        PartnerId = partnerId ?? throw new ArgumentException("Partner id is required.", nameof(partnerId));
        ThisEnd = thisEnd;
        PartnerEnd = partnerEnd;
    }
}

/// <summary>
/// One placed instance: stable instance id plus its explicit 3D transform.
/// </summary>
public sealed record Placement
{
    public PartInstanceId InstanceId { get; }
    public RigidTransform3D Transform { get; }
    public CommonCutPair? CommonCut { get; }

    /// <summary>
    /// Leftmost occupied station in stock coordinates (mm). This is the authoritative
    /// position for the plan; <see cref="Transform"/> carries the nominal CAD placement.
    /// </summary>
    public double StartXMm { get; }

    /// <summary>
    /// True when the part is rotated 180° about stock +Z so its Right end faces left and its Left
    /// end faces right (for example, to mate a miter-to-miter shared cut).
    /// </summary>
    public bool IsReversed { get; }

    /// <summary>
    /// Right-handed axial roll angle (degrees) applied about the part axis before optional Z-flip
    /// (for example, 90°/180°/270° on square tubes or cyclic alignment on round pipes).
    /// </summary>
    public double RollDegrees { get; }

    /// <summary>
    /// True when this placement was nested flush against the raw stock end (<c>EndX == StockLengthMm</c>)
    /// via clamp tail recovery so the right clamp deadzone becomes part of its clean body (no rear cut).
    /// </summary>
    public bool IsTailPiece { get; }

    public Placement(
        PartInstanceId instanceId,
        RigidTransform3D transform,
        CommonCutPair? commonCut = null,
        double startXMm = 0,
        bool isReversed = false,
        double rollDegrees = 0,
        bool isTailPiece = false)
    {
        InstanceId = instanceId ?? throw new ArgumentException("Instance id is required.", nameof(instanceId));
        Transform = transform ?? throw new ArgumentException("Transform is required.", nameof(transform));
        if (!double.IsFinite(startXMm) || startXMm < 0)
            throw new ArgumentException("Placement start must be finite and non-negative.", nameof(startXMm));
        if (!double.IsFinite(rollDegrees))
            throw new ArgumentException("Placement roll angle must be finite.", nameof(rollDegrees));
        if (commonCut is not null && commonCut.PartnerId == instanceId)
            throw new ArgumentException("A placement cannot be its own common-cut partner.");

        StartXMm = startXMm;
        CommonCut = commonCut;
        IsReversed = isReversed;
        RollDegrees = Math.Abs(rollDegrees) <= 1e-9 ? 0.0 : rollDegrees;
        IsTailPiece = isTailPiece;
    }
}

/// <summary>One stock result: a zero-padded-index bar with its placements.</summary>
public sealed record StockResult
{
    /// <summary>1-based stock index (exported zero-padded as 001+, PRD §5).</summary>
    public int Index { get; }

    public ImmutableArray<Placement> Placements { get; }

    /// <summary>
    /// Length of the bar this stock was cut from (mm). <c>0</c> means the result does not record
    /// it — a hand-built stock in a test, never a plan the nester produced.
    /// </summary>
    public double StockLengthMm { get; }

    /// <summary>Usable span minus the used span: what is left of the bar (mm).</summary>
    public double LeftoverMm { get; }

    /// <summary>
    /// The reusable part of <see cref="LeftoverMm"/>: the leftover itself when it reaches the job's
    /// remnant threshold, otherwise 0 (Gap 3).
    /// </summary>
    public double RemnantMm { get; }

    /// <summary>
    /// The part of <see cref="LeftoverMm"/> that is too short to reuse: leftover below the remnant
    /// threshold. <c>RemnantMm + WasteMm == LeftoverMm</c> for every stock the nester produced.
    /// </summary>
    public double WasteMm { get; }

    /// <summary>
    /// Start X coordinate (mm) of the isolated intermediate gap before a clamp tail piece, when present;
    /// <c>0</c> for classic bars or flush tail pieces with no intermediate gap.
    /// </summary>
    public double IntermediateGapStartMm { get; }

    /// <summary>
    /// Length (mm) of the isolated intermediate gap sitting immediately before a clamp tail piece
    /// (classified as reusable remnant when &gt;= <see cref="JobSettings.RemnantThresholdMm"/>, otherwise
    /// isolated scrap). <c>0</c> when no intermediate gap exists.
    /// </summary>
    public double IntermediateGapMm { get; }

    /// <summary>
    /// Right clamp deadzone length (mm) reclaimed into a tail piece on this bar; <c>0</c> on classic bars.
    /// </summary>
    public double RecoveredClampMm { get; }

    /// <summary>True when this stock bar carries a clamp-tail-recovered part flush at its right end.</summary>
    public bool HasTailPiece => Placements.Any(p => p.IsTailPiece);

    public StockResult(
        int index,
        IEnumerable<Placement> placements,
        double stockLengthMm = 0,
        double leftoverMm = 0,
        double remnantMm = 0,
        double wasteMm = 0,
        double intermediateGapStartMm = 0,
        double intermediateGapMm = 0,
        double recoveredClampMm = 0)
    {
        if (index < 1)
            throw new ArgumentException("Stock index must be 1-based.", nameof(index));
        ArgumentNullException.ThrowIfNull(placements);

        ImmutableArray<Placement> collected = placements.ToImmutableArray();
        if (collected.IsDefaultOrEmpty)
            throw new ArgumentException("A stock result needs at least one placement.", nameof(placements));
        if (collected.Select(p => p.InstanceId).Distinct().Count() != collected.Length)
            throw new ArgumentException("A stock result cannot place the same instance twice.");
        if (!double.IsFinite(stockLengthMm) || stockLengthMm < 0)
            throw new ArgumentException("Stock length must be finite and non-negative.", nameof(stockLengthMm));
        if (!double.IsFinite(leftoverMm) || leftoverMm < 0
            || !double.IsFinite(remnantMm) || remnantMm < 0
            || !double.IsFinite(wasteMm) || wasteMm < 0)
            throw new ArgumentException("Leftover, remnant and waste must be finite and non-negative.");
        if (!double.IsFinite(intermediateGapStartMm) || intermediateGapStartMm < 0
            || !double.IsFinite(intermediateGapMm) || intermediateGapMm < 0
            || !double.IsFinite(recoveredClampMm) || recoveredClampMm < 0)
            throw new ArgumentException("Intermediate gap and recovered clamp must be finite and non-negative.");
        if (Math.Abs(leftoverMm - (remnantMm + wasteMm)) > LengthMath.EpsilonMm)
        {
            throw new ArgumentException(
                $"Remnant and waste must add up to the leftover (got {remnantMm} + {wasteMm} != {leftoverMm}).");
        }

        Index = index;
        Placements = collected;
        StockLengthMm = stockLengthMm;
        LeftoverMm = leftoverMm;
        RemnantMm = remnantMm;
        WasteMm = wasteMm;
        IntermediateGapStartMm = intermediateGapStartMm;
        IntermediateGapMm = intermediateGapMm;
        RecoveredClampMm = recoveredClampMm;
    }
}

/// <summary>Bars of one length a plan consumed: the answer to "how many 6 m bars does this job take".</summary>
public sealed record StockConsumption(double LengthMm, int Count);

/// <summary>
/// Nesting result of one job: every part instance is placed exactly once across
/// the stocks or explicitly listed as unplaced (architecture §4).
/// </summary>
public sealed record NestResult
{
    public JobId Job { get; }
    public ImmutableArray<StockResult> Stocks { get; }
    public ImmutableArray<PartInstanceId> UnplacedInstanceIds { get; }

    /// <summary>
    /// Bars consumed per length, ascending. Derived from <see cref="Stocks"/> — one stock row is
    /// one consumed bar — so it cannot disagree with the plan or double count. Empty for a
    /// hand-built result whose stocks do not record their bar length.
    /// </summary>
    public ImmutableArray<StockConsumption> ConsumedByLength { get; }

    public NestResult(
        JobId job,
        IEnumerable<StockResult> stocks,
        IEnumerable<PartInstanceId>? unplacedInstanceIds = null)
    {
        Job = job ?? throw new ArgumentException("Job id is required.", nameof(job));
        ArgumentNullException.ThrowIfNull(stocks);

        ImmutableArray<StockResult> collectedStocks = stocks.ToImmutableArray();
        ImmutableArray<PartInstanceId> collectedUnplaced =
            (unplacedInstanceIds ?? Enumerable.Empty<PartInstanceId>()).ToImmutableArray();

        if (collectedStocks.Select(s => s.Index).Distinct().Count() != collectedStocks.Length)
            throw new ArgumentException("Stock indices must be unique.");

        PartInstanceId[] placed = collectedStocks.SelectMany(s => s.Placements).Select(p => p.InstanceId).ToArray();
        if (placed.Distinct().Count() != placed.Length)
            throw new ArgumentException("An instance can be placed at most once across all stocks.");
        if (placed.Intersect(collectedUnplaced).Any())
            throw new ArgumentException("An instance cannot be both placed and unplaced.");
        if (collectedUnplaced.Distinct().Count() != collectedUnplaced.Length)
            throw new ArgumentException("Unplaced instance ids must be unique.");

        Job = job;
        Stocks = collectedStocks;
        UnplacedInstanceIds = collectedUnplaced;
        ConsumedByLength = collectedStocks
            .Where(s => s.StockLengthMm > 0)
            .GroupBy(s => s.StockLengthMm)
            .OrderBy(g => g.Key)
            .Select(g => new StockConsumption(g.Key, g.Count()))
            .ToImmutableArray();
    }
}
