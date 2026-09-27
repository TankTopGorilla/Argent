namespace TPNA_V2.Domain;

/// <summary>
/// A VERIFIED contour-equivalence identity, supplied by the future geometry adapter
/// (PRD §7 leaves detailed contour-equivalence and mirrored-profile rules to later
/// tested decisions — this type is the contract slot for them). Opaque to the domain:
/// two parts are contour-equivalent exactly when their verified contour identities
/// are equal. Section shape + dimension tolerance is NEVER sufficient proof of
/// cross-section equivalence on its own.
/// </summary>
public sealed record ContourIdentity
{
    public string Value { get; }

    public ContourIdentity(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Contour identity must be non-empty.", nameof(value));
        Value = value;
    }

    public override string ToString() => Value;
}
