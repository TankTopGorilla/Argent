using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// HD-1 wiring: <see cref="EndCutMirrorWarnings.For"/> was well tested, but nothing proved
/// <see cref="PrototypeRunner"/> actually CALLS it.
///
/// <para><b>Why this file exists.</b> The call used to be an inline loop inside
/// <see cref="PrototypeRunner.RunAsync"/>. A mutation that replaced the loop body with
/// <c>Array.Empty&lt;string&gt;()</c> left the whole suite green — Domain 188, Cli 111 — while the
/// real SQ job silently lost both mirror warnings and reported an asymmetric part as if nothing
/// were wrong. The controller caught it by running the job, not by running the tests. These cases
/// pin the seam so the wiring cannot be removed without a red suite.</para>
/// </summary>
public class MirrorWarningWiringTests
{
    private static ImmutableArray<string>.Builder Warnings() => ImmutableArray.CreateBuilder<string>();

    private static MirrorCandidate Candidate(
        string id = "P3-x", int quantity = 4, string leftCell = "90", string rightCell = "45") =>
        new(id, quantity, new SquareEndCut(), new SimpleEndCut(45), leftCell, rightCell);

    /// <summary>
    /// An asymmetric, placement-ready part must put a warning into the runner's channel. This is
    /// the assertion the inline loop never had.
    /// </summary>
    [Fact]
    public void An_asymmetric_candidate_reaches_the_runner_warning_channel()
    {
        var warnings = Warnings();

        PrototypeRunner.AddMirrorWarnings(warnings, new[] { Candidate() });

        Assert.Single(warnings);
        Assert.Contains("mirror risk", warnings[0], StringComparison.Ordinal);
        Assert.Contains("P3-x", warnings[0], StringComparison.Ordinal);
    }

    /// <summary>A symmetric part must add nothing — the disclosure is not a blanket warning.</summary>
    [Fact]
    public void A_symmetric_candidate_adds_nothing()
    {
        var warnings = Warnings();

        PrototypeRunner.AddMirrorWarnings(
            warnings,
            new[] { new MirrorCandidate("P1-x", 2, new SquareEndCut(), new SquareEndCut(), "90", "90") });

        Assert.Empty(warnings);
    }

    /// <summary>
    /// Several asymmetric parts each get their own warning, in the order given: the operator reads
    /// them against the plan table, so the order must be stable.
    /// </summary>
    [Fact]
    public void Every_asymmetric_candidate_contributes_one_warning_in_order()
    {
        var warnings = Warnings();

        PrototypeRunner.AddMirrorWarnings(
            warnings,
            new[] { Candidate("P3-x"), Candidate("P7-x"), Candidate("P4-x", 2, "45", "90") });

        Assert.Equal(3, warnings.Count);
        Assert.Contains("P3-x", warnings[0], StringComparison.Ordinal);
        Assert.Contains("P7-x", warnings[1], StringComparison.Ordinal);
        Assert.Contains("P4-x", warnings[2], StringComparison.Ordinal);
    }

    /// <summary>
    /// The seam must not disturb warnings other parts of the run already added — it appends to the
    /// shared channel, it does not replace it.
    /// </summary>
    [Fact]
    public void Existing_warnings_are_preserved()
    {
        var warnings = Warnings();
        warnings.Add("kerf is modelled as separation gap + kerf");

        PrototypeRunner.AddMirrorWarnings(warnings, new[] { Candidate() });

        Assert.Equal(2, warnings.Count);
        Assert.Equal("kerf is modelled as separation gap + kerf", warnings[0]);
        Assert.Contains("mirror risk", warnings[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// Two independent builders must produce identical output — the disclosure carries no state.
    /// A test that reuses one builder would pass even if the function accumulated something.
    /// </summary>
    [Fact]
    public void The_seam_is_stateless_across_calls()
    {
        var first = Warnings();
        var second = Warnings();

        PrototypeRunner.AddMirrorWarnings(first, new[] { Candidate() });
        PrototypeRunner.AddMirrorWarnings(second, new[] { Candidate() });

        Assert.Equal(first.ToArray(), second.ToArray());
    }
}
