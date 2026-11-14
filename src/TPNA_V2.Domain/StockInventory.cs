using System.Collections.Immutable;
using System.Globalization;

namespace TPNA_V2.Domain;

/// <summary>
/// One length of stock on the rack, and how many bars of it there are. <c>Count == int.MaxValue</c>
/// means "unlimited": the behaviour every job had before inventory existed, kept as the
/// compatibility default (<see cref="StockInventory.Unlimited"/>).
/// </summary>
public sealed record StockBatch
{
    /// <summary>Bar length (mm). Finite and positive.</summary>
    public double LengthMm { get; }

    /// <summary>How many bars of this length the workshop actually has. Always at least 1.</summary>
    public int Count { get; }

    public bool IsUnlimited => Count == int.MaxValue;

    public StockBatch(double lengthMm, int count)
    {
        if (!double.IsFinite(lengthMm) || lengthMm <= 0)
            throw new ArgumentException("Stock length must be finite and positive.", nameof(lengthMm));
        if (count < 1)
            throw new ArgumentException("A stock batch needs at least one bar (use int.MaxValue for unlimited).", nameof(count));

        LengthMm = lengthMm;
        Count = count;
    }
}

/// <summary>
/// What is on the rack: one batch per bar length. The nester opens bars from these batches and
/// stops when a batch's count is used up — a finite rack, not an unlimited supply of one length.
///
/// <para>Empty is a valid, explicitly empty rack (no bar can be consumed); it is never the same
/// as "unlimited". Duplicate lengths are rejected: one rack has one count per length.</para>
/// </summary>
public sealed record StockInventory
{
    public ImmutableArray<StockBatch> Batches { get; }

    public StockInventory(IEnumerable<StockBatch> batches)
    {
        ArgumentNullException.ThrowIfNull(batches);

        ImmutableArray<StockBatch> collected = batches.ToImmutableArray();
        if (collected.Any(b => b is null))
            throw new ArgumentException("A stock batch is required.", nameof(batches));

        double? duplicate = collected
            .GroupBy(b => b.LengthMm)
            .Where(g => g.Count() > 1)
            .Select(g => (double?)g.Key)
            .FirstOrDefault();
        if (duplicate is double twice)
        {
            throw new ArgumentException(
                "One rack cannot declare the same stock length twice " +
                $"({twice.ToString("0.###", CultureInfo.InvariantCulture)} mm); aggregate the count instead.",
                nameof(batches));
        }

        Batches = collected;
    }

    /// <summary>No bars at all — a job against an empty rack has nothing to open.</summary>
    public static StockInventory Empty { get; } = new(Array.Empty<StockBatch>());

    public bool IsEmpty => Batches.IsDefaultOrEmpty;

    /// <summary>Every bar has the same length and there are infinitely many of them.</summary>
    public bool IsUnlimited => Batches.Length == 1 && Batches[0].IsUnlimited;

    /// <summary>The longest bar on the rack (0 for an empty rack).</summary>
    public double LongestMm => Batches.IsDefaultOrEmpty ? 0 : Batches.Max(b => b.LengthMm);

    /// <summary>Batches ordered by length, which is also the order the reports print.</summary>
    public IEnumerable<StockBatch> ByLength =>
        (Batches.IsDefaultOrEmpty ? ImmutableArray<StockBatch>.Empty : Batches).OrderBy(b => b.LengthMm);

    /// <summary>
    /// The one constructor that keeps every existing plan bit-identical: an unbounded number of
    /// bars of a single length.
    /// </summary>
    public static StockInventory Unlimited(double lengthMm) =>
        new(new[] { new StockBatch(lengthMm, int.MaxValue) });

    public static StockInventory Of(params StockBatch[] batches) => new(batches ?? Array.Empty<StockBatch>());

    /// <summary>The rack as the report states it: "4 × 6000 mm, 2 × 12000 mm".</summary>
    public string Describe()
    {
        if (IsEmpty)
            return "empty rack";

        return string.Join(", ", ByLength.Select(b =>
            b.IsUnlimited ? $"unlimited × {Mm(b.LengthMm)} mm" : $"{b.Count} × {Mm(b.LengthMm)} mm"));
    }

    /// <summary>
    /// The sentence an operator needs when the plan cannot continue: the shortage by length.
    /// "4 bars of 6000 mm and 2 of 12000 mm are fully used".
    /// </summary>
    public string DescribeExhausted()
    {
        if (IsEmpty)
            return "no stock is declared";

        // The first clause carries the unit ("4 bars of 6000 mm"), the rest only the count
        // ("2 of 12000 mm"): the sentence the operator reads in the report.
        string[] clauses = ByLength
            .Select((b, i) => i == 0
                ? b.Count == 1 ? $"1 bar of {Mm(b.LengthMm)} mm" : $"{b.Count} bars of {Mm(b.LengthMm)} mm"
                : $"{b.Count} of {Mm(b.LengthMm)} mm")
            .ToArray();

        string list = clauses.Length == 1
            ? clauses[0]
            : string.Join(", ", clauses.Take(clauses.Length - 1)) + " and " + clauses[^1];

        long total = Batches.All(b => !b.IsUnlimited) ? Batches.Sum(b => (long)b.Count) : 2;
        return list + (total == 1 ? " is fully used" : " are fully used");
    }

    public bool Equals(StockInventory? other) =>
        other is not null
        && (Batches.IsDefaultOrEmpty ? other.Batches.IsDefaultOrEmpty : !other.Batches.IsDefaultOrEmpty)
        && Batches.AsSpan().SequenceEqual(other.Batches.AsSpan());

    public override int GetHashCode()
    {
        int hash = 17;
        foreach (StockBatch batch in Batches.IsDefaultOrEmpty ? ImmutableArray<StockBatch>.Empty : Batches)
            hash = unchecked(hash * 31 + batch.GetHashCode());
        return hash;
    }

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
