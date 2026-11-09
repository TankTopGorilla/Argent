using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class CommonCutMergerTests
{
    private static readonly PartInstanceId A = new("A#1");
    private static readonly PartInstanceId B = new("B#1");

    private static IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right)> Ends(
        EndCut aRight, EndCut bLeft) =>
        new Dictionary<PartInstanceId, (EndCut, EndCut)>
        {
            [A] = (new SquareEndCut(), aRight),
            [B] = (bLeft, new SquareEndCut()),
        };

    [Fact]
    public void Square_ends_share_one_cut_and_recover_the_excess()
    {
        MergeSlot[] input =
        {
            new(A, 0, 400),
            new(B, 405, 400),     // 5 mm after A
        };

        var merged = CommonCutMerger.Merge(input, Ends(new SquareEndCut(), new SquareEndCut()),
            kerfMm: 2);

        Assert.Equal(0, merged[0].StartMm);
        Assert.Equal(402, merged[1].StartMm);
        Assert.Null(merged[0].CommonCut);
        Assert.Equal(A, merged[1].CommonCut!.PartnerId);
        Assert.Equal(PartEnd.Left, merged[1].CommonCut!.ThisEnd);
        Assert.Equal(PartEnd.Right, merged[1].CommonCut!.PartnerEnd);
    }

    [Fact]
    public void A_large_gap_is_pulled_together_to_one_kerf()
    {
        MergeSlot[] input =
        {
            new(A, 0, 400),
            new(B, 900, 400),     // inserted far away by the nester
        };

        var merged = CommonCutMerger.Merge(input, Ends(new SquareEndCut(), new SquareEndCut()),
            kerfMm: 2);

        Assert.Equal(402, merged[1].StartMm);
        Assert.NotNull(merged[1].CommonCut);
    }

    [Fact]
    public void A_miter_facing_a_square_is_not_merged()
    {
        MergeSlot[] input =
        {
            new(A, 0, 400),
            new(B, 405, 400),
        };

        var merged = CommonCutMerger.Merge(input, Ends(new SimpleEndCut(45), new SquareEndCut()),
            kerfMm: 2);

        Assert.Equal(405, merged[1].StartMm);
        Assert.Null(merged[1].CommonCut);
    }

    [Fact]
    public void A_boundary_closer_than_kerf_is_rejected()
    {
        MergeSlot[] input =
        {
            new(A, 0, 400),
            new(B, 401, 400),     // 1 mm < kerf 2
        };

        Assert.Throws<ArgumentException>(() =>
            CommonCutMerger.Merge(input, Ends(new SquareEndCut(), new SquareEndCut()), kerfMm: 2));
    }
}
