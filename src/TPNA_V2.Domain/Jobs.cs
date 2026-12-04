using System.Collections.Immutable;
using System.Globalization;

namespace TPNA_V2.Domain;

/// <summary>
/// Per-job settings (PRD §2 step 4). Every job has independent settings.
/// Canonical units are millimeters; stock left is X = 0 and placement grows along
/// +X, so the right clamp deadzone occupies [L − D, L] (PRD §4). Stock length is a
/// setting; part LENGTH and its tolerance stay undecided until the placement
/// contract is specified.
/// </summary>
public sealed record JobSettings
{
    /// <summary>Stock length L. Must be positive.</summary>
    public double StockLengthMm { get; }

    /// <summary>Starting clearance from the left stock end to the first part's leftmost geometry.</summary>
    public double StartGapMm { get; }

    /// <summary>Requested global minimum gap between neighboring part solids.</summary>
    public double InterPartGapMm { get; }

    /// <summary>Right clamp deadzone D; no part geometry may enter [L − D, L].</summary>
    public double RightClampDeadzoneMm { get; }

    /// <summary>Job-wide opt-in: valid mating cuts may touch at 0 mm (PRD §4).</summary>
    public bool AllowCommonCuts { get; }

    /// <summary>
    /// Job-wide opt-in: when <see cref="RightClampDeadzoneMm"/> is positive, eligible clean square-ended
    /// parts may sit flush against the raw stock end so the clamp deadzone becomes part of their body
    /// instead of scrap (no laser cuts inside the clamp zone; raw 90° rear end untouched).
    /// </summary>
    public bool AllowClampTailRecovery { get; }

    /// <summary>True when clamp tail recovery is enabled AND the machine has a positive right clamp deadzone.</summary>
    public bool ClampTailRecoveryActive => AllowClampTailRecovery && RightClampDeadzoneMm > 0;

    /// <summary>Cut width removed at every cut (mm). Zero means kerf is not modelled.</summary>
    public double KerfMm { get; }

    /// <summary>
    /// Optional head-trim (end-trim / facing cut) allowance removed from the raw stock start (mm).
    /// Zero means raw stock ends are assumed square with no end trim; when positive, the facing
    /// cut removes <see cref="HeadTrimMm"/> plus one <see cref="KerfMm"/> at the stock start.
    /// </summary>
    public double HeadTrimMm { get; }

    /// <summary>
    /// Material consumed at the stock start by the optional head-trim cut:
    /// <c>HeadTrimMm + KerfMm</c> when <see cref="HeadTrimMm"/> is positive, and <c>0</c> when
    /// <see cref="HeadTrimMm"/> is zero (even if <see cref="KerfMm"/> is positive).
    /// </summary>
    public double HeadTrimConsumedMm => HeadTrimMm > 0 ? HeadTrimMm + KerfMm : 0.0;

    /// <summary>
    /// Effective start X coordinate of the usable bar span: <see cref="StartGapMm"/> plus
    /// <see cref="HeadTrimConsumedMm"/>.
    /// </summary>
    public double EffectiveStartMm => StartGapMm + HeadTrimConsumedMm;

    /// <summary>
    /// What is on the rack: the bar lengths the nester may open, and how many of each. When the
    /// caller supplies none this is <see cref="StockInventory.Unlimited"/> at
    /// <see cref="StockLengthMm"/>, which is exactly the pre-inventory behaviour (one length, as
    /// many bars as the job needs). <see cref="StockLengthMm"/> stays the reference length of the
    /// run and the bar length of that default inventory; <see cref="Inventory"/> is authoritative
    /// for the nester.
    /// </summary>
    public StockInventory Inventory { get; }

    /// <summary>
    /// Leftover at a bar's right-hand end that is worth putting back on the rack. At or above this
    /// length the leftover is a remnant; below it, it is waste (Gap 3). Default 300 mm — a policy
    /// default, not a measurement: it is the length below which this shop treats an offcut as
    /// scrap rather than stock. It is a setting, so a shop with a different rack rule changes it.
    /// </summary>
    public double RemnantThresholdMm { get; }

    /// <summary>
    /// Separation required between two separately-cut neighbouring parts: the requested
    /// clearance plus the material the cut removes before the next part begins.
    /// </summary>
    public double SeparationMm => InterPartGapMm + KerfMm;

    public JobSettings(
        double stockLengthMm,
        double startGapMm,
        double interPartGapMm,
        double rightClampDeadzoneMm,
        bool allowCommonCuts = false,
        double kerfMm = 0,
        StockInventory? inventory = null,
        double remnantThresholdMm = 300,
        double headTrimMm = 0,
        bool allowClampTailRecovery = false)
    {
        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
            throw new ArgumentException("Stock length must be finite and positive.", nameof(stockLengthMm));
        ValidateNonNegative(startGapMm, nameof(startGapMm));
        ValidateNonNegative(interPartGapMm, nameof(interPartGapMm));
        ValidateNonNegative(rightClampDeadzoneMm, nameof(rightClampDeadzoneMm));
        ValidateNonNegative(kerfMm, nameof(kerfMm));
        ValidateNonNegative(headTrimMm, nameof(headTrimMm));

        double headTrimConsumedMm = headTrimMm > 0 ? headTrimMm + kerfMm : 0.0;
        double effectiveStartMm = startGapMm + headTrimConsumedMm;
        if (effectiveStartMm + rightClampDeadzoneMm >= stockLengthMm)
        {
            if (headTrimMm > 0)
            {
                throw new ArgumentException(
                    "Start gap + head trim (+ kerf) + right clamp deadzone must leave a positive usable span " +
                    $"(got {FormatMm(startGapMm)} + {FormatMm(headTrimConsumedMm)} + {FormatMm(rightClampDeadzoneMm)} >= {FormatMm(stockLengthMm)}).");
            }

            throw new ArgumentException(
                "Start gap + right clamp deadzone must leave a positive usable span " +
                $"(got {startGapMm} + {rightClampDeadzoneMm} >= {stockLengthMm}).");
        }
        if (!double.IsFinite(remnantThresholdMm) || remnantThresholdMm < 0)
            throw new ArgumentException("Remnant threshold must be finite and non-negative.", nameof(remnantThresholdMm));

        StockLengthMm = stockLengthMm;
        StartGapMm = startGapMm;
        InterPartGapMm = interPartGapMm;
        RightClampDeadzoneMm = rightClampDeadzoneMm;
        AllowCommonCuts = allowCommonCuts;
        AllowClampTailRecovery = allowClampTailRecovery;
        KerfMm = kerfMm;
        HeadTrimMm = headTrimMm;
        Inventory = inventory ?? StockInventory.Unlimited(stockLengthMm);
        RemnantThresholdMm = remnantThresholdMm;

        // The single-length rule above is this same inequality applied to StockLengthMm. A rack can
        // hold several lengths, so it is applied to every bar: one bar that cannot hold the start gap
        // plus the clamp is refused by name here, before recognition, instead of being opened later
        // and blamed on a part ("part length does not fit the usable stock span").
        foreach (StockBatch bar in Inventory.ByLength)
        {
            if (TryGetUsableLength(bar.LengthMm, out _, out string? reason))
                continue;

            throw new ArgumentException(
                $"{reason} (stock inventory: {Inventory.Describe()}). " +
                "Every bar on the rack must leave a positive usable span after the start gap and " +
                "the right clamp deadzone.",
                nameof(inventory));
        }
    }

    /// <summary>X where the right clamp exclusion starts on a bar of <paramref name="stockLengthMm"/>.</summary>
    public double RightClampStartFor(double stockLengthMm) => stockLengthMm - RightClampDeadzoneMm;

    /// <summary>Usable span of a bar of <paramref name="stockLengthMm"/>: [EffectiveStartMm, length − clamp].</summary>
    public double UsableLengthFor(double stockLengthMm) => stockLengthMm - EffectiveStartMm - RightClampDeadzoneMm;

    /// <summary>
    /// Whether a bar of <paramref name="stockLengthMm"/> leaves a positive usable span once the start
    /// gap (plus optional head trim and its kerf) and the right clamp deadzone are taken out of it.
    /// The same inequality the constructor applies to <see cref="StockLengthMm"/>, available for any bar length.
    ///
    /// <para><paramref name="reason"/>, when this returns false, states the arithmetic and stops
    /// there: the settings do not know a single part length, so nothing here claims a part does not
    /// fit — only that the bar itself cannot be used.</para>
    /// </summary>
    public bool TryGetUsableLength(double stockLengthMm, out double usableMm, out string? reason)
    {
        usableMm = UsableLengthFor(stockLengthMm);
        if (double.IsFinite(usableMm) && usableMm > 0)
        {
            reason = null;
            return true;
        }

        reason = HeadTrimMm > 0
            ? $"a {FormatMm(stockLengthMm)} mm bar cannot be used: effective start {FormatMm(EffectiveStartMm)} mm " +
              $"(start gap {FormatMm(StartGapMm)} mm + head trim {FormatMm(HeadTrimMm)} mm + kerf {FormatMm(KerfMm)} mm) " +
              $"+ right clamp {FormatMm(RightClampDeadzoneMm)} mm leave {FormatMm(usableMm)} mm of usable length"
            : $"a {FormatMm(stockLengthMm)} mm bar cannot be used: start gap {FormatMm(StartGapMm)} mm " +
              $"+ right clamp {FormatMm(RightClampDeadzoneMm)} mm leave {FormatMm(usableMm)} mm of usable length";
        return false;
    }

    /// <summary>X where the right clamp exclusion starts: [RightClampStartMm, StockLengthMm].</summary>
    public double RightClampStartMm => RightClampStartFor(StockLengthMm);

    /// <summary>Usable span for part geometry: [EffectiveStartMm, RightClampStartMm].</summary>
    public double UsableLengthMm => UsableLengthFor(StockLengthMm);

    private static void ValidateNonNegative(double value, string paramName)
    {
        if (!double.IsFinite(value) || value < 0)
            throw new ArgumentException("Gaps and deadzones must be finite and non-negative.", paramName);
    }

    /// <summary>Millimetres as the messages state them: no trailing zeros, invariant decimal point.</summary>
    private static string FormatMm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// One job: the verified cross-section identity its parts share, its independent
/// settings, and its part requests. Nest results attach to jobs later.
/// </summary>
public sealed record Job
{
    public JobId Id { get; }
    public CrossSectionIdentity CrossSection { get; }
    public JobSettings Settings { get; }
    public ImmutableArray<PartRequest> Requests { get; }

    /// <summary>Instance expansion of the requests, with stable unique ids.</summary>
    public ImmutableArray<PartInstance> Instances { get; }

    private Job(
        JobId id,
        CrossSectionIdentity crossSection,
        JobSettings settings,
        ImmutableArray<PartRequest> requests,
        ImmutableArray<PartInstance> instances)
    {
        Id = id;
        CrossSection = crossSection;
        Settings = settings;
        Requests = requests;
        Instances = instances;
    }

    public static Job Create(
        JobId id,
        CrossSectionIdentity crossSection,
        JobSettings settings,
        IEnumerable<PartRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(crossSection);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(requests);

        ImmutableArray<PartRequest> collected = requests.ToImmutableArray();
        if (collected.IsDefaultOrEmpty)
            throw new ArgumentException("A job needs at least one part request.", nameof(requests));

        var seenDefinitions = new HashSet<PartDefinitionId>();
        foreach (PartRequest request in collected)
        {
            if (!request.Definition.TryGetVerifiedCrossSection(out CrossSectionIdentity requestIdentity))
            {
                throw new ArgumentException(
                    $"Definition '{request.Definition.Id}' has no verified cross-section identity " +
                    $"(profile status: {request.Definition.Profile.Status}, " +
                    $"contour: {request.Definition.Contour?.Value ?? "unknown"}); " +
                    "it is excluded from nesting (PRD §3).");
            }

            if (!CrossSectionMatcher.AreCompatible(crossSection, requestIdentity))
            {
                throw new ArgumentException(
                    $"Definition '{request.Definition.Id}' does not share the job's cross-section identity.");
            }

            if (!seenDefinitions.Add(request.Definition.Id))
            {
                throw new ArgumentException(
                    $"Definition '{request.Definition.Id}' is requested twice in one job; aggregate quantities instead.");
            }
        }

        ImmutableArray<PartInstance> instances = collected
            .SelectMany(r => PartInstance.Expand(r))
            .ToImmutableArray();

        return new Job(id, crossSection, settings, collected, instances);
    }

    /// <summary>Replaces the job settings (kept independent per job).</summary>
    public Job WithSettings(JobSettings settings) => Create(Id, CrossSection, settings, Requests);
}
