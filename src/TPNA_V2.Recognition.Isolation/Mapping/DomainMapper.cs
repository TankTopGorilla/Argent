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
        // It is MAPPED AND REFUSED, with its measured dimensions preserved as evidence. A deliberate,
        // named gap rather than a bug: the domain can now HOLD an open section
        // (`SectionShape.Channel`/`Angle`), but the nester still groups by closed-tube invariants, so
        // placing one is the next phase. Refusing here is what keeps that honest.
        if (observation.OpenSection is { } open)
        {
            return new RecognitionOutcome(observation, null,
                $"open profile measured as {open.Family} {open.HeightMm:F3} x {open.WidthMm:F3} mm " +
                $"(thickness {open.FlangeThicknessMm:F3} mm, taper {open.TaperDeg:F3} deg, " +
                $"clear span {open.ClearSpanMm:F3} mm) — a supported open section, but the nesting kernel " +
                "groups only closed tubes today, so it is not placed rather than placed wrongly");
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
        // The end profiles are material offsets relative to each end's datum — never a bbox.
        EndProfile leftProfile = MapProfile(observation.EndA);
        EndProfile rightProfile = MapProfile(observation.EndB);
        var definition = new ImportedPartDefinition(
            id, name, observation.SourcePath, profile, left, right, contour, observation.LengthMm,
            leftProfile, rightProfile);

        string? review = contour is null
            ? "contour equivalence not established (" + (observation.Contour?.Reason ?? "no evidence") + ") — do not group"
            : null;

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
