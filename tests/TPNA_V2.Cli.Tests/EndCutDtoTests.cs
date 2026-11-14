using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// The report projection of one measured end. Every angle here is a literal from the real
/// 60×40 stair fixture (normal-vs-axis = 90 − saw: the cutting list's <c>54.14</c> saw cell is
/// a 35.862 normal, and P6's <c>54.14 + 35.86</c> cell is the two-region 54.138/35.862 end),
/// never a value read back out of the object that produced it.
/// </summary>
public class EndCutDtoTests
{
    [Fact]
    public void A_square_end_reports_SQUARE_and_no_angle()
    {
        EndCutDto dto = EndCutDto.From(new SquareEndCut());

        Assert.Equal("SQUARE", dto.Kind);
        Assert.Null(dto.NormalAngleDeg);
        Assert.Empty(dto.Regions);
        Assert.Null(dto.Reason);
        Assert.Equal("Square", dto.Describe());
    }

    [Fact]
    public void A_simple_end_reports_SIMPLE_with_its_measured_normal_angle()
    {
        EndCutDto dto = EndCutDto.From(new SimpleEndCut(54.138));

        Assert.Equal("SIMPLE", dto.Kind);
        Assert.NotNull(dto.NormalAngleDeg);
        Assert.Equal(54.138, dto.NormalAngleDeg.Value, 3);
        Assert.Empty(dto.Regions);
        Assert.Null(dto.Reason);
        Assert.Equal("54.138° (normal-vs-axis)", dto.Describe());
    }

    [Fact]
    public void A_complex_end_keeps_both_regions_and_never_emits_a_single_angle()
    {
        var cut = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 537.84),
            new CutFaceRegion(35.862, 317.84),
        });

        EndCutDto dto = EndCutDto.From(cut);

        Assert.Equal("COMPLEX", dto.Kind);
        // A two-region end has no single angle: collapsing it would misstate the cut.
        Assert.Null(dto.NormalAngleDeg);
        Assert.Equal(2, dto.Regions.Length);
        Assert.Equal(54.138, dto.Regions[0].NormalAngleDeg, 3);
        Assert.Equal(537.84, dto.Regions[0].AreaMm2, 3);
        Assert.Equal(35.862, dto.Regions[1].NormalAngleDeg, 3);
        Assert.Equal(317.84, dto.Regions[1].AreaMm2, 3);
        Assert.Null(dto.Reason);
        Assert.Equal("2 regions: 54.138° / 35.862°", dto.Describe());
    }

    [Fact]
    public void A_review_required_end_keeps_its_reason_and_yields_no_angle()
    {
        EndCutDto dto = EndCutDto.From(new ReviewRequiredEndCut("vertex-fit residual 1.16e-2"));

        Assert.Equal("REVIEW_REQUIRED", dto.Kind);
        Assert.Null(dto.NormalAngleDeg);
        Assert.Empty(dto.Regions);
        Assert.Equal("vertex-fit residual 1.16e-2", dto.Reason);
        Assert.Equal("REVIEW: vertex-fit residual 1.16e-2", dto.Describe());
    }

    [Fact]
    public void A_null_end_becomes_REVIEW_REQUIRED_never_SQUARE()
    {
        EndCutDto dto = EndCutDto.From(null);

        Assert.Equal("REVIEW_REQUIRED", dto.Kind);
        Assert.Null(dto.NormalAngleDeg);
        Assert.False(string.IsNullOrWhiteSpace(dto.Reason));
    }

    [Fact]
    public void An_unrecognised_end_type_becomes_REVIEW_REQUIRED_naming_its_runtime_type()
    {
        // This subtype claims EndCutKind.Square. A converter that switched on Kind instead of
        // on the runtime type would certify it as a square cut — exactly the silent collapse
        // this test forbids.
        EndCutDto dto = EndCutDto.From(new UnrecognisedSquareishEndCut());

        Assert.Equal("REVIEW_REQUIRED", dto.Kind);
        Assert.Null(dto.NormalAngleDeg);
        Assert.Contains("UnrecognisedSquareishEndCut", dto.Reason);
    }

    [Fact]
    public void A_placed_row_carries_the_end_dtos_a_real_60x40_part_measures()
    {
        // P6 of the 60×40 stair fixture: a single-planar 35.862 normal on the left end and the
        // two-region 54.138/35.862 end on the right.
        var row = new PlacedRow(
            "P6-40x60x3.2 x 2#1",
            "P6",
            4280.5,
            0,
            LeftEnd: EndCutDto.From(new SimpleEndCut(35.862)),
            RightEnd: EndCutDto.From(new ComplexEndCut(new[]
            {
                new CutFaceRegion(54.138, 537.84),
                new CutFaceRegion(35.862, 317.84),
            })));

        Assert.NotNull(row.LeftEnd);
        Assert.Equal("SIMPLE", row.LeftEnd.Kind);
        Assert.Equal(35.862, row.LeftEnd.NormalAngleDeg!.Value, 3);

        Assert.NotNull(row.RightEnd);
        Assert.Equal("COMPLEX", row.RightEnd.Kind);
        Assert.Null(row.RightEnd.NormalAngleDeg);
        Assert.Equal(2, row.RightEnd.Regions.Length);
        Assert.Equal(54.138, row.RightEnd.Regions[0].NormalAngleDeg, 3);
        Assert.Equal(35.862, row.RightEnd.Regions[1].NormalAngleDeg, 3);
    }

    /// <summary>An end subtype outside the four the converter knows about.</summary>
    private sealed record UnrecognisedSquareishEndCut() : EndCut(EndCutKind.Square);
}
