using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// One targeted profile repair to apply to a discovered part definition before the binding gate.
/// Pairs a part identifier (its file stem, matched case-insensitively like <see cref="PartQuantity"/>)
/// with the domain <see cref="ProfileCorrection"/> to validate through <see cref="ProfileRepair.TryApply"/>.
/// </summary>
public sealed record PartRepairSpec
{
    public string PartId { get; }
    public ProfileCorrection Correction { get; }

    public PartRepairSpec(string partId, ProfileCorrection correction)
    {
        if (string.IsNullOrWhiteSpace(partId))
            throw new ArgumentException("Repair part id must be non-empty.", nameof(partId));
        ArgumentNullException.ThrowIfNull(correction);

        PartId = partId.Trim();
        Correction = correction;
    }
}
