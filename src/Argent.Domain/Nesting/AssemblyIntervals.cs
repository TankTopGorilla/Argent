namespace Argent.Domain;

/// <summary>
/// The single float-comparison convention of the placement kernel. TubesT compares every
/// length with an absolute epsilon of 1e-6 (ALGORITHM.md §3.5, observed pseudocode); Argent
/// keeps that number so boundary behaviour is reproducible against the extraction.
/// </summary>
public static class LengthMath
{
    /// <summary>Absolute comparison epsilon in millimetres (TubesT parity).</summary>
    public const double EpsilonMm = 1e-6;

    public static bool LessEquals(double value, double limit) => value <= limit + EpsilonMm;

    public static bool GreaterEquals(double value, double limit) => value + EpsilonMm >= limit;

    public static bool AlmostEquals(double a, double b) => Math.Abs(a - b) <= EpsilonMm;
}

/// <summary>One occupied axial slot on a stock bar, in stock coordinates (mm).</summary>
public readonly record struct PlacedSlot(double StartMm, double LengthMm)
{
    public double EndMm => StartMm + LengthMm;
}

/// <summary>
/// A free span between two neighbours (or a stock end). <see cref="HasLeftNeighbour"/> and
/// <see cref="HasRightNeighbour"/> say how many inter-part gaps an insertion must pay for:
/// one per real neighbour, none at an open stock end. This is the whole remnant rule —
/// N parts in a tube consume sum(lengths) + (N-1) * gap.
/// </summary>
public readonly record struct FreeGap(
    double LowerEdgeMm,
    double UpperEdgeMm,
    bool HasLeftNeighbour,
    bool HasRightNeighbour)
{
    public double SpanMm => UpperEdgeMm - LowerEdgeMm;
}

/// <summary>Which free gap a fit search prefers inside one tube.</summary>
public enum FitMode
{
    /// <summary>The earliest usable gap in X order (first-fit).</summary>
    FirstFit,

    /// <summary>The gap with the least residual space after insertion (best-fit).</summary>
    BestFit,
}

/// <summary>
/// Mutable placement state of one stock bar: an ordered slot list plus the exact fit test
/// from the TubesT kernel (whole-fit with eps 1e-6, remnant-interval search). One instance
/// per stock. Not thread-safe; the nester owns it.
/// </summary>
public sealed class TubePlan
{
    private readonly List<PlacedSlot> slots = new();

    public TubePlan(double usableStartMm, double usableEndMm, double interPartGapMm, double kerfMm = 0)
    {
        if (!double.IsFinite(usableStartMm) || usableStartMm < 0)
            throw new ArgumentException("Usable start must be finite and non-negative.", nameof(usableStartMm));
        if (!double.IsFinite(usableEndMm) || usableEndMm <= usableStartMm)
            throw new ArgumentException("Usable end must be finite and greater than the start.", nameof(usableEndMm));
        if (!double.IsFinite(interPartGapMm) || interPartGapMm < 0)
            throw new ArgumentException("Inter-part gap must be finite and non-negative.", nameof(interPartGapMm));
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        UsableStartMm = usableStartMm;
        UsableEndMm = usableEndMm;
        InterPartGapMm = interPartGapMm;
        KerfMm = kerfMm;
    }

    public double UsableStartMm { get; }

    public double UsableEndMm { get; }

    /// <summary>Length of the usable window (end − start); this is a LENGTH, not a station.</summary>
    public double UsableLengthMm => UsableEndMm - UsableStartMm;

    public double InterPartGapMm { get; }

    public double KerfMm { get; }

    /// <summary>Separation paid at every boundary between two separately-cut parts.</summary>
    public double SeparationMm => InterPartGapMm + KerfMm;

    public IReadOnlyList<PlacedSlot> Slots => slots;

    /// <summary>Gaps in ascending X order, including the open ends.</summary>
    public IReadOnlyList<FreeGap> FreeGaps()
    {
        var gaps = new List<FreeGap>(slots.Count + 1);
        double lower = UsableStartMm;
        bool hasLeft = false;

        foreach (PlacedSlot slot in slots)
        {
            gaps.Add(new FreeGap(lower, slot.StartMm, hasLeft, HasRightNeighbour: true));
            lower = slot.EndMm;
            hasLeft = true;
        }

        gaps.Add(new FreeGap(lower, UsableEndMm, hasLeft, HasRightNeighbour: false));
        return gaps;
    }

    /// <summary>
    /// Finds a legal start station for a part of the given length, or returns false.
    /// A candidate start is legal when it clears the left neighbour by the gap and the
    /// resulting end (plus the right gap, when a neighbour follows) still fits the span.
    /// </summary>
    public bool TryFindStart(double partLengthMm, FitMode mode, out double startMm, out double residualMm)
    {
        if (!double.IsFinite(partLengthMm) || partLengthMm <= 0)
            throw new ArgumentException("Part length must be finite and positive.", nameof(partLengthMm));

        startMm = 0;
        residualMm = double.PositiveInfinity;
        bool found = false;

        foreach (FreeGap gap in FreeGaps())
        {
            double candidateStart = gap.LowerEdgeMm + (gap.HasLeftNeighbour ? SeparationMm : 0);
            double consumedEnd = candidateStart + partLengthMm + (gap.HasRightNeighbour ? SeparationMm : 0);
            if (!LengthMath.LessEquals(consumedEnd, gap.UpperEdgeMm))
                continue;

            double residual = gap.UpperEdgeMm - consumedEnd;
            switch (mode)
            {
                case FitMode.FirstFit:
                    startMm = candidateStart;
                    residualMm = residual;
                    return true;

                case FitMode.BestFit:
                    if (!found || residual < residualMm - LengthMath.EpsilonMm)
                    {
                        startMm = candidateStart;
                        residualMm = residual;
                        found = true;
                    }
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown fit mode.");
            }
        }

        return found;
    }

    /// <summary>Records a placement. Throws when the slot would break the plan invariants.</summary>
    public void Add(double startMm, double partLengthMm)
    {
        if (!double.IsFinite(startMm) || startMm < 0)
            throw new ArgumentException("Slot start must be finite and non-negative.", nameof(startMm));
        if (!double.IsFinite(partLengthMm) || partLengthMm <= 0)
            throw new ArgumentException("Slot length must be finite and positive.", nameof(partLengthMm));

        var slot = new PlacedSlot(startMm, partLengthMm);
        int index = slots.FindIndex(s => s.StartMm > startMm);
        if (index < 0) index = slots.Count;

        slots.Insert(index, slot);
        if (!IsValid())
        {
            slots.RemoveAt(index);
            throw new InvalidOperationException(
                $"slot [{startMm}, {startMm + partLengthMm}] overlaps an existing slot or leaves the usable span");
        }
    }

    /// <summary>Unusable span: open span minus parts minus the gaps between them.</summary>
    public double WasteMm
    {
        get
        {
            if (slots.Count == 0) return UsableLengthMm;
            double used = slots.Sum(s => s.LengthMm) + SeparationMm * (slots.Count - 1);
            return Math.Max(0, UsableLengthMm - used);
        }
    }

    private bool IsValid()
    {
        double previousEnd = double.NegativeInfinity;
        foreach (PlacedSlot slot in slots)
        {
            if (slot.StartMm < UsableStartMm - LengthMath.EpsilonMm) return false;
            if (!LengthMath.LessEquals(slot.EndMm, UsableEndMm)) return false;
            if (previousEnd > double.NegativeInfinity && !LengthMath.GreaterEquals(slot.StartMm, previousEnd + SeparationMm))
                return false;
            previousEnd = slot.EndMm;
        }

        return true;
    }
}
