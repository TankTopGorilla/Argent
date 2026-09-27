using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class StockAndPlacementTests
{
    private static Job SqJob() => Job.Create(
        new JobId("SQ"),
        new CrossSectionIdentity(SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour),
        new JobSettings(stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 500),
        TestSupport.SqRequests());

    [Fact]
    public void Transforms_are_explicit_3D_rigid_transforms()
    {
        Assert.Equal((1.0, 2.0, 3.0), RigidTransform3D.Identity.ApplyTo(1, 2, 3));

        // 90° about Z plus translation: p=(1,2,3) -> (-2,1,3) + (10,20,30).
        var transform = new RigidTransform3D(
            0, -1, 0,
            1, 0, 0,
            0, 0, 1,
            10, 20, 30);
        Assert.Equal((8.0, 21.0, 33.0), transform.ApplyTo(1, 2, 3));
    }

    [Fact]
    public void Stock_results_reference_instances_by_stable_id()
    {
        Job job = SqJob();
        ImmutableArray<PartInstance> instances = job.Instances;
        var transform = RigidTransform3D.Identity;

        var result = new NestResult(
            job.Id,
            new[]
            {
                new StockResult(1, new[]
                {
                    new Placement(instances[0].Id, transform),
                    new Placement(instances[1].Id, transform),
                }),
                new StockResult(2, new[]
                {
                    new Placement(instances[2].Id, transform),
                }),
            },
            unplacedInstanceIds: instances.Skip(3).Select(i => i.Id));

        Assert.Equal(2, result.Stocks.Length);
        Assert.Equal(new[] { "SQ/P1#1", "SQ/P1#2" }, result.Stocks[0].Placements.Select(p => p.InstanceId.Value));
        Assert.Equal("SQ/P2#1", result.Stocks[1].Placements.Single().InstanceId.Value);
        Assert.Equal(16, result.UnplacedInstanceIds.Length);
    }

    [Fact]
    public void Unplaced_instances_are_tracked_explicitly_and_disjointly()
    {
        Job job = SqJob();
        ImmutableArray<PartInstance> instances = job.Instances;
        var result = new NestResult(
            job.Id,
            new[] { new StockResult(1, new[] { new Placement(instances[0].Id, RigidTransform3D.Identity) }) },
            unplacedInstanceIds: new[] { instances[1].Id });

        Assert.Single(result.Stocks[0].Placements);
        Assert.Equal(new[] { "SQ/P1#2" }, result.UnplacedInstanceIds.Select(i => i.Value));
    }

    [Fact]
    public void An_instance_is_placed_at_most_once()
    {
        Job job = SqJob();
        PartInstanceId id = job.Instances[0].Id;
        var placement = new Placement(id, RigidTransform3D.Identity);

        // Twice in one stock.
        Assert.Throws<ArgumentException>(() => new StockResult(1, new[] { placement, placement }));

        // Once in each of two stocks.
        Assert.Throws<ArgumentException>(() => new NestResult(
            job.Id,
            new[]
            {
                new StockResult(1, new[] { placement }),
                new StockResult(2, new[] { new Placement(id, RigidTransform3D.Identity) }),
            }));

        // Placed and simultaneously unplaced.
        Assert.Throws<ArgumentException>(() => new NestResult(
            job.Id,
            new[] { new StockResult(1, new[] { placement }) },
            unplacedInstanceIds: new[] { id }));
    }

    [Fact]
    public void Stock_indices_are_1_based_and_unique()
    {
        var placement = new Placement(SqJob().Instances[0].Id, RigidTransform3D.Identity);

        Assert.Throws<ArgumentException>(() => new StockResult(0, new[] { placement }));

        Assert.Throws<ArgumentException>(() => new NestResult(
            new JobId("SQ"),
            new[]
            {
                new StockResult(1, new[] { placement }),
                new StockResult(1, new[] { new Placement(SqJob().Instances[1].Id, RigidTransform3D.Identity) }),
            }));
    }

    [Fact]
    public void A_placement_cannot_be_its_own_common_cut_partner()
    {
        PartInstanceId id = SqJob().Instances[0].Id;
        var selfPair = new CommonCutPair(id, PartEnd.Right, PartEnd.Left);

        Assert.Throws<ArgumentException>(() => new Placement(id, RigidTransform3D.Identity, selfPair));
    }

    [Fact]
    public void Common_cut_pairing_carries_the_decision_without_proving_mating()
    {
        ImmutableArray<PartInstance> instances = SqJob().Instances;
        var placement = new Placement(
            instances[0].Id,
            RigidTransform3D.Identity,
            new CommonCutPair(instances[1].Id, PartEnd.Right, PartEnd.Left));

        Assert.NotNull(placement.CommonCut);
        Assert.Equal(instances[1].Id, placement.CommonCut!.PartnerId);
        // Whether the cut ends actually mate is Geometry's validation (PRD §4), not Domain's.
    }
}
