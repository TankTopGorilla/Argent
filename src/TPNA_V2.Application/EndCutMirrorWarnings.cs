using System.Collections.Immutable;
using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// One placement-ready definition the mirror disclosure must consider: what was measured at each
/// end. A record rather than an argument list so a caller cannot swap the measured pair by position.
/// </summary>
/// <param name="DefinitionId">Definition identity as the operator knows it (e.g. <c>P3-40x40x4 x 4</c>).</param>
/// <param name="Quantity">Instances of that definition — every one of them inherits the risk.</param>
/// <param name="LeftEnd">The measured end the caller calls left (the end at the minimum station).</param>
/// <param name="RightEnd">The other measured end.</param>
public sealed record MirrorCandidate(
    string DefinitionId,
    int Quantity,
    EndCut LeftEnd,
    EndCut RightEnd);

/// <summary>
/// HD-1: the disclosure for a part whose two ends differ.
///
/// <para><b>The bug this closes.</b> <see cref="StockFrameBuilder"/>'s own documentation says the
/// measured axis carries a canonical sign chosen by recognition — <c>DetectAxis</c>'s sign branch
/// tests the world-axis components, so it is an ordering of the world, not a statement about the
/// part — and that a part whose two ends differ may therefore be exported axially mirrored, with
/// callers obliged to flag it. Nothing flagging it means a saw operator receives the mirror of the
/// design with both ends named and both angles correct: invisible from the report.</para>
///
/// <para><b>Disclosure, never a guess.</b> There is no geometric fact that says which end of a STEP
/// file is the operator's left. So this type states what it measured, says plainly that the export
/// may be mirrored, and tells the operator to verify the first part against the drawing. It never
/// invents an orientation.</para>
///
/// <para><b>What changed when the part list went.</b> The warning used to carry a three-way
/// cross-check against the list's own Left/Right cells ("the list agrees", "agrees only after a
/// swap", "matches neither"). That file is no longer an input, so there is no second opinion to
/// compare with and the warning no longer pretends to have one. <b>This is a real reduction in
/// operator information</b>: the asymmetry and the mirror risk are still disclosed, but the
/// list-based corroboration is gone with the list.</para>
///
/// <para><b>Who decides symmetry.</b> <see cref="EndCutSymmetry.AreSwappable"/> — Domain owns that
/// comparison because Domain is the only layer that may know the end subtypes.</para>
/// </summary>
public static class EndCutMirrorWarnings
{
    /// <summary>The prefix every line starts with, so an operator (or a grep) can find all of them.</summary>
    public const string Prefix = "mirror risk: ";

    /// <summary>
    /// One warning per asymmetric candidate, in the order given and skipping the symmetric ones, so
    /// two runs of the same job produce the same warnings in the same order.
    /// </summary>
    public static ImmutableArray<string> For(IEnumerable<MirrorCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var warnings = ImmutableArray.CreateBuilder<string>();
        foreach (MirrorCandidate candidate in candidates)
        {
            string? warning = For(candidate);
            if (warning is not null)
                warnings.Add(warning);
        }

        return warnings.ToImmutable();
    }

    /// <summary>
    /// The warning for one definition, or <c>null</c> when its two ends are interchangeable (no
    /// handedness to lose).
    /// </summary>
    public static string? For(MirrorCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(candidate.LeftEnd);
        ArgumentNullException.ThrowIfNull(candidate.RightEnd);

        // Symmetric ends: swapping them changes no cut, so an orientation claim would be noise —
        // and every 90/90 and 45/45 part in the approved fixtures is exactly this.
        if (EndCutSymmetry.AreSwappable(candidate.LeftEnd, candidate.RightEnd, out _))
            return null;

        return
            $"{Prefix}{candidate.DefinitionId} ({Instances(candidate.Quantity)}): the two ends differ — " +
            $"left: {Describe(candidate.LeftEnd)}; right: {Describe(candidate.RightEnd)} — " +
            "so the exported solid may be the axial mirror of the design. Nothing in the part's own " +
            "geometry says which end is the operator's left: verify the first part against the drawing.";
    }

    /// <summary>
    /// One end in the operator vocabulary the cut schedule already uses (<see cref="EndCutDto.Describe"/>),
    /// folded to a single line: this text is embedded in a report bullet, and a review reason can
    /// carry line breaks.
    ///
    /// <para>Unlike a cut-schedule CELL, this bullet has no header above it stating what an angle
    /// means, so the unit is named here — once per warning, by the caller, never once per end.</para>
    /// </summary>
    private static string Describe(EndCut end) =>
        OneLine(EndCutDto.From(end).DescribeWithUnit());

    private static string Instances(int quantity) =>
        quantity == 1 ? "1 instance" : quantity.ToString(CultureInfo.InvariantCulture) + " instances";

    /// <summary>This warning travels in a report bullet: one line, never a wrapped reason.</summary>
    private static string OneLine(string text) =>
        text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
}
