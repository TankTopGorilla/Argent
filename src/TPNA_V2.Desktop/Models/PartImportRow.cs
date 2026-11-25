using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TPNA_V2.Application;

namespace TPNA_V2.Desktop.Models;

/// <summary>Lifecycle state of one part row inside the Import Parts dialog.</summary>
public enum PartRowStatus
{
    /// <summary>Recognition worker is measuring the CAD file.</summary>
    Measuring,

    /// <summary>Recognised and placement-ready.</summary>
    Ready,

    /// <summary>Recognition or binding failed; row stays visible with its reason and is excluded from OK.</summary>
    Failed,
}

/// <summary>
/// Immutable snapshot of one row in the Import Parts dialog so re-opening Import restores every
/// row — including skipped (quantity 0) and failed rows — without re-measuring from scratch.
/// </summary>
public sealed record PartImportRowSnapshot(
    string FilePath,
    string Stem,
    PartRowStatus Status,
    string ProfileLabel,
    double? LengthMm,
    string? FailureReason,
    int Quantity,
    string? WarningMessage = null);

/// <summary>
/// Confirmed output of the Import Parts dialog: <see cref="SelectedParts"/> is the direct output of
/// <see cref="PartDirectory.Select"/> (failed rows excluded, quantity 0 skipped), while
/// <see cref="Rows"/> preserves the full dialog state for reopening.
/// </summary>
public sealed record ImportPartsResult(
    IReadOnlyList<SelectedPart> SelectedParts,
    ImmutableArray<PartImportRowSnapshot> Rows,
    int AssemblyMultiplier = 1)
{
    public ImmutableArray<string> PartFiles { get; } =
        SelectedParts.Select(part => part.Path).ToImmutableArray();

    public ImmutableArray<PartQuantity> Quantities { get; } =
        SelectedParts.Select(part => new PartQuantity(part.Id, part.Quantity)).ToImmutableArray();

    public int TotalPieces { get; } = SelectedParts.Sum(part => part.Quantity);
}
