using System.Collections.Immutable;

namespace Argent.Domain;

/// <summary>
/// Pure-domain eligibility and bar-layout helper for <b>Clamp Tail Recovery</b>: nesting an eligible
/// part flush against the raw 90° stock end (<c>EndX == StockLengthMm</c>) so the right clamp deadzone
/// becomes part of the part's clean body instead of scrap.
///
/// <para><b>Physical invariants enforced here (and re-verified independently by <see cref="NestPlanValidator"/>):</b></para>
/// <list type="bullet">
/// <item>At most one tail piece per bar, always last, sitting flush at <c>StartX = StockLengthMm - LengthMm</c>.</item>
/// <item>Effective rear (right) end must be <see cref="SquareEndCut"/> with a constant profile (raw mill end, no rear laser cut).</item>
/// <item>Measured clean raw-stock span inward from that rear end must be <c>&gt;= RightClampDeadzoneMm</c> (unmeasured = ineligible, fail-closed).</item>
/// <item>180° flip (<c>IsReversed = true</c>) is used only when legal for the job's cross-section family (chiral angles never flip).</item>
/// <item>The entire front (left) separating cut must stay inside the laser-accessible window:
/// <c>StartX + max(0, effectiveLeftProfile.Max) &lt;= StockLengthMm - RightClampDeadzoneMm</c>
/// and <c>StartX + LeftStockClearance &gt;= EffectiveStartMm</c>.</item>
/// </list>
/// </summary>
internal static class ClampTailOptimizer
{
    internal readonly record struct PartEndInfo(
        EndCut Left,
        EndCut Right,
        EndProfile LeftProfile,
        EndProfile RightProfile,
        IReadOnlyList<PartAxialOrientation> AllowedOrientations,
        double? LeftCleanSpanMm,
        double? RightCleanSpanMm);

    internal readonly record struct TailCandidate(
        PartAxialOrientation Orientation,
        EndCut EffectiveLeftCut,
        EndProfile EffectiveLeftProfile,
        double StartMm);

    /// <summary>
    /// Returns every legal orientation (ordered by increasing shop-floor effort) in which the part can
    /// legally sit flush at the right end of a bar of length <paramref name="stockLengthMm"/>.
    /// </summary>
    public static List<TailCandidate> FindValidTailOrientations(
        double partLengthMm,
        in PartEndInfo info,
        double stockLengthMm,
        JobSettings settings)
    {
        var results = new List<TailCandidate>();
        if (!settings.ClampTailRecoveryActive)
            return results;
        if (!double.IsFinite(partLengthMm) || partLengthMm <= 0 || !double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
            return results;

        double startMm = stockLengthMm - partLengthMm;
        if (startMm < -LengthMath.EpsilonMm)
            return results;
        if (startMm < 0)
            startMm = 0;

        double rightClampStartMm = settings.RightClampStartFor(stockLengthMm);
        bool sectionAllowsFlip = info.AllowedOrientations.Any(o => o.IsReversed);

        // Try canonical roll=0 orientations first (unflipped, then 180° Z-flip if section-legal).
        // Axial roll does not change square-end cleanliness, only front-end azimuth when mating a shared cut.
        var baseCandidates = new List<PartAxialOrientation>(2)
        {
            new(false, 0),
        };
        if (sectionAllowsFlip)
            baseCandidates.Add(new(true, 0));

        foreach (PartAxialOrientation orient in baseCandidates)
        {
            if (TryValidateOrientation(startMm, partLengthMm, info, orient, rightClampStartMm, settings, out TailCandidate valid))
                results.Add(valid);
        }

        return results;
    }

    /// <summary>
    /// True when the part can legally serve as a tail piece on a bar of <paramref name="stockLengthMm"/>
    /// in at least one section-legal orientation.
    /// </summary>
    public static bool CanFitAsSoloTail(
        double partLengthMm,
        in PartEndInfo info,
        double stockLengthMm,
        JobSettings settings,
        out TailCandidate bestCandidate)
    {
        List<TailCandidate> valid = FindValidTailOrientations(partLengthMm, info, stockLengthMm, settings);
        if (valid.Count > 0)
        {
            bestCandidate = valid[0];
            return true;
        }

        bestCandidate = default;
        return false;
    }

    /// <summary>
    /// Attempts to place <paramref name="tailId"/> flush at the end of <paramref name="stockLengthMm"/>
    /// behind an already-sequenced (possibly empty) list of normal body slots.
    /// </summary>
    public static bool TryAttachTail(
        ImmutableArray<MergeSlot> bodySlots,
        PartInstanceId tailId,
        double tailLengthMm,
        double stockLengthMm,
        JobSettings settings,
        IReadOnlyDictionary<PartInstanceId, PartEndInfo> ends,
        out MergeSlot tailSlot)
    {
        tailSlot = default;
        if (!settings.ClampTailRecoveryActive)
            return false;

        PartEndInfo tailInfo = ends[tailId];
        List<TailCandidate> baseCandidates = FindValidTailOrientations(tailLengthMm, tailInfo, stockLengthMm, settings);
        if (baseCandidates.Count == 0)
            return false;

        if (bodySlots.IsDefaultOrEmpty)
        {
            TailCandidate first = baseCandidates[0];
            tailSlot = new MergeSlot(
                tailId,
                first.StartMm,
                tailLengthMm,
                CommonCut: null,
                IsReversed: first.Orientation.IsReversed,
                ProfileAdvanceMm: 0,
                RollDegrees: first.Orientation.NormalizedRollDegrees,
                IsTailPiece: true);
            return true;
        }

        MergeSlot prev = bodySlots[^1];
        if (prev.IsTailPiece)
            return false;

        double prevEnd = prev.StartMm + prev.LengthMm;
        PartEndInfo prevInfo = ends[prev.InstanceId];
        (_, EndCut prevRightCut, _, EndProfile prevRightProfile) = EndProfileMath.TransformEnds(
            prevInfo.Left, prevInfo.Right,
            prevInfo.LeftProfile, prevInfo.RightProfile,
            prev.IsReversed, prev.RollDegrees);

        // If AllowCommonCuts is enabled and the tail piece sits tightly enough to share a cut with the
        // preceding part (e.g., exact flush square/square or parallel miter), test section-legal rolls.
        // For non-shared boundaries behind a profiled end, also include the optimal profile-interlock
        // orientation from EndProfileMath.FindBestProfileInterlock so a flush tail can tuck cleanly
        // without intruding on the clamp deadzone.
        bool found = false;
        MergeSlot bestSlot = default;
        (int IsSharedNeg, int EffortPenalty, int IsNonCardinal, long ProfileAdvanceMicrons, double RollMagnitude) bestKey = default;

        double rightClampStartMm = settings.RightClampStartFor(stockLengthMm);
        double tailStartMm = Math.Max(0, stockLengthMm - tailLengthMm);

        IEnumerable<PartAxialOrientation> candidatesToTry = settings.AllowCommonCuts
            ? CollectCandidatesIncludingMatingRolls(tailInfo, baseCandidates, prevRightCut)
            : CollectCandidatesIncludingInterlockRolls(tailInfo, baseCandidates, prevRightProfile);

        foreach (PartAxialOrientation orient in candidatesToTry)
        {
            if (!TryValidateOrientation(tailStartMm, tailLengthMm, tailInfo, orient, rightClampStartMm, settings, out TailCandidate cand))
                continue;

            double actualGap = cand.StartMm - prevEnd;
            double profileAdvance = EndProfileMath.RequiredProfileAdvance(prevRightProfile, cand.EffectiveLeftProfile);

            // Check exact shared cut first (when enabled and gap matches required shared cut within epsilon).
            bool shared = false;
            double sharedProfileAdv = 0;
            if (settings.AllowCommonCuts)
            {
                if (prevRightCut is SquareEndCut && cand.EffectiveLeftCut is SquareEndCut)
                {
                    if (LengthMath.AlmostEquals(actualGap, settings.KerfMm))
                    {
                        shared = true;
                        sharedProfileAdv = 0;
                    }
                }
                else
                {
                    MiterMatingResult mating = EndProfileMath.TryCheckSharedCutMating(
                        prevRightCut, prevRightProfile,
                        cand.EffectiveLeftCut, cand.EffectiveLeftProfile,
                        settings.KerfMm);
                    if (mating.CanMate)
                    {
                        double requiredShared = mating.ProfileAdvanceMm + mating.AxialKerfMm;
                        if (LengthMath.AlmostEquals(actualGap, requiredShared))
                        {
                            shared = true;
                            sharedProfileAdv = mating.ProfileAdvanceMm;
                        }
                    }
                }
            }

            if (!shared)
            {
                // Two separate cuts: the exact clearance is profileAdvance + SeparationMm, which is
                // negative when the tail's front end tucks into the previous part's troughs. The
                // tail's own station is fixed flush at the stock end and its front cut was already
                // proven outside the clamp deadzone, so a tuck never reaches into the clamp.
                double requiredSeparate = profileAdvance + settings.SeparationMm;
                if (!LengthMath.GreaterEquals(actualGap, requiredSeparate))
                    continue;
            }

            double mod90 = orient.NormalizedRollDegrees % 90.0;
            bool isNonCardinal = mod90 > 1e-9 && 90.0 - mod90 > 1e-9;
            var key = (
                shared ? 0 : 1,
                orient.EffortPenalty,
                isNonCardinal ? 1 : 0,
                (long)Math.Round(profileAdvance * 1000.0),
                EndProfileMath.RollMagnitude(orient));
            if (!found || key.CompareTo(bestKey) < 0)
            {
                found = true;
                bestKey = key;
                double realizedAdvance = !shared
                    && actualGap < settings.SeparationMm - LengthMath.EpsilonMm
                    && profileAdvance < -LengthMath.EpsilonMm
                    ? Math.Max(profileAdvance, actualGap - settings.SeparationMm)
                    : 0;
                bestSlot = new MergeSlot(
                    tailId,
                    cand.StartMm,
                    tailLengthMm,
                    CommonCut: shared ? new CommonCutPair(prev.InstanceId, PartEnd.Left, PartEnd.Right) : null,
                    IsReversed: orient.IsReversed,
                    ProfileAdvanceMm: shared ? sharedProfileAdv : realizedAdvance,
                    RollDegrees: orient.NormalizedRollDegrees,
                    IsTailPiece: true);
            }
        }

        if (!found)
            return false;

        tailSlot = bestSlot;
        return true;
    }

    /// <summary>
    /// Computes the exact bar accounting (leftover, remnant, waste, intermediate gap, and recovered clamp)
    /// for an ordered list of bar slots. Guarantees <c>RemnantMm + WasteMm == LeftoverMm</c>.
    /// </summary>
    public static (
        double LeftoverMm,
        double RemnantMm,
        double WasteMm,
        double IntermediateGapStartMm,
        double IntermediateGapMm,
        double RecoveredClampMm) ComputeBarAccounting(
        IReadOnlyList<MergeSlot> orderedSlots,
        double stockLengthMm,
        JobSettings settings,
        double profileAdvanceBeforeTailMm = 0)
    {
        if (orderedSlots.Count == 0)
        {
            double usable = Math.Max(0, settings.UsableLengthFor(stockLengthMm));
            double rem = usable >= settings.RemnantThresholdMm ? usable : 0;
            return (usable, rem, usable - rem, 0, 0, 0);
        }

        MergeSlot last = orderedSlots[^1];
        if (!last.IsTailPiece)
        {
            double leadingOffset = Math.Max(0, orderedSlots[0].StartMm - settings.EffectiveStartMm);
            double used = leadingOffset + orderedSlots[0].LengthMm;
            for (int i = 1; i < orderedSlots.Count; i++)
                used += orderedSlots[i].LengthMm + (orderedSlots[i].StartMm - (orderedSlots[i - 1].StartMm + orderedSlots[i - 1].LengthMm));

            double leftover = Math.Max(0, settings.UsableLengthFor(stockLengthMm) - used);
            double remnant = leftover >= settings.RemnantThresholdMm ? leftover : 0;
            return (leftover, remnant, leftover - remnant, 0, 0, 0);
        }

        double recoveredClampMm = settings.RightClampDeadzoneMm;
        double gapStartMm;
        double rawGapMm;
        bool hasIsolatedGap;

        if (orderedSlots.Count == 1)
        {
            gapStartMm = settings.EffectiveStartMm;
            rawGapMm = Math.Max(0, last.StartMm - settings.EffectiveStartMm);
            hasIsolatedGap = rawGapMm > LengthMath.EpsilonMm;
        }
        else
        {
            MergeSlot prev = orderedSlots[^2];
            double prevEnd = prev.StartMm + prev.LengthMm;
            gapStartMm = prevEnd;
            double actualGapMm = last.StartMm - prevEnd;
            rawGapMm = Math.Max(0, actualGapMm);

            // The tight separation of a non-shared boundary is profileAdvance + SeparationMm, which
            // a profile tuck makes negative; compare the signed station gap against it.
            double tightSep = last.CommonCut is not null
                ? settings.KerfMm
                : profileAdvanceBeforeTailMm + settings.SeparationMm;
            hasIsolatedGap = last.CommonCut is null
                && actualGapMm > tightSep + LengthMath.EpsilonMm
                && actualGapMm > Math.Max(0, settings.SeparationMm) + LengthMath.EpsilonMm;
        }

        if (!hasIsolatedGap)
        {
            return (0, 0, 0, 0, 0, recoveredClampMm);
        }

        double gapRemnant = rawGapMm >= settings.RemnantThresholdMm ? rawGapMm : 0;
        return (rawGapMm, gapRemnant, rawGapMm - gapRemnant, gapStartMm, rawGapMm, recoveredClampMm);
    }

    private static bool TryValidateOrientation(
        double startMm,
        double partLengthMm,
        in PartEndInfo info,
        PartAxialOrientation orient,
        double rightClampStartMm,
        JobSettings settings,
        out TailCandidate candidate)
    {
        candidate = default;

        (EndCut effLeftCut, EndCut effRightCut, EndProfile effLeftProfile, EndProfile effRightProfile) =
            EndProfileMath.TransformEnds(
                info.Left, info.Right,
                info.LeftProfile, info.RightProfile,
                orient.IsReversed, orient.RollDegrees);

        if (effRightCut is not SquareEndCut || !effRightProfile.IsConstant)
            return false;

        double? effRightCleanSpan = orient.IsReversed ? info.LeftCleanSpanMm : info.RightCleanSpanMm;
        if (effRightCleanSpan is null || !LengthMath.GreaterEquals(effRightCleanSpan.Value, settings.RightClampDeadzoneMm))
            return false;

        double leftMaterial = startMm + EndProfileMath.LeftStockClearance(effLeftProfile);
        if (leftMaterial < settings.EffectiveStartMm - LengthMath.EpsilonMm)
            return false;

        double frontCutRightmost = startMm + (effLeftProfile.IsConstant ? 0.0 : Math.Max(0.0, effLeftProfile.Max));
        if (!LengthMath.LessEquals(frontCutRightmost, rightClampStartMm))
            return false;

        candidate = new TailCandidate(orient, effLeftCut, effLeftProfile, startMm);
        return true;
    }

    /// <summary>
    /// Non-shared tail candidates: the base (roll 0) orientations plus, when the previous part's
    /// right end is profiled, the section-legal cardinal rolls (0/90/180/270) and the exact optimal
    /// orientation from <see cref="EndProfileMath.FindBestProfileInterlock"/> (for arbitrary round-pipe
    /// azimuths) of the same legal flip parities. Ordered by effort so the shop-floor tie-break stays
    /// deterministic.
    /// </summary>
    private static IEnumerable<PartAxialOrientation> CollectCandidatesIncludingInterlockRolls(
        in PartEndInfo tailInfo,
        List<TailCandidate> baseCandidates,
        EndProfile prevRightProfile)
    {
        if (prevRightProfile.IsConstant)
            return baseCandidates.Select(c => c.Orientation);

        var allowedFlips = new HashSet<bool>(baseCandidates.Select(c => c.Orientation.IsReversed));
        var flipAllowed = tailInfo.AllowedOrientations
            .Where(o => allowedFlips.Contains(o.IsReversed))
            .ToList();

        var candidates = flipAllowed
            .Where(o => Math.Abs(o.NormalizedRollDegrees % 90.0) <= 1e-9)
            .ToList();

        ProfileInterlockResult best = EndProfileMath.FindBestProfileInterlock(
            prevRightProfile,
            tailInfo.Left, tailInfo.LeftProfile,
            tailInfo.Right, tailInfo.RightProfile,
            flipAllowed);
        if (best.Found && !candidates.Contains(best.RightOrientation))
            candidates.Add(best.RightOrientation);

        return candidates
            .OrderBy(o => o.EffortPenalty)
            .ThenBy(o => EndProfileMath.RollMagnitude(o))
            .ToList();
    }

    private static IEnumerable<PartAxialOrientation> CollectCandidatesIncludingMatingRolls(
        in PartEndInfo tailInfo,
        List<TailCandidate> baseCandidates,
        EndCut prevRightCut)
    {
        if (prevRightCut is SquareEndCut)
            return baseCandidates.Select(c => c.Orientation);

        var allowedFlips = new HashSet<bool>(baseCandidates.Select(c => c.Orientation.IsReversed));
        return tailInfo.AllowedOrientations
            .Where(o => allowedFlips.Contains(o.IsReversed));
    }
}
