using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.Mapping;

/// <summary>
/// Maps a real-file observation into Phase 1 domain types. Preserves source-file and
/// part-definition identity (the caller owns the PartDefinitionId — it is never derived
/// from file order or names), measured dimensions (converted under the documented
/// <see cref="DomainValue"/> policy), end-cut distinctions, validation status, and the
/// contour-evidence outcome. Fail-closed: anything unproven maps to a review reason.
/// </summary>
public static class DomainMapper
{
    public static RecognitionOutcome ToOutcome(PartObservation observation, PartDefinitionId id, string name)
    {
        if (observation.Status != RecognitionStatus.Observed)
        {
            return new RecognitionOutcome(observation, null,
                $"recognition {observation.Status}: {observation.FailureReason}");
        }

        // ---- OPEN PROFILES FIRST: no wall, no inner width, no closed contour identity ----------------
        // An open section is not a tube with a missing wall: it has no bore at all, so every value the
        // tube branch below would compute is a fabrication. Mapping it as a RectangularTube would put a
        // channel on a stock as a rectangular tube — a wrong part, not an error.
        //
        // This check MUST precede the `Section is null` guard: an open observation carries its measurement
        // on OpenSection, so Section is legitimately null and the generic guard would swallow it into
        // "no section measurement" — which is exactly what happened on the real fixture run.
        //
        // PHASE 3c: an open profile now becomes a PLACED part. The definition is built from
        // OpenProfileDimensions (no wall — the dimension type has no such property, deliberately) plus the
        // measured OUTLINE proof. The old text ("the nesting kernel groups only closed tubes") described
        // the previous phase's limitation and would now be a false statement about a part that is placed.
        if (observation.OpenSection is { } open)
        {
            return MapOpen(observation, open, id, name);
        }

        if (observation.Section is null)
        {
            return new RecognitionOutcome(observation, null,
                "no section measurement — descriptive data cannot be verified (PRD §3)");
        }

        var section = observation.Section;

        var wall = DomainValue.FromMillimeters((section.Wall1Mm + section.Wall2Mm) / 2.0);
        SectionShape shape;
        ProfileDimensions dimensions;
        if (section.Family == "ROUND")
        {
            shape = SectionShape.RoundPipe;
            dimensions = new PipeProfileDimensions(
                DomainValue.FromMillimeters((section.D1Mm + section.D2Mm) / 2.0),
                wall);
        }
        else
        {
            // "SQUARE" and "RECT" are both rectangular-tube families; the as-measured
            // axes are preserved verbatim (no orientation normalization — the canonical
            // stock frame is a separate domain contract).
            shape = SectionShape.RectangularTube;
            dimensions = new TubeProfileDimensions(
                DomainValue.FromMillimeters(section.D1Mm),
                DomainValue.FromMillimeters(section.D2Mm),
                wall);
        }

        var profile = new ProfileData(
            new MeasuredProfile(shape, dimensions),
            correction: null,
            ProfileValidationStatus.Verified);

        // LeftEnd = the end at the minimum station along the canonically-signed stock
        // axis. Cutting-list left/right ordering has no established orientation, so
        // comparisons are order-insensitive (documented).
        EndCut left = MapEnd(observation.EndA, "left end");
        EndCut right = MapEnd(observation.EndB, "right end");

        ContourIdentity? contour = observation.Contour?.Identity;
        // Length is the measured axial span, never a cutting-list value. A missing length
        // stays null: the part is groupable but not placeable, and the nester says so.
        // End profiles are canonicalized into the stock (Y_wide, Z_thin) basis using the same
        // SectionProfileAngle convention as PartExporter so parts modeled at different CAD world
        // orientations share a single θ basis during mating and sequencing.
        double thinAngleDeg = ResolveThinDirectionAngleDeg(section);
        EndProfile leftProfile = EndProfileMath.ToCanonicalStockBasis(MapProfile(observation.EndA), thinAngleDeg);
        EndProfile rightProfile = EndProfileMath.ToCanonicalStockBasis(MapProfile(observation.EndB), thinAngleDeg);
        var definition = new ImportedPartDefinition(
            id, name, observation.SourcePath, profile, left, right, contour, observation.LengthMm,
            leftProfile, rightProfile,
            observation.LeftEndCleanSpanMm, observation.RightEndCleanSpanMm);

        string? review = contour is null
            ? "contour equivalence not established (" + (observation.Contour?.Reason ?? "no evidence") + ") — do not group"
            : null;

        return new RecognitionOutcome(observation, definition, review);
    }

    /// <summary>
    /// Builds the definition for a measured OPEN profile (channel or angle).
    ///
    /// <para><b>What is deliberately absent.</b> No wall, no inner width, and no closed contour identity.
    /// An open section has no bore, so a wall is not "unknown" — it does not exist, and
    /// <see cref="OpenProfileDimensions"/> has no property for one. Adding a wall to make a downstream
    /// rule pass would fabricate the single value this phase exists to keep out.</para>
    ///
    /// <para><b>Ends are carried from the measurement, not fabricated.</b> The recogniser measures each
    /// end's KIND and normal angle from the cut faces (measured on both real fixtures: MITER with the true
    /// angle at both ends); only the 360 axial PROFILE is absent, because it is solved against a section
    /// support contour that an open profile cannot produce. So the ends are real observations and are
    /// mapped normally; the end PROFILE falls back to the conservative constant through
    /// <see cref="MapProfile"/>'s existing rule, which places material exactly at the datum and can never
    /// under-reserve an advance. An absent end observation still maps to review-required, as always.</para>
    ///
    /// <para><b>Verified, and only when the geometry was actually proven.</b> The runner requires
    /// <see cref="ProfileValidationStatus.Verified"/> to place anything, and that status is earned here by
    /// having a measured open profile AND a minted outline identity. Without the outline there is no
    /// proof, so the part goes to review with the reason instead of being placed unproven.</para>
    /// </summary>
    private static RecognitionOutcome MapOpen(
        PartObservation observation, OpenSectionObservation open, PartDefinitionId id, string name)
    {
        if (observation.Status != RecognitionStatus.Observed)
        {
            // Defensive: ToOutcome already returned for a non-Observed status. An open measurement on a
            // non-observed part would be incoherent (the validator rejects it), so never trust it.
            return new RecognitionOutcome(observation, null,
                $"recognition {observation.Status}: {observation.FailureReason}");
        }

        // The family vocabulary is exact and closed. A default here would silently place an unknown shape
        // as a channel, so an unrecognised family is a named refusal instead.
        SectionShape shape = open.Family switch
        {
            "CHANNEL" => SectionShape.Channel,
            "ANGLE" => SectionShape.Angle,
            "IBEAM" => SectionShape.IBeam,
            _ => (SectionShape)(-1),
        };

        if (shape == (SectionShape)(-1))
        {
            return new RecognitionOutcome(observation, null,
                $"open section family '{open.Family}' is not one of CHANNEL | ANGLE | IBEAM, so no profile is " +
                "issued rather than a fabricated one");
        }

        // OpenProfileDimensions validates every value itself (positive extents/flange/clear span, positive
        // web WHEN PRESENT), and MeasuredProfile enforces shape/dimension agreement (e.g. IBeam requires web).
        // A NaN or non-positive measurement throws there; convert it into a review reason so a bad
        // observation never crashes the run and never becomes a definition.
        MeasuredProfile measuredProfile;
        try
        {
            ProfileDimensions dimensions = new OpenProfileDimensions(
                DomainValue.FromMillimeters(open.HeightMm),
                DomainValue.FromMillimeters(open.WidthMm),
                // An angle has NO web: the wire spells absence as null, and a measured zero must never be
                // read as a web. NaN (the in-process spelling) is treated the same way.
                open.WebThicknessMm is { } web && !double.IsNaN(web)
                    ? DomainValue.FromMillimeters(web)
                    : null,
                DomainValue.FromMillimeters(open.FlangeThicknessMm),
                DomainValue.FromMillimeters(open.TaperDeg),
                DomainValue.FromMillimeters(open.ClearSpanMm));
            measuredProfile = new MeasuredProfile(shape, dimensions);
        }
        catch (ArgumentException ex)
        {
            return new RecognitionOutcome(observation, null,
                $"open section {open.Family} measured dimensions are not usable ({ex.Message}), so no " +
                "profile is issued rather than a fabricated one");
        }

        var profile = new ProfileData(
            measuredProfile,
            correction: null,
            ProfileValidationStatus.Verified);

        // The proof comes from the OUTLINE the adapter minted, never from the width profile (blind to the
        // mouth) and never from the dimension scalars. Absence of it is a legitimate review state.
        ContourProof? proof = observation.Contour?.OpenIdentity is { } openIdentity
            ? new ContourProof.Open(openIdentity)
            : null;

        string? review = proof is null
            ? "open section contour not established (" +
              (observation.Contour?.Reason ?? "no outline evidence") + ") — do not group"
            : null;

        EndCut left = MapEnd(observation.EndA, "left end");
        EndCut right = MapEnd(observation.EndB, "right end");

        // Length is the measured axial span, never a cutting-list value (same rule as the tube path).
        var definition = new ImportedPartDefinition(
            id, name, observation.SourcePath, profile, left, right, proof, observation.LengthMm,
            MapProfile(observation.EndA), MapProfile(observation.EndB),
            observation.LeftEndCleanSpanMm, observation.RightEndCleanSpanMm);

        return new RecognitionOutcome(observation, definition, review);
    }

    /// <summary>
    /// Maps one end's measured axial profile to the domain. Only a genuinely sampled PLANAR end
    /// becomes a sampled <see cref="EndProfile"/>; CONSTANT, UNMEASURED, absent and any other
    /// kind map to <see cref="EndProfile.Constant"/>.
    ///
    /// <para><b>Why constant is the conservative fallback.</b> It places material exactly at the
    /// end datum — the maximum material extent — so a square-ended assumption can never
    /// under-reserve an advance, while a true saw trim (which removes material inside the datum)
    /// can only free space. A bounding box is never substituted for a missing profile.</para>
    /// </summary>
    private static double ResolveThinDirectionAngleDeg(SectionObservation section)
    {
        if (string.Equals(section.Family, "ROUND", StringComparison.Ordinal))
            return 0.0;

        if (section.OuterWidths is { Length: SectionProfileAngle.Samples } outer
            && outer.Any(w => double.IsFinite(w) && w > 0)
            && SectionProfileAngle.TryFromSupportWidths(outer, out double angleFromWidths, out _))
        {
            return angleFromWidths;
        }

        return double.IsFinite(section.ProfileAngleDeg) ? section.ProfileAngleDeg : 0.0;
    }

    private static EndProfile MapProfile(EndObservation? end)
    {
        if (end is null)
            return EndProfile.Constant;

        // PLANAR = solved from a true cut plane; BOUNDARY = sampled from a curved (copе/saddle)
        // end's patch surfaces. Both are MEASURED material boundaries and both are legitimate
        // domain profiles. UNMEASURED/CONSTANT/absent stay conservative-constant.
        bool measured = string.Equals(end.ProfileKind, "PLANAR", StringComparison.Ordinal) ||
                        string.Equals(end.ProfileKind, "BOUNDARY", StringComparison.Ordinal);
        if (!measured || end.ProfileMm.IsDefaultOrEmpty)
        {
            return EndProfile.Constant;
        }

        return EndProfile.FromSamples(end.ProfileMm);
    }

    private static EndCut MapEnd(EndObservation? end, string label)
    {
        if (end is null)
            return new ReviewRequiredEndCut($"{label}: no end measurement");

        switch (end.Kind)
        {
            case "SQUARE":
                return new SquareEndCut();
            case "MITER":
                double? a = end.NormalAngleDeg;
                if (a is > 0 and < 90)
                    return new SimpleEndCut(a.Value);
                return new ReviewRequiredEndCut($"{label}: miter angle {a}° outside the valid 0–90° range (normal-vs-axis)");
            case "COMPLEX":
                if (end.Regions.Length >= 2)
                    return new ComplexEndCut(end.Regions);
                return new ReviewRequiredEndCut($"{label}: complex end with fewer than two regions");
            default:
                return new ReviewRequiredEndCut($"{label}: {end.Note}");
        }
    }
}
