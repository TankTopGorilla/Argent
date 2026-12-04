using System.Collections.Immutable;

namespace TPNA_V2.Domain;

/// <summary>
/// One imported part definition: what one source file represents (PRD §2: one file
/// = one profile part). Carries descriptive data only — no CAD geometry, no OCCT,
/// no file dialogs. Quantities and instances are separate concepts.
/// </summary>
public sealed record ImportedPartDefinition
{
    public PartDefinitionId Id { get; }
    public string Name { get; }

    /// <summary>Source label for provenance (e.g. "P3-40x40x4 x 4.step"). Data only.</summary>
    public string? SourceFileName { get; }

    public ProfileData Profile { get; }
    public EndCut LeftEnd { get; }
    public EndCut RightEnd { get; }

    /// <summary>
    /// VERIFIED contour proof from the future geometry adapter: either a closed tube's support-width
    /// profile or an open profile's measured outline (see <see cref="ContourProof"/>). null = unknown,
    /// in which case the part is never silently grouped.
    /// </summary>
    public ContourProof? Contour { get; }

    /// <summary>
    /// Measured axial length (mm) along the stock axis. Null = not established, in which
    /// case the part can never be placed (the nester reports it as Unsupported). It is
    /// measured, never read from a cutting list (PRD: lists are expectations only).
    /// </summary>
    public double? LengthMm { get; }

    /// <summary>
    /// True shape of the left end as material offsets relative to <see cref="LengthMm"/>'s
    /// datum (normally ≥ 0, i.e. trimmed inside the datum). Never a bounding box and never a
    /// reserved blank length; <see cref="EndProfile.Constant"/> means a square or unmeasured end.
    /// </summary>
    public EndProfile LeftProfile { get; }

    /// <summary>
    /// True shape of the right end as material offsets relative to its datum (normally ≤ 0).
    /// </summary>
    public EndProfile RightProfile { get; }

    /// <summary>
    /// Measured axial distance (mm) from the left end (<c>tMin</c>) before any non-raw-stock laser
    /// feature (hole, slot, window, notch, chamfer, miter/cope face) begins. <c>0</c> when the left
    /// end is not a clean 90° square cut; <c>null</c> when unmeasured (fail-closed: never eligible
    /// for clamp tail recovery).
    /// </summary>
    public double? LeftEndCleanSpanMm { get; }

    /// <summary>
    /// Measured axial distance (mm) from the right end (<c>tMax</c>) before any non-raw-stock laser
    /// feature begins. <c>0</c> when the right end is not a clean 90° square cut; <c>null</c> when
    /// unmeasured (fail-closed: never eligible for clamp tail recovery).
    /// </summary>
    public double? RightEndCleanSpanMm { get; }

    public ImportedPartDefinition(
        PartDefinitionId id,
        string name,
        string? sourceFileName,
        ProfileData profile,
        EndCut leftEnd,
        EndCut rightEnd,
        ContourProof? contour,
        double? lengthMm = null,
        EndProfile? leftProfile = null,
        EndProfile? rightProfile = null,
        double? leftEndCleanSpanMm = null,
        double? rightEndCleanSpanMm = null)
    {
        Id = id ?? throw new ArgumentException("Definition id is required.", nameof(id));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Definition name must be non-empty.", nameof(name));
        Profile = profile ?? throw new ArgumentException("Profile data is required.", nameof(profile));
        LeftEnd = leftEnd ?? throw new ArgumentException("Left end is required.", nameof(leftEnd));
        RightEnd = rightEnd ?? throw new ArgumentException("Right end is required.", nameof(rightEnd));

        if (lengthMm is not null && (!double.IsFinite(lengthMm.Value) || lengthMm.Value <= 0))
        {
            throw new ArgumentException(
                "A measured length must be finite and strictly positive when present.",
                nameof(lengthMm));
        }

        if (leftEndCleanSpanMm is not null && (!double.IsFinite(leftEndCleanSpanMm.Value) || leftEndCleanSpanMm.Value < 0))
        {
            throw new ArgumentException(
                "Left end clean span must be finite and non-negative when present.",
                nameof(leftEndCleanSpanMm));
        }

        if (rightEndCleanSpanMm is not null && (!double.IsFinite(rightEndCleanSpanMm.Value) || rightEndCleanSpanMm.Value < 0))
        {
            throw new ArgumentException(
                "Right end clean span must be finite and non-negative when present.",
                nameof(rightEndCleanSpanMm));
        }

        Name = name;
        SourceFileName = sourceFileName;
        Contour = contour;
        LengthMm = lengthMm;
        LeftProfile = leftProfile ?? EndProfile.Constant;
        RightProfile = rightProfile ?? EndProfile.Constant;
        LeftEndCleanSpanMm = leftEndCleanSpanMm;
        RightEndCleanSpanMm = rightEndCleanSpanMm;
    }

    /// <summary>
    /// Yields the verified cross-section identity only when BOTH proofs exist:
    /// verified descriptive data and a verified contour-equivalence identity.
    /// </summary>
    public bool TryGetVerifiedCrossSection(out CrossSectionIdentity identity)
    {
        identity = null!;
        if (Contour is null || !Profile.TryGetVerified(out MeasuredProfile verified))
            return false;

        identity = new CrossSectionIdentity(verified.Shape, verified.Dimensions, Contour);
        return true;
    }

    /// <summary>
    /// Replaces the descriptive profile only (the repair path). Identity, source file,
    /// ends, contour evidence, measured length, both end profiles, and clean end spans are preserved.
    /// </summary>
    public ImportedPartDefinition WithProfile(ProfileData profile) =>
        new(Id, Name, SourceFileName, profile, LeftEnd, RightEnd, Contour, LengthMm,
            LeftProfile, RightProfile, LeftEndCleanSpanMm, RightEndCleanSpanMm);
}

/// <summary>
/// The requested quantity of one definition (architecture §3: "PartRequests
/// (part definition + quantity)"). A quantity of 12 expands to 12 uniquely
/// identified instances without importing geometry 12 times.
/// </summary>
public sealed record PartRequest
{
    public ImportedPartDefinition Definition { get; }
    public int Quantity { get; }

    public PartRequest(ImportedPartDefinition definition, int quantity)
    {
        Definition = definition ?? throw new ArgumentException("Definition is required.", nameof(definition));
        if (quantity < 1)
            throw new ArgumentException("Quantity must be at least 1.", nameof(quantity));
        Quantity = quantity;
    }
}

/// <summary>One requested part instance with a stable, deterministic id.</summary>
public sealed record PartInstance
{
    public PartInstanceId Id { get; }
    public PartDefinitionId DefinitionId { get; }

    public PartInstance(PartInstanceId id, PartDefinitionId definitionId)
    {
        Id = id ?? throw new ArgumentException("Instance id is required.", nameof(id));
        DefinitionId = definitionId ?? throw new ArgumentException("Definition id is required.", nameof(definitionId));
    }

    /// <summary>
    /// Expands a request into its instances with stable ids "{definitionId}#1..#n".
    /// </summary>
    public static ImmutableArray<PartInstance> Expand(PartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var builder = ImmutableArray.CreateBuilder<PartInstance>(request.Quantity);
        for (int i = 1; i <= request.Quantity; i++)
        {
            builder.Add(new PartInstance(
                new PartInstanceId($"{request.Definition.Id.Value}#{i}"),
                request.Definition.Id));
        }

        return builder.MoveToImmutable();
    }
}
