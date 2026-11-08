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
                new Placement(job.Instances[1].Id, RigidTransform3D.Identity, startXMm: 500),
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
                new Placement(job.Instances[0].Id, RigidTransform3D.Identity, startXMm: 5500),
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
                new Placement(job.Instances[1].Id, RigidTransform3D.Identity, startXMm: 1000),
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
            new StockResult(1, new[] { new Placement(job.Instances[0].Id, RigidTransform3D.Identity, startXMm: 5000) }),
        });

        Assert.Contains(NestPlanValidator.Validate(job, result), v => v.Contains("right clamp"));
    }
}
