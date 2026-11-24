using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// One placement entering or leaving the merge pass. Input links are null; the output carries the
/// shared-cut link of each boundary on its right-hand placement, plus whether the placement was
/// flipped 180° about stock +Z to mate a miter-to-miter shared cut and the resulting profile advance.
/// </summary>
public readonly record struct MergeSlot(
    PartInstanceId InstanceId,
    double StartMm,
    double LengthMm,
    CommonCutPair? CommonCut = null,
    bool IsReversed = false,
    double ProfileAdvanceMm = 0);

/// <summary>
/// Deterministic common-cut pass over one stock's ordered placements. A boundary is merged when
/// facing ends are both <see cref="SquareEndCut"/> (separation drops to one kerf) or when both
/// facing ends are parallel <see cref="SimpleEndCut"/> miters verified across the full perimeter
/// by <see cref="EndProfileMath.TryCheckMiterMating"/> (optionally flipping the right-hand part
/// 180° about +Z when <c>AllowFlip</c> permits). No search is rerun; recovered space is left as
/// leftover/remnant.
/// </summary>
public static class CommonCutMerger
{
    public static ImmutableArray<MergeSlot> Merge(
        IReadOnlyList<MergeSlot> ordered,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right)> ends,
        double kerfMm)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(ends);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));

        var result = ordered.ToArray();

        // Measure every separation on the ORIGINAL stations. result[i-1] is already shifted by
        // the previous merges, so measuring against it would add the accumulated shift into the
        // next boundary and double-count it (a run of three merged parts went negative).
        double[] originalStarts = result.Select(s => s.StartMm).ToArray();
        double shift = 0;

        for (int i = 1; i < result.Length; i++)
        {
            double separation = originalStarts[i] - (originalStarts[i - 1] + result[i - 1].LengthMm);
            if (separation < kerfMm - LengthMath.EpsilonMm)
            {
                throw new ArgumentException(
                    $"slot '{result[i].InstanceId}' enters the merge {separation} mm after its neighbour, " +
                    $"below the kerf {kerfMm}",
                    nameof(ordered));
            }

            bool compatible =
                ends.TryGetValue(result[i - 1].InstanceId, out var previousEnds) &&
                ends.TryGetValue(result[i].InstanceId, out var currentEnds) &&
                previousEnds.Right is SquareEndCut &&
                currentEnds.Left is SquareEndCut;

            if (compatible)
            {
                shift += separation - kerfMm;
                result[i] = result[i] with
                {
                    StartMm = originalStarts[i] - shift,
                    CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                };
            }
            else
            {
                result[i] = result[i] with { StartMm = result[i].StartMm - shift };
            }
        }

        return result.ToImmutableArray();
    }

    /// <summary>
    /// Profile-aware common-cut merge pass supporting square/square boundaries and parallel
    /// miter/miter boundaries (including 180° axial flip of the right-hand part when allowed by
    /// the section family).
    /// </summary>
    public static ImmutableArray<MergeSlot> Merge(
        IReadOnlyList<MergeSlot> ordered,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, bool AllowFlip)> ends,
        double kerfMm,
        double startGapMm = 0)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(ends);
        if (!double.IsFinite(kerfMm) || kerfMm < 0)
            throw new ArgumentException("Kerf must be finite and non-negative.", nameof(kerfMm));
        if (!double.IsFinite(startGapMm) || startGapMm < 0)
            throw new ArgumentException("Start gap must be finite and non-negative.", nameof(startGapMm));

        var result = ordered.ToArray();
        if (result.Length <= 1)
            return result.ToImmutableArray();

        double[] originalStarts = result.Select(s => s.StartMm).ToArray();
        double minAllowedStart = Math.Max(0, startGapMm);
        double shift = 0;

        for (int i = 1; i < result.Length; i++)
        {
            double separation = originalStarts[i] - (originalStarts[i - 1] + result[i - 1].LengthMm);
            if (separation < kerfMm - LengthMath.EpsilonMm)
            {
                throw new ArgumentException(
                    $"slot '{result[i].InstanceId}' enters the merge {separation} mm after its neighbour, " +
                    $"below the kerf {kerfMm}",
                    nameof(ordered));
            }

            if (!ends.TryGetValue(result[i - 1].InstanceId, out var prevInfo)
                || !ends.TryGetValue(result[i].InstanceId, out var currInfo))
            {
                result[i] = result[i] with { StartMm = originalStarts[i] - shift };
                continue;
            }

            EndCut prevRightCut = result[i - 1].IsReversed ? prevInfo.Left : prevInfo.Right;
            EndProfile prevRightProfile = result[i - 1].IsReversed
                ? EndProfileMath.ReverseAxial(prevInfo.LeftProfile)
                : prevInfo.RightProfile;

            // 1. Square/square: exact legacy behaviour (separation drops to one kerf).
            if (prevRightCut is SquareEndCut && currInfo.Left is SquareEndCut)
            {
                shift += separation - kerfMm;
                result[i] = result[i] with
                {
                    StartMm = originalStarts[i] - shift,
                    CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                    IsReversed = false,
                    ProfileAdvanceMm = 0,
                };
                continue;
            }

            // 2. Parallel miter/miter with current part unflipped.
            MiterMatingResult unflipped = EndProfileMath.TryCheckMiterMating(
                prevRightCut, prevRightProfile, currInfo.Left, currInfo.LeftProfile, kerfMm);
            if (TryAcceptMiterMerge(
                    unflipped,
                    originalStarts[i],
                    separation,
                    shift,
                    minAllowedStart,
                    currInfo.LeftProfile,
                    out double unflippedShift,
                    out double unflippedStart))
            {
                shift = unflippedShift;
                result[i] = result[i] with
                {
                    StartMm = unflippedStart,
                    CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                    IsReversed = false,
                    ProfileAdvanceMm = unflipped.ProfileAdvanceMm,
                };
                continue;
            }

            // 3. Parallel miter/miter with current part flipped 180° about stock +Z (when section allows).
            if (currInfo.AllowFlip)
            {
                EndProfile flippedLeftProfile = EndProfileMath.ReverseAxial(currInfo.RightProfile);
                MiterMatingResult flipped = EndProfileMath.TryCheckMiterMating(
                    prevRightCut, prevRightProfile, currInfo.Right, flippedLeftProfile, kerfMm);

                if (TryAcceptMiterMerge(
                        flipped,
                        originalStarts[i],
                        separation,
                        shift,
                        minAllowedStart,
                        flippedLeftProfile,
                        out double flippedShift,
                        out double flippedStart))
                {
                    EndProfile flippedRightProfile = EndProfileMath.ReverseAxial(currInfo.LeftProfile);
                    double origRightBound = originalStarts[i] + result[i].LengthMm
                                            + EndProfileMath.RightStockOvershoot(currInfo.RightProfile);
                    double flippedRightBound = flippedStart + result[i].LengthMm
                                               + EndProfileMath.RightStockOvershoot(flippedRightProfile);

                    if (flippedRightBound <= origRightBound + LengthMath.EpsilonMm)
                    {
                        shift = flippedShift;
                        result[i] = result[i] with
                        {
                            StartMm = flippedStart,
                            CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                            IsReversed = true,
                            ProfileAdvanceMm = flipped.ProfileAdvanceMm,
                        };
                        continue;
                    }
                }
            }

            result[i] = result[i] with { StartMm = originalStarts[i] - shift };
        }

        return result.ToImmutableArray();
    }

    private static bool TryAcceptMiterMerge(
        MiterMatingResult mating,
        double originalStartMm,
        double originalSeparationMm,
        double currentShiftMm,
        double minAllowedStartMm,
        EndProfile effectiveLeftProfile,
        out double newShiftMm,
        out double newStartMm)
    {
        newShiftMm = currentShiftMm;
        newStartMm = originalStartMm - currentShiftMm;
        if (!mating.CanMate)
            return false;

        double targetSeparation = mating.ProfileAdvanceMm + mating.AxialKerfMm;
        double delta = originalSeparationMm - targetSeparation;
        if (delta < -LengthMath.EpsilonMm)
            return false;

        double candidateShift = currentShiftMm + delta;
        double candidateStart = originalStartMm - candidateShift;
        if (candidateStart < minAllowedStartMm - LengthMath.EpsilonMm)
            return false;

        double leftMaterial = candidateStart + EndProfileMath.LeftStockClearance(effectiveLeftProfile);
        if (leftMaterial < minAllowedStartMm - LengthMath.EpsilonMm)
            return false;

        newShiftMm = candidateShift;
        newStartMm = candidateStart;
        return true;
    }
}
