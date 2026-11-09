using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// One placement entering or leaving the merge pass. Input links are null; the output carries the
/// shared-cut link of each boundary on its right-hand placement.
/// </summary>
public readonly record struct MergeSlot(
    PartInstanceId InstanceId,
    double StartMm,
    double LengthMm,
    CommonCutPair? CommonCut = null);

/// <summary>
/// Deterministic common-cut pass over one stock's ordered placements. A boundary is merged when
/// the left part's RIGHT end and the right part's LEFT end are both <see cref="SquareEndCut"/>:
/// the separation drops to one kerf, and the right-hand part plus everything after it shifts left
/// by the excess separation it was paying. No search is rerun; the recovered space is left as waste.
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
}
