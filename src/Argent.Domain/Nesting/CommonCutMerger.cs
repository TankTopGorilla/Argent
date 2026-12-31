using System.Collections.Immutable;

namespace Argent.Domain;

/// <summary>
/// One placement entering or leaving the merge pass. Input links are null; the output carries the
/// shared-cut link of each boundary on its right-hand placement, whether the placement was rolled
/// about <c>+X</c> (<see cref="RollDegrees"/>) and/or flipped 180° about stock <c>+Z</c>
/// (<see cref="IsReversed"/>), and the resulting profile advance.
/// </summary>
public readonly record struct MergeSlot(
    PartInstanceId InstanceId,
    double StartMm,
    double LengthMm,
    CommonCutPair? CommonCut = null,
    bool IsReversed = false,
    double ProfileAdvanceMm = 0,
    double RollDegrees = 0,
    bool IsTailPiece = false);

/// <summary>
/// Deterministic common-cut pass over one stock's ordered placements. A boundary is merged when
/// facing ends are both <see cref="SquareEndCut"/> (separation drops to one kerf), when both
/// facing ends are parallel <see cref="SimpleEndCut"/> miters, or when both facing ends are
/// complementary measured <see cref="ComplexEndCut"/> copes/saddles verified across the full
/// perimeter by <see cref="EndProfileMath.TryCheckSharedCutMating"/> (optionally flipping or
/// rolling the right-hand part within legal orientations). No search is rerun; recovered space is
/// left as leftover/remnant.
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

        var orientedEnds = ends.ToDictionary(
            kvp => kvp.Key,
            kvp => (
                kvp.Value.Left,
                kvp.Value.Right,
                kvp.Value.LeftProfile,
                kvp.Value.RightProfile,
                AllowedOrientations: (IReadOnlyList<PartAxialOrientation>)(kvp.Value.AllowFlip
                    ? new[] { new PartAxialOrientation(false, 0), new PartAxialOrientation(true, 0) }
                    : new[] { new PartAxialOrientation(false, 0) })));

        return Merge(ordered, orientedEnds, kerfMm, startGapMm);
    }

    /// <summary>
    /// Profile- and orientation-aware common-cut merge pass supporting square/square boundaries and
    /// parallel miter/miter boundaries across any legal <see cref="PartAxialOrientation"/> (180°
    /// axial Z-flip and/or axial roll about <c>+X</c>). Preserves incoming orientations already
    /// chosen upstream (e.g. by <see cref="BarSequencer"/>) when testing boundaries.
    /// </summary>
    public static ImmutableArray<MergeSlot> Merge(
        IReadOnlyList<MergeSlot> ordered,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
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

            if (!ends.TryGetValue(result[i - 1].InstanceId, out var prevInfo)
                || !ends.TryGetValue(result[i].InstanceId, out var currInfo))
            {
                if (separation < kerfMm - LengthMath.EpsilonMm)
                {
                    throw new ArgumentException(
                        $"slot '{result[i].InstanceId}' enters the merge {separation} mm after its neighbour, " +
                        $"below the kerf {kerfMm}",
                        nameof(ordered));
                }

                result[i] = result[i] with { StartMm = originalStarts[i] - shift };
                continue;
            }

            (_, EndCut prevRightCut, _, EndProfile prevRightProfile) = EndProfileMath.TransformEnds(
                prevInfo.Left, prevInfo.Right,
                prevInfo.LeftProfile, prevInfo.RightProfile,
                result[i - 1].IsReversed, result[i - 1].RollDegrees);

            var incomingOrientation = new PartAxialOrientation(result[i].IsReversed, result[i].RollDegrees);
            (EndCut currLeftCut, _, EndProfile currLeftProfile, EndProfile currRightProfile) = EndProfileMath.TransformEnds(
                currInfo.Left, currInfo.Right,
                currInfo.LeftProfile, currInfo.RightProfile,
                incomingOrientation.IsReversed, incomingOrientation.RollDegrees);

            // A non-common-cut profile interlock ("tuck") legitimately enters below one kerf, even
            // negative: the floor is the true two-cut clearance reqAdv + kerf, never less.
            double incomingAdvance = SafeRequiredAdvance(prevRightProfile, currLeftProfile) ?? 0;
            double separationFloor = Math.Min(kerfMm, incomingAdvance + kerfMm);
            if (separation < separationFloor - LengthMath.EpsilonMm)
            {
                throw new ArgumentException(
                    $"slot '{result[i].InstanceId}' enters the merge {separation} mm after its neighbour, " +
                    $"below the kerf {kerfMm} plus its end-profile advance {incomingAdvance}",
                    nameof(ordered));
            }

            // 1. Square/square in current orientation: exact kerf-only merge.
            if (prevRightCut is SquareEndCut && currLeftCut is SquareEndCut)
            {
                shift += separation - kerfMm;
                result[i] = result[i] with
                {
                    StartMm = originalStarts[i] - shift,
                    CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                    IsReversed = incomingOrientation.IsReversed,
                    RollDegrees = incomingOrientation.NormalizedRollDegrees,
                    ProfileAdvanceMm = 0,
                };
                continue;
            }

            double preMergeRightBound = originalStarts[i] + result[i].LengthMm
                                        + EndProfileMath.RightStockOvershoot(currRightProfile);

            // 2. Try incoming orientation first for parallel miter/miter or complementary cope/cope mating.
            MiterMatingResult incomingMating = EndProfileMath.TryCheckSharedCutMating(
                prevRightCut, prevRightProfile, currLeftCut, currLeftProfile, kerfMm);
            if (TryAcceptSharedCutMerge(
                    incomingMating,
                    originalStarts[i],
                    separation,
                    shift,
                    minAllowedStart,
                    currLeftProfile,
                    out double incomingShift,
                    out double incomingStart))
            {
                double mergedRightBound = incomingStart + result[i].LengthMm
                                          + EndProfileMath.RightStockOvershoot(currRightProfile);
                if (mergedRightBound <= preMergeRightBound + LengthMath.EpsilonMm)
                {
                    shift = incomingShift;
                    result[i] = result[i] with
                    {
                        StartMm = incomingStart,
                        CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                        IsReversed = incomingOrientation.IsReversed,
                        RollDegrees = incomingOrientation.NormalizedRollDegrees,
                        ProfileAdvanceMm = incomingMating.ProfileAdvanceMm,
                    };
                    continue;
                }
            }

            // 3. Only if incoming wasn't already non-default and couldn't mate, search legal orientations
            // on the right-hand part (preserves standalone CommonCutMerger.Merge behaviour).
            bool mergedViaSearch = false;
            if (currInfo.AllowedOrientations is { Count: > 0 } allowed
                && !incomingOrientation.IsReversed
                && incomingOrientation.NormalizedRollDegrees == 0
                && (prevRightCut is SimpleEndCut or ComplexEndCut)
                && !prevRightProfile.IsConstant)
            {
                double origRightBound = originalStarts[i] + result[i].LengthMm
                                        + EndProfileMath.RightStockOvershoot(currInfo.RightProfile);

                // Re-orienting this part changes its RIGHT end too: the next boundary entered the
                // merge with a separation sized for the incoming orientation (possibly a tuck), so a
                // candidate may never demand more advance there than the incoming orientation did.
                EndProfile? nextLeftProfile = null;
                double incomingNextAdvance = 0;
                if (i + 1 < result.Length
                    && ends.TryGetValue(result[i + 1].InstanceId, out var nextInfo))
                {
                    (_, _, nextLeftProfile, _) = EndProfileMath.TransformEnds(
                        nextInfo.Left, nextInfo.Right,
                        nextInfo.LeftProfile, nextInfo.RightProfile,
                        result[i + 1].IsReversed, result[i + 1].RollDegrees);
                    incomingNextAdvance = SafeRequiredAdvance(currRightProfile, nextLeftProfile) ?? double.PositiveInfinity;
                }

                bool hasBest = false;
                PartAxialOrientation bestCandidate = default;
                MiterMatingResult bestMating = default;
                double bestShift = shift;
                double bestStart = 0;
                int bestPenalty = int.MaxValue;

                foreach (PartAxialOrientation candidate in allowed)
                {
                    if (!candidate.IsReversed && candidate.NormalizedRollDegrees == 0)
                        continue;

                    int penalty = candidate.EffortPenalty;
                    if (hasBest && penalty > bestPenalty)
                        continue;

                    EndCut rawFacingCut = candidate.IsReversed ? currInfo.Right : currInfo.Left;
                    EndProfile rawFacingProfile = candidate.IsReversed ? currInfo.RightProfile : currInfo.LeftProfile;
                    if (rawFacingCut.Kind != prevRightCut.Kind || rawFacingProfile.IsConstant)
                        continue;

                    (EndCut candLeftCut, _, EndProfile candLeftProfile, EndProfile candRightProfile) =
                        EndProfileMath.TransformEnds(
                            currInfo.Left, currInfo.Right,
                            currInfo.LeftProfile, currInfo.RightProfile,
                            candidate.IsReversed, candidate.RollDegrees);

                    MiterMatingResult mating = EndProfileMath.TryCheckSharedCutMating(
                        prevRightCut, prevRightProfile, candLeftCut, candLeftProfile, kerfMm);

                    if (!TryAcceptSharedCutMerge(
                            mating,
                            originalStarts[i],
                            separation,
                            shift,
                            minAllowedStart,
                            candLeftProfile,
                            out double candShift,
                            out double candStart))
                    {
                        continue;
                    }

                    double candRightBound = candStart + result[i].LengthMm
                                            + EndProfileMath.RightStockOvershoot(candRightProfile);
                    if (candRightBound > origRightBound + LengthMath.EpsilonMm)
                        continue;

                    if (nextLeftProfile is not null
                        && !((SafeRequiredAdvance(candRightProfile, nextLeftProfile) ?? double.PositiveInfinity)
                             <= incomingNextAdvance + LengthMath.EpsilonMm))
                    {
                        continue;
                    }

                    if (!hasBest
                        || penalty < bestPenalty
                        || (penalty == bestPenalty && mating.FlatnessErrorMm < bestMating.FlatnessErrorMm - 1e-6))
                    {
                        hasBest = true;
                        bestCandidate = candidate;
                        bestMating = mating;
                        bestShift = candShift;
                        bestStart = candStart;
                        bestPenalty = penalty;
                    }
                }

                if (hasBest)
                {
                    shift = bestShift;
                    result[i] = result[i] with
                    {
                        StartMm = bestStart,
                        CommonCut = new CommonCutPair(result[i - 1].InstanceId, PartEnd.Left, PartEnd.Right),
                        IsReversed = bestCandidate.IsReversed,
                        RollDegrees = bestCandidate.NormalizedRollDegrees,
                        ProfileAdvanceMm = bestMating.ProfileAdvanceMm,
                    };
                    mergedViaSearch = true;
                }
            }

            if (!mergedViaSearch)
            {
                // Two separate cuts. The separation is preserved, so a tucked boundary keeps its
                // exact reqAdv + clearance; record the (non-positive) profile advance it relies on.
                result[i] = result[i] with
                {
                    StartMm = originalStarts[i] - shift,
                    CommonCut = null,
                    ProfileAdvanceMm = incomingAdvance < -LengthMath.EpsilonMm ? incomingAdvance : 0,
                };
            }
        }

        return result.ToImmutableArray();
    }

    /// <summary>RequiredProfileAdvance, or null when the profiles are sampled on different θ bases.</summary>
    private static double? SafeRequiredAdvance(EndProfile leftNeighbourRight, EndProfile nextLeft)
    {
        try
        {
            return EndProfileMath.RequiredProfileAdvance(leftNeighbourRight, nextLeft);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool TryAcceptSharedCutMerge(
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
