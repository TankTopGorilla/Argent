using System.Collections.Immutable;
using TPNA_V2.Domain;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Geometry.Mapping;

/// <summary>
/// Reconstructs a measured <see cref="PartObservation"/> from a wire result that has ALREADY
/// passed <c>ResponseValidator.Validate</c>. This is the parent half of the trust boundary,
/// documented explicitly:
/// <list type="number">
/// <item>RESPONSE VALIDATION happens in <c>TPNA_V2.Recognition.Isolation.Protocol.ResponseValidator</c>
/// (version, correlation, exact input-id set, structural payloads, size limits) — before any
/// mapping runs.</item>
/// <item>AUTHORIZED CONSTRUCTION of contour evidence happens afterwards, parent-side, in
/// <c>TPNA_V2.Geometry.Recognition.ContourEvidence.Assign</c> + <c>DomainMapper.ToOutcome</c>
/// (called by <c>IsolatedPartRecognizer</c>) — the only place a <c>ContourIdentity</c> is
/// ever minted, and only from the measured profile arrays carried as evidence.</item>
/// </list>
/// This class itself performs NO validation and must never be called on unvalidated data;
/// it certainly never trusts anything as a "verified identity" — the wire cannot carry one.
/// </summary>
public static class WireObservations
{
    public static PartObservation ToObservation(PartRecognitionResult result)
    {
        string? reason = result.FailureReason;
        RecognitionStatus status = ParseStatus(result.Status, out bool recognized);
        if (!recognized)
        {
            // Defensive fail-closed path: the validator guarantees a recognized status name,
            // so this is unreachable for validated responses. Never guess a verdict —
            // report the payload as a protocol failure instead.
            status = RecognitionStatus.ProtocolFailed;
            reason = $"response status '{result.Status}' is not a recognized RecognitionStatus";
        }

        return new PartObservation(
            result.SourcePath,
            string.IsNullOrEmpty(result.Format) ? "STEP" : result.Format,
            status,
            reason,
            result.Section is null ? null : ToSection(result.Section),
            result.EndA is null ? null : ToEnd(result.EndA),
            result.EndB is null ? null : ToEnd(result.EndB),
            result.ContourSampleValid,
            null, // contour evidence is deliberately NOT taken from the wire — assigned
                  // parent-side by ContourEvidence.Assign after validation (trust boundary)
            result.LengthMm,
            result.Evidence is null
                ? ImmutableArray<string>.Empty
                : ImmutableArray.CreateRange(result.Evidence))
        {
            OpenSection = result.OpenSection is null ? null : ToOpenSection(result.OpenSection),
        };
    }

    /// <summary>
    /// Wire → observation for an open profile. No wall and no inner widths exist to map: an open section
    /// has no bore, and <see cref="OpenSectionObservation"/> has no field for either.
    /// </summary>
    private static OpenSectionObservation ToOpenSection(OpenSectionWireDto s) => new(
        s.Family,
        s.HeightMm,
        s.WidthMm,
        s.WebThicknessMm,
        s.FlangeThicknessMm,
        s.TaperDeg,
        s.ClearSpanMm,
        s.OuterWidths ?? Array.Empty<double>(),
        s.StationMm);

    /// <summary>Name-based, case-insensitive status parse; <paramref name="recognized"/> is
    /// false for null/numeric/unknown strings (Enum.TryParse would accept "7").</summary>
    private static RecognitionStatus ParseStatus(string? status, out bool recognized)
    {
        recognized = false;
        if (status is not null)
        {
            foreach (string name in Enum.GetNames<RecognitionStatus>())
            {
                if (string.Equals(name, status, StringComparison.OrdinalIgnoreCase))
                {
                    recognized = true;
                    return (RecognitionStatus)Enum.Parse(typeof(RecognitionStatus), name);
                }
            }
        }

        return default;
    }

    private static SectionObservation ToSection(SectionWireDto s) => new(
        s.Family,
        s.D1Mm,
        s.D2Mm,
        s.Wall1Mm,
        s.Wall2Mm,
        s.ProfileAngleDeg,
        s.OuterWidths ?? Array.Empty<double>(),
        s.InnerWidths ?? Array.Empty<double>(),
        s.StationMm);

    private static EndObservation ToEnd(EndWireDto e)
    {
        CutFaceRegionWireDto[] regions = e.Regions ?? Array.Empty<CutFaceRegionWireDto>();
        // An absent profile (older payload) and an empty one (constant/unmeasured end) are the
        // same statement: no 360-sample contour was solved for this end.
        ImmutableArray<double> profile = e.ProfileMm is { Length: > 0 }
            ? ImmutableArray.CreateRange(e.ProfileMm)
            : default;
        return new EndObservation(
            e.Kind ?? "REVIEW_REQUIRED",
            e.NormalAngleDeg,
            ImmutableArray.CreateRange(
                regions.Select(r => new CutFaceRegion(r.NormalAngleDeg, r.AreaMm2))),
            e.Note ?? string.Empty,
            e.PlaneNormalX, e.PlaneNormalY, e.PlaneNormalZ,
            e.PlaneOffsetMm,
            profile,
            string.IsNullOrEmpty(e.ProfileKind) ? "UNMEASURED" : e.ProfileKind);
    }
}
