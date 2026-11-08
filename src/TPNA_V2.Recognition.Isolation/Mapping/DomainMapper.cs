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
        var definition = new ImportedPartDefinition(
            id, name, observation.SourcePath, profile, left, right, contour, observation.LengthMm);

        string? review = contour is null
            ? "contour equivalence not established (" + (observation.Contour?.Reason ?? "no evidence") + ") — do not group"
            : null;

        return new RecognitionOutcome(observation, definition, review);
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
