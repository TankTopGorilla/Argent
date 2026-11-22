using System.Collections.Immutable;
using System.Globalization;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// One placement-ready definition the mirror disclosure must consider: what was measured at each
/// end, and what the cutting list's own two cells say. A record rather than an argument list so a
/// caller cannot swap the measured pair against the listed pair by position.
/// </summary>
/// <param name="DefinitionId">Definition identity as the operator knows it (e.g. <c>P3-40x40x4 x 4</c>).</param>
/// <param name="Quantity">Instances of that definition — every one of them inherits the risk.</param>
/// <param name="LeftEnd">The measured end the caller calls left (the end at the minimum station).</param>
/// <param name="RightEnd">The other measured end.</param>
/// <param name="LeftCell">The cutting list's raw <c>Left End Cut</c> cell, verbatim.</param>
/// <param name="RightCell">The cutting list's raw <c>Right End Cut</c> cell, verbatim.</param>
public sealed record MirrorCandidate(
    string DefinitionId,
    int Quantity,
    EndCut LeftEnd,
    EndCut RightEnd,
    string LeftCell,
    string RightCell);

/// <summary>
/// HD-1: the disclosure for a part whose two ends differ.
///
/// <para><b>The bug this closes.</b> <see cref="StockFrameBuilder"/>'s own documentation says the
/// measured axis carries a canonical sign chosen by recognition — <c>DetectAxis</c>'s sign branch
/// tests the world-axis components, so it is an ordering of the world, not a statement about the
/// part — and that a part whose two ends differ may therefore be exported axially mirrored, with
/// callers obliged to flag it. Nothing flagging it means a saw operator receives the mirror of the
/// cutting list with both ends named and both angles correct: invisible from the report.</para>
///
/// <para><b>Disclosure, never a guess.</b> There is no geometric fact that says which end of a STEP
/// file is the operator's left; the cutting list's Left/Right cells are the only statement of
/// intent, and they may themselves have been written from the other end. So this type reports three
/// different things and never invents an orientation: the list agrees with the measurement's order,
/// it agrees only after a swap, or it cannot be cross-checked at all (a cope, free text, a cell that
/// matches neither order).</para>
///
/// <para><b>Who decides symmetry.</b> <see cref="EndCutSymmetry.AreSwappable"/> — Domain owns that
/// comparison because Domain is the only layer that may know the end subtypes. This type owns only
/// the CSV cell vocabulary (the saw-angle convention belongs to the import/export edge:
/// <c>EndCuts.cs</c> states that the domain angle is <c>90 − saw</c>).</para>
/// </summary>
public static class EndCutMirrorWarnings
{
    /// <summary>The prefix every line starts with, so an operator (or a grep) can find all of them.</summary>
    public const string Prefix = "mirror risk: ";

    /// <summary>
    /// One warning per asymmetric candidate, in the order given and skipping the symmetric ones, so
    /// two runs of the same cutting list produce the same warnings in the same order.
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
    /// handedness to lose) or when a caller provided no cells to compare against.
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

        string ends =
            $"{Prefix}{candidate.DefinitionId} ({Instances(candidate.Quantity)}): the two ends differ — " +
            $"left: {Describe(candidate.LeftEnd)}; right: {Describe(candidate.RightEnd)} — " +
            "so the exported solid may be the axial mirror of the cutting list. ";

        bool leftParsed = TryParseCell(candidate.LeftCell, out CellSpec left);
        bool rightParsed = TryParseCell(candidate.RightCell, out CellSpec right);
        string cells = leftParsed && rightParsed
            ? candidate.LeftCell.Trim() + " / " + candidate.RightCell.Trim()
            : Quote(candidate.LeftCell) + " / " + Quote(candidate.RightCell);

        if (!leftParsed || !rightParsed)
        {
            // A cope, a compound annotation this reader cannot trust, an empty cell: the list makes
            // no readable left/right statement, so say exactly that instead of guessing one.
            return ends +
                $"The cutting list's end cells ({cells}) are not plain saw angles, so they could not be " +
                "cross-checked against the measured ends — verify the first part against the drawing " +
                "and the list's own left/right meaning.";
        }

        if (Matches(candidate.LeftEnd, left) && Matches(candidate.RightEnd, right))
        {
            // The list's order agrees with the measurement's order — which still cannot prove
            // either file's own left is the operator's left. State the agreement, keep the doubt.
            return ends +
                $"Measured ends read the same as the list's Left/Right cells ({cells}), but that cell " +
                "order cannot prove the file's own left is the operator's left — verify the first " +
                "part against the drawing.";
        }

        if (Matches(candidate.LeftEnd, right) && Matches(candidate.RightEnd, left))
        {
            return ends +
                $"The list's Left/Right cells ({cells}) match only after swapping left and right: either " +
                "the file is oriented the other way round or the list was written from the other end — " +
                "verify before cutting.";
        }

        return ends +
            $"The list's Left/Right cells ({cells}) match neither order, so the list and the measurement " +
            "disagree about this part's ends — verify before cutting.";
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

    /// <summary>An empty cell reads as <c>(empty)</c> instead of two bare quotes.</summary>
    private static string Quote(string cell) =>
        string.IsNullOrWhiteSpace(cell) ? "(empty)" : "'" + OneLine(cell) + "'";

    private static string Instances(int quantity) =>
        quantity == 1 ? "1 instance" : quantity.ToString(CultureInfo.InvariantCulture) + " instances";

    /// <summary>A cell, translated into the product's normal-vs-axis vocabulary.</summary>
    private readonly record struct CellSpec(bool Square, ImmutableArray<double> Normals);

    /// <summary>
    /// Reads one cutting-list end cell as the saw angles it states. <c>90</c> is a square end; any
    /// other saw angle <c>s</c> in (0°, 90°) is a normal-vs-axis angle of <c>|90 − s|</c>; a
    /// compound cell (<c>54.14 + 35.86</c>) lists one angle per cut region. Anything else — a cope,
    /// free text, out-of-range numbers, a decimal comma — is refused rather than approximated, and
    /// the caller reports that it could not cross-check the cell.
    /// </summary>
    private static bool TryParseCell(string cell, out CellSpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(cell))
            return false;

        string[] parts = cell.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        var normals = ImmutableArray.CreateBuilder<double>(parts.Length);
        foreach (string part in parts)
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double saw)
                || !double.IsFinite(saw) || saw <= 0 || saw > 90)
            {
                return false;
            }

            // A 90° saw cut is the square end; a 0° normal has no cut face and is refused above.
            if (saw < 90)
                normals.Add(Math.Abs(90 - saw));
        }

        if (normals.Count == 0)
        {
            if (parts.Length != 1)
                return false;

            spec = new CellSpec(true, ImmutableArray<double>.Empty);
            return true;
        }

        spec = new CellSpec(false, normals.ToImmutable());
        return true;
    }

    /// <summary>
    /// Whether one measured end is the cut a cell states. A one-angle cell is a simple miter; a
    /// multi-angle cell is a complex end whose regions must pair one-to-one with the cell's angles
    /// (the same order-insensitive pairing the Phase-0.1 end comparison uses).
    /// </summary>
    private static bool Matches(EndCut end, CellSpec spec)
    {
        if (spec.Square)
            return end is SquareEndCut;

        if (spec.Normals.Length == 1)
        {
            return end is SimpleEndCut simple
                && Math.Abs(simple.NormalAngleDeg - spec.Normals[0]) <= EndCutSymmetry.AngleToleranceDeg;
        }

        if (end is not ComplexEndCut complex || complex.Regions.Length != spec.Normals.Length)
            return false;

        bool[] paired = new bool[complex.Regions.Length];
        foreach (double normal in spec.Normals)
        {
            bool found = false;
            for (int i = 0; i < complex.Regions.Length; i++)
            {
                if (paired[i])
                    continue;
                if (Math.Abs(complex.Regions[i].NormalAngleDeg - normal) <= EndCutSymmetry.AngleToleranceDeg)
                {
                    paired[i] = true;
                    found = true;
                    break;
                }
            }

            if (!found)
                return false;
        }

        return true;
    }

    /// <summary>This warning travels in a report bullet: one line, never a wrapped reason.</summary>
    private static string OneLine(string text) =>
        text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
}
