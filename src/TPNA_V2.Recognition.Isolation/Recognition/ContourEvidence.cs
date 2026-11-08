using System.Collections.Immutable;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.Recognition;

/// <summary>
/// Attaches contour EVIDENCE to observations — the adapter's half of the contract.
///
/// <para>The adapter decides only one thing per part: is this section measurable and
/// trustworthy (loaded, measured, prismatic between stations clear of the cut ends)? If so
/// it issues a <see cref="ContourIdentity"/> carrying that measurement; otherwise it returns
/// null with an explicit reason and the part goes to review.</para>
///
/// <para>What it deliberately does NOT do any more: decide equivalence between parts.
/// A part's identity is derived from its OWN profile only, never from the lex-min of a
/// batch's members, so its value cannot change with batch composition or import order
/// (correction pass, item 2). Whether two verified contours denote the same cross-section is
/// a pairwise, tolerance-based decision made in the domain at grouping time by
/// <see cref="ContourEquivalence"/> — over the full set being grouped, which is the only
/// place a batch-independent answer exists.</para>
/// </summary>
public static class ContourEvidence
{
    /// <summary>
    /// Assigns per-part contour evidence (or an explicit "not established" reason).
    /// Order-independent and batch-composition-independent by construction.
    /// </summary>
    public static ImmutableArray<PartObservation> Assign(IReadOnlyList<PartObservation> observations)
    {
        var result = observations.ToList();
        for (int i = 0; i < result.Count; i++)
        {
            PartObservation o = result[i];

            if (o.Section is null || o.Status != RecognitionStatus.Observed || !o.ContourSampleValid)
            {
                string reason = o.Section is not null && o.Status == RecognitionStatus.Observed
                    ? "section not prismatic between sampled stations — contour equivalence not established"
                    : "no section sample available — contour equivalence not established";

                result[i] = o with { Contour = new ContourEvidenceRecord(null, reason, string.Empty) };
                continue;
            }

            var identity = new ContourIdentity(o.Section.OuterWidths, o.Section.InnerWidths);
            result[i] = o with
            {
                Contour = new ContourEvidenceRecord(
                    identity,
                    "360-sample support-width profile measured prismatic clear of the cut ends " +
                    "(ray-sampled, or derived from the measured section faces on the parametric " +
                    "path — the observation's sectionSource evidence states which); " +
                    "the identity value is derived from THIS part's profile only — equivalence is decided " +
                    "pairwise at grouping time, so batch composition and import order cannot change it",
                    identity.Value),
            };
        }

        return result.ToImmutableArray();
    }
}
