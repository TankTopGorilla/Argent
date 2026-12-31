using System.Collections.Immutable;

namespace Argent.Domain;

/// <summary>
/// Deterministic per-bar part sequencing and orientation planner. Reorders parts already allocated
/// to a single stock bar and selects legal <see cref="PartAxialOrientation"/> values (Z-flip and
/// section-legal axial roll) to maximize:
/// <list type="number">
/// <item>Square cut at station 0 (avoiding an angled trim cut against the raw mill bar end);</item>
/// <item>Count of shared / matching adjacent boundaries (<c>Square↔Square</c>, parallel miter pairs, and complementary measured cope/saddle pairs);</item>
/// <item>Recovered miter/cope overlap (mm);</item>
/// <item>Square cut at the trailing bar end (leaving a square remnant face);</item>
/// <item>Minimal flips and axial rolls, breaking remaining ties by original arrival order.</item>
/// </list>
/// </summary>
public static class BarSequencer
{
    private const int ExactDpPartLimit = 10;

    /// <summary>Tuck savings closer than this (µm) are treated as equal so effort decides.</summary>
    private const long TuckEffortEpsilonMicrons = (long)(EndProfileMath.InterlockEffortEpsilonMm * 1000.0);

    private static long TuckBucket(long microns) =>
        (microns + TuckEffortEpsilonMicrons / 2) / TuckEffortEpsilonMicrons;

    private static int CompareTuck(long a, long b) =>
        TuckBucket(a).CompareTo(TuckBucket(b));

    /// <summary>Result of sequencing one stock bar prior to (or prepared for) common-cut merging.</summary>
    public readonly record struct SequencedBarSlot(
        PartInstanceId InstanceId,
        double StartMm,
        double LengthMm,
        bool IsReversed,
        double RollDegrees);

    private readonly record struct OrientationState(
        PartAxialOrientation Orientation,
        EndCut LeftCut,
        EndCut RightCut,
        EndProfile LeftProfile,
        EndProfile RightProfile,
        double LeftClearanceMm,
        double RightOvershootMm,
        bool StartSquare,
        bool EndSquare,
        int Penalty,
        double NormalizedRoll);

    private readonly record struct TransitionEdge(
        bool IsMated,
        long OverlapMicrons,
        double SeparationMm,
        long TuckMicrons = 0);

    private readonly record struct PathState(
        bool Valid,
        int MatedBoundaries,
        long OverlapMicrons,
        int PenaltySum,
        ulong PackedOrder,
        int RollSum,
        int PrevPart,
        int PrevOrient,
        long TuckMicrons = 0,
        int StartPenalty = 0)
    {
        public bool IsBetterIntermediateThan(in PathState other)
        {
            if (!Valid) return false;
            if (!other.Valid) return true;
            if (MatedBoundaries != other.MatedBoundaries) return MatedBoundaries > other.MatedBoundaries;
            if (OverlapMicrons != other.OverlapMicrons) return OverlapMicrons > other.OverlapMicrons;
            int tuck = CompareTuck(TuckMicrons, other.TuckMicrons);
            if (tuck != 0) return tuck > 0;
            if (PenaltySum != other.PenaltySum) return PenaltySum < other.PenaltySum;
            if (TuckMicrons != other.TuckMicrons) return TuckMicrons > other.TuckMicrons;
            if (PackedOrder != other.PackedOrder) return PackedOrder < other.PackedOrder;
            if (StartPenalty != other.StartPenalty) return StartPenalty < other.StartPenalty;
            return RollSum < other.RollSum;
        }
    }

    /// <summary>
    /// Greedy / local-search objective, compared lexicographically: square start, mated (shared-cut)
    /// boundaries, recovered shared overlap, recovered non-common-cut tuck length (with the
    /// <see cref="EndProfileMath.InterlockEffortEpsilonMm"/> effort window), square end, effort.
    /// </summary>
    private readonly record struct SequenceScore(
        int StartSq, int Mated, long Overlap, long Tuck, int EndSq, int NegPenalty)
        : IComparable<SequenceScore>
    {
        public int CompareTo(SequenceScore other)
        {
            int c = StartSq.CompareTo(other.StartSq);
            if (c != 0) return c;
            c = Mated.CompareTo(other.Mated);
            if (c != 0) return c;
            c = Overlap.CompareTo(other.Overlap);
            if (c != 0) return c;
            c = CompareTuck(Tuck, other.Tuck);
            if (c != 0) return c;
            c = EndSq.CompareTo(other.EndSq);
            if (c != 0) return c;
            c = NegPenalty.CompareTo(other.NegPenalty);
            if (c != 0) return c;
            return Tuck.CompareTo(other.Tuck);
        }
    }

    private readonly record struct StepScore(int IsMated, long Overlap, long Tuck, int IsEndSqBonus, int NegPenalty)
        : IComparable<StepScore>
    {
        public int CompareTo(StepScore other)
        {
            int c = IsMated.CompareTo(other.IsMated);
            if (c != 0) return c;
            c = Overlap.CompareTo(other.Overlap);
            if (c != 0) return c;
            c = CompareTuck(Tuck, other.Tuck);
            if (c != 0) return c;
            c = IsEndSqBonus.CompareTo(other.IsEndSqBonus);
            if (c != 0) return c;
            c = NegPenalty.CompareTo(other.NegPenalty);
            if (c != 0) return c;
            return Tuck.CompareTo(other.Tuck);
        }
    }

    public static ImmutableArray<SequencedBarSlot> Sequence(
        IReadOnlyList<MergeSlot> arrivalSlots,
        double stockLengthMm,
        JobSettings settings,
        CrossSectionIdentity crossSection,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> ends)
    {
        ArgumentNullException.ThrowIfNull(arrivalSlots);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(crossSection);
        ArgumentNullException.ThrowIfNull(ends);

        if (arrivalSlots.Count == 0)
            return ImmutableArray<SequencedBarSlot>.Empty;

        var original = arrivalSlots
            .Select(s => new SequencedBarSlot(s.InstanceId, s.StartMm, s.LengthMm, s.IsReversed, s.RollDegrees))
            .ToImmutableArray();

        int n = arrivalSlots.Count;
        var baseAllowed = EndProfileMath.AllowedOrientations(crossSection);
        var partStates = BuildPartStates(arrivalSlots, crossSection, baseAllowed, ends);

        int[] bestParts;
        int[] bestOrients;

        if (n <= ExactDpPartLimit)
        {
            if (!TrySolveExactDp(n, partStates, settings, out bestParts, out bestOrients))
                return original;
        }
        else
        {
            if (!TrySolveGreedyAndLocalSearch(n, partStates, settings, out bestParts, out bestOrients))
                return original;
        }

        // Fast short-circuit if identity arrival order in arrival orientations already won: keep the
        // arrival stations unless the reflowed layout only compacts them (e.g. it realizes
        // non-common-cut profile tucks the arrival layout did not take).
        bool unchanged = true;
        for (int i = 0; i < n; i++)
        {
            OrientationState chosen = partStates[bestParts[i]][bestOrients[i]];
            if (bestParts[i] != i
                || chosen.Orientation.IsReversed != arrivalSlots[i].IsReversed
                || Math.Abs(chosen.NormalizedRoll - arrivalSlots[i].RollDegrees) > 1e-6)
            {
                unchanged = false;
                break;
            }
        }

        if (!TryBuildReflowedSlots(
                arrivalSlots, partStates, bestParts, bestOrients, stockLengthMm, settings,
                out ImmutableArray<SequencedBarSlot> reflowed))
        {
            return original;
        }

        if (unchanged)
        {
            bool onlyCompacts = true;
            bool anyMoved = false;
            for (int i = 0; i < n; i++)
            {
                double delta = reflowed[i].StartMm - original[i].StartMm;
                if (delta > LengthMath.EpsilonMm)
                {
                    onlyCompacts = false;
                    break;
                }

                if (delta < -LengthMath.EpsilonMm)
                    anyMoved = true;
            }

            if (!onlyCompacts || !anyMoved)
                return original;
        }

        return reflowed;
    }

    private static OrientationState[][] BuildPartStates(
        IReadOnlyList<MergeSlot> arrivalSlots,
        CrossSectionIdentity crossSection,
        IReadOnlyList<PartAxialOrientation> baseAllowed,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> ends)
    {
        int n = arrivalSlots.Count;
        var perPartCandidates = new IReadOnlyList<PartAxialOrientation>[n];

        if (crossSection.Shape == SectionShape.RoundPipe)
        {
            var cardinal = new[]
            {
                new PartAxialOrientation(false, 0),
                new PartAxialOrientation(true, 0),
                new PartAxialOrientation(false, 90),
                new PartAxialOrientation(false, 180),
                new PartAxialOrientation(false, 270),
                new PartAxialOrientation(true, 90),
                new PartAxialOrientation(true, 180),
                new PartAxialOrientation(true, 270),
            };

            // For round pipes, find exact cyclic shifts between sampled miter ends on this bar
            // so arbitrary CAD azimuths mate accurately without exploding the DP state space to 720.
            var extraRolls = new List<HashSet<int>>(n);
            for (int i = 0; i < n; i++)
                extraRolls.Add(new HashSet<int>());

            for (int i = 0; i < n; i++)
            {
                var infoI = ends[arrivalSlots[i].InstanceId];
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    var infoJ = ends[arrivalSlots[j].InstanceId];

                    CollectRoundMatchingRolls(infoJ.Right, infoJ.RightProfile, infoI.Left, infoI.LeftProfile, infoI.Right, infoI.RightProfile, extraRolls[i]);
                    CollectRoundMatchingRolls(infoJ.Left, EndProfileMath.ReverseAxial(infoJ.LeftProfile), infoI.Left, infoI.LeftProfile, infoI.Right, infoI.RightProfile, extraRolls[i]);
                }
            }

            // Non-common-cut profile interlock ("tuck") rolls: for every distinct facing pair, query
            // EndProfileMath.FindBestProfileInterlock over the round pipe's legal rolls (unflipped
            // and flipped separately) so arbitrary CAD azimuths get their exact optimum in addition
            // to the 0/90/180/270 cardinal rolls.
            PartAxialOrientation[] unflippedRound = baseAllowed.Where(o => !o.IsReversed).ToArray();
            PartAxialOrientation[] flippedRound = baseAllowed.Where(o => o.IsReversed).ToArray();
            var cachedInterlockRolls = new Dictionary<(EndProfile, EndProfile, EndProfile, EndProfile), HashSet<int>>();
            for (int i = 0; i < n; i++)
            {
                var infoI = ends[arrivalSlots[i].InstanceId];
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    var infoJ = ends[arrivalSlots[j].InstanceId];
                    var key = (infoJ.RightProfile, infoJ.LeftProfile, infoI.LeftProfile, infoI.RightProfile);
                    if (!cachedInterlockRolls.TryGetValue(key, out HashSet<int>? cached))
                    {
                        cached = new HashSet<int>();
                        CollectRoundInterlockRolls(
                            infoJ.RightProfile, infoI.Left, infoI.LeftProfile, infoI.Right, infoI.RightProfile,
                            unflippedRound, flippedRound, cached);
                        if (!infoJ.LeftProfile.IsConstant)
                        {
                            CollectRoundInterlockRolls(
                                EndProfileMath.ReverseAxial(infoJ.LeftProfile),
                                infoI.Left, infoI.LeftProfile, infoI.Right, infoI.RightProfile,
                                unflippedRound, flippedRound, cached);
                        }

                        cachedInterlockRolls[key] = cached;
                    }

                    extraRolls[i].UnionWith(cached);
                }
            }

            for (int i = 0; i < n; i++)
            {
                var list = new List<PartAxialOrientation>(cardinal.Length + extraRolls[i].Count * 2);
                list.AddRange(cardinal);
                foreach (int deg in extraRolls[i].OrderBy(d => d))
                {
                    if (deg % 90 == 0) continue;
                    list.Add(new PartAxialOrientation(false, deg));
                }
                foreach (int deg in extraRolls[i].OrderBy(d => d))
                {
                    if (deg % 90 == 0) continue;
                    list.Add(new PartAxialOrientation(true, deg));
                }
                perPartCandidates[i] = list;
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
                perPartCandidates[i] = baseAllowed;
        }

        var result = new OrientationState[n][];
        for (int i = 0; i < n; i++)
        {
            var info = ends[arrivalSlots[i].InstanceId];
            var unique = new List<OrientationState>();

            foreach (PartAxialOrientation candidate in perPartCandidates[i])
            {
                (EndCut leftCut, EndCut rightCut, EndProfile leftProf, EndProfile rightProf) =
                    EndProfileMath.TransformEnds(
                        info.Left, info.Right,
                        info.LeftProfile, info.RightProfile,
                        candidate.IsReversed, candidate.RollDegrees);

                bool duplicate = unique.Any(existing =>
                    existing.LeftCut.Equals(leftCut)
                    && existing.RightCut.Equals(rightCut)
                    && existing.LeftProfile.Equals(leftProf)
                    && existing.RightProfile.Equals(rightProf));

                if (duplicate)
                    continue;

                unique.Add(new OrientationState(
                    candidate,
                    leftCut,
                    rightCut,
                    leftProf,
                    rightProf,
                    EndProfileMath.LeftStockClearance(leftProf),
                    EndProfileMath.RightStockOvershoot(rightProf),
                    leftCut is SquareEndCut,
                    rightCut is SquareEndCut,
                    candidate.EffortPenalty,
                    candidate.NormalizedRollDegrees));
            }

            result[i] = unique.ToArray();
        }

        return result;
    }

    private static void CollectRoundMatchingRolls(
        EndCut targetCut,
        EndProfile targetProfile,
        EndCut rawLeftCut,
        EndProfile rawLeftProfile,
        EndCut rawRightCut,
        EndProfile rawRightProfile,
        HashSet<int> rollAngles)
    {
        if (targetProfile.IsConstant)
            return;

        bool isMiter = targetCut is SimpleEndCut;
        bool isCope = targetCut is ComplexEndCut && targetProfile.Count == EndProfileMath.ExpectedProfileSamples;
        if (!isMiter && !isCope)
            return;

        double toleranceMm = isMiter
            ? EndProfileMath.MiterFlatnessToleranceMm
            : EndProfileMath.CopeFlatnessToleranceMm;

        bool leftCompatible = isMiter
            ? rawLeftCut is SimpleEndCut && !rawLeftProfile.IsConstant
            : rawLeftCut is ComplexEndCut
              && !rawLeftProfile.IsConstant
              && rawLeftProfile.Count == EndProfileMath.ExpectedProfileSamples;

        if (leftCompatible)
        {
            int bestUnflipped = FindBestCyclicRoll(targetProfile, rawLeftProfile, toleranceMm);
            if (bestUnflipped >= 0)
                rollAngles.Add(bestUnflipped);
        }

        bool rightCompatible = isMiter
            ? rawRightCut is SimpleEndCut && !rawRightProfile.IsConstant
            : rawRightCut is ComplexEndCut
              && !rawRightProfile.IsConstant
              && rawRightProfile.Count == EndProfileMath.ExpectedProfileSamples;

        if (rightCompatible)
        {
            EndProfile revRight = EndProfileMath.ReverseAxial(rawRightProfile);
            int bestFlipped = FindBestCyclicRoll(targetProfile, revRight, toleranceMm);
            if (bestFlipped >= 0)
                rollAngles.Add((360 - bestFlipped) % 360);
        }
    }

    private static readonly PartAxialOrientation[] CardinalUnflipped =
    {
        new(false, 0), new(false, 90), new(false, 180), new(false, 270),
    };

    private static readonly PartAxialOrientation[] CardinalFlipped =
    {
        new(true, 0), new(true, 90), new(true, 180), new(true, 270),
    };

    /// <summary>
    /// Adds the integer roll (unflipped and flipped) discovered by
    /// <see cref="EndProfileMath.FindBestProfileInterlock"/> against <paramref name="targetRight"/>
    /// when it improves on the best cardinal (0/90/180/270) roll by more than the effort window.
    /// </summary>
    private static void CollectRoundInterlockRolls(
        EndProfile targetRight,
        EndCut rawLeftCut,
        EndProfile rawLeftProfile,
        EndCut rawRightCut,
        EndProfile rawRightProfile,
        IReadOnlyList<PartAxialOrientation> unflippedRound,
        IReadOnlyList<PartAxialOrientation> flippedRound,
        HashSet<int> rollAngles)
    {
        if (targetRight.IsConstant || targetRight.Count != EndProfileMath.ExpectedProfileSamples)
            return;

        if (!rawLeftProfile.IsConstant && rawLeftProfile.Count == targetRight.Count)
        {
            ProfileInterlockResult bestAll = EndProfileMath.FindBestProfileInterlock(
                targetRight, rawLeftCut, rawLeftProfile, rawRightCut, rawRightProfile, unflippedRound);
            ProfileInterlockResult bestCardinal = EndProfileMath.FindBestProfileInterlock(
                targetRight, rawLeftCut, rawLeftProfile, rawRightCut, rawRightProfile, CardinalUnflipped);
            if (bestAll.Found
                && (!bestCardinal.Found
                    || bestAll.ProfileAdvanceMm < bestCardinal.ProfileAdvanceMm - EndProfileMath.InterlockEffortEpsilonMm))
            {
                rollAngles.Add((int)Math.Round(bestAll.RightOrientation.NormalizedRollDegrees) % 360);
            }
        }

        if (!rawRightProfile.IsConstant && rawRightProfile.Count == targetRight.Count)
        {
            ProfileInterlockResult bestAll = EndProfileMath.FindBestProfileInterlock(
                targetRight, rawLeftCut, rawLeftProfile, rawRightCut, rawRightProfile, flippedRound);
            ProfileInterlockResult bestCardinal = EndProfileMath.FindBestProfileInterlock(
                targetRight, rawLeftCut, rawLeftProfile, rawRightCut, rawRightProfile, CardinalFlipped);
            if (bestAll.Found
                && (!bestCardinal.Found
                    || bestAll.ProfileAdvanceMm < bestCardinal.ProfileAdvanceMm - EndProfileMath.InterlockEffortEpsilonMm))
            {
                rollAngles.Add((int)Math.Round(bestAll.RightOrientation.NormalizedRollDegrees) % 360);
            }
        }
    }

    private static int FindBestCyclicRoll(EndProfile targetRight, EndProfile sourceLeft, double toleranceMm)
    {
        int count = targetRight.Count;
        if (sourceLeft.Count != count || count == 0)
            return -1;

        int bestShift = -1;
        double bestFlatness = double.PositiveInfinity;
        for (int shift = 0; shift < count; shift++)
        {
            double minD = double.PositiveInfinity;
            double maxD = double.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                double d = targetRight.At(i) - sourceLeft.At((i - shift + count) % count);
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }

            double flatness = maxD - minD;
            if (flatness < bestFlatness)
            {
                bestFlatness = flatness;
                bestShift = shift;
            }
        }

        return bestFlatness <= toleranceMm
            ? (int)Math.Round(bestShift * 360.0 / count) % 360
            : -1;
    }

    private static TransitionEdge EvaluateEdge(
        in OrientationState leftState,
        in OrientationState rightState,
        JobSettings settings)
    {
        double reqAdv = EndProfileMath.RequiredProfileAdvance(leftState.RightProfile, rightState.LeftProfile);

        // Two separate cuts: the exact clearance rule is reqAdv + SeparationMm, which is NEGATIVE
        // when the right part's ears tuck into the left part's troughs (profile interlock). Never
        // clamp it to SeparationMm — that would throw the tuck away.
        double unmergedSep = reqAdv + settings.SeparationMm;
        long tuckMicrons = Math.Max(0L, (long)Math.Round(-reqAdv * 1000.0));

        if (!settings.AllowCommonCuts)
        {
            // No shared cut exists without common cuts: every boundary is two separate cuts and
            // its only saving is the profile tuck.
            return new TransitionEdge(
                IsMated: false,
                OverlapMicrons: 0,
                SeparationMm: unmergedSep,
                TuckMicrons: tuckMicrons);
        }

        if (leftState.RightCut is SquareEndCut && rightState.LeftCut is SquareEndCut)
        {
            return new TransitionEdge(
                IsMated: true,
                OverlapMicrons: 0,
                SeparationMm: settings.KerfMm);
        }

        MiterMatingResult mating = EndProfileMath.TryCheckSharedCutMating(
            leftState.RightCut, leftState.RightProfile,
            rightState.LeftCut, rightState.LeftProfile,
            settings.KerfMm);

        if (mating.CanMate)
        {
            long overlapMicrons = Math.Max(0L, (long)Math.Round(-mating.ProfileAdvanceMm * 1000.0));
            return new TransitionEdge(
                IsMated: true,
                OverlapMicrons: overlapMicrons,
                SeparationMm: mating.ProfileAdvanceMm + mating.AxialKerfMm);
        }

        return new TransitionEdge(
            IsMated: false,
            OverlapMicrons: 0,
            SeparationMm: unmergedSep,
            TuckMicrons: tuckMicrons);
    }

    private static TransitionEdge[,,,] BuildEdgeTable(
        int n,
        OrientationState[][] partStates,
        JobSettings settings)
    {
        int maxOrients = partStates.Max(s => s.Length);
        var edges = new TransitionEdge[n, maxOrients, n, maxOrients];

        for (int u = 0; u < n; u++)
        {
            for (int ou = 0; ou < partStates[u].Length; ou++)
            {
                for (int v = 0; v < n; v++)
                {
                    if (u == v) continue;
                    for (int ov = 0; ov < partStates[v].Length; ov++)
                    {
                        edges[u, ou, v, ov] = EvaluateEdge(partStates[u][ou], partStates[v][ov], settings);
                    }
                }
            }
        }

        return edges;
    }

    private static bool TrySolveExactDp(
        int n,
        OrientationState[][] partStates,
        JobSettings settings,
        out int[] bestParts,
        out int[] bestOrients)
    {
        bestParts = Array.Empty<int>();
        bestOrients = Array.Empty<int>();

        TransitionEdge[,,,] edges = BuildEdgeTable(n, partStates, settings);
        int maxOrients = edges.GetLength(1);

        bool anySquareStart = partStates.Any(arr => arr.Any(s => s.StartSquare));
        int[] startClasses = anySquareStart ? new[] { 1, 0 } : new[] { 0 };

        int maskCount = 1 << n;
        int fullMask = maskCount - 1;
        var dp = new PathState[maskCount, n, maxOrients];

        foreach (int startSquareTarget in startClasses)
        {
            Array.Clear(dp);

            for (int u = 0; u < n; u++)
            {
                for (int ou = 0; ou < partStates[u].Length; ou++)
                {
                    OrientationState s = partStates[u][ou];
                    if ((s.StartSquare ? 1 : 0) != startSquareTarget)
                        continue;

                    dp[1 << u, u, ou] = new PathState(
                        Valid: true,
                        MatedBoundaries: 0,
                        OverlapMicrons: 0,
                        PenaltySum: s.Penalty,
                        PackedOrder: (ulong)u,
                        RollSum: (int)Math.Round(s.NormalizedRoll),
                        PrevPart: -1,
                        PrevOrient: -1,
                        TuckMicrons: 0,
                        StartPenalty: s.Penalty);
                }
            }

            for (int mask = 1; mask < fullMask; mask++)
            {
                for (int u = 0; u < n; u++)
                {
                    if ((mask & (1 << u)) == 0) continue;

                    for (int ou = 0; ou < partStates[u].Length; ou++)
                    {
                        PathState cur = dp[mask, u, ou];
                        if (!cur.Valid) continue;

                        for (int v = 0; v < n; v++)
                        {
                            if ((mask & (1 << v)) != 0) continue;
                            int nextMask = mask | (1 << v);

                            for (int ov = 0; ov < partStates[v].Length; ov++)
                            {
                                TransitionEdge edge = edges[u, ou, v, ov];
                                OrientationState sv = partStates[v][ov];
                                var candidate = new PathState(
                                    Valid: true,
                                    MatedBoundaries: cur.MatedBoundaries + (edge.IsMated ? 1 : 0),
                                    OverlapMicrons: cur.OverlapMicrons + edge.OverlapMicrons,
                                    PenaltySum: cur.PenaltySum + sv.Penalty,
                                    PackedOrder: (cur.PackedOrder << 4) | (uint)v,
                                    RollSum: cur.RollSum + (int)Math.Round(sv.NormalizedRoll),
                                    PrevPart: u,
                                    PrevOrient: ou,
                                    TuckMicrons: cur.TuckMicrons + edge.TuckMicrons,
                                    StartPenalty: cur.StartPenalty);

                                if (candidate.IsBetterIntermediateThan(in dp[nextMask, v, ov]))
                                {
                                    dp[nextMask, v, ov] = candidate;
                                }
                            }
                        }
                    }
                }
            }

            bool foundFinal = false;
            int winLastPart = -1;
            int winLastOrient = -1;
            int winEndSquare = -1;
            PathState winState = default;

            for (int u = 0; u < n; u++)
            {
                for (int ou = 0; ou < partStates[u].Length; ou++)
                {
                    PathState candidate = dp[fullMask, u, ou];
                    if (!candidate.Valid) continue;

                    int endSquare = partStates[u][ou].EndSquare ? 1 : 0;
                    if (!foundFinal || IsBetterTerminal(candidate, endSquare, winState, winEndSquare))
                    {
                        foundFinal = true;
                        winLastPart = u;
                        winLastOrient = ou;
                        winEndSquare = endSquare;
                        winState = candidate;
                    }
                }
            }

            if (foundFinal)
            {
                bestParts = new int[n];
                bestOrients = new int[n];

                int curMask = fullMask;
                int curPart = winLastPart;
                int curOrient = winLastOrient;
                for (int pos = n - 1; pos >= 0; pos--)
                {
                    bestParts[pos] = curPart;
                    bestOrients[pos] = curOrient;
                    PathState cell = dp[curMask, curPart, curOrient];
                    curMask ^= 1 << curPart;
                    curPart = cell.PrevPart;
                    curOrient = cell.PrevOrient;
                }

                return true;
            }
        }

        return false;
    }

    private static bool IsBetterTerminal(
        in PathState a, int aEndSquare,
        in PathState b, int bEndSquare)
    {
        if (a.MatedBoundaries != b.MatedBoundaries) return a.MatedBoundaries > b.MatedBoundaries;
        if (a.OverlapMicrons != b.OverlapMicrons) return a.OverlapMicrons > b.OverlapMicrons;
        int tuck = CompareTuck(a.TuckMicrons, b.TuckMicrons);
        if (tuck != 0) return tuck > 0;
        if (aEndSquare != bEndSquare) return aEndSquare > bEndSquare;
        if (a.PenaltySum != b.PenaltySum) return a.PenaltySum < b.PenaltySum;
        if (a.TuckMicrons != b.TuckMicrons) return a.TuckMicrons > b.TuckMicrons;
        if (a.PackedOrder != b.PackedOrder) return a.PackedOrder < b.PackedOrder;
        if (a.StartPenalty != b.StartPenalty) return a.StartPenalty < b.StartPenalty;
        return a.RollSum < b.RollSum;
    }

    private static bool TrySolveGreedyAndLocalSearch(
        int n,
        OrientationState[][] partStates,
        JobSettings settings,
        out int[] bestParts,
        out int[] bestOrients)
    {
        bestParts = Array.Empty<int>();
        bestOrients = Array.Empty<int>();
        SequenceScore bestScore = default;
        bool hasBest = false;
        TransitionEdge[,,,] edges = BuildEdgeTable(n, partStates, settings);

        // Seed from square-start states first (or all states if none start square).
        var seedList = new List<(int Part, int Orient)>();
        for (int i = 0; i < n; i++)
        {
            for (int o = 0; o < partStates[i].Length; o++)
            {
                if (partStates[i][o].StartSquare)
                    seedList.Add((i, o));
            }
        }

        if (seedList.Count == 0)
        {
            for (int i = 0; i < n; i++)
                for (int o = 0; o < partStates[i].Length; o++)
                    seedList.Add((i, o));
        }

        foreach ((int seedPart, int seedOrient) in seedList)
        {
            var used = new bool[n];
            var parts = new int[n];
            var orients = new int[n];
            parts[0] = seedPart;
            orients[0] = seedOrient;
            used[seedPart] = true;

            for (int step = 1; step < n; step++)
            {
                int prevPart = parts[step - 1];
                int prevOrient = orients[step - 1];
                int pickPart = -1;
                int pickOrient = -1;
                StepScore pickScore = default;

                for (int v = 0; v < n; v++)
                {
                    if (used[v]) continue;
                    for (int ov = 0; ov < partStates[v].Length; ov++)
                    {
                        OrientationState sv = partStates[v][ov];
                        TransitionEdge edge = edges[prevPart, prevOrient, v, ov];
                        int endSqBonus = step == n - 1 && sv.EndSquare ? 1 : 0;
                        var score = new StepScore(edge.IsMated ? 1 : 0, edge.OverlapMicrons, edge.TuckMicrons, endSqBonus, -sv.Penalty);

                        if (pickPart < 0 || score.CompareTo(pickScore) > 0)
                        {
                            pickPart = v;
                            pickOrient = ov;
                            pickScore = score;
                        }
                    }
                }

                parts[step] = pickPart;
                orients[step] = pickOrient;
                used[pickPart] = true;
            }

            // Local adjacent swap refinement + orientation polish.
            bool improved = true;
            int guard = 0;
            while (improved && guard++ < n * 4)
            {
                improved = false;
                for (int pos = 0; pos < n; pos++)
                {
                    int origO = orients[pos];
                    var curScore = ScoreSequence(parts, orients, partStates, edges);
                    for (int candO = 0; candO < partStates[parts[pos]].Length; candO++)
                    {
                        orients[pos] = candO;
                        var candScore = ScoreSequence(parts, orients, partStates, edges);
                        if (candScore.CompareTo(curScore) > 0)
                        {
                            origO = candO;
                            curScore = candScore;
                            improved = true;
                        }
                    }
                    orients[pos] = origO;
                }

                for (int pos = 0; pos + 1 < n; pos++)
                {
                    var curScore = ScoreSequence(parts, orients, partStates, edges);
                    (parts[pos], parts[pos + 1]) = (parts[pos + 1], parts[pos]);
                    (orients[pos], orients[pos + 1]) = (orients[pos + 1], orients[pos]);
                    var swappedScore = ScoreSequence(parts, orients, partStates, edges);
                    if (swappedScore.CompareTo(curScore) > 0)
                    {
                        improved = true;
                    }
                    else
                    {
                        (parts[pos], parts[pos + 1]) = (parts[pos + 1], parts[pos]);
                        (orients[pos], orients[pos + 1]) = (orients[pos + 1], orients[pos]);
                    }
                }
            }

            var finalScore = ScoreSequence(parts, orients, partStates, edges);
            if (!hasBest || finalScore.CompareTo(bestScore) > 0)
            {
                hasBest = true;
                bestScore = finalScore;
                bestParts = parts;
                bestOrients = orients;
            }
        }

        return hasBest;
    }

    private static SequenceScore ScoreSequence(
        int[] parts,
        int[] orients,
        OrientationState[][] partStates,
        TransitionEdge[,,,] edges)
    {
        int n = parts.Length;
        int startSq = partStates[parts[0]][orients[0]].StartSquare ? 1 : 0;
        int endSq = partStates[parts[n - 1]][orients[n - 1]].EndSquare ? 1 : 0;
        int mated = 0;
        long overlap = 0;
        long tuck = 0;
        int penalty = partStates[parts[0]][orients[0]].Penalty;

        for (int i = 1; i < n; i++)
        {
            OrientationState curr = partStates[parts[i]][orients[i]];
            TransitionEdge edge = edges[parts[i - 1], orients[i - 1], parts[i], orients[i]];
            if (edge.IsMated) mated++;
            overlap += edge.OverlapMicrons;
            tuck += edge.TuckMicrons;
            penalty += curr.Penalty;
        }

        return new SequenceScore(startSq, mated, overlap, tuck, endSq, -penalty);
    }

    private static bool TryBuildReflowedSlots(
        IReadOnlyList<MergeSlot> arrivalSlots,
        OrientationState[][] partStates,
        int[] bestParts,
        int[] bestOrients,
        double stockLengthMm,
        JobSettings settings,
        out ImmutableArray<SequencedBarSlot> reflowed)
    {
        reflowed = ImmutableArray<SequencedBarSlot>.Empty;
        int n = arrivalSlots.Count;
        double rightClampStartMm = stockLengthMm > 0
            ? settings.RightClampStartFor(stockLengthMm)
            : settings.RightClampStartMm;

        var builder = ImmutableArray.CreateBuilder<SequencedBarSlot>(n);
        double cursor = 0;
        double maxRightMaterialUnmerged = double.NegativeInfinity;

        for (int pos = 0; pos < n; pos++)
        {
            int p = bestParts[pos];
            OrientationState state = partStates[p][bestOrients[pos]];
            MergeSlot orig = arrivalSlots[p];

            double startMm;
            if (pos == 0)
            {
                startMm = Math.Max(settings.EffectiveStartMm, settings.EffectiveStartMm - state.LeftClearanceMm);
            }
            else
            {
                OrientationState prevState = partStates[bestParts[pos - 1]][bestOrients[pos - 1]];
                TransitionEdge edge = EvaluateEdge(prevState, state, settings);
                startMm = cursor + PreMergeSeparation(prevState, state, edge, settings);

                // A tuck can never be deeper than the previous part is long (station order is the
                // plan's part order); a degenerate profile that demands it is not a legal layout.
                if (startMm <= builder[pos - 1].StartMm + LengthMath.EpsilonMm)
                    return false;

                // Ensure even after common-cut merging the left material does not cross EffectiveStartMm.
                double mergedCandidate = cursor + edge.SeparationMm;
                if (settings.AllowCommonCuts
                    && mergedCandidate + state.LeftClearanceMm < settings.EffectiveStartMm - LengthMath.EpsilonMm)
                {
                    return false;
                }
            }

            if (startMm + state.LeftClearanceMm < settings.EffectiveStartMm - LengthMath.EpsilonMm)
                return false;

            double endMm = startMm + orig.LengthMm;
            double rightMat = endMm + state.RightOvershootMm;
            if (rightMat > maxRightMaterialUnmerged)
                maxRightMaterialUnmerged = rightMat;

            builder.Add(new SequencedBarSlot(
                orig.InstanceId,
                startMm,
                orig.LengthMm,
                state.Orientation.IsReversed,
                state.NormalizedRoll));

            cursor = endMm;
        }

        // Check if even unmerged fits rightClampStartMm; if unmerged overshoots ONLY because of
        // recovered miter overlap / kerf savings when AllowCommonCuts is true, evaluate merged span.
        if (LengthMath.LessEquals(maxRightMaterialUnmerged, rightClampStartMm))
        {
            reflowed = builder.MoveToImmutable();
            return true;
        }

        if (!settings.AllowCommonCuts)
            return false;

        // Compute exact merged right material span when AllowCommonCuts is true.
        double prevMergedStart = builder[0].StartMm;
        double mergedCursor = prevMergedStart + builder[0].LengthMm;
        double maxMergedRightMaterial = mergedCursor + partStates[bestParts[0]][bestOrients[0]].RightOvershootMm;
        for (int pos = 1; pos < n; pos++)
        {
            OrientationState prevState = partStates[bestParts[pos - 1]][bestOrients[pos - 1]];
            OrientationState currState = partStates[bestParts[pos]][bestOrients[pos]];
            TransitionEdge edge = EvaluateEdge(prevState, currState, settings);
            double conservativeSep = PreMergeSeparation(prevState, currState, edge, settings);
            double effectiveSep = edge.IsMated && edge.SeparationMm <= conservativeSep + LengthMath.EpsilonMm
                ? edge.SeparationMm
                : conservativeSep;

            double candidateStart = mergedCursor + effectiveSep;
            if (candidateStart < prevMergedStart)
                return false;
            if (candidateStart + currState.LeftClearanceMm < settings.EffectiveStartMm - LengthMath.EpsilonMm)
                return false;

            prevMergedStart = candidateStart;
            mergedCursor = candidateStart + builder[pos].LengthMm;
            double rightMat = mergedCursor + currState.RightOvershootMm;
            if (rightMat > maxMergedRightMaterial)
                maxMergedRightMaterial = rightMat;
        }

        if (!LengthMath.LessEquals(maxMergedRightMaterial, rightClampStartMm))
            return false;

        // Return pre-merge stations (mated boundaries enter at >= SeparationMm >= KerfMm, tucked
        // non-common-cut boundaries at their exact reqAdv + SeparationMm) so CommonCutMerger.Merge
        // compacts all mated boundaries cleanly inside [EffectiveStartMm, rightClampStartMm].
        reflowed = builder.MoveToImmutable();
        return true;
    }

    /// <summary>
    /// Station separation a boundary enters <see cref="CommonCutMerger"/> with. A mated boundary
    /// (common cuts enabled) enters conservatively at <c>max(SeparationMm, reqAdv + SeparationMm,
    /// shared separation)</c> so the merger pulls the shared cut together from a valid station; every
    /// other boundary is two separate cuts and enters at its exact clearance
    /// <c>reqAdv + SeparationMm</c> (negative for a profile tuck), which the merger preserves.
    /// </summary>
    private static double PreMergeSeparation(
        in OrientationState prevState,
        in OrientationState currState,
        in TransitionEdge edge,
        JobSettings settings)
    {
        double reqAdv = EndProfileMath.RequiredProfileAdvance(prevState.RightProfile, currState.LeftProfile);
        double separate = reqAdv + settings.SeparationMm;
        if (settings.AllowCommonCuts && edge.IsMated)
            return Math.Max(Math.Max(settings.SeparationMm, separate), edge.SeparationMm);

        return separate;
    }
}
