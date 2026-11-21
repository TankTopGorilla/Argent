using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// Verified cross-section identity: profile family + section dimensions + the
/// VERIFIED contour-equivalence proof supplied by the geometry adapter. Shape +
/// dimension tolerance alone is NEVER sufficient proof of cross-section equivalence:
/// equal dimensions do not make unlike shapes compatible (PRD §3), and same-shape
/// parts with equal dimensions are still different sections unless the adapter
/// verified their contours equivalent (PRD §7 defers the equivalence rules).
///
/// <para><b>Either kind of proof, never both and never neither.</b> A closed tube is proved by
/// <see cref="ContourIdentity"/>'s support-width profile and an open profile by
/// <see cref="OpenContourIdentity"/>'s outline; <see cref="ContourProof"/> holds exactly one, and its
/// constructor is the place the shape/proof agreement is enforced. The constructor below re-checks it
/// through <see cref="ContourProof.TryCreate"/> so this type cannot be built into an incoherent state
/// even if a caller constructs a proof directly.</para>
/// </summary>
public sealed record CrossSectionIdentity
{
    public SectionShape Shape { get; }
    public ProfileDimensions Dimensions { get; }

    /// <summary>
    /// The verified contour proof. Exactly one kind is present: a support-width profile for a closed
    /// section, an outline for an open one. Whether two proofs denote the same section is decided at
    /// grouping time by the matching comparer — never by <c>==</c> on this value.
    /// </summary>
    public ContourProof Contour { get; }

    public CrossSectionIdentity(SectionShape shape, ProfileDimensions dimensions, ContourProof contour)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        ArgumentNullException.ThrowIfNull(contour);
        if (!SectionShapeRules.Accepts(shape, dimensions))
        {
            throw new ArgumentException(
                $"Dimension kind '{dimensions.GetType().Name}' does not fit section shape '{shape}'.");
        }

        // Re-derive the proof through the ONE factory so a proof built by hand cannot disagree with
        // the shape it is attached to. This is belt-and-braces on purpose: grouping and job creation
        // both trust this type, and a channel carrying a bore profile would silently compare support
        // widths — blind exactly where an open section is concave.
        if (!ContourProof.TryCreate(
                shape,
                contour as ContourProof.Closed is { } c ? c.Identity : null,
                contour as ContourProof.Open is { } o ? o.Identity : null,
                out ContourProof? checkedProof,
                out string? refusal))
        {
            throw new ArgumentException(refusal, nameof(contour));
        }

        Shape = shape;
        Dimensions = dimensions;
        Contour = checkedProof!;
    }
}

/// <summary>
/// Cross-section compatibility screening. Requires the same shape family AND the two
/// measured contours proven equivalent by the comparer that fits their kind AND every
/// specified section dimension within the fixed PRD §3 tolerance (0.05 mm, exact).
/// The dimension screen and the contour rule are separate evidence: neither substitutes
/// for the other.
/// </summary>
public static class CrossSectionMatcher
{
    public static bool AreCompatible(CrossSectionIdentity a, CrossSectionIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        // Equivalence of two measured contours is a pairwise geometric decision made by the
        // comparer for that KIND of proof — NOT value equality on the identity, which would make
        // grouping depend on which batch a part happened to be recognized in — and NOT one
        // comparer forced onto the other kind.
        return a.Shape == b.Shape
            && CompareContours(a.Contour, b.Contour) == ContourRelation.Equivalent
            && DimensionsWithinTolerance(a.Dimensions, b.Dimensions);
    }

    /// <summary>
    /// Sends a pair to the comparer that fits its kind. <b>Dispatch, never coercion:</b>
    /// <see cref="ContourEquivalence"/> compares 360-sample support-width profiles and is blind to an
    /// open section's mouth (measured: a C80x8 and its own 80x35 bounding rectangle differ by 0.0000 mm
    /// on that basis), while <see cref="OpenContourEquivalence"/> compares real outlines and does no
    /// rotation search. Forcing either kind through the other's rule produces a confident wrong answer.
    ///
    /// <para>A mixed pair cannot arise through <see cref="CrossSectionIdentity"/> (its constructor
    /// refuses a shape/proof mismatch), and it cannot group here either: the pair is only compared when
    /// <c>Shape</c> already matches, and the shape decides the proof kind. The explicit mixed arm is
    /// therefore a throw — a state that cannot be reached is a defect, not a "not equivalent".</para>
    /// </summary>
    /// <exception cref="ArgumentException">The two proofs are of different kinds.</exception>
    public static ContourRelation CompareContours(ContourProof a, ContourProof b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        return (a, b) switch
        {
            (ContourProof.Closed ca, ContourProof.Closed cb) =>
                ContourEquivalence.Compare(ca.Identity, cb.Identity),
            (ContourProof.Open oa, ContourProof.Open ob) =>
                OpenContourEquivalence.Compare(oa.Identity, ob.Identity),

            // Mixed kinds are unreachable through CrossSectionIdentity (it refuses a shape/proof
            // mismatch) and are not "a different section": they are a programming defect. Fail loudly
            // rather than reporting Different, which would look like a legitimate geometry verdict.
            _ => throw new ArgumentException(
                $"cannot compare a {a.Kind} contour proof with a {b.Kind} one: the two kinds are " +
                "measured by different rules and a pair is only ever compared within one shape."),
        };
    }

    /// <summary>The product's fixed PRD §3 dimension screen (0.05 mm, decimal-exact).</summary>
    public static bool DimensionsWithinTolerance(ProfileDimensions a, ProfileDimensions b) =>
        (a, b) switch
        {
            // Tube families: sides compared orientation-agnostically — as-measured axes
            // carry no orientation (Phase-0.1 B8d: "60x40x3.2" vs "40x60x3.2" is label
            // order only).
            (TubeProfileDimensions ta, TubeProfileDimensions tb) =>
                Within(Math.Max(ta.WidthMm, ta.HeightMm), Math.Max(tb.WidthMm, tb.HeightMm))
                && Within(Math.Min(ta.WidthMm, ta.HeightMm), Math.Min(tb.WidthMm, tb.HeightMm))
                && Within(ta.WallThicknessMm, tb.WallThicknessMm),
            (PipeProfileDimensions pa, PipeProfileDimensions pb) =>
                Within(pa.OutsideDiameterMm, pb.OutsideDiameterMm)
                && Within(pa.WallThicknessMm, pb.WallThicknessMm),

            // Open profiles. Extents are compared orientation-agnostically for the same reason as the
            // tube arm. The WEB is compared by PRESENCE first: a channel has one and an angle does not,
            // so a present web can never be "within tolerance" of an absent one — that is what keeps a
            // channel from grouping onto an angle of the same extents. When BOTH sides have one, their
            // thicknesses are screened like any other specified dimension.
            //
            // The presence test is "both present or both absent", NOT "both present". An angle has no
            // web at all, so requiring two webs would make an angle fail to match itself — measured on
            // the real L fixture: four identical angle parts produced four singleton groups, and
            // Job.Create then rejected a definition the grouper had just grouped.
            (OpenProfileDimensions oa, OpenProfileDimensions ob) =>
                Within(Math.Max(oa.WidthMm, oa.HeightMm), Math.Max(ob.WidthMm, ob.HeightMm))
                && Within(Math.Min(oa.WidthMm, oa.HeightMm), Math.Min(ob.WidthMm, ob.HeightMm))
                && Within(oa.FlangeThicknessMm, ob.FlangeThicknessMm)
                && (oa.WebThicknessMm is null) == (ob.WebThicknessMm is null)
                && WebWithin(oa.WebThicknessMm, ob.WebThicknessMm),

            // An open dimension set never matches a tube/pipe one: they are different kinds of
            // section, and no tolerance makes a wall equal a flange.
            _ => false,
        };

    /// <summary>Web thicknessses within tolerance; true when both are absent (an angle, compared to itself).</summary>
    private static bool WebWithin(decimal? a, decimal? b) =>
        a is null && b is null || (a is { } x && b is { } y && Within(x, y));

    private static bool Within(decimal a, decimal b) => Math.Abs(a - b) <= ProfileDimensionTolerance.Mm;
}

/// <summary>Definitions sharing one verified cross-section identity.</summary>
public sealed record CrossSectionGroup
{
    public CrossSectionIdentity Identity { get; }
    public ImmutableArray<ImportedPartDefinition> Definitions { get; }

    public CrossSectionGroup(CrossSectionIdentity identity, ImmutableArray<ImportedPartDefinition> definitions)
    {
        Identity = identity ?? throw new ArgumentException("Identity is required.", nameof(identity));
        if (definitions.IsDefaultOrEmpty)
            throw new ArgumentException("A cross-section group needs at least one definition.", nameof(definitions));
        Definitions = definitions;
    }
}

/// <summary>Why a definition was sent to review instead of being grouped.</summary>
public enum GroupingReviewReason
{
    /// <summary>Descriptive data is not verified (CannotVerify / VerifiedContradiction / Pending).</summary>
    ProfileNotVerified,

    /// <summary>No verified contour-equivalence identity — grouping would be unproven.</summary>
    ContourEquivalenceUnknown,

    /// <summary>
    /// The tolerance comparison chain is non-transitive (a ≈ b ≈ c but a ≉ c), so
    /// membership is ambiguous and must be resolved by a human/agent instead of
    /// being decided by import order.
    /// </summary>
    AmbiguousToleranceChain,
}

/// <summary>An explicit review outcome for one definition.</summary>
public sealed record GroupingReview
{
    public ImportedPartDefinition Definition { get; }
    public GroupingReviewReason Reason { get; }
    public string Detail { get; }

    public GroupingReview(ImportedPartDefinition definition, GroupingReviewReason reason, string detail)
    {
        Definition = definition ?? throw new ArgumentException("Definition is required.", nameof(definition));
        Detail = detail ?? string.Empty;
        Reason = reason;
    }
}

/// <summary>Grouping outcome: proven groups plus explicit review items — never a silent guess.</summary>
public sealed record GroupingOutcome
{
    public ImmutableArray<CrossSectionGroup> Groups { get; }
    public ImmutableArray<GroupingReview> Reviews { get; }

    public GroupingOutcome(ImmutableArray<CrossSectionGroup> groups, ImmutableArray<GroupingReview> reviews)
    {
        Groups = groups;
        Reviews = reviews;
    }
}

/// <summary>
/// Groups definitions by verified cross-section identity. Deterministic and
/// independent of import order: definitions are processed in definition-id order,
/// and any compatibility component that is not pairwise-proven (tolerance
/// non-transitivity) goes to review as a whole instead of being split by order.
/// </summary>
public static class CrossSectionGrouper
{
    public static GroupingOutcome Group(IEnumerable<ImportedPartDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        ImportedPartDefinition[] ordered = definitions
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .ToArray();

        var eligible = new List<(ImportedPartDefinition Def, CrossSectionIdentity Identity)>();
        var reviews = new List<GroupingReview>();

        foreach (ImportedPartDefinition definition in ordered)
        {
            if (definition.Profile.Status != ProfileValidationStatus.Verified)
            {
                reviews.Add(new GroupingReview(
                    definition,
                    GroupingReviewReason.ProfileNotVerified,
                    $"profile status is {definition.Profile.Status}"));
                continue;
            }

            if (definition.Contour is null)
            {
                reviews.Add(new GroupingReview(
                    definition,
                    GroupingReviewReason.ContourEquivalenceUnknown,
                    "no verified contour-equivalence identity from the geometry adapter"));
                continue;
            }

            if (!definition.TryGetVerifiedCrossSection(out CrossSectionIdentity identity))
            {
                throw new InvalidOperationException(
                    $"Definition '{definition.Id}' passed the review checks but has no verified identity.");
            }

            eligible.Add((definition, identity));
        }

        int n = eligible.Count;
        var groups = new List<CrossSectionGroup>();
        var edges = new HashSet<(int, int)>();
        var mirrorPairs = new List<(int I, int J)>();

        // Pairwise contour relation plus the dimension screen. Mirrored-only matches are
        // tracked separately because they are an OPEN product decision (architecture §8):
        // they must reach review, never a silent merge and never a silent split.
        //
        // The relation comes from the comparer that fits the proof KIND (closed support-width vs
        // open outline). Only the CLOSED comparer can report MirrorOnly: the open rule does no
        // reflection matching at all, because for the achiral profiles it serves a mirror is
        // congruent to the original under a proper rotation (a C 80x8 rotated 180 degrees IS its
        // mirror), so a reflection-only match cannot be told from a rotation match. A rotated
        // open part is therefore Different — a visible split, never a silent merge.
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                CrossSectionIdentity a = eligible[i].Identity;
                CrossSectionIdentity b = eligible[j].Identity;
                if (a.Shape != b.Shape) continue;
                if (!CrossSectionMatcher.DimensionsWithinTolerance(a.Dimensions, b.Dimensions)) continue;

                ContourRelation relation = CrossSectionMatcher.CompareContours(a.Contour, b.Contour);
                if (relation == ContourRelation.Equivalent) edges.Add((i, j));
                else if (relation == ContourRelation.MirrorOnly) mirrorPairs.Add((i, j));
            }
        }

        bool Adjacent(int i, int j) => edges.Contains(i < j ? (i, j) : (j, i));

        // Connected components over the equivalence edges, each with a stable id so the
        // mirror-only check below can address them.
        var componentOf = Enumerable.Repeat(-1, n).ToArray();
        var components = new List<List<int>>();
        for (int start = 0; start < n; start++)
        {
            if (componentOf[start] >= 0) continue;

            int id = components.Count;
            var component = new List<int> { start };
            componentOf[start] = id;
            for (int cursor = 0; cursor < component.Count; cursor++)
            {
                for (int other = 0; other < n; other++)
                {
                    if (componentOf[other] < 0 && Adjacent(component[cursor], other))
                    {
                        componentOf[other] = id;
                        component.Add(other);
                    }
                }
            }

            components.Add(component);
        }

        // A mirror-only match BETWEEN two components sends both to review.
        var mirrorTouched = new bool[components.Count];
        foreach ((int i, int j) in mirrorPairs)
        {
            if (componentOf[i] == componentOf[j]) continue;
            mirrorTouched[componentOf[i]] = true;
            mirrorTouched[componentOf[j]] = true;
        }

        for (int id = 0; id < components.Count; id++)
        {
            List<int> component = components[id];

            // Pairwise-proven? (a component that is not a clique means the tolerance
            // chain is non-transitive somewhere inside → membership is ambiguous.)
            bool pairwiseProven = true;
            for (int i = 0; i < component.Count && pairwiseProven; i++)
            {
                for (int j = i + 1; j < component.Count; j++)
                {
                    if (!Adjacent(component[i], component[j]))
                    {
                        pairwiseProven = false;
                        break;
                    }
                }
            }

            if (pairwiseProven && !mirrorTouched[id])
            {
                groups.Add(new CrossSectionGroup(
                    eligible[component[0]].Identity,
                    component.Select(c => eligible[c].Def).ToImmutableArray()));
                continue;
            }

            if (!pairwiseProven)
            {
                string detail = "non-transitive tolerance chain: "
                    + string.Join(", ", component.Select(c => eligible[c].Def.Id.Value))
                    + " are not pairwise compatible";
                foreach (int member in component)
                {
                    reviews.Add(new GroupingReview(
                        eligible[member].Def,
                        GroupingReviewReason.AmbiguousToleranceChain,
                        detail));
                }
            }
            else
            {
                foreach (int member in component)
                {
                    reviews.Add(new GroupingReview(
                        eligible[member].Def,
                        GroupingReviewReason.ContourEquivalenceUnknown,
                        "verified contours match another part only under a mirrored section orientation — mirror equivalence is an open product decision; review required"));
                }
            }
        }

        // Deterministic output order regardless of input order.
        var orderedGroups = groups
            .OrderBy(g => g.Definitions[0].Id.Value, StringComparer.Ordinal)
            .ToImmutableArray();
        ImmutableArray<GroupingReview> orderedReviews = reviews
            .OrderBy(r => r.Definition.Id.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        return new GroupingOutcome(orderedGroups, orderedReviews);
    }
}
