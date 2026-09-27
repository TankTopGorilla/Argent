namespace TPNA_V2.Domain;

/// <summary>
/// Stable identity of an imported part definition (one source file = one definition).
/// Instance quantities never create additional definitions.
/// </summary>
public sealed record PartDefinitionId
{
    public string Value { get; }

    public PartDefinitionId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Part definition id must be non-empty.", nameof(value));
        Value = value;
    }

    public override string ToString() => Value;
}

/// <summary>
/// Stable identity of one requested part instance. Deterministic and unique per
/// definition index (e.g. "SQ/P3#1".."SQ/P3#4"), so placements can reference it.
/// </summary>
public sealed record PartInstanceId
{
    public string Value { get; }

    public PartInstanceId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Part instance id must be non-empty.", nameof(value));
        Value = value;
    }

    public override string ToString() => Value;
}

/// <summary>Identity of one job (one verified cross-section group).</summary>
public sealed record JobId
{
    public string Value { get; }

    public JobId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Job id must be non-empty.", nameof(value));
        Value = value;
    }

    public override string ToString() => Value;
}

/// <summary>The two ends of a profile part (source CSVs use LeftCut/RightCut).</summary>
public enum PartEnd { Left, Right }
