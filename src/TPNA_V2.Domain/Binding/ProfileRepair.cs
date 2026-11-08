namespace TPNA_V2.Domain;

/// <summary>
/// The A8 "set the part's measurement" repair command, in domain form. A correction is
/// only accepted when it agrees with the measured solid inside the product's fixed 0.05 mm
/// dimension screen — a correction that contradicts the measurement is refused, never
/// promoted (PRD §3: manual correction never bypasses geometric validation).
/// </summary>
public static class ProfileRepair
{
    public static bool TryApply(
        ImportedPartDefinition definition,
        ProfileCorrection correction,
        out ImportedPartDefinition repaired,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(correction);

        repaired = definition;

        MeasuredProfile measured = definition.Profile.Measured;
        SectionShape proposedShape = correction.Shape ?? measured.Shape;
        ProfileDimensions proposedDimensions = correction.Dimensions ?? measured.Dimensions;

        if (!SectionShapeRules.Accepts(proposedShape, proposedDimensions))
        {
            reason = $"correction shape '{proposedShape}' does not accept '{proposedDimensions.GetType().Name}'";
            return false;
        }

        if (proposedShape != measured.Shape)
        {
            reason = $"shape-family change '{measured.Shape}' → '{proposedShape}' requires geometric re-verification and is refused";
            return false;
        }

        if (!CrossSectionMatcher.DimensionsWithinTolerance(proposedDimensions, measured.Dimensions))
        {
            reason =
                "corrected dimensions contradict the measured solid beyond the 0.05 mm screen — " +
                "the correction is refused (PRD §3)";
            return false;
        }

        // Re-verified: the correction passed the same tolerance screen the product uses, so
        // the profile may be promoted back to Verified. Only the descriptive data changes.
        ProfileData corrected = definition.Profile
            .ApplyCorrection(correction)
            .WithStatus(ProfileValidationStatus.Verified);

        repaired = definition.WithProfile(corrected);
        reason = string.Empty;
        return true;
    }
}
