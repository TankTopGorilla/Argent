namespace TPNA_V2.Domain;

/// <summary>
/// A VERIFIED contour proof for one part's cross-section: either a closed tube's support-width
/// profile (<see cref="ContourIdentity"/>) or an open profile's measured outline
/// (<see cref="OpenContourIdentity"/>).
///
/// <para><b>Why a sum type and not one widened type.</b> The two proofs measure different things and
/// are compared by different rules. A tube identity is a 360-sample support-width profile (outer and
/// inner, a bore exists) and is compared by <see cref="ContourEquivalence"/> under an in-plane
/// rotation. An open identity is a real outline (a single loop, no bore) and is compared by
/// <see cref="OpenContourEquivalence"/> pointwise on that outline. A single type holding either as
/// <c>object</c> — or a closed identity whose width fields were made nullable — would let a malformed
/// payload pass as the other kind. This type makes the two kinds explicit and imposes the invariant in
/// the constructor: <b>exactly one</b> proof is ever present, and its kind must agree with the section
/// shape that carries it.</para>
///
/// <para><b>Fail-closed, and enforced here rather than by convention.</b> There is no public
/// constructor that takes a nullable proof, and no way to build a proof that is "neither": the only
/// constructors take a concrete, non-null identity of one kind. "Both" is unrepresentable by
/// construction; "neither" is the absence of the proof itself (<c>null</c> where a
/// <see cref="ContourProof"/> is expected), which every caller already treats as "not established".</para>
///
/// <para><b>Trust boundary unchanged.</b> This wrapper mints nothing. The identities inside are still
/// only constructible by the adapter (internal constructors) or by
/// <see cref="OpenContourIdentity.TryCreate"/> from a measured loop. Carrying a
/// <see cref="ContourProof"/> proves a part has a measured contour; whether two contours denote the
/// same section stays a pairwise, tolerance-based decision made at grouping time.</para>
/// </summary>
public abstract record ContourProof
{
    /// <summary>Which kind of proof this is — dispatch on this, never on a cast that might default.</summary>
    public abstract ContourProofKind Kind { get; }

    /// <summary>The canonical serialization of the underlying identity (identity value as data).</summary>
    public abstract string Value { get; }

    private ContourProof()
    {
    }

    /// <summary>
    /// Wraps a measured support-width identity as its (only) proof kind.
    /// <para>
    /// The mapping is TOTAL and one-directional, which is why an implicit conversion is honest here:
    /// <see cref="ContourIdentity"/> is <em>always and only</em> a closed proof, and there is no
    /// implicit path in the other direction (an <see cref="OpenContourIdentity"/> is a different type
    /// with no conversion at all). It therefore cannot smuggle a closed proof into an open shape:
    /// <see cref="CrossSectionIdentity"/>'s constructor re-checks the pairing through
    /// <see cref="TryCreate"/> and throws on a mismatch, and "both"/"neither" stay unrepresentable.
    /// </para>
    /// <para><b>A null identity stays null.</b> "No contour proof established" is a legitimate,
    /// load-bearing state — it is what sends a part to review instead of silently grouping it — so
    /// converting it into an exception would turn an honest absence into a crash. The null check is
    /// therefore part of the conversion's contract, not a convenience.</para>
    /// </summary>
    public static implicit operator ContourProof?(ContourIdentity? identity) =>
        identity is null ? null : new Closed(identity);

    /// <summary>
    /// A closed tube's support-width proof.
    /// <para>
    /// <see cref="ContourIdentity"/> converts here implicitly because the mapping is TOTAL and
    /// one-directional: a support-width identity is always and only a closed proof, and there is no
    /// implicit path to <see cref="Open"/> (an outline identity is a different type). The conversion
    /// therefore cannot smuggle a closed proof into an open shape — <see cref="CrossSectionIdentity"/>'s
    /// constructor re-checks the pairing through <see cref="TryCreate"/> and throws. It exists so the
    /// closed/call-site surface did not have to change for this phase, which is what keeps open-profile
    /// work away from the closed-tube code path.
    /// </para>
    /// </summary>
    public sealed record Closed : ContourProof
    {
        /// <summary>The measured support-width identity.</summary>
        public ContourIdentity Identity { get; }

        /// <param name="identity">The measured support-width identity; required.</param>
        public Closed(ContourIdentity identity) =>
            Identity = identity ?? throw new ArgumentException(
                "A closed contour proof requires a measured ContourIdentity.", nameof(identity));

        public override ContourProofKind Kind => ContourProofKind.Closed;

        public override string Value => Identity.Value;

        public override string ToString() => Identity.Value;
    }

    /// <summary>An open profile's outline proof.</summary>
    public sealed record Open : ContourProof
    {
        /// <summary>The measured outline identity.</summary>
        public OpenContourIdentity Identity { get; }

        /// <param name="identity">The measured outline identity; required.</param>
        public Open(OpenContourIdentity identity) =>
            Identity = identity ?? throw new ArgumentException(
                "An open contour proof requires a measured OpenContourIdentity.", nameof(identity));

        public override ContourProofKind Kind => ContourProofKind.Open;

        public override string Value => Identity.Value;

        public override string ToString() => Identity.Value;
    }

    /// <summary>
    /// Wraps whichever identity was measured, or refuses when that identity's kind does not fit the
    /// section shape. This is the ONE place the shape/proof agreement is decided, so no caller can
    /// pair a channel with a bore or a tube with an outline.
    /// </summary>
    /// <param name="shape">The section family the part was measured as.</param>
    /// <param name="closed">The support-width identity, when the section is closed.</param>
    /// <param name="open">The outline identity, when the section is open.</param>
    /// <param name="proof">The proof, when exactly one was supplied and it fits the shape.</param>
    /// <param name="refusal">Why not, in words an operator can act on, when it does not fit.</param>
    public static bool TryCreate(
        SectionShape shape,
        ContourIdentity? closed,
        OpenContourIdentity? open,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ContourProof? proof,
        out string? refusal)
    {
        proof = null;

        if (closed is not null && open is not null)
        {
            refusal =
                $"section {shape}: BOTH a closed support-width identity and an open outline identity " +
                "were supplied — they are different kinds of measurement and only one can be true.";
            return false;
        }

        if (closed is null && open is null)
        {
            refusal = $"section {shape}: no contour proof was supplied, so equivalence is not established.";
            return false;
        }

        bool openShape = SectionShapeRules.IsOpen(shape);

        if (open is not null)
        {
            if (!openShape)
            {
                refusal =
                    $"section {shape}: an OPEN outline identity cannot prove a closed section — " +
                    "a tube has a bore and is compared by its support-width profile, not by an outline.";
                return false;
            }

            proof = new Open(open);
            refusal = null;
            return true;
        }

        if (openShape)
        {
            refusal =
                $"section {shape}: a CLOSED support-width identity cannot prove an open section — " +
                "an open profile has no bore, so its width profile carries no information about its mouth.";
            return false;
        }

        proof = new Closed(closed!);
        refusal = null;
        return true;
    }
}

/// <summary>Which kind of contour proof a part carries.</summary>
public enum ContourProofKind
{
    /// <summary>A closed section's 360-sample support-width profile (outer + inner).</summary>
    Closed,

    /// <summary>An open section's measured outline (one loop, no bore).</summary>
    Open,
}
