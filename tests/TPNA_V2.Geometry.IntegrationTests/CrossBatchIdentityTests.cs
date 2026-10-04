using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Cross-batch contour identity (correction pass, item 2). Verified section equivalence
/// must NOT depend on which <c>RecognizeBatch</c> call a part was imported in, nor on
/// import order, nor on whether a part is recognized alone. Every scenario uses real,
/// distinct approved STEP/IGES fixtures of the same section (not renamed copies).
/// </summary>
public class CrossBatchIdentityTests
{
    private static string PathOf(string group, string part, string format) =>
        TestPaths.ManifestRows.Single(r => r.Group == group && r.Part == part && r.Format == format).Path;

    private static RecognitionOutcome One(string group, string part, string format) =>
        PartRecognizer.Recognize(
            new PartDefinitionId($"{group}/{part}"),
            $"{group}/{part} [{format}]",
            PathOf(group, part, format));

    private static IReadOnlyList<RecognitionOutcome> Batch(params (string G, string P, string F)[] specs) =>
        PartRecognizer.RecognizeBatch(specs
            .Select(s => (new PartDefinitionId($"{s.G}/{s.P}"), $"{s.G}/{s.P} [{s.F}]", PathOf(s.G, s.P, s.F)))
            .ToArray());

    // A recognition costs a full OCCT scan, so each scenario shape runs at most once.
    private static readonly Lazy<RecognitionOutcome> AloneA = new(() => One("SQ", "P1", "STEP"));
    private static readonly Lazy<RecognitionOutcome> AloneB = new(() => One("SQ", "P2", "STEP"));
    private static readonly Lazy<RecognitionOutcome> AloneAIGES = new(() => One("SQ", "P1", "IGES"));
    private static readonly Lazy<RecognitionOutcome> AloneC = new(() => One("RECT", "P1", "STEP"));
    private static readonly Lazy<IReadOnlyList<RecognitionOutcome>> BatchAB =
        new(() => Batch(("SQ", "P1", "STEP"), ("SQ", "P2", "STEP")));
    private static readonly Lazy<IReadOnlyList<RecognitionOutcome>> BatchBA =
        new(() => Batch(("SQ", "P2", "STEP"), ("SQ", "P1", "STEP")));
    private static readonly Lazy<IReadOnlyList<RecognitionOutcome>> BatchABC =
        new(() => Batch(("SQ", "P1", "STEP"), ("SQ", "P2", "STEP"), ("RECT", "P1", "STEP")));

    private static ImportedPartDefinition Def(RecognitionOutcome outcome) =>
        outcome.Definition ?? throw new InvalidOperationException(
            $"recognition produced no definition: {outcome.ReviewReason}");

    private static GroupingOutcome Group(params ImportedPartDefinition[] definitions) =>
        CrossSectionGrouper.Group(definitions);

    private static GroupingOutcome Group(IEnumerable<ImportedPartDefinition> definitions) =>
        CrossSectionGrouper.Group(definitions);

    private static string Snapshot(GroupingOutcome outcome) =>
        "G:" + string.Join("|", outcome.Groups.Select(g =>
            "[" + string.Join(",", g.Definitions.Select(d => d.Id.Value)) + "]"))
        + " R:" + string.Join("|", outcome.Reviews.Select(r => r.Definition.Id.Value + ":" + r.Reason));

    [Fact]
    public void Identity_value_is_stable_across_batch_composition()
    {
        RecognitionOutcome aloneA = AloneA.Value;
        RecognitionOutcome aloneB = AloneB.Value;
        IReadOnlyList<RecognitionOutcome> batch = BatchAB.Value;

        Assert.NotNull(aloneA.Definition?.Contour);
        Assert.NotNull(aloneB.Definition?.Contour);
        Assert.NotNull(batch[0].Definition?.Contour);
        Assert.NotNull(batch[1].Definition?.Contour);

        // The same part must carry the same verified identity whether it was recognized
        // on its own or alongside other parts.
        Assert.Equal(aloneA.Definition!.Contour!.Value, batch[0].Definition!.Contour!.Value);
        Assert.Equal(aloneB.Definition!.Contour!.Value, batch[1].Definition!.Contour!.Value);
    }

    [Fact]
    public void One_batch_and_separate_calls_group_identically()
    {
        GroupingOutcome together = Group(BatchAB.Value.Select(Def));
        GroupingOutcome separate = Group(Def(AloneA.Value), Def(AloneB.Value));

        Assert.Equal(Snapshot(together), Snapshot(separate));
        Assert.Single(together.Groups);
        Assert.Single(separate.Groups);
        Assert.Empty(separate.Reviews);
        Assert.Equal(2, separate.Groups[0].Definitions.Length);
    }

    [Fact]
    public void Import_order_never_changes_the_grouping()
    {
        GroupingOutcome forward = Group(BatchAB.Value.Select(Def));
        GroupingOutcome reversedBatch = Group(BatchBA.Value.Select(Def));
        GroupingOutcome reversedSeparate = Group(Def(AloneB.Value), Def(AloneA.Value));

        Assert.Equal(Snapshot(forward), Snapshot(reversedBatch));
        Assert.Equal(Snapshot(forward), Snapshot(reversedSeparate));
        Assert.Single(forward.Groups);
        Assert.Empty(forward.Reviews);
    }

    [Fact]
    public void Adding_a_part_later_matches_importing_everything_together()
    {
        GroupingOutcome allAtOnce = Group(BatchABC.Value.Select(Def));
        GroupingOutcome addedLater = Group(Def(AloneA.Value), Def(AloneB.Value), Def(AloneC.Value));

        Assert.Equal(Snapshot(allAtOnce), Snapshot(addedLater));
        Assert.Equal(2, allAtOnce.Groups.Length);
        Assert.Empty(allAtOnce.Reviews);
        Assert.Empty(addedLater.Reviews);
    }

    [Fact]
    public void Step_and_iges_equivalents_are_the_same_section()
    {
        GroupingOutcome twin = Group(Def(AloneA.Value), Def(AloneAIGES.Value));

        Assert.Empty(twin.Reviews);
        CrossSectionGroup group = Assert.Single(twin.Groups);
        Assert.Equal(2, group.Definitions.Length);
    }

    [Fact]
    public void A_genuinely_different_section_is_never_merged()
    {
        GroupingOutcome mixed = Group(Def(AloneA.Value), Def(AloneC.Value));

        Assert.Empty(mixed.Reviews);
        Assert.Equal(2, mixed.Groups.Length);
        Assert.All(mixed.Groups, g => Assert.Single(g.Definitions));

        // With the whole set at once the same separation must hold.
        GroupingOutcome all = Group(BatchABC.Value.Select(Def));
        Assert.Equal(2, all.Groups.Length);
    }
}
