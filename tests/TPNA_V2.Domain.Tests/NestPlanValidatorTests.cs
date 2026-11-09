using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class NestPlanValidatorTests
{
    private static Job Job() => TestSupport.LengthJob(6000, interPartGapMm: 0, ("A", 1000, 2));

    [Fact]
    public void A_complete_valid_plan_has_no_violations()
    {
        Job job = Job();
        NestOutcome outcome = Nester.Nest(job);

        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result!));
    }

    [Fact]
    public void Overlapping_placements_are_reported()
    {
        Job job = Job();
        var result = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, RigidTransform3D.Identity, startXMm: 0),
                new Placement(job.Instances[1].Id, PlacementTransform.StockFrame(500), startXMm: 500),
            }),
        });

        ImmutableArray<string> violations = NestPlanValidator.Validate(job, result);

        Assert.Contains(violations, v => v.Contains("gap violation"));
    }

    [Fact]
    public void A_placement_beyond_the_usable_span_is_reported()
    {
        Job job = Job();
        var result = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(5500), startXMm: 5500),
                new Placement(job.Instances[1].Id, RigidTransform3D.Identity, startXMm: 0),
            }),
        });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("beyond the right clamp"));
    }

    [Fact]
    public void A_silently_dropped_instance_is_reported()
    {
        Job job = Job();
        var result = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[] { new Placement(job.Instances[0].Id, RigidTransform3D.Identity) }),
        });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("neither placed nor listed"));
    }

    [Fact]
    public void A_scaled_transform_is_reported()
    {
        Job job = Job();
        var scaled = new RigidTransform3D(
            2, 0, 0,
            0, 1, 0,
            0, 0, 1,
            0, 0, 0);
        var result = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[]
            {
                new Placement(job.Instances[0].Id, scaled),
                new Placement(job.Instances[1].Id, PlacementTransform.StockFrame(1000), startXMm: 1000),
            }),
        });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("not orthonormal"));
    }

    [Fact]
    public void An_unknown_unplaced_id_is_reported()
    {
        Job job = Job();
        var result = new NestResult(
            job.Id,
            new[] { new StockResult(1, new[] { new Placement(job.Instances[0].Id, RigidTransform3D.Identity) }) },
            unplacedInstanceIds: new[] { job.Instances[1].Id, new PartInstanceId("NOPE#1") });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("is not an instance"));
    }

    [Fact]
    public void A_placement_before_the_start_clearance_is_reported()
    {
        Job job = TestSupport.LengthJobInWindow(6000, 50, 0, 100, ("A", 1000, 1));
        var result = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[] { new Placement(job.Instances[0].Id, RigidTransform3D.Identity, startXMm: 0) }),
        });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("start clearance"));
    }

    [Fact]
    public void A_placement_inside_the_right_clamp_is_reported()
    {
        Job job = TestSupport.LengthJobInWindow(6000, 0, 0, 100, ("A", 1000, 1));
        var result = new NestResult(job.Id, new[]
        {
            new StockResult(1, new[] { new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(5000), startXMm: 5000) }),
        });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("right clamp"));
    }

    [Fact]
    public void A_nominal_transform_that_does_not_match_its_station_is_reported()
    {
        Job job = Job();
        var result = new NestResult(
            job.Id,
            new[] { new StockResult(1, new[] { new Placement(job.Instances[0].Id, RigidTransform3D.Identity, startXMm: 3000) }) },
            unplacedInstanceIds: new[] { job.Instances[1].Id });

        ImmutableArray<string> violations = NestPlanValidator.Validate(job, result);

        string violation = Assert.Single(violations, v => v.Contains("placement station"));
        Assert.Contains("3000.000", violation);
        Assert.Contains("Tx=0.000", violation);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(0, -5)]
    [InlineData(5, 0)]
    public void A_nominal_transform_off_the_stock_axis_is_reported(double tyMm, double tzMm)
    {
        Job job = Job();
        var offAxis = new RigidTransform3D(
            1, 0, 0,
            0, 1, 0,
            0, 0, 1,
            3000, tyMm, tzMm);
        var result = new NestResult(
            job.Id,
            new[] { new StockResult(1, new[] { new Placement(job.Instances[0].Id, offAxis, startXMm: 3000) }) },
            unplacedInstanceIds: new[] { job.Instances[1].Id });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("placement station"));
    }

    [Fact]
    public void The_nominal_transform_for_its_station_is_accepted()
    {
        Job job = Job();
        var result = new NestResult(
            job.Id,
            new[] { new StockResult(1, new[] { new Placement(job.Instances[0].Id, PlacementTransform.StockFrame(3000), startXMm: 3000) }) },
            unplacedInstanceIds: new[] { job.Instances[1].Id });

        Assert.DoesNotContain(NestPlanValidator.Validate(job, result), v => v.Contains("placement station"));
    }

    [Fact]
    public void A_shared_cut_below_kerf_is_reported()
    {
        Job job = TestSupport.LengthJobWithKerf(1000, interPartGapMm: 3, kerfMm: 2,
            allowCommonCuts: true, ("A", 400, 1), ("B", 400, 1));
        PartInstanceId a = job.Instances[0].Id;
        PartInstanceId b = job.Instances[1].Id;

        var stock = new StockResult(1, new[]
        {
            new Placement(a, PlacementTransform.StockFrame(0), startXMm: 0),
            new Placement(b, PlacementTransform.StockFrame(401),
                new CommonCutPair(a, PartEnd.Left, PartEnd.Right), startXMm: 401),
        });
        var result = new NestResult(job.Id, new[] { stock });

        Assert.Contains(NestPlanValidator.Validate(job, result),
            v => v.Contains("below the required 2.000"));
    }

    [Fact]
    public void A_shared_cut_must_name_the_left_neighbour()
    {
        Job job = TestSupport.LengthJobWithKerf(1000, interPartGapMm: 3, kerfMm: 2,
            allowCommonCuts: true, ("A", 400, 1), ("B", 400, 1), ("C", 100, 1));
        PartInstanceId[] ids = job.Instances.Select(i => i.Id).ToArray();

        var stock = new StockResult(1, new[]
        {
            new Placement(ids[0], PlacementTransform.StockFrame(0), startXMm: 0),
            new Placement(ids[1], PlacementTransform.StockFrame(402),
                new CommonCutPair(ids[0], PartEnd.Left, PartEnd.Right), startXMm: 402),
            new Placement(ids[2], PlacementTransform.StockFrame(504),
                new CommonCutPair(ids[0], PartEnd.Left, PartEnd.Right), startXMm: 504),
        });
        var result = new NestResult(job.Id, new[] { stock });

        Assert.Contains(NestPlanValidator.Validate(job, result),
            v => v.Contains("left neighbour"));
    }
}
