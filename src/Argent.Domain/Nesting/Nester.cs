using System.Collections.Immutable;
using System.Globalization;

namespace Argent.Domain;

/// <summary>
/// The constructive nesting core extracted from TubesT (ALGORITHM.md §3.2b/§3.5), reduced
/// to what Argent's product allows: parts are final cut lengths, the section is proven
/// identical, so the only remaining freedom is the axial station. Whole-fit only — a part
/// is never split, because the export contract is "transformed original part solids".
///
/// <para>Pipeline: reject unsupported preconditions → sort → per part, search every open
/// stock for a legal station (interval fit, eps 1e-6) → open a new stock when none fits →
/// build and validate the plan. The validator is the gate: an invalid plan throws rather
/// than being returned.</para>
/// </summary>
public static class Nester
{
    /// <summary>Nests one job. Deterministic for a given input and options.</summary>
    public static NestOutcome Nest(Job job, NestingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        options ??= new NestingOptions();
        if (options.RandomAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "RandomAttempts must be at least 1.");
        ValidateObjective(options.Objective);

        var definitions = job.Requests.ToDictionary(r => r.Definition.Id, r => r.Definition);
        IReadOnlyList<PartAxialOrientation> allowedOrientations = EndProfileMath.AllowedOrientations(job.CrossSection);
        var ends = job.Instances.ToDictionary(
            i => i.Id,
            i =>
            {
                ImportedPartDefinition def = definitions[i.DefinitionId];
                return (
                    Left: def.LeftEnd,
                    Right: def.RightEnd,
                    LeftProfile: def.LeftProfile,
                    RightProfile: def.RightProfile,
                    AllowedOrientations: allowedOrientations);
            });
        var tailEndInfos = job.Instances.ToDictionary(
            i => i.Id,
            i =>
            {
                ImportedPartDefinition def = definitions[i.DefinitionId];
                return new ClampTailOptimizer.PartEndInfo(
                    def.LeftEnd,
                    def.RightEnd,
                    def.LeftProfile,
                    def.RightProfile,
                    allowedOrientations,
                    def.LeftEndCleanSpanMm,
                    def.RightEndCleanSpanMm);
            });
        var lengths = new Dictionary<PartInstanceId, double>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);

        foreach (PartInstance instance in job.Instances)
        {
            ImportedPartDefinition definition = definitions[instance.DefinitionId];
            double? measured = definition.LengthMm;
            if (measured is double length && length > 0 && double.IsFinite(length))
                lengths[instance.Id] = length;
            else
                missing.Add(definition.Id.Value);
        }

        if (missing.Count > 0)
            return NestOutcome.Unsupported("no measured length for: " + string.Join(", ", missing));

        List<(PartInstance Instance, double Length)> descending = job.Instances
            .Select(i => (Instance: i, Length: lengths[i.Id]))
            .OrderByDescending(x => x.Length)
            .ThenBy(x => x.Instance.Id.Value, StringComparer.Ordinal)
            .ToList();

        return options.Strategy switch
        {
            NestStrategy.FirstFitDecreasing => RunJob(job, descending, FitMode.FirstFit, ends, tailEndInfos),
            NestStrategy.BestFitDecreasing => RunJob(job, descending, FitMode.BestFit, ends, tailEndInfos),
            NestStrategy.RandomizedBestFit => RunRandomized(job, descending, options, lengths, ends, tailEndInfos),
            NestStrategy.AutoBest => RunAutoBest(job, descending, options, lengths, ends, tailEndInfos),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.Strategy, "Unknown strategy."),
        };
    }

    /// <summary>
    /// Evaluates constructive strategies on the same job and options, returning one
    /// <see cref="StrategyBenchmark"/> per strategy. Set <paramref name="includeRandomized"/> to
    /// <c>false</c> to evaluate only the fast deterministic strategies (FFD + BFD).
    /// </summary>
    public static ImmutableArray<StrategyBenchmark> CompareAll(
        Job job,
        NestingOptions? options = null,
        bool includeRandomized = true)
    {
        ArgumentNullException.ThrowIfNull(job);
        options ??= new NestingOptions();
        if (options.RandomAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "RandomAttempts must be at least 1.");
        ValidateObjective(options.Objective);

        NestStrategy[] strategies = includeRandomized
            ? new[]
            {
                NestStrategy.FirstFitDecreasing,
                NestStrategy.BestFitDecreasing,
                NestStrategy.RandomizedBestFit,
            }
            : new[]
            {
                NestStrategy.FirstFitDecreasing,
                NestStrategy.BestFitDecreasing,
            };

        var builder = ImmutableArray.CreateBuilder<StrategyBenchmark>(strategies.Length);
        foreach (NestStrategy strategy in strategies)
        {
            NestOutcome outcome = Nest(job, options with { Strategy = strategy });
            builder.Add(ToBenchmark(strategy, job, outcome));
        }

        return builder.ToImmutable();
    }

    private readonly record struct PlanSlot(
        int TubeIndex, PartInstanceId InstanceId, double StartMm, double LengthMm,
        CommonCutPair? CommonCut, bool IsReversed = false, double RollDegrees = 0,
        bool IsTailPiece = false);

    /// <summary>One open bar: its fit state, stock length, and the inventory batch index it came from.</summary>
    private readonly record struct AllocatedTube(TubePlan Plan, double StockLengthMm, int BatchIndex);

    /// <summary>Mutable bar state used during cross-bar common-cut and clamp-tail compaction.</summary>
    private sealed class CompactedBar
    {
        public AllocatedTube Tube { get; set; }
        public ImmutableArray<MergeSlot> Slots { get; set; }

        public CompactedBar(AllocatedTube tube, ImmutableArray<MergeSlot> slots)
        {
            Tube = tube;
            Slots = slots;
        }

        public double UsedSpanMm => ComputeUsedSpan(Slots);
    }

    private static NestOutcome RunJob(
        Job job,
        List<(PartInstance Instance, double Length)> order,
        FitMode mode,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        var tubes = new List<AllocatedTube>();
        var placements = new List<PlanSlot>();
        var unplaced = new List<UnplacedPart>();

        // What the rack still has, per declared batch. int.MaxValue stays MaxValue: an unlimited
        // batch is never counted down to a shortage.
        int[] remaining = job.Settings.Inventory.Batches.Select(b => b.Count).ToArray();

        foreach ((PartInstance instance, double length) in order)
        {
            int chosen = -1;
            double chosenStart = 0;
            double chosenResidual = double.PositiveInfinity;

            for (int t = 0; t < tubes.Count; t++)
            {
                if (!tubes[t].Plan.TryFindStart(length, mode, out double start, out double residual))
                    continue;

                if (chosen < 0 || residual < chosenResidual - LengthMath.EpsilonMm)
                {
                    chosen = t;
                    chosenStart = start;
                    chosenResidual = residual;
                }

                if (mode == FitMode.FirstFit)
                    break;
            }

            if (chosen < 0)
            {
                if (!TryOpenStock(job, remaining, length, out int batch, out AllocatedTube tube, out double start, out string reason))
                {
                    unplaced.Add(new UnplacedPart(instance.Id, length, reason));
                    continue;
                }

                if (remaining[batch] != int.MaxValue)
                    remaining[batch]--;

                tubes.Add(tube);
                chosen = tubes.Count - 1;
                chosenStart = start;
            }

            tubes[chosen].Plan.Add(chosenStart, length);
            placements.Add(new PlanSlot(chosen, instance.Id, chosenStart, length, null));
        }

        var sequencerEnds = ends.ToDictionary(
            kvp => kvp.Key,
            kvp => (kvp.Value.Left, kvp.Value.Right, kvp.Value.LeftProfile, kvp.Value.RightProfile));

        if (placements.Count > 0)
        {
            var indexById = placements
                .Select((p, i) => (p.InstanceId, Index: i))
                .ToDictionary(x => x.InstanceId, x => x.Index);

            for (int t = 0; t < tubes.Count; t++)
            {
                List<PlanSlot> stockSlots = placements
                    .Where(p => p.TubeIndex == t)
                    .OrderBy(p => p.StartMm)
                    .ToList();
                if (stockSlots.Count == 0) continue;

                MergeSlot[] arrival = stockSlots
                    .Select(p => new MergeSlot(p.InstanceId, p.StartMm, p.LengthMm, null, p.IsReversed, 0, p.RollDegrees))
                    .ToArray();

                ImmutableArray<BarSequencer.SequencedBarSlot> sequenced = BarSequencer.Sequence(
                    arrival, tubes[t].StockLengthMm, job.Settings, job.CrossSection, sequencerEnds);

                MergeSlot[] mergeInput = sequenced
                    .Select(s => new MergeSlot(s.InstanceId, s.StartMm, s.LengthMm, null, s.IsReversed, 0, s.RollDegrees))
                    .ToArray();

                ImmutableArray<MergeSlot> finalSlots = job.Settings.AllowCommonCuts && mergeInput.Length >= 2
                    ? CommonCutMerger.Merge(mergeInput, ends, job.Settings.KerfMm, job.Settings.EffectiveStartMm)
                    : mergeInput.ToImmutableArray();

                for (int i = 0; i < finalSlots.Length; i++)
                {
                    MergeSlot updated = finalSlots[i];
                    int index = indexById[updated.InstanceId];
                    placements[index] = new PlanSlot(
                        t,
                        updated.InstanceId,
                        updated.StartMm,
                        updated.LengthMm,
                        updated.CommonCut,
                        updated.IsReversed,
                        updated.RollDegrees,
                        updated.IsTailPiece);
                }
            }
        }

        bool anyProfiledEnds = ends.Values.Any(e => !e.LeftProfile.IsConstant || !e.RightProfile.IsConstant);
        if (((job.Settings.AllowCommonCuts || anyProfiledEnds) && placements.Count > 0)
            || (job.Settings.ClampTailRecoveryActive && (placements.Count > 0 || unplaced.Count > 0)))
        {
            CompactAcrossBars(job, tubes, placements, unplaced, remaining, ends, sequencerEnds, tailEndInfos);
        }

        return Build(job, tubes, placements, unplaced.ToImmutableArray());
    }

    /// <summary>
    /// Deterministic cross-bar compaction post-pass (runs when <see cref="JobSettings.AllowCommonCuts"/>
    /// or <see cref="JobSettings.ClampTailRecoveryActive"/> is true):
    /// <list type="bullet">
    /// <item><b>Pass A (Unplaced rescue):</b> rescues unplaced parts onto existing bars using shared-cut savings and/or clamp tail recovery, and opens solo-tail bars for parts longer than <c>L − clamp</c> that fit <c>L</c>.</item>
    /// <item><b>Pass B (Whole-bar elimination):</b> atomically relocates every part from low-utilization/tail bars onto surviving bars (including shifting eligible parts into the clamp tail to free normal span), crediting freed rack supply.</item>
    /// <item><b>Pass C (Shortest-feasible rack downsizing):</b> swaps surviving bars onto strictly shorter available stock batches when their layout fits.</item>
    /// <item><b>Pass D (In-bar clamp tail recovery):</b> when clamp tail recovery is active, nests the best eligible part on remaining bars flush at <c>StockLengthMm</c> whenever doing so strictly reduces bar scrap or grows the reusable remnant.</item>
    /// </list>
    /// </summary>
    private static void CompactAcrossBars(
        Job job,
        List<AllocatedTube> tubes,
        List<PlanSlot> placements,
        List<UnplacedPart> unplaced,
        int[] remaining,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        var bars = new List<CompactedBar>(tubes.Count);
        for (int t = 0; t < tubes.Count; t++)
        {
            ImmutableArray<MergeSlot> barSlots = placements
                .Where(p => p.TubeIndex == t)
                .OrderBy(p => p.StartMm)
                .Select(p => new MergeSlot(p.InstanceId, p.StartMm, p.LengthMm, p.CommonCut, p.IsReversed, 0, p.RollDegrees, p.IsTailPiece))
                .ToImmutableArray();
            if (barSlots.Length > 0)
            {
                bars.Add(new CompactedBar(tubes[t], barSlots));
            }
        }

        if (bars.Count == 0 && (!job.Settings.ClampTailRecoveryActive || unplaced.Count == 0))
            return;

        // Pass A: Rescue unplaced parts onto existing bars (common cuts + clamp tail recovery).
        RescueUnplacedOntoExistingBars(job, bars, unplaced, ends, sequencerEnds, tailEndInfos);

        // When clamp tail recovery is active, a part longer than (L - D) that fits L as a clean tail
        // piece may still be unplaced; open the shortest rack bar that can take it, then rescue onto it.
        if (job.Settings.ClampTailRecoveryActive && unplaced.Count > 0)
        {
            if (TryOpenSoloTailBarsForUnplaced(job, bars, unplaced, remaining, tailEndInfos))
            {
                RescueUnplacedOntoExistingBars(job, bars, unplaced, ends, sequencerEnds, tailEndInfos);
            }
        }

        // Pass B: Eliminate whole bars by atomically relocating all parts onto surviving bars.
        bool anyBarEliminated = EliminateWholeBars(job, bars, remaining, ends, sequencerEnds, tailEndInfos);

        // If Pass B freed rack bars while unplaced parts still remain, try opening freed bars
        // and rescuing any remaining unplaced parts onto them.
        if (anyBarEliminated && unplaced.Count > 0)
        {
            TryPlaceUnplacedIntoFreedStock(job, bars, unplaced, remaining, ends, sequencerEnds, tailEndInfos);
            if (job.Settings.ClampTailRecoveryActive && unplaced.Count > 0)
                TryOpenSoloTailBarsForUnplaced(job, bars, unplaced, remaining, tailEndInfos);
            RescueUnplacedOntoExistingBars(job, bars, unplaced, ends, sequencerEnds, tailEndInfos);
        }

        // Pass C: Downsize surviving bars onto the shortest feasible available stock batch.
        DownsizeBarsToShorterBatches(job, bars, remaining, ends, sequencerEnds, tailEndInfos);

        // Pass D: In-bar clamp tail recovery on surviving bars to eliminate dead clamp scrap
        // (and/or extend reusable remnants) where strictly beneficial.
        if (job.Settings.ClampTailRecoveryActive)
        {
            OptimizeInBarTailRecovery(job, bars, ends, sequencerEnds, tailEndInfos);
        }

        // Rebuild tubes and placements from surviving compacted bars.
        tubes.Clear();
        placements.Clear();
        for (int t = 0; t < bars.Count; t++)
        {
            tubes.Add(bars[t].Tube);
            foreach (MergeSlot slot in bars[t].Slots)
            {
                placements.Add(new PlanSlot(
                    t,
                    slot.InstanceId,
                    slot.StartMm,
                    slot.LengthMm,
                    slot.CommonCut,
                    slot.IsReversed,
                    slot.RollDegrees,
                    slot.IsTailPiece));
            }
        }
    }

    private static bool TryOpenSoloTailBarsForUnplaced(
        Job job,
        List<CompactedBar> bars,
        List<UnplacedPart> unplaced,
        int[] remaining,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        bool openedAnyOverall = false;
        StockInventory inventory = job.Settings.Inventory;
        int[] batchesByLength = Enumerable.Range(0, inventory.Batches.Length)
            .OrderBy(i => inventory.Batches[i].LengthMm)
            .ThenBy(i => i)
            .ToArray();

        bool openedAny;
        do
        {
            openedAny = false;
            int[] candidateOrder = Enumerable.Range(0, unplaced.Count)
                .OrderByDescending(i => unplaced[i].LengthMm)
                .ThenBy(i => unplaced[i].InstanceId.Value, StringComparer.Ordinal)
                .ToArray();

            foreach (int uIdx in candidateOrder)
            {
                UnplacedPart candidate = unplaced[uIdx];
                ClampTailOptimizer.PartEndInfo info = tailEndInfos[candidate.InstanceId];

                foreach (int batch in batchesByLength)
                {
                    if (remaining[batch] <= 0)
                        continue;

                    double barLength = inventory.Batches[batch].LengthMm;
                    if (!TryNewTube(job.Settings, barLength, out TubePlan plan))
                        continue;

                    if (!ClampTailOptimizer.CanFitAsSoloTail(
                            candidate.LengthMm, info, barLength, job.Settings,
                            out ClampTailOptimizer.TailCandidate tail))
                    {
                        continue;
                    }

                    if (remaining[batch] != int.MaxValue)
                        remaining[batch]--;

                    var soloSlot = new MergeSlot(
                        candidate.InstanceId,
                        tail.StartMm,
                        candidate.LengthMm,
                        CommonCut: null,
                        IsReversed: tail.Orientation.IsReversed,
                        ProfileAdvanceMm: 0,
                        RollDegrees: tail.Orientation.NormalizedRollDegrees,
                        IsTailPiece: true);

                    bars.Add(new CompactedBar(
                        new AllocatedTube(plan, barLength, batch),
                        ImmutableArray.Create(soloSlot)));
                    unplaced.RemoveAt(uIdx);
                    openedAny = true;
                    openedAnyOverall = true;
                    break;
                }

                if (openedAny)
                    break;
            }
        }
        while (openedAny && unplaced.Count > 0);

        return openedAnyOverall;
    }

    private static void OptimizeInBarTailRecovery(
        Job job,
        List<CompactedBar> bars,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        for (int b = 0; b < bars.Count; b++)
        {
            if (bars[b].Slots.Any(s => s.IsTailPiece))
                continue;

            double barLength = bars[b].Tube.StockLengthMm;
            var currentAcc = ClampTailOptimizer.ComputeBarAccounting(bars[b].Slots, barLength, job.Settings);

            // Shop-floor policy: if the bar already has zero dead scrap (e.g. a contiguous
            // reusable remnant in the chuck or a 100% packed bar), keep the parts grouped at
            // the start rather than pulling a piece to the tail and creating a floating drop.
            if (currentAcc.WasteMm <= LengthMath.EpsilonMm)
                continue;

            int currentSharedCuts = bars[b].Slots.Count(s => s.CommonCut is not null);
            var parts = bars[b].Slots.Select(s => (s.InstanceId, s.LengthMm)).ToList();
            if (!TryLayoutBarWithTail(
                    parts, barLength, job, ends, sequencerEnds, tailEndInfos,
                    out ImmutableArray<MergeSlot> tailLayout, out _))
            {
                continue;
            }

            int newSharedCuts = tailLayout.Count(s => s.CommonCut is not null);
            if (newSharedCuts < currentSharedCuts)
                continue;

            double profileAdvBeforeTail = ComputeProfileAdvanceBeforeTail(tailLayout, ends);
            var newAcc = ClampTailOptimizer.ComputeBarAccounting(tailLayout, barLength, job.Settings, profileAdvBeforeTail);

            if (newAcc.WasteMm < currentAcc.WasteMm - LengthMath.EpsilonMm)
            {
                bars[b].Slots = tailLayout;
            }
        }
    }

    private static void RescueUnplacedOntoExistingBars(
        Job job,
        List<CompactedBar> bars,
        List<UnplacedPart> unplaced,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        if (unplaced.Count == 0 || bars.Count == 0)
            return;

        bool rescuedAny;
        do
        {
            rescuedAny = false;
            int[] candidateOrder = Enumerable.Range(0, unplaced.Count)
                .OrderByDescending(i => unplaced[i].LengthMm)
                .ThenBy(i => unplaced[i].InstanceId.Value, StringComparer.Ordinal)
                .ToArray();

            foreach (int uIdx in candidateOrder)
            {
                UnplacedPart candidate = unplaced[uIdx];
                int bestBar = -1;
                ImmutableArray<MergeSlot> bestMerged = default;
                (double DeltaUsed, double Leftover, int BarIndex) bestScore = default;

                for (int b = 0; b < bars.Count; b++)
                {
                    var parts = new List<(PartInstanceId InstanceId, double LengthMm)>(bars[b].Slots.Length + 1);
                    foreach (MergeSlot s in bars[b].Slots)
                        parts.Add((s.InstanceId, s.LengthMm));
                    parts.Add((candidate.InstanceId, candidate.LengthMm));

                    if (!TryLayoutBar(
                            parts, bars[b].Tube.StockLengthMm, job, ends, sequencerEnds, tailEndInfos,
                            out ImmutableArray<MergeSlot> merged, out double usedSpan))
                    {
                        continue;
                    }

                    double deltaUsed = Math.Round(usedSpan - bars[b].UsedSpanMm, 6);
                    var acc = ClampTailOptimizer.ComputeBarAccounting(
                        merged, bars[b].Tube.StockLengthMm, job.Settings, ComputeProfileAdvanceBeforeTail(merged, ends));
                    double leftover = Math.Round(acc.LeftoverMm, 6);
                    var score = (deltaUsed, leftover, b);

                    if (bestBar < 0 || score.CompareTo(bestScore) < 0)
                    {
                        bestBar = b;
                        bestMerged = merged;
                        bestScore = score;
                    }
                }

                if (bestBar >= 0)
                {
                    bars[bestBar].Slots = bestMerged;
                    unplaced.RemoveAt(uIdx);
                    rescuedAny = true;
                    break;
                }
            }
        }
        while (rescuedAny && unplaced.Count > 0);
    }

    private static bool EliminateWholeBars(
        Job job,
        List<CompactedBar> bars,
        int[] remaining,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        bool anyEliminatedOverall = false;
        if (bars.Count < 2)
            return false;

        bool eliminatedAny;
        do
        {
            eliminatedAny = false;
            int[] candidateOrder = Enumerable.Range(0, bars.Count)
                .OrderBy(i =>
                {
                    double usable = job.Settings.UsableLengthFor(bars[i].Tube.StockLengthMm);
                    return usable > 0 ? Math.Round(bars[i].UsedSpanMm / usable, 6) : 1.0;
                })
                .ThenByDescending(i => bars[i].Tube.StockLengthMm)
                .ThenByDescending(i => i)
                .ToArray();

            foreach (int c in candidateOrder)
            {
                var partsToRelocate = bars[c].Slots
                    .Select(s => (s.InstanceId, s.LengthMm))
                    .OrderByDescending(p => p.LengthMm)
                    .ThenBy(p => p.InstanceId.Value, StringComparer.Ordinal)
                    .ToList();

                var tentative = new Dictionary<int, ImmutableArray<MergeSlot>>();
                bool allRelocated = true;

                foreach ((PartInstanceId partId, double partLen) in partsToRelocate)
                {
                    int bestTarget = -1;
                    ImmutableArray<MergeSlot> bestMerged = default;
                    (double DeltaUsed, double Leftover, int BarIndex) bestScore = default;

                    for (int t = 0; t < bars.Count; t++)
                    {
                        if (t == c) continue;

                        ImmutableArray<MergeSlot> targetSlots = tentative.TryGetValue(t, out ImmutableArray<MergeSlot> updated)
                            ? updated
                            : bars[t].Slots;

                        var parts = new List<(PartInstanceId InstanceId, double LengthMm)>(targetSlots.Length + 1);
                        foreach (MergeSlot s in targetSlots)
                            parts.Add((s.InstanceId, s.LengthMm));
                        parts.Add((partId, partLen));

                        if (!TryLayoutBar(
                                parts, bars[t].Tube.StockLengthMm, job, ends, sequencerEnds, tailEndInfos,
                                out ImmutableArray<MergeSlot> merged, out double usedSpan))
                        {
                            continue;
                        }

                        double oldUsed = ComputeUsedSpan(targetSlots);
                        double deltaUsed = Math.Round(usedSpan - oldUsed, 6);
                        var acc = ClampTailOptimizer.ComputeBarAccounting(
                            merged, bars[t].Tube.StockLengthMm, job.Settings, ComputeProfileAdvanceBeforeTail(merged, ends));
                        double leftover = Math.Round(acc.LeftoverMm, 6);
                        var score = (deltaUsed, leftover, t);

                        if (bestTarget < 0 || score.CompareTo(bestScore) < 0)
                        {
                            bestTarget = t;
                            bestMerged = merged;
                            bestScore = score;
                        }
                    }

                    if (bestTarget < 0)
                    {
                        allRelocated = false;
                        break;
                    }

                    tentative[bestTarget] = bestMerged;
                }

                if (!allRelocated)
                    continue;

                // Atomic commit: update all target bars, credit freed batch, and drop emptied bar.
                foreach (KeyValuePair<int, ImmutableArray<MergeSlot>> kvp in tentative)
                {
                    bars[kvp.Key].Slots = kvp.Value;
                }

                int freedBatch = bars[c].Tube.BatchIndex;
                if (remaining[freedBatch] != int.MaxValue)
                    remaining[freedBatch]++;

                bars.RemoveAt(c);
                eliminatedAny = true;
                anyEliminatedOverall = true;
                break;
            }
        }
        while (eliminatedAny && bars.Count >= 2);

        return anyEliminatedOverall;
    }

    private static void TryPlaceUnplacedIntoFreedStock(
        Job job,
        List<CompactedBar> bars,
        List<UnplacedPart> unplaced,
        int[] remaining,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        bool openedAny;
        do
        {
            openedAny = false;
            int[] candidateOrder = Enumerable.Range(0, unplaced.Count)
                .OrderByDescending(i => unplaced[i].LengthMm)
                .ThenBy(i => unplaced[i].InstanceId.Value, StringComparer.Ordinal)
                .ToArray();

            foreach (int uIdx in candidateOrder)
            {
                UnplacedPart candidate = unplaced[uIdx];
                if (!TryOpenStock(job, remaining, candidate.LengthMm, out int batch, out AllocatedTube tube, out _, out _))
                    continue;

                var singlePart = new[] { (candidate.InstanceId, candidate.LengthMm) };
                if (!TryLayoutBar(
                        singlePart, tube.StockLengthMm, job, ends, sequencerEnds, tailEndInfos,
                        out ImmutableArray<MergeSlot> merged, out _))
                {
                    continue;
                }

                if (remaining[batch] != int.MaxValue)
                    remaining[batch]--;

                bars.Add(new CompactedBar(tube, merged));
                unplaced.RemoveAt(uIdx);
                openedAny = true;
                break;
            }
        }
        while (openedAny && unplaced.Count > 0);
    }

    private static void DownsizeBarsToShorterBatches(
        Job job,
        List<CompactedBar> bars,
        int[] remaining,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        StockInventory inventory = job.Settings.Inventory;
        if (inventory.Batches.Length <= 1 || bars.Count == 0)
            return;

        int[] batchesByLength = Enumerable.Range(0, inventory.Batches.Length)
            .OrderBy(i => inventory.Batches[i].LengthMm)
            .ThenBy(i => i)
            .ToArray();

        bool downsizedAny;
        do
        {
            downsizedAny = false;
            int[] barOrder = Enumerable.Range(0, bars.Count)
                .OrderBy(i => Math.Round(bars[i].UsedSpanMm, 6))
                .ThenByDescending(i => bars[i].Tube.StockLengthMm)
                .ThenBy(i => i)
                .ToArray();

            foreach (int b in barOrder)
            {
                double currentLength = bars[b].Tube.StockLengthMm;
                int currentBatch = bars[b].Tube.BatchIndex;
                var parts = bars[b].Slots
                    .Select(s => (s.InstanceId, s.LengthMm))
                    .ToList();

                foreach (int candBatch in batchesByLength)
                {
                    double candLength = inventory.Batches[candBatch].LengthMm;
                    if (candLength >= currentLength - LengthMath.EpsilonMm)
                        break;

                    if (remaining[candBatch] <= 0)
                        continue;

                    if (!TryNewTube(job.Settings, candLength, out TubePlan candPlan))
                        continue;

                    if (!TryLayoutBar(
                            parts, candLength, job, ends, sequencerEnds, tailEndInfos,
                            out ImmutableArray<MergeSlot> merged, out _))
                    {
                        continue;
                    }

                    if (remaining[currentBatch] != int.MaxValue)
                        remaining[currentBatch]++;
                    if (remaining[candBatch] != int.MaxValue)
                        remaining[candBatch]--;

                    bars[b].Tube = new AllocatedTube(candPlan, candLength, candBatch);
                    bars[b].Slots = merged;
                    downsizedAny = true;
                    break;
                }

                if (downsizedAny)
                    break;
            }
        }
        while (downsizedAny);
    }

    private static bool TryLayoutBar(
        IReadOnlyList<(PartInstanceId InstanceId, double LengthMm)> parts,
        double stockLengthMm,
        Job job,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos,
        out ImmutableArray<MergeSlot> mergedSlots,
        out double usedSpanMm)
    {
        if (TrySequenceAndMergeBar(parts, stockLengthMm, job, ends, sequencerEnds, out mergedSlots, out usedSpanMm))
            return true;

        if (job.Settings.ClampTailRecoveryActive
            && TryLayoutBarWithTail(parts, stockLengthMm, job, ends, sequencerEnds, tailEndInfos, out mergedSlots, out usedSpanMm))
        {
            return true;
        }

        mergedSlots = ImmutableArray<MergeSlot>.Empty;
        usedSpanMm = 0;
        return false;
    }

    private static bool TryLayoutBarWithTail(
        IReadOnlyList<(PartInstanceId InstanceId, double LengthMm)> parts,
        double stockLengthMm,
        Job job,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos,
        out ImmutableArray<MergeSlot> bestSlots,
        out double bestUsedSpanMm)
    {
        bestSlots = ImmutableArray<MergeSlot>.Empty;
        bestUsedSpanMm = 0;

        if (!job.Settings.ClampTailRecoveryActive || parts.Count == 0)
            return false;

        bool found = false;
        (double WasteMm, double NegRemnantMm, int NegSharedCuts, double TailLenMm, int TailReversed, string TailId) bestKey = default;

        for (int idx = 0; idx < parts.Count; idx++)
        {
            (PartInstanceId tailId, double tailLen) = parts[idx];
            ClampTailOptimizer.PartEndInfo tailInfo = tailEndInfos[tailId];
            if (ClampTailOptimizer.FindValidTailOrientations(tailLen, tailInfo, stockLengthMm, job.Settings).Count == 0)
                continue;

            ImmutableArray<MergeSlot> bodySlots;
            if (parts.Count == 1)
            {
                bodySlots = ImmutableArray<MergeSlot>.Empty;
            }
            else
            {
                var bodyParts = new List<(PartInstanceId InstanceId, double LengthMm)>(parts.Count - 1);
                for (int j = 0; j < parts.Count; j++)
                {
                    if (j != idx)
                        bodyParts.Add(parts[j]);
                }

                if (!TrySequenceAndMergeBar(bodyParts, stockLengthMm, job, ends, sequencerEnds, out bodySlots, out _))
                    continue;
            }

            if (!ClampTailOptimizer.TryAttachTail(
                    bodySlots, tailId, tailLen, stockLengthMm, job.Settings, tailEndInfos,
                    out MergeSlot tailSlot))
            {
                continue;
            }

            ImmutableArray<MergeSlot> combined = bodySlots.Add(tailSlot);
            var acc = ClampTailOptimizer.ComputeBarAccounting(
                combined, stockLengthMm, job.Settings, ComputeProfileAdvanceBeforeTail(combined, ends));
            int sharedCuts = combined.Count(s => s.CommonCut is not null);
            var key = (
                WasteMm: Math.Round(acc.WasteMm, 6),
                NegRemnantMm: -Math.Round(acc.RemnantMm, 6),
                NegSharedCuts: -sharedCuts,
                TailLenMm: Math.Round(tailLen, 6),
                TailReversed: tailSlot.IsReversed ? 1 : 0,
                TailId: tailId.Value);

            if (!found || key.CompareTo(bestKey) < 0)
            {
                found = true;
                bestKey = key;
                bestSlots = combined;
                bestUsedSpanMm = ComputeUsedSpan(combined);
            }
        }

        return found;
    }

    private static bool TrySequenceAndMergeBar(
        IReadOnlyList<(PartInstanceId InstanceId, double LengthMm)> parts,
        double stockLengthMm,
        Job job,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile)> sequencerEnds,
        out ImmutableArray<MergeSlot> mergedSlots,
        out double usedSpanMm)
    {
        mergedSlots = ImmutableArray<MergeSlot>.Empty;
        usedSpanMm = 0;

        if (parts.Count == 0)
            return false;

        JobSettings settings = job.Settings;
        double rightClampStartMm = settings.RightClampStartFor(stockLengthMm);
        if (!double.IsFinite(rightClampStartMm) || rightClampStartMm <= settings.EffectiveStartMm)
            return false;

        var arrival = new MergeSlot[parts.Count];
        double cursor = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            (PartInstanceId id, double len) = parts[i];
            var info = ends[id];
            double startMm;
            if (i == 0)
            {
                double leftClearance = EndProfileMath.LeftStockClearance(info.LeftProfile);
                startMm = Math.Max(settings.EffectiveStartMm, settings.EffectiveStartMm - leftClearance);
            }
            else
            {
                var prevInfo = ends[parts[i - 1].InstanceId];
                double reqAdv = EndProfileMath.RequiredProfileAdvance(prevInfo.RightProfile, info.LeftProfile);
                double separate = reqAdv + settings.SeparationMm;

                // A boundary that can share a cut enters conservatively (the merger pulls it
                // together); every other boundary is two separate cuts at its exact clearance
                // reqAdv + SeparationMm, negative when the ends tuck (profile interlock).
                bool canShare = settings.AllowCommonCuts
                    && ((prevInfo.Right is SquareEndCut && info.Left is SquareEndCut)
                        || EndProfileMath.TryCheckSharedCutMating(
                            prevInfo.Right, prevInfo.RightProfile,
                            info.Left, info.LeftProfile,
                            settings.KerfMm).CanMate);
                double sep = canShare ? Math.Max(settings.SeparationMm, separate) : separate;
                startMm = cursor + sep;
                if (startMm <= arrival[i - 1].StartMm + LengthMath.EpsilonMm)
                    return false;
            }

            arrival[i] = new MergeSlot(id, startMm, len, null, IsReversed: false, ProfileAdvanceMm: 0, RollDegrees: 0);
            cursor = startMm + len;
        }

        ImmutableArray<BarSequencer.SequencedBarSlot> sequenced = BarSequencer.Sequence(
            arrival, stockLengthMm, settings, job.CrossSection, sequencerEnds);

        MergeSlot[] mergeInput = sequenced
            .Select(s => new MergeSlot(s.InstanceId, s.StartMm, s.LengthMm, null, s.IsReversed, 0, s.RollDegrees))
            .ToArray();

        ImmutableArray<MergeSlot> candidate = settings.AllowCommonCuts && mergeInput.Length >= 2
            ? CommonCutMerger.Merge(mergeInput, ends, settings.KerfMm, settings.EffectiveStartMm)
            : mergeInput.ToImmutableArray();

        if (!IsBarPlacementValid(candidate, stockLengthMm, settings, ends))
            return false;

        mergedSlots = candidate;
        usedSpanMm = ComputeUsedSpan(candidate);
        return true;
    }

    private static bool IsBarPlacementValid(
        ImmutableArray<MergeSlot> slots,
        double stockLengthMm,
        JobSettings settings,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends)
    {
        if (slots.IsDefaultOrEmpty)
            return false;

        double rightClampStartMm = settings.RightClampStartFor(stockLengthMm);
        double previousEnd = double.NegativeInfinity;
        EndCut? previousRightCut = null;
        EndProfile previousRightProfile = EndProfile.Constant;

        for (int i = 0; i < slots.Length; i++)
        {
            MergeSlot slot = slots[i];
            if (!double.IsFinite(slot.StartMm) || slot.StartMm < 0)
                return false;

            if (i > 0 && slot.StartMm < slots[i - 1].StartMm)
                return false;

            var info = ends[slot.InstanceId];
            (EndCut effectiveLeftCut, EndCut effectiveRightCut, EndProfile effectiveLeftProfile, EndProfile effectiveRightProfile) =
                EndProfileMath.TransformEnds(
                    info.Left, info.Right,
                    info.LeftProfile, info.RightProfile,
                    slot.IsReversed, slot.RollDegrees);

            double leftMaterial = slot.StartMm + EndProfileMath.LeftStockClearance(effectiveLeftProfile);
            if (leftMaterial < settings.EffectiveStartMm - LengthMath.EpsilonMm)
                return false;

            double rightMaterial = slot.StartMm + slot.LengthMm + EndProfileMath.RightStockOvershoot(effectiveRightProfile);
            if (!LengthMath.LessEquals(rightMaterial, rightClampStartMm))
                return false;

            if (i > 0)
            {
                double actual = slot.StartMm - previousEnd;
                double profileAdvance = EndProfileMath.RequiredProfileAdvance(previousRightProfile, effectiveLeftProfile);
                double required;
                if (slot.CommonCut is not null)
                {
                    if (previousRightCut is SquareEndCut && effectiveLeftCut is SquareEndCut)
                    {
                        required = profileAdvance + settings.KerfMm;
                    }
                    else if (previousRightCut is not null)
                    {
                        MiterMatingResult mating = EndProfileMath.TryCheckSharedCutMating(
                            previousRightCut, previousRightProfile,
                            effectiveLeftCut, effectiveLeftProfile,
                            settings.KerfMm);
                        if (!mating.CanMate)
                            return false;
                        required = mating.ProfileAdvanceMm + mating.AxialKerfMm;
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    required = profileAdvance + settings.SeparationMm;
                }

                if (!LengthMath.GreaterEquals(actual, required))
                    return false;
            }

            if (slot.CommonCut is CommonCutPair pair)
            {
                if (i == 0
                    || slots[i - 1].InstanceId != pair.PartnerId
                    || pair.ThisEnd != PartEnd.Left
                    || pair.PartnerEnd != PartEnd.Right
                    || previousRightCut is null)
                {
                    return false;
                }

                bool compatible =
                    (previousRightCut is SquareEndCut && effectiveLeftCut is SquareEndCut)
                    || EndProfileMath.TryCheckSharedCutMating(
                        previousRightCut, previousRightProfile,
                        effectiveLeftCut, effectiveLeftProfile,
                        settings.KerfMm).CanMate;
                if (!compatible)
                    return false;
            }

            previousRightCut = effectiveRightCut;
            previousRightProfile = effectiveRightProfile;
            previousEnd = slot.StartMm + slot.LengthMm;
        }

        return true;
    }

    private static double ComputeUsedSpan(ImmutableArray<MergeSlot> slots)
    {
        if (slots.IsDefaultOrEmpty)
            return 0;

        double used = slots[0].LengthMm;
        for (int i = 1; i < slots.Length; i++)
        {
            double gap = slots[i].StartMm - (slots[i - 1].StartMm + slots[i - 1].LengthMm);
            if (i == slots.Length - 1 && slots[i].IsTailPiece && slots[i].CommonCut is null)
            {
                // Exclude the empty intermediate drop before a flush tail piece so bar scoring
                // reflects actual steel consumed, not the empty space up to the chuck.
                used += slots[i].LengthMm + Math.Min(0, gap);
            }
            else
            {
                used += slots[i].LengthMm + gap;
            }
        }

        return used;
    }

    private static double ComputeProfileAdvanceBeforeTail(
        IReadOnlyList<MergeSlot> slots,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends)
    {
        if (slots.Count < 2 || !slots[^1].IsTailPiece)
            return 0;

        MergeSlot prev = slots[^2];
        MergeSlot tail = slots[^1];
        if (!ends.TryGetValue(prev.InstanceId, out var prevInfo) || !ends.TryGetValue(tail.InstanceId, out var tailInfo))
            return 0;

        (_, _, _, EndProfile prevRight) = EndProfileMath.TransformEnds(
            prevInfo.Left, prevInfo.Right, prevInfo.LeftProfile, prevInfo.RightProfile,
            prev.IsReversed, prev.RollDegrees);
        (_, _, EndProfile tailLeft, _) = EndProfileMath.TransformEnds(
            tailInfo.Left, tailInfo.Right, tailInfo.LeftProfile, tailInfo.RightProfile,
            tail.IsReversed, tail.RollDegrees);

        return EndProfileMath.RequiredProfileAdvance(prevRight, tailLeft);
    }

    private static double ComputeProfileAdvanceBeforeTail(
        IReadOnlyList<MergeSlot> slots,
        IReadOnlyDictionary<PartInstanceId, ImportedPartDefinition> definitionsByInstance)
    {
        if (slots.Count < 2 || !slots[^1].IsTailPiece)
            return 0;

        MergeSlot prev = slots[^2];
        MergeSlot tail = slots[^1];
        if (!definitionsByInstance.TryGetValue(prev.InstanceId, out ImportedPartDefinition? prevDef)
            || !definitionsByInstance.TryGetValue(tail.InstanceId, out ImportedPartDefinition? tailDef))
        {
            return 0;
        }

        (_, _, _, EndProfile prevRight) = EndProfileMath.TransformEnds(
            prevDef.LeftEnd, prevDef.RightEnd, prevDef.LeftProfile, prevDef.RightProfile,
            prev.IsReversed, prev.RollDegrees);
        (_, _, EndProfile tailLeft, _) = EndProfileMath.TransformEnds(
            tailDef.LeftEnd, tailDef.RightEnd, tailDef.LeftProfile, tailDef.RightProfile,
            tail.IsReversed, tail.RollDegrees);

        return EndProfileMath.RequiredProfileAdvance(prevRight, tailLeft);
    }

    /// <summary>
    /// Opens a bar from the rack. The shortest bar that can physically take the part and still has
    /// stock wins: a workshop uses the offcut before cutting a new full bar, so the preference is
    /// by bar length and never by the inventory's declaration order.
    ///
    /// <para>When nothing can be opened the reason names the shortage — every bar that could have
    /// taken the part is used up, or the part is longer than the longest bar. A part is never
    /// placed on a bar the rack does not have.</para>
    /// </summary>
    private static bool TryOpenStock(
        Job job,
        int[] remaining,
        double partLengthMm,
        out int openedBatch,
        out AllocatedTube tube,
        out double startMm,
        out string reason)
    {
        openedBatch = -1;
        tube = default;
        startMm = 0;
        reason = string.Empty;

        StockInventory inventory = job.Settings.Inventory;

        // Ascending by bar length; a stable tie-break keeps the plan deterministic when two
        // batches are (illegally) the same length.
        var feasible = new List<(int Batch, TubePlan Plan, double Start)>(inventory.Batches.Length);
        foreach (int batch in Enumerable.Range(0, inventory.Batches.Length)
                     .OrderBy(i => inventory.Batches[i].LengthMm)
                     .ThenBy(i => i))
        {
            if (!TryNewTube(job.Settings, inventory.Batches[batch].LengthMm, out TubePlan plan))
                continue;
            if (plan.TryFindStart(partLengthMm, FitMode.FirstFit, out double start, out _))
                feasible.Add((batch, plan, start));
        }

        foreach ((int batch, TubePlan plan, double start) in feasible)
        {
            if (remaining[batch] <= 0)
                continue;

            openedBatch = batch;
            tube = new AllocatedTube(plan, inventory.Batches[batch].LengthMm, batch);
            startMm = start;
            return true;
        }

        reason = feasible.Count == 0
            ? TooLongReason(job.Settings, inventory, partLengthMm)
            : "no stock available: " + inventory.DescribeExhausted();
        return false;
    }

    /// <summary>A fresh bar of the given length, or false when the settings leave it no usable span.</summary>
    private static bool TryNewTube(JobSettings settings, double stockLengthMm, out TubePlan plan)
    {
        plan = null!;

        double usableEnd = settings.RightClampStartFor(stockLengthMm);
        if (!double.IsFinite(usableEnd) || usableEnd <= settings.EffectiveStartMm)
            return false;

        plan = new TubePlan(settings.EffectiveStartMm, usableEnd, settings.InterPartGapMm, settings.KerfMm);
        return true;
    }

    /// <summary>"This part fits no bar we have, and the longest one is N mm."</summary>
    private static string TooLongReason(JobSettings settings, StockInventory inventory, double partLengthMm)
    {
        if (inventory.IsEmpty)
            return "no stock available: " + inventory.DescribeExhausted();

        double longest = inventory.LongestMm;
        return
            $"part length {partLengthMm.ToString("F3", CultureInfo.InvariantCulture)} mm does not fit any stock: " +
            $"the longest bar is {longest.ToString("0.###", CultureInfo.InvariantCulture)} mm " +
            $"(usable span {settings.UsableLengthFor(longest).ToString("F3", CultureInfo.InvariantCulture)} mm)";
    }

    private static NestOutcome RunAutoBest(
        Job job,
        List<(PartInstance Instance, double Length)> descending,
        NestingOptions options,
        IReadOnlyDictionary<PartInstanceId, double> lengths,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        NestOutcome best = RunJob(job, descending, FitMode.FirstFit, ends, tailEndInfos);
        (int Unplaced, int Stocks, double Primary, double Secondary) bestScore =
            Score(best, job, lengths, options.Objective);

        NestOutcome bestFit = RunJob(job, descending, FitMode.BestFit, ends, tailEndInfos);
        (int Unplaced, int Stocks, double Primary, double Secondary) bestFitScore =
            Score(bestFit, job, lengths, options.Objective);
        if (bestFitScore.CompareTo(bestScore) < 0)
        {
            best = bestFit;
            bestScore = bestFitScore;
        }

        NestOutcome randomized = RunRandomized(job, descending, options, lengths, ends, tailEndInfos);
        (int Unplaced, int Stocks, double Primary, double Secondary) randomizedScore =
            Score(randomized, job, lengths, options.Objective);
        if (randomizedScore.CompareTo(bestScore) < 0)
        {
            best = randomized;
        }

        return best;
    }

    private static NestOutcome RunRandomized(
        Job job,
        List<(PartInstance Instance, double Length)> descending,
        NestingOptions options,
        IReadOnlyDictionary<PartInstanceId, double> lengths,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends,
        IReadOnlyDictionary<PartInstanceId, ClampTailOptimizer.PartEndInfo> tailEndInfos)
    {
        // Attempt 0 is the deterministic best-fit plan, so the randomized variant can
        // never be worse than the strategy it extends.
        NestOutcome best = RunJob(job, descending, FitMode.BestFit, ends, tailEndInfos);
        (int Unplaced, int Stocks, double Primary, double Secondary) bestScore =
            Score(best, job, lengths, options.Objective);

        var attemptOrder = descending.ToList();
        for (int attempt = 1; attempt < options.RandomAttempts; attempt++)
        {
            var random = new Random(unchecked(options.Seed * 31 + attempt));
            for (int i = attemptOrder.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (attemptOrder[i], attemptOrder[j]) = (attemptOrder[j], attemptOrder[i]);
            }

            NestOutcome candidate = RunJob(job, attemptOrder, FitMode.BestFit, ends, tailEndInfos);
            (int Unplaced, int Stocks, double Primary, double Secondary) score =
                Score(candidate, job, lengths, options.Objective);
            if (score.CompareTo(bestScore) < 0)
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    private static (int Unplaced, int Stocks, double Primary, double Secondary) Score(
        NestOutcome outcome,
        Job job,
        IReadOnlyDictionary<PartInstanceId, double> lengths,
        NestObjective objective)
    {
        if (outcome.Result is null)
            return (int.MaxValue, int.MaxValue, double.PositiveInfinity, double.PositiveInfinity);

        double waste = 0;
        double maxLeftover = 0;
        foreach (StockResult stock in outcome.Result.Stocks)
        {
            double leftover;
            if (job.Settings.ClampTailRecoveryActive)
            {
                leftover = stock.LeftoverMm;
                waste += stock.WasteMm + (stock.HasTailPiece ? 0 : job.Settings.RightClampDeadzoneMm);
            }
            else
            {
                double used = stock.Placements.Max(p => p.StartXMm + lengths[p.InstanceId])
                              - stock.Placements.Min(p => p.StartXMm);

                // A mixed rack wastes against each bar's own span, not the run's reference length.
                double usable = stock.StockLengthMm > 0
                    ? job.Settings.UsableLengthFor(stock.StockLengthMm)
                    : job.Settings.UsableLengthMm;
                leftover = Math.Max(0, usable - used);
                waste += leftover;
            }

            if (leftover > maxLeftover)
                maxLeftover = leftover;
        }

        double roundedWaste = Math.Round(waste, 6);
        double roundedMaxLeftover = Math.Round(maxLeftover, 6);

        return objective switch
        {
            NestObjective.MinimizeStocks =>
                (outcome.Result.UnplacedInstanceIds.Length, outcome.Result.Stocks.Length, roundedWaste, 0.0),
            NestObjective.MaximizeLongestRemnant =>
                (outcome.Result.UnplacedInstanceIds.Length, outcome.Result.Stocks.Length, -roundedMaxLeftover, roundedWaste),
            _ => throw new ArgumentOutOfRangeException(nameof(objective), objective, "Unknown objective."),
        };
    }

    private static StrategyBenchmark ToBenchmark(NestStrategy strategy, Job job, NestOutcome outcome)
    {
        if (outcome.Result is null)
        {
            return new StrategyBenchmark(
                strategy,
                Stocks: 0,
                Unplaced: job.Instances.Length,
                Utilization: 0,
                LongestRemnantMm: 0,
                TotalWasteMm: 0);
        }

        ImmutableArray<StockResult> stocks = outcome.Result.Stocks;
        double totalWaste = 0;
        double longestRemnant = 0;
        double used = 0;
        double capacity = 0;

        foreach (StockResult stock in stocks)
        {
            double usable = stock.StockLengthMm > 0
                ? job.Settings.UsableLengthFor(stock.StockLengthMm)
                : job.Settings.UsableLengthMm;
            double effectiveCapacity = usable + stock.RecoveredClampMm;
            capacity += effectiveCapacity;
            totalWaste += stock.LeftoverMm;
            used += Math.Max(0, effectiveCapacity - stock.LeftoverMm);
            if (stock.LeftoverMm > longestRemnant)
                longestRemnant = stock.LeftoverMm;
        }

        double utilization = capacity <= 0 ? 0 : used / capacity;

        return new StrategyBenchmark(
            strategy,
            Stocks: stocks.Length,
            Unplaced: outcome.Result.UnplacedInstanceIds.Length,
            Utilization: utilization,
            LongestRemnantMm: longestRemnant,
            TotalWasteMm: totalWaste);
    }

    private static void ValidateObjective(NestObjective objective)
    {
        if (objective is not (NestObjective.MinimizeStocks or NestObjective.MaximizeLongestRemnant))
            throw new ArgumentOutOfRangeException(nameof(objective), objective, "Unknown objective.");
    }

    private static NestOutcome Build(
        Job job,
        List<AllocatedTube> tubes,
        List<PlanSlot> placements,
        ImmutableArray<UnplacedPart> unplaced)
    {
        JobSettings settings = job.Settings;
        var definitions = job.Requests.ToDictionary(r => r.Definition.Id, r => r.Definition);
        var definitionsByInstance = job.Instances.ToDictionary(inst => inst.Id, inst => definitions[inst.DefinitionId]);
        var stocks = new List<StockResult>(tubes.Count);
        for (int t = 0; t < tubes.Count; t++)
        {
            List<PlanSlot> slots = placements
                .Where(p => p.TubeIndex == t)
                .OrderBy(p => p.StartMm)
                .ToList();

            List<Placement> stockPlacements = slots
                .Select(p => new Placement(
                    p.InstanceId,
                    PlacementTransform.StockFrame(p.StartMm, p.LengthMm, p.IsReversed, p.RollDegrees),
                    p.CommonCut,
                    p.StartMm,
                    p.IsReversed,
                    p.RollDegrees,
                    p.IsTailPiece))
                .ToList();

            double stockLengthMm = tubes[t].StockLengthMm;
            var mergeSlots = slots
                .Select(s => new MergeSlot(s.InstanceId, s.StartMm, s.LengthMm, s.CommonCut, s.IsReversed, 0, s.RollDegrees, s.IsTailPiece))
                .ToArray();

            double tailProfileAdv = ComputeProfileAdvanceBeforeTail(mergeSlots, definitionsByInstance);
            var accounting = ClampTailOptimizer.ComputeBarAccounting(mergeSlots, stockLengthMm, settings, tailProfileAdv);

            stocks.Add(new StockResult(
                stocks.Count + 1,
                stockPlacements,
                stockLengthMm,
                accounting.LeftoverMm,
                accounting.RemnantMm,
                accounting.WasteMm,
                accounting.IntermediateGapStartMm,
                accounting.IntermediateGapMm,
                accounting.RecoveredClampMm));
        }

        // The plan may never claim more bars than the rack declared: consumption is derived from
        // the stocks, so this is the one place a mis-accounted batch could hide.
        foreach (IGrouping<double, StockResult> byLength in stocks.GroupBy(s => s.StockLengthMm))
        {
            StockBatch? batch = settings.Inventory.Batches.FirstOrDefault(b => b.LengthMm == byLength.Key);
            if (batch is null)
            {
                throw new InvalidOperationException(
                    $"nesting opened a {byLength.Key} mm bar that the inventory does not declare");
            }

            if (!batch.IsUnlimited && byLength.Count() > batch.Count)
            {
                throw new InvalidOperationException(
                    $"nesting consumed {byLength.Count()} bars of {byLength.Key} mm from a batch of {batch.Count}");
            }
        }

        var placed = placements.Select(p => p.InstanceId).ToHashSet();
        var unplacedIds = job.Instances
            .Select(i => i.Id)
            .Where(id => !placed.Contains(id))
            .OrderBy(id => id.Value, StringComparer.Ordinal);

        var unplacedFromPlans = unplaced.Select(u => u.InstanceId).ToHashSet();
        if (!unplacedFromPlans.SetEquals(unplacedIds.ToHashSet()))
        {
            throw new InvalidOperationException(
                "unplaced accounting diverged: reasons and result ids disagree");
        }

        var result = new NestResult(job.Id, stocks, unplacedIds);

        ImmutableArray<string> violations = NestPlanValidator.Validate(job, result);
        if (violations.Length > 0)
        {
            throw new InvalidOperationException(
                "nesting produced an invalid plan: " + string.Join(" | ", violations));
        }

        string kerfAndTrimWarning = settings.HeadTrimMm > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"kerf is modelled as separation gap + kerf; stock head trim consumes {settings.HeadTrimMm:0.###} mm + {settings.KerfMm:0.###} mm kerf = {settings.HeadTrimConsumedMm:0.###} mm at stock start")
            : "kerf is modelled as separation gap + kerf; stock ends are assumed square (no end trim)";

        ImmutableArray<string> warnings = ImmutableArray.Create(
            kerfAndTrimWarning,
            "shared cuts support square/square, parallel miter/miter, and complementary measured cope/saddle facing ends; unmeasured or non-complementary copes remain separate",
            "stock-frame transforms are nominal: the part-local CAD frame is not established");

        return NestOutcome.Success(result, unplaced, warnings);
    }
}
