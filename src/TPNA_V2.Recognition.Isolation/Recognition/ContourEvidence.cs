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
    ///
    /// <para><b>Two kinds of section, two kinds of proof.</b> A closed section is proved by its 360-sample
    /// support-width profile (<see cref="ContourIdentity"/>). An open section has no bore, so a
    /// <see cref="ContourIdentity"/> cannot even be constructed for one — its own constructor demands
    /// equal-length outer AND inner arrays — and the proof is the measured OUTLINE
    /// (<see cref="OpenContourIdentity"/>). The missing identity is therefore legal for an open part, not
    /// a failure: the check below must admit it or every channel stays a review row, which is exactly
    /// the defect this phase exists to remove.</para>
    /// </summary>
    public static ImmutableArray<PartObservation> Assign(IReadOnlyList<PartObservation> observations)
    {
        var result = observations.ToList();
        for (int i = 0; i < result.Count; i++)
        {
            PartObservation o = result[i];

            // ---- OPEN: the outline is the proof. Mirrors the closed arm below, nothing shared ----
            if (o.OpenSection is { } open)
            {
                if (o.Status != RecognitionStatus.Observed)
                {
                    result[i] = o with
                    {
                        Contour = new ContourEvidenceRecord(
                            null, "no section sample available — contour equivalence not established", string.Empty),
                    };
                    continue;
                }

                result[i] = o with { Contour = OpenEvidence(open) };
                continue;
            }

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

    /// <summary>
    /// Contour evidence for an OPEN section, minted from the measured outline.
    ///
    /// <para><b>Why the outline and never the width profile.</b> The support-width profile casts rays from
    /// the outline's area centroid, which on a channel sits in the mouth cavity and on an angle in the
    /// notch — outside the steel — so it is legitimately absent (measured: 0 samples on both real
    /// fixtures). Even when a width profile can be computed it is blind here: a C80x8 and a solid bar of
    /// its own bounding rectangle have identical width functions (measured difference 0.0000 mm). The
    /// outline is the only measurement that sees the mouth.</para>
    ///
    /// <para><b>Absent outline fails closed.</b> No loop means the section could not be ringed; the part
    /// goes to review with a reason rather than acquiring a fabricated identity from scalars.</para>
    /// </summary>
    private static ContourEvidenceRecord OpenEvidence(OpenSectionObservation open)
    {
        if (open.LoopMm.IsDefaultOrEmpty)
        {
            return new ContourEvidenceRecord(
                null,
                "open section measured, but its contour loop was not carried — no outline means no " +
                "identity can be issued (the width profile is blind to an open section's mouth)",
                string.Empty);
        }

        // A single closed ring is the only shape an open identity can describe; TryCreate enforces that
        // and every other refusal (non-finite, degenerate area, too few points) by name.
        if (!OpenContourIdentity.TryCreate(
                ImmutableArray.Create(open.LoopMm),
                out OpenContourIdentity? identity,
                out string? refusal))
        {
            return new ContourEvidenceRecord(
                null,
                "open section outline refused: " + (refusal ?? "no reason recorded") + " — do not group",
                string.Empty);
        }

        return new ContourEvidenceRecord(
            null,
            "measured OUTLINE of the section's single contour loop, normalised to " +
            $"{OpenContourIdentity.SampleCount} equal-arc samples about the area centroid; compared " +
            "pairwise as outlines, as drawn or rotated 180 degrees, within " +
            OpenContourIdentity.CoincidenceToleranceMm.ToString(
                "F2", System.Globalization.CultureInfo.InvariantCulture) +
            " mm; an open profile has no bore, so the support-width profile cannot identify it. " +
            "The identity value is derived from THIS part's outline only — equivalence is decided " +
            "pairwise at grouping time, so batch composition and import order cannot change it",
            identity.Value)
        {
            OpenIdentity = identity,
        };
    }
}
