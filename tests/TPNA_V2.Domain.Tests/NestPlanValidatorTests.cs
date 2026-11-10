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

    // ---- End profiles: material offsets, never a bounding box -------------------------

    /// <summary>A saw-cut profile: <c>amplitude · (1 − cos θ)</c>, 0 at θ = 0.</summary>
    private static EndProfile Saw(double amplitude, int count = 360)
    {
        var values = new double[count];
        for (int i = 0; i < count; i++)
            values[i] = amplitude * (1 - Math.Cos(i * Math.PI / 180.0));

        return EndProfile.FromSamples(values);
    }

    /// <summary>A 0.06 mm wobble — sampled, but close enough to square not to dominate a term.</summary>
    private static EndProfile Wobble() =>
        EndProfile.FromSamples(Enumerable.Range(0, 360).Select(i => i % 2 == 0 ? 0.0 : 0.06));

    private static NestResult Plan(Job job, params double[] starts)
    {
        var placements = new List<Placement>(starts.Length);
        for (int i = 0; i < starts.Length; i++)
            placements.Add(new Placement(
                job.Instances[i].Id, PlacementTransform.StockFrame(starts[i]), startXMm: starts[i]));

        return new NestResult(job.Id, new[] { new StockResult(1, placements) });
    }

    [Fact]
    public void Constant_profiles_reproduce_the_constant_separation()
    {
        Job job = TestSupport.ProfiledJob(6000, 5,
            ("A", 1000, EndProfile.Constant, EndProfile.Constant),
            ("B", 1000, EndProfile.Constant, EndProfile.Constant));

        Assert.Empty(NestPlanValidator.Validate(job, Plan(job, 0, 1005)));
        Assert.Contains(NestPlanValidator.Validate(job, Plan(job, 0, 1004.999)),
            v => v.Contains("gap violation"));
    }

    [Fact]
    public void A_definition_without_profiles_behaves_as_constant()
    {
        Job job = TestSupport.LengthJob(6000, interPartGapMm: 5, ("A", 1000, 1), ("B", 1000, 1));

        Assert.Empty(NestPlanValidator.Validate(job, Plan(job, 0, 1005)));
        Assert.Contains(NestPlanValidator.Validate(job, Plan(job, 0, 1004.999)),
            v => v.Contains("gap violation"));
    }

    [Fact]
    public void Inward_miter_profiles_pass_at_span_plus_gap()
    {
        // A's right end and B's left end are trimmed inside their datums (R ≤ 0, L ≥ 0) and
        // meet at the datum plane, so the profile term is 0 — the datum spacing is enough.
        Job job = TestSupport.ProfiledJob(6000, 5,
            ("A", 1000, EndProfile.Constant, Saw(-16)),
            ("B", 1000, Saw(16), EndProfile.Constant));

        Assert.Empty(NestPlanValidator.Validate(job, Plan(job, 0, 1005)));
    }

    [Fact]
    public void One_thousandth_of_a_millimetre_inside_the_gap_is_rejected()
    {
        Job job = TestSupport.ProfiledJob(6000, 5,
            ("A", 1000, EndProfile.Constant, Saw(-16)),
            ("B", 1000, Saw(16), EndProfile.Constant));

        string violation = Assert.Single(
            NestPlanValidator.Validate(job, Plan(job, 0, 1004.999)),
            v => v.Contains("gap violation"));

        Assert.DoesNotContain("end-profile advance", violation);
    }

    [Fact]
    public void An_outward_right_profile_requires_its_positive_advance()
    {
        // A's right profile protrudes 5 mm past its datum, so B must advance 5 mm more.
        Job job = TestSupport.ProfiledJob(6000, 5,
            ("A", 1000, EndProfile.Constant, Saw(2.5)),
            ("B", 1000, Wobble(), EndProfile.Constant));

        string violation = Assert.Single(
            NestPlanValidator.Validate(job, Plan(job, 0, 1005)),
            v => v.Contains("gap violation"));

        Assert.Contains("of end-profile advance", violation);
        Assert.Contains("10.000", violation);
        Assert.Empty(NestPlanValidator.Validate(job, Plan(job, 0, 1010)));
    }

    [Fact]
    public void A_left_profile_left_of_its_datum_requires_that_much_start_clearance()
    {
        // A's left profile reaches 2 mm left of its datum: at station 0 the material would sit
        // 2 mm before the stock start.
        Job job = TestSupport.ProfiledJob(6000, interPartGapMm: 0, startGapMm: 0,
            ("A", 1000, Saw(-1), EndProfile.Constant));

        string violation = Assert.Single(
            NestPlanValidator.Validate(job, Plan(job, 0)),
            v => v.Contains("before the start clearance"));

        Assert.Contains("left end-profile", violation);
        Assert.Empty(NestPlanValidator.Validate(job, Plan(job, 2)));
    }

    [Fact]
    public void Profiles_on_different_theta_bases_are_reported_not_thrown()
    {
        Job job = TestSupport.ProfiledJob(6000, 5,
            ("A", 1000, EndProfile.Constant, Saw(-16)),
            ("B", 1000, Saw(16, count: 359), EndProfile.Constant));

        ImmutableArray<string> violations = NestPlanValidator.Validate(job, Plan(job, 0, 1005));

        Assert.Contains(violations, v => v.Contains("cannot be certified"));
    }

    [Fact]
    public void A_right_profile_past_the_clamp_is_reported()
    {
        Job job = TestSupport.ProfiledJob(6000, interPartGapMm: 0,
            ("A", 1000, EndProfile.Constant, Saw(2.5)));

        Assert.Contains(NestPlanValidator.Validate(job, Plan(job, 4999)),
            v => v.Contains("beyond the right clamp"));
        Assert.Empty(NestPlanValidator.Validate(job, Plan(job, 4995)));
    }
}
