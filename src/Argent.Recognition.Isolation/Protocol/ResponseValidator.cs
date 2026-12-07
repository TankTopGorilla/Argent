using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Argent.Geometry.Mapping;

namespace Argent.Recognition.Isolation.Protocol;

/// <summary>
/// Structural validator for the process-isolated recognition wire. It takes a candidate
/// response bytes plus the expected request correlation id and the expected input ids, and
/// returns <see cref="ProtocolValidationResult.Success"/> or a non-empty list of
/// <see cref="ProtocolViolation"/>s.
///
/// <para><b>This validation is STRUCTURAL ONLY.</b> It checks that the payload has the right
/// shape, ids, version and finite/positive numbers — it does <b>not</b> trust the geometry it
/// sees. A <c>Observed</c> status is accepted as "the worker claims it measured", never as
/// "this part is valid". Geometry trust comes from the parent's authorized
/// <c>Argent.Domain.ContourIdentity</c> construction afterwards, over the profile arrays the
/// parent receives — which is the only place a verified identity can be minted.</para>
///
/// <para>It rejects: empty / oversized / unparseable / truncated JSON, protocol-version
/// mismatch, request-id mismatch, missing input ids, unexpected input ids, duplicate input
/// ids, unparseable status values, and structurally invalid section/end payloads (mismatched
/// array lengths, non-finite numbers, non-positive widths).</para>
/// </summary>
public static class ResponseValidator
{
    /// <summary>
    /// Validate a candidate response against the expected request.
    /// </summary>
    /// <param name="responseBytes">The raw response bytes the worker wrote.</param>
    /// <param name="expectedCorrelationId">The correlation id the parent sent; must be echoed.</param>
    /// <param name="expectedInputIds">The part-definition ids the parent requested; every one must be present, exactly once.</param>
    /// <returns>
    /// <c>Success</c> when the response is structurally valid; otherwise a
    /// <see cref="ProtocolValidationResult"/> whose <see cref="ProtocolValidationResult.IsSuccess"/>
    /// is false and whose <see cref="ProtocolValidationResult.Failures"/> lists every violation found.
    /// </returns>
    public static ProtocolValidationResult Validate(
        ReadOnlyMemory<byte> responseBytes,
        string expectedCorrelationId,
        IEnumerable<string> expectedInputIds)
    {
        var failures = new List<ProtocolViolation>();

        if (responseBytes.Length == 0)
            return new ProtocolValidationResult(false, ImmutableArray.Create(V(ProtocolViolationCode.EmptyResponse)));

        if (responseBytes.Length > RecognitionProtocol.MaxResponseBytes)
            return new ProtocolValidationResult(false, ImmutableArray.Create(V(ProtocolViolationCode.ResponseOversized)));

        RecognitionResponse? response = TryParse(responseBytes, failures);
        if (response is null)
            return new ProtocolValidationResult(false, failures.ToImmutableArray());

        // JSON nulls can appear despite non-nullable annotations: coerce the envelope so the
        // checks below report violations instead of throwing, and so a null element can never
        // stand in for an expected input (it is dropped; missing-id detection then reports the
        // gap — nothing is ever silently accepted).
        response = response with
        {
            Results = response.Results is null
                ? Array.Empty<PartRecognitionResult>()
                : response.Results.Where(r => r is not null).ToArray(),
        };

        if (!string.Equals(response.ProtocolVersion, RecognitionProtocol.ProtocolVersion, StringComparison.Ordinal))
            failures.Add(V(ProtocolViolationCode.VersionMismatch));

        if (!string.Equals(response.CorrelationId, expectedCorrelationId, StringComparison.Ordinal))
            failures.Add(V(ProtocolViolationCode.RequestIdMismatch));

        ValidateInputIds(response.Results, expectedInputIds, failures);
        ValidateNoIdentityLeak(response, failures);

        if (failures.Count > 0)
            return new ProtocolValidationResult(false, failures.ToImmutableArray());

        foreach (PartRecognitionResult result in response.Results)
        {
            if (!TryValidateStatus(result, out RecognitionStatus status, failures))
                continue;

            // Coherence: a non-observed result carries NO measurements — the producer never
            // emits them, and mapping must never receive payload that contradicts the status
            // it is about to interpret.
            if (status != RecognitionStatus.Observed)
            {
                if (result.Section is not null || result.OpenSection is not null
                    || result.EndA is not null || result.EndB is not null
                    || result.ContourSampleValid || result.LengthMm is not null
                    || result.LeftEndCleanSpanMm is not null || result.RightEndCleanSpanMm is not null)
                {
                    failures.Add(new ProtocolViolation(ProtocolViolationCode.IncoherentStatusPayload,
                        $"Result for part '{result.PartDefinitionId}' has status {result.Status} " +
                        "but carries measurement payload (section/open-section/ends/length/contour-sample flag)."));
                }

                continue;
            }

            // Only an observed part carries geometry; a non-geometry verdict has no section/end to check.
            // A part carries EXACTLY ONE kind of section: a closed tube with walls and a bore, or an open
            // profile with neither. Both, or neither, is a malformed payload rather than a judgement call.
            bool hasClosed = result.Section is not null;
            bool hasOpen = result.OpenSection is not null;

            if (hasClosed == hasOpen)
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                    hasClosed
                        ? "An observed part carries BOTH a closed section and an open profile; they are " +
                          "different kinds of measurement and only one can be true."
                        : "An observed part has no section payload (neither a closed section nor an open " +
                          "profile)."));
            }
            else if (hasClosed)
            {
                ValidateSection(result.Section!, failures);
            }
            else
            {
                ValidateOpenSection(result.OpenSection!, failures);
            }

            ValidateLength(result.LengthMm, failures);
            ValidateCleanSpan(result.LeftEndCleanSpanMm, "LeftEndCleanSpanMm", failures);
            ValidateCleanSpan(result.RightEndCleanSpanMm, "RightEndCleanSpanMm", failures);

            foreach (EndWireDto? end in new[] { result.EndA, result.EndB })
                ValidateEnd(end, failures);
        }

        return failures.Count > 0
            ? new ProtocolValidationResult(false, failures.ToImmutableArray())
            : ProtocolValidationResult.Success;
    }

    /// <summary>Standard-message violation for the given structural code.</summary>
    private static ProtocolViolation V(ProtocolViolationCode code) =>
        new(code, RecognitionProtocol.MessageFor(code));

    private static void ValidateInputIds(
        PartRecognitionResult[] results,
        IEnumerable<string> expectedInputIds,
        List<ProtocolViolation> failures)
    {
        var expected = new HashSet<string>(expectedInputIds);
        var seen = new HashSet<string>();

        if (expected.Count == 0)
        {
            // Nothing was requested: any result at all is an unexpected id.
            if (results.Length > 0)
                failures.Add(new ProtocolViolation(ProtocolViolationCode.UnexpectedInputIds,
                    $"Worker returned {results.Length} result(s) for an empty request."));
            return;
        }

        foreach (PartRecognitionResult result in results)
        {
            if (!expected.Contains(result.PartDefinitionId))
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.UnexpectedInputIds,
                    $"Unexpected input id '{result.PartDefinitionId}'."));
                continue;
            }

            if (!seen.Add(result.PartDefinitionId))
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.DuplicateInputIds,
                    $"Duplicate input id '{result.PartDefinitionId}'."));
            }
        }

        var missing = expected.Where(id => !results.Any(r => r.PartDefinitionId == id)).ToList();
        if (missing.Count > 0)
            failures.Add(new ProtocolViolation(ProtocolViolationCode.MissingInputIds,
                $"Missing input id(s): {string.Join(", ", missing)}."));
    }

    private static bool TryValidateStatus(
        PartRecognitionResult result, out RecognitionStatus status, List<ProtocolViolation> failures)
    {
        status = default;

        // Name-based, case-insensitive match only: numeric or undefined enum strings
        // (Enum.TryParse accepts "7" even for undefined values) are rejected outright.
        string? canonical = Enum.GetNames<RecognitionStatus>()
            .FirstOrDefault(n => string.Equals(n, result.Status, StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.UnparseableStatus,
                $"Unparseable status '{result.Status}' for part '{result.PartDefinitionId}'."));
            return false;
        }

        status = (RecognitionStatus)Enum.Parse(typeof(RecognitionStatus), canonical);
        return true;
    }

    private static void ValidateSection(SectionWireDto section, List<ProtocolViolation> failures)
    {
        if (section.OuterWidths is null || section.InnerWidths is null)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "Section is missing its width arrays."));
            return;
        }

        // Sample-count requirement: exactly RecognitionProtocol.ContourSampleCount samples per
        // array (the producer's ray scan contract). Empty or differently sized arrays are
        // structurally invalid — this rejects them before anything downstream can read them.
        if (section.OuterWidths.Length != RecognitionProtocol.ContourSampleCount ||
            section.InnerWidths.Length != RecognitionProtocol.ContourSampleCount)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                $"Section width arrays must each contain exactly {RecognitionProtocol.ContourSampleCount} samples " +
                $"(outer {section.OuterWidths.Length}, inner {section.InnerWidths.Length})."));
            return;
        }

        if (section.Family is not ("SQUARE" or "RECT" or "ROUND"))
        {
            // Supported families are the mapper's own contract (ROUND → pipe, SQUARE/RECT →
            // tube); anything else must be rejected rather than silently mapped as a tube.
            failures.Add(new ProtocolViolation(ProtocolViolationCode.UnsupportedSectionFamily,
                $"Section family '{section.Family}' is not one of SQUARE | RECT | ROUND."));
            return;
        }

        if (!IsPositiveFinite(section.D1Mm) || !IsPositiveFinite(section.D2Mm) ||
            !IsPositiveFinite(section.Wall1Mm) || !IsPositiveFinite(section.Wall2Mm))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "Section dimensions and walls must be finite and strictly positive."));
            return;
        }

        if (!double.IsFinite(section.ProfileAngleDeg) || !double.IsFinite(section.StationMm))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "Section profile angle and station must be finite."));
            return;
        }

        foreach (double[] widths in new[] { section.OuterWidths, section.InnerWidths })
        {
            foreach (double v in widths)
            {
                if (!double.IsFinite(v) || v <= 0)
                {
                    failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                        "Section support widths must be finite and strictly positive."));
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Validate an OPEN-profile payload. Kept deliberately separate from <see cref="ValidateSection"/>
    /// because the two contracts are opposites: a closed section is REQUIRED to have a bore (360 inner
    /// widths, two strictly-positive walls), and an open section is REQUIRED not to.
    ///
    /// <para><b>The negative case is the point.</b> An open section has no bore, so a payload carrying
    /// inner widths is claiming a wall that cannot exist — that is a violation, not ignored data. The
    /// same goes for a wall thickness, which the record has no field for at all.</para>
    /// </summary>
    private static void ValidateOpenSection(OpenSectionWireDto section, List<ProtocolViolation> failures)
    {
        if (section.OuterWidths is null)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "Open section is missing its outer width array."));
            return;
        }

        if (section.Family is not ("CHANNEL" or "ANGLE" or "IBEAM"))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.UnsupportedSectionFamily,
                $"Open section family '{section.Family}' is not one of CHANNEL | ANGLE | IBEAM."));
            return;
        }

        // OUTER widths are OPTIONAL for an open section, and that is a measured fact rather than a
        // loosening: the support profile casts rays from the outline's AREA CENTROID, and an open
        // profile's centroid falls in the notch — OUTSIDE the steel — so the ray finds no boundary.
        // Measured on both real fixtures (C80x8 channel and L110x110x9 angle): 0 samples, not 360.
        // When present they must obey the closed-section contract exactly, so a malformed profile
        // still cannot slip through.
        if (section.OuterWidths.Length != 0 &&
            section.OuterWidths.Length != RecognitionProtocol.ContourSampleCount)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                $"Open section outer width array must be EMPTY (an open profile cannot cast a centroid " +
                $"ray) or contain exactly {RecognitionProtocol.ContourSampleCount} samples " +
                $"(got {section.OuterWidths.Length})."));
            return;
        }

        foreach (double v in section.OuterWidths)
        {
            if (!double.IsFinite(v) || v <= 0)
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                    "Open section outer support widths must be finite and strictly positive."));
                return;
            }
        }

        // A web is a channel's joining member. An angle has none, and the field is absent rather than
        // zero precisely so a consumer cannot read "no web" as "web measured as nothing".
        if (section.Family == "ANGLE" && section.WebThicknessMm is not null)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                $"An ANGLE has no web, but the payload carries WebThicknessMm={section.WebThicknessMm}. " +
                "A measured zero would be indistinguishable from a real web; report absence instead."));
            return;
        }

        if (section.Family is "CHANNEL" or "IBEAM" &&
            (section.WebThicknessMm is not { } web || !double.IsFinite(web) || web <= 0))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                section.Family == "CHANNEL"
                    ? "A CHANNEL must carry a finite, strictly positive web thickness."
                    : "An IBEAM must carry a finite, strictly positive web thickness."));
            return;
        }

        if (!IsPositiveFinite(section.HeightMm) || !IsPositiveFinite(section.WidthMm) ||
            !IsPositiveFinite(section.FlangeThicknessMm) || !IsPositiveFinite(section.ClearSpanMm))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "Open section dimensions must be finite and strictly positive."));
            return;
        }

        // Taper may be exactly 0 (a parallel flange) and may be negative (a draft the other way), so it is
        // only required to be finite.
        if (!double.IsFinite(section.TaperDeg) || !double.IsFinite(section.StationMm))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "Open section taper and station must be finite."));
            return;
        }

        ValidateOpenLoop(section.LoopMm, failures);
    }

    /// <summary>
    /// Structural check of the measured OPEN profile outline: the open section's identity basis.
    ///
    /// <para><b>Required, not optional.</b> A CHANNEL/ANGLE payload without a loop cannot be identified
    /// at all — an open profile has no bore, so its width profile is blind to the mouth (measured: a
    /// C80x8 and its own bounding rectangle differ by 0.0000 mm on that basis), and the only proof left
    /// is the outline. Accepting a loop-less open payload would hand the parent a part that must be
    /// refused at grouping, which is the review row this phase exists to remove. So it is a violation,
    /// mirroring the existing "a CHANNEL must carry a web" rule: the field is part of the contract, not
    /// a nicety.</para>
    ///
    /// <para>Shape rules only here — flat and even-length, at least 3 ring points, every coordinate
    /// finite. Whether the ring encloses area is <see cref="Domain.OpenContourIdentity.TryCreate"/>'s
    /// question (a degenerate ring is refused there, with a message an operator can act on); the
    /// validator's job is to say the payload is unusable, never to judge the geometry.</para>
    /// </summary>
    private static void ValidateOpenLoop(double[]? loopMm, List<ProtocolViolation> failures)
    {
        const int MinPoints = 3;

        if (loopMm is null || loopMm.Length == 0)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                "An open section must carry its measured contour loop (LoopMm): an open profile has no " +
                "bore, so its outline is the only basis that can identify it."));
            return;
        }

        if (loopMm.Length % 2 != 0)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                $"Open section loop must be flat x,y pairs, so its length must be even (got {loopMm.Length})."));
            return;
        }

        int points = loopMm.Length / 2;
        if (points < MinPoints)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                $"Open section loop has {points} point(s); a closed ring needs at least {MinPoints}."));
            return;
        }

        foreach (double v in loopMm)
        {
            if (!double.IsFinite(v))
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidSectionPayload,
                    "Open section loop coordinates must be finite — a non-finite point is not a measurement."));
                return;
            }
        }
    }

    private static bool IsPositiveFinite(double v) => double.IsFinite(v) && v > 0;

    /// <summary>Optional measured length: absent is fine; present must be finite and positive.</summary>
    private static void ValidateLength(double? lengthMm, List<ProtocolViolation> failures)
    {
        if (lengthMm is null)
            return;

        if (!double.IsFinite(lengthMm.Value) || lengthMm.Value <= 0)
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidLengthPayload,
                $"Measured length must be finite and strictly positive when present (was {lengthMm.Value})."));
    }

    /// <summary>Optional measured clean end span: absent is fine; present must be finite and non-negative.</summary>
    private static void ValidateCleanSpan(double? cleanSpanMm, string fieldName, List<ProtocolViolation> failures)
    {
        if (cleanSpanMm is null)
            return;

        if (!double.IsFinite(cleanSpanMm.Value) || cleanSpanMm.Value < 0)
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidLengthPayload,
                $"{fieldName} must be finite and non-negative when present (was {cleanSpanMm.Value})."));
    }

    private static void ValidateEnd(EndWireDto? end, List<ProtocolViolation> failures)
    {
        // A missing end maps to an explicit review-required outcome — legitimate, never rejected.
        if (end is null)
            return;

        if (end.Kind is not ("SQUARE" or "MITER" or "COMPLEX" or "REVIEW_REQUIRED"))
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.UnsupportedEndKind,
                $"End kind '{end.Kind}' is not one of SQUARE | MITER | COMPLEX | REVIEW_REQUIRED."));
            return;
        }

        // Simple miter: the kind promises a normal-vs-axis angle strictly inside the mapper's
        // own (0°, 90°) contract. A producer that cannot prove that angle emits
        // REVIEW_REQUIRED with evidence instead — so a MITER without a valid angle is
        // malformed payload, not a legitimate review outcome.
        if (end.Kind == "MITER")
        {
            double? angle = end.NormalAngleDeg;
            if (angle is null || !double.IsFinite(angle.Value) || angle.Value <= 0 || angle.Value >= 90)
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidEndPayload,
                    $"A MITER end requires a finite normal-vs-axis angle strictly inside (0°, 90°) " +
                    $"(was {angle?.ToString() ?? "null"})."));
                return;
            }
        }

        if (end.Regions is null)
        {
            if (end.Kind == "COMPLEX")
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidEndPayload,
                    "A COMPLEX end requires its cut-face regions."));
            return;
        }

        if (end.Kind == "COMPLEX" && end.Regions.Length < 2)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidEndPayload,
                $"A COMPLEX end needs at least two cut-face regions (had {end.Regions.Length}); " +
                "one region is a simple end."));
            return;
        }

        for (int i = 0; i < end.Regions.Length; i++)
        {
            CutFaceRegionWireDto? region = end.Regions[i];
            if (region is null)
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidEndPayload,
                    $"Cut-face region[{i}] was null."));
                return;
            }

            if (!double.IsFinite(region.NormalAngleDeg) || region.NormalAngleDeg < 0 || region.NormalAngleDeg >= 90)
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidEndPayload,
                    "A cut-face region's normal-vs-axis angle must be finite and in [0°, 90°)."));
                return;
            }

            if (!double.IsFinite(region.AreaMm2) || region.AreaMm2 <= 0)
            {
                failures.Add(new ProtocolViolation(ProtocolViolationCode.InvalidEndPayload,
                    "A cut-face region's area must be finite and positive."));
                return;
            }
        }
    }

    /// <summary>
    /// The wire carries EVIDENCE only — a canonical-form/identity string in any
    /// worker-authored field is a protocol violation, not data. This is the structural
    /// enforcement of "transport evidence, not a caller-supplied verified identity".
    /// </summary>
    private static void ValidateNoIdentityLeak(RecognitionResponse response, List<ProtocolViolation> failures)
    {
        foreach (PartRecognitionResult r in response.Results)
        {
            foreach (string? s in CandidateStrings(r))
            {
                if (s is not null &&
                    s.Contains(RecognitionProtocol.CanonicalFormPrefix, StringComparison.Ordinal))
                {
                    failures.Add(new ProtocolViolation(ProtocolViolationCode.IdentityOnWire,
                        $"Part '{r.PartDefinitionId}' carried a canonical-form/identity string " +
                        $"({RecognitionProtocol.CanonicalFormPrefix}…) — the wire transports measured evidence only."));
                    return;
                }
            }
        }
    }

    /// <summary>Every worker-authored free-text field in a result (parent-owned id/name/path excluded).</summary>
    private static IEnumerable<string?> CandidateStrings(PartRecognitionResult r)
    {
        yield return r.FailureReason;
        yield return r.Format;
        yield return r.Section?.Family;
        yield return r.OpenSection?.Family;
        if (r.Evidence is not null)
            foreach (string e in r.Evidence) yield return e;
        foreach (EndWireDto? end in new[] { r.EndA, r.EndB })
        {
            if (end is null) continue;
            yield return end.Kind;
            yield return end.Note;
        }
    }

    /// <summary>
    /// Parse a response, classifying the failure. Returns <c>null</c> when the bytes are not a
    /// usable JSON document, appending the reason to <paramref name="failures"/>.
    /// </summary>
    /// <remarks>
    /// Malformed and truncated JSON are both rejected. The exact kind is chosen by a simple
    /// message check (System.Text.Json's own wording), but both map to a rejection — the tests
    /// assert rejection, not the wording.
    /// </remarks>
    private static RecognitionResponse? TryParse(ReadOnlyMemory<byte> bytes, List<ProtocolViolation> failures)
    {
        string text = Encoding.UTF8.GetString(bytes.Span);

        RecognitionResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<RecognitionResponse>(text, RecognitionProtocol.SharedOptions);
        }
        catch (JsonException ex)
        {
            // The worker was killed mid-write (truncated), or the bytes are not JSON at all.
            // Both are a rejection; the distinction is informational only.
            failures.Add(new ProtocolViolation(
                ex.Message.Contains("truncated", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("incomplete", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("end of", StringComparison.OrdinalIgnoreCase)
                        ? ProtocolViolationCode.TruncatedJson
                        : ProtocolViolationCode.UnparseableJson,
                "Response JSON was truncated or not valid JSON."));
            return null;
        }

        if (parsed is null)
        {
            failures.Add(new ProtocolViolation(ProtocolViolationCode.UnparseableJson,
                "Response did not deserialize to a RecognitionResponse."));
            return null;
        }

        return parsed;
    }
}
