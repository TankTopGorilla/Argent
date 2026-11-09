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

    public Placement(
        PartInstanceId instanceId,
        RigidTransform3D transform,
        CommonCutPair? commonCut = null,
        double startXMm = 0)
    {
        InstanceId = instanceId ?? throw new ArgumentException("Instance id is required.", nameof(instanceId));
        Transform = transform ?? throw new ArgumentException("Transform is required.", nameof(transform));
        if (!double.IsFinite(startXMm) || startXMm < 0)
            throw new ArgumentException("Placement start must be finite and non-negative.", nameof(startXMm));
        if (commonCut is not null && commonCut.PartnerId == instanceId)
            throw new ArgumentException("A placement cannot be its own common-cut partner.");

        StartXMm = startXMm;
        CommonCut = commonCut;
    }
}

/// <summary>One stock result: a zero-padded-index bar with its placements.</summary>
public sealed record StockResult
{
    /// <summary>1-based stock index (exported zero-padded as 001+, PRD §5).</summary>
    public int Index { get; }

    public ImmutableArray<Placement> Placements { get; }

    public StockResult(int index, IEnumerable<Placement> placements)
    {
        if (index < 1)
            throw new ArgumentException("Stock index must be 1-based.", nameof(index));
        ArgumentNullException.ThrowIfNull(placements);

        ImmutableArray<Placement> collected = placements.ToImmutableArray();
        if (collected.IsDefaultOrEmpty)
            throw new ArgumentException("A stock result needs at least one placement.", nameof(placements));
        if (collected.Select(p => p.InstanceId).Distinct().Count() != collected.Length)
            throw new ArgumentException("A stock result cannot place the same instance twice.");

        Index = index;
        Placements = collected;
    }
}

/// <summary>
/// Nesting result of one job: every part instance is placed exactly once across
/// the stocks or explicitly listed as unplaced (architecture §4).
/// </summary>
public sealed record NestResult
{
    public JobId Job { get; }
    public ImmutableArray<StockResult> Stocks { get; }
    public ImmutableArray<PartInstanceId> UnplacedInstanceIds { get; }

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
    }
}
