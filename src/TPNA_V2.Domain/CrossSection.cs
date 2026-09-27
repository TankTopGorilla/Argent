using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// Verified cross-section identity: profile family + section dimensions + the
/// VERIFIED contour-equivalence identity supplied by the geometry adapter. Shape +
/// dimension tolerance alone is NEVER sufficient proof of cross-section equivalence:
/// equal dimensions do not make unlike shapes compatible (PRD §3), and same-shape
/// parts with equal dimensions are still different sections unless the adapter
/// verified their contours equivalent (PRD §7 defers the equivalence rules).
/// </summary>
public sealed record CrossSectionIdentity
{
    public SectionShape Shape { get; }
    public ProfileDimensions Dimensions { get; }
    public ContourIdentity Contour { get; }

    public CrossSectionIdentity(SectionShape shape, ProfileDimensions dimensions, ContourIdentity contour)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        ArgumentNullException.ThrowIfNull(contour);
        if (!SectionShapeRules.Accepts(shape, dimensions))
        {
            throw new ArgumentException(
                $"Dimension kind '{dimensions.GetType().Name}' does not fit section shape '{shape}'.");
        }

        Shape = shape;
        Dimensions = dimensions;
        Contour = contour;
    }
}

/// <summary>
/// Cross-section compatibility screening. Requires the same shape family AND the
/// same verified contour identity AND every specified section dimension within the
/// fixed PRD §3 tolerance (0.05 mm, exact).
/// </summary>
public static class CrossSectionMatcher
{
    public static bool AreCompatible(CrossSectionIdentity a, CrossSectionIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        return a.Shape == b.Shape
            && a.Contour == b.Contour
            && DimensionsWithinTolerance(a.Dimensions, b.Dimensions);
    }

    private static bool DimensionsWithinTolerance(ProfileDimensions a, ProfileDimensions b) =>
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
            _ => false,
        };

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
        var edges = new HashSet<(int, int)>();
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                if (CrossSectionMatcher.AreCompatible(eligible[i].Identity, eligible[j].Identity))
                    edges.Add((i, j));
            }
        }

        bool Adjacent(int i, int j) => edges.Contains(i < j ? (i, j) : (j, i));

        var visited = new bool[n];
        var groups = new List<CrossSectionGroup>();
        for (int start = 0; start < n; start++)
        {
            if (visited[start]) continue;

            // Connected component via BFS.
            var component = new List<int> { start };
            visited[start] = true;
            for (int cursor = 0; cursor < component.Count; cursor++)
            {
                for (int other = 0; other < n; other++)
                {
                    if (!visited[other] && Adjacent(component[cursor], other))
                    {
                        visited[other] = true;
                        component.Add(other);
                    }
                }
            }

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

            if (pairwiseProven)
            {
                groups.Add(new CrossSectionGroup(
                    eligible[component[0]].Identity,
                    component.Select(c => eligible[c].Def).ToImmutableArray()));
            }
            else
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
