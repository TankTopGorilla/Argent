using System.Collections.Immutable;
using OcctSharp;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Diagnostics;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry;

/// <summary>
/// The narrow application/infrastructure boundary: real STEP/IGES file → geometric
/// observation → Phase 1 domain types. Import and measurement run behind one gate
/// (native AVs are uncatchable, so Occt work is serialized); contour equivalence is
/// assigned across the batch by geometric proof only (ContourEvidence), fail-closed.
/// </summary>
public static class PartRecognizer
{
    private static readonly object OcctGate = new();

    /// <summary>
    /// Largest face count accepted as a laser-cut tube/profile section. Measured on the
    /// supported fixtures: Ø32 pipe = 6, 40×40×4 square = 18, 60×40 rect = similar. A machined
    /// T-slot/sigma profile measures 257 faces (151 cylinders), and sigma cannot be laser cut at
    /// all — so this screens it in microseconds instead of spending ~190 s in the ray fallback.
    /// Set well above every supported fixture and far below the machined shape.
    /// </summary>
    internal const int MaxSectionFaces = 64;

    /// <summary>
    /// What one attempt at the contour path produced. Three outcomes, and the difference between
    /// the last two is the whole safety argument of this path: a refusal that merely says "this
    /// reader could not settle the part" may fall through to the established ray path, while a
    /// refusal that is a VERDICT about the part may not — the ray width model would otherwise
    /// fabricate the profile the cut just disproved (measured: hexagon -> RECT 38.971x44.138,
    /// ellipse -> RECT 29.982x49.876, 90-degree elbow -> straight pipe 164.049 mm long).
    /// </summary>
    private enum ContourAttempt
    {
        /// <summary>A section was measured, classified and corroborated at a second station.</summary>
        Classified,

        /// <summary>This reader could not settle the part: keep falling through to the ray path.</summary>
        FallThrough,

        /// <summary>The cut settled it: the part is not a straight tube of a supported section.</summary>
        Verdict,

        /// <summary>
        /// The cut settled it the OTHER way: the part is a supported OPEN profile (channel/angle) and
        /// carries a measured <see cref="OpenSectionObservation"/>. Distinct from <see cref="Classified"/>
        /// because that path returns a <see cref="ParametricSection"/> with a bore; an open profile has
        /// none, and the caller must not read one.
        /// </summary>
        Measured,
    }

    /// <summary>Evidence token for a section measured from the face census (A6).</summary>
    private const string SectionSourceParametric = "parametric";

    /// <summary>
    /// Evidence token for a section measured from a cross-section CUT (phase D). Deliberately
    /// distinct from <see cref="SectionSourceParametric"/>: a contour-derived section carries no
    /// body face group (<c>BodyFaceCount</c> is 0), so reusing the census token would have to
    /// either publish a misleading <c>faces=0</c> or drop the field, and a reviewer could no
    /// longer tell from the evidence alone which path classified a part.
    /// </summary>
    private const string SectionSourceContour = "contour";

    public static RecognitionOutcome Recognize(PartDefinitionId id, string name, string path) =>
        RecognizeBatch(new[] { (id, name, path) })[0];

    /// <summary>
    /// Recognizes a set of files together so contour equivalence can be proven across
    /// them. The caller owns part-definition identity; import order never decides
    /// anything (ContourEvidence is order-independent).
    /// </summary>
    public static IReadOnlyList<RecognitionOutcome> RecognizeBatch(
        IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> parts)
    {
        var observations = new List<PartObservation>();
        foreach (var (id, name, path) in parts)
        {
            _ = id;
            _ = name;
            observations.Add(Observe(path));
        }

        ImmutableArray<PartObservation> assigned = ContourEvidence.Assign(observations);
        var outcomes = new List<RecognitionOutcome>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
            outcomes.Add(DomainMapper.ToOutcome(assigned[i], parts[i].Id, parts[i].Name));
        return outcomes;
    }

    /// <summary>
    /// Child-process path: measures each file and returns the raw observations WITHOUT
    /// attaching contour evidence or mapping to domain definitions. This is what the
    /// isolated worker calls — the parent reconstructs the observations from the validated
    /// response and runs <see cref="Recognition.ContourEvidence.Assign"/> +
    /// <see cref="Mapping.DomainMapper"/> itself, so authorized ContourIdentity
    /// construction happens in exactly one place: the parent, after response validation.
    /// </summary>
    public static IReadOnlyList<PartObservation> ObserveBatch(
        IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> parts)
    {
        var observations = new List<PartObservation>(parts.Count);
        foreach (var (id, name, path) in parts)
        {
            _ = id;
            _ = name;
            observations.Add(Observe(path));
        }

        return observations;
    }

    private static PartObservation Observe(string path)
    {
        string format = Path.GetExtension(path).ToLowerInvariant() is ".igs" or ".iges" ? "IGES" : "STEP";
        var evidence = ImmutableArray.CreateBuilder<string>();
        var phase = System.Diagnostics.Stopwatch.StartNew();
        Phase2ADiag.Mark("observe-enter");
        try
        {
            lock (OcctGate)
            {
                Phase2ADiag.Mark("tryimport-call");
                long tStage = Phase2ADiag.Ts();
                ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);
                Phase2ADiag.Sub("m.TryImport(total, incl. its JIT gap)", tStage);
                Phase2ADiag.Mark("tryimport-returned");
                Console.Error.WriteLine($"[phase] import done {phase.ElapsedMilliseconds}ms");
                if (solid is null)
                {
                    return new PartObservation(path, format,
                        parsedButNoSolid ? RecognitionStatus.NotSingleSolid : RecognitionStatus.LoadFailed,
                        failure, null, null, null, false, null, null, evidence.ToImmutable());
                }

                evidence.Add($"recovery={solid.Recovery}");
                var shape = solid.Shape;

                // ---- Parametric first (A6) -------------------------------------------------
                // A prismatic tube's section, wall and axis are fully present in its face
                // topology; reading them costs ~1 ms. The 360-ray classifier scan is kept
                // below as the fallback and as the profile-support gate, but it must not be
                // the primary path: a coped pipe (P3) makes near-tangent rays cross many
                // surface flips, and the scan never finished inside the worker budget.
                tStage = Phase2ADiag.Ts();
                ParametricSection? parametric = null;
                string? parametricReason = null;
                bool parametricOk = false;
                try
                {
                    parametricOk = ParametricSectionReader.TryRead(shape, out parametric, out parametricReason);
                }
                catch (NativeEnvironmentException)
                {
                    throw; // environment failure — never folded into a geometry verdict
                }
                catch (Exception ex)
                {
                    // A reader defect must degrade to the established path, never fail the part.
                    parametricReason = $"parametric: reader threw {ex.GetType().Name}: {ex.Message}";
                }

                Phase2ADiag.Leaf("m.ParametricSectionReader", tStage);
                Console.Error.WriteLine($"[phase] parametric done {phase.ElapsedMilliseconds}ms ok={parametricOk}");

                if (parametricOk && parametric is not null)
                {
                    return ObserveParametric(path, format, shape, parametric, evidence, phase);
                }

                // ---- Section-by-contour (phase D) -------------------------------------
                // SECOND attempt, and only because the census refused: the census costs ~1 ms and
                // is the established, heavily-tested STEP path, so it keeps first refusal and every
                // parametric STEP behaviour stays bit-for-bit. The contour cut costs 6-1450 ms
                // measured on the fixtures, which is 1000x under where the old fallback sat, and it
                // is confined to parts the census cannot read (IGES square/rect today: an IGES
                // surface-of-revolution/BSpline export defeats the face census) and to parts the
                // 360-ray fallback would spend minutes on. A section is the one representation STEP
                // and IGES agree on, so the cut answers family and multi-interval directly.
                tStage = Phase2ADiag.Ts();
                try
                {
                    ContourAttempt attempt = TryContourSection(
                        shape, path, format, evidence, out ParametricSection? contoured,
                        out string? contourReason, out int contourLoops,
                        out PartObservation? openMeasurement);

                    Phase2ADiag.Leaf("m.ContourSectionReader", tStage);

                    if (attempt == ContourAttempt.Measured && openMeasurement is not null)
                    {
                        // The part is a supported OPEN profile with a real measurement attached. It is
                        // returned as Observed — not refused — so the domain sees the numbers. Whether
                        // the kernel can then PLACE it is a separate question answered downstream.
                        Console.Error.WriteLine($"[phase] contour done {phase.ElapsedMilliseconds}ms open=True");
                        return openMeasurement;
                    }

                    if (attempt == ContourAttempt.Classified && contoured is not null)
                    {
                        Console.Error.WriteLine($"[phase] contour done {phase.ElapsedMilliseconds}ms ok=True");
                        return ObserveParametric(
                            path, format, shape, contoured, evidence, phase,
                            sectionSource: SectionSourceContour, censusReason: parametricReason,
                            contourLoopCount: contourLoops);
                    }

                    if (attempt == ContourAttempt.Verdict)
                    {
                        // The cut SUCCEEDED and the section it measured is not a straight tube of
                        // a supported section. That is a verdict about the PART, not a statement
                        // that this reader could not settle it: falling through would let the ray
                        // width model fabricate a profile (measured before this gate: a hexagon
                        // read as 38.971x44.138 RECT, a 50x30 ellipse as 29.982x49.876 RECT, and a
                        // 90-degree elbow as a straight 32x2 pipe 164.049 mm long).
                        evidence.Add($"sectionSource={SectionSourceContour} verdict " +
                                     $"reason={contourReason ?? "contour: rejected without a reason"}");
                        return new PartObservation(path, format, RecognitionStatus.MeasurementFailed,
                            contourReason, null, null, null, false, null, null, evidence.ToImmutable());
                    }

                    Console.Error.WriteLine($"[phase] contour done {phase.ElapsedMilliseconds}ms ok=False");
                    evidence.Add($"sectionSource={SectionSourceContour} refused " +
                                 $"reason={contourReason ?? "contour: rejected without a reason"}");
                }
                catch (NativeEnvironmentException)
                {
                    throw; // environment failure — never folded into a geometry verdict
                }
                catch (Exception ex)
                {
                    // A reader defect must degrade to the established path, never fail the part.
                    evidence.Add($"sectionSource={SectionSourceContour} refused " +
                                 $"reason=contour: reader threw {ex.GetType().Name}: {ex.Message}");
                }

                evidence.Add($"sectionSource=rayFallback reason={parametricReason ?? "parametric: rejected without a reason"}");

                // TOPOLOGY PRE-SCREEN. A laser-cut tube/profile has a simple section shell: the
                // fixtures measure 6 faces (Ø32 pipe), 18 (40×40×4 square), 257 for the
                // T-slot sigma. Sigma is not a laser-cuttable profile at all (product decision),
                // and the ray fallback costs ~190 s per station on it because the classifier is
                // ~4.5 ms/call on a 257-face solid. Screening the face count rejects the shape in
                // microseconds with a named reason, and never delays a real tube: the largest
                // supported fixture is 18 faces.
                int faceCount = shape.CountSubShapes(ShapeKind.Face);
                Phase2ADiag.Count("faces.total", faceCount);
                if (faceCount > MaxSectionFaces)
                {
                    evidence.Add($"topology: {faceCount} faces exceeds the {MaxSectionFaces}-face " +
                                 "section budget (a machined profile, not a laser-cut tube)");
                    return new PartObservation(path, format, RecognitionStatus.MeasurementFailed,
                        $"section has {faceCount} faces; a laser-cut tube or profile section is " +
                        $"expected to carry at most {MaxSectionFaces}. Multi-interval machined " +
                        "profiles (T-slot/sigma) cannot be laser cut and are not supported.",
                        null, null, null, false, null, null, evidence.ToImmutable());
                }

                tStage = Phase2ADiag.Ts();
                var axis = SolidMeasurement.DetectAxis(shape, out double axisWeight);
                Phase2ADiag.Leaf("m.DetectAxis", tStage);
                Console.Error.WriteLine($"[phase] axis done {phase.ElapsedMilliseconds}ms");
                evidence.Add($"axis=({axis.X:F5},{axis.Y:F5},{axis.Z:F5}) voteWeight={axisWeight:E2}");

                tStage = Phase2ADiag.Ts();
                var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
                Phase2ADiag.Leaf("m.Stations(vertices + 16 samples/edge)", tStage);
                tStage = Phase2ADiag.Ts();
                var (vMin, vMax) = SolidMeasurement.VertexStations(shape, axis);
                Phase2ADiag.Leaf("m.VertexStations", tStage);
                Console.Error.WriteLine($"[phase] stations done {phase.ElapsedMilliseconds}ms");
                double span = tMax - tMin;

                tStage = Phase2ADiag.Ts();
                ShapeInspectionProperties props = shape.InspectProperties(InspectionPropertyKind.Volume);
                GpPoint com = props.CenterOfMass;
                Phase2ADiag.Leaf("m.InspectProperties(Volume)+CenterOfMass", tStage);
                double tCom = com.X * axis.X + com.Y * axis.Y + com.Z * axis.Z;
                Console.Error.WriteLine($"[phase] com done {phase.ElapsedMilliseconds}ms");

                // Sections are sampled AWAY FROM CUT ENDS: the end regions are the outer
                // 25% of the span each (AnalyzeEnds), so 40%/60% stations are clear of
                // every cut. Two stations must agree (prismatic check) before any contour
                // evidence can be established.
                // Ray origin = the SECTION's own centre, not the COM line: the COM of a
                // mitered part sits ~1 mm off the section centre, and measuring from there
                // moved the corner-zone widths by 0.35–1.15 mm on the SAME part (the whole
                // apparent P1↔P2 "corner difference"); from the section centre both parts
                // agree to 0.036 mm. Cheap 36-ray estimate, applied to both stations (the
                // lateral offset is constant along the axis).
                var comLineMid = StationPoint(axis, com, tCom, tMin + 0.5 * span);
                var comLineCheck = StationPoint(axis, com, tCom, tMin + 0.4 * span);
                // Per-station estimate: the offset is constant along a perfectly straight
                // part, but the axis detection carries a small tilt (~0.002 rad), so the
                // constant-offset shortcut left the two stations' origins ~0.4 mm apart
                // lateral to their true centres and pushed the prismatic check over its
                // 0.1 mm gate on mitered parts (P7 measured 0.128 mm deviation).
                tStage = Phase2ADiag.Ts();
                var centreOffMid = SolidMeasurement.CentreOffset(shape, comLineMid, axis);
                Phase2ADiag.Leaf("m.CentreOffset(mid)", tStage);
                tStage = Phase2ADiag.Ts();
                var centreOffCheck = SolidMeasurement.CentreOffset(shape, comLineCheck, axis);
                Phase2ADiag.Leaf("m.CentreOffset(check)", tStage);
                double offMidLen = Math.Sqrt(centreOffMid.X * centreOffMid.X + centreOffMid.Y * centreOffMid.Y + centreOffMid.Z * centreOffMid.Z);
                double offCheckLen = Math.Sqrt(centreOffCheck.X * centreOffCheck.X + centreOffCheck.Y * centreOffCheck.Y + centreOffCheck.Z * centreOffCheck.Z);
                Console.Error.WriteLine($"[phase] centre-offset done {phase.ElapsedMilliseconds}ms (mid={offMidLen:F4} check={offCheckLen:F4})");
                evidence.Add($"scanOrigin=sectionCentre comLineOffsetMm={offMidLen:F4}/{offCheckLen:F4}");

                // Fast rejection for multi-interval sections (T-slot/sigma). A single-interval
                // tube has at most two material transitions on any ray; detecting one ray with
                // more proves the width model cannot represent the part. Without this, the
                // fallback runs two 360-ray sweeps (~190 s each on a 257-face sigma solid).
                tStage = Phase2ADiag.Ts();
                var scanOrigin = Shift(comLineMid, centreOffMid);
                bool multiInterval = SolidMeasurement.HasMultipleMaterialIntervals(shape, scanOrigin, axis);
                Phase2ADiag.Leaf("m.HasMultipleMaterialIntervals", tStage);
                if (multiInterval)
                {
                    evidence.Add("scan: multi-interval ray evidence (single-interval width model cannot represent this section)");
                    return new PartObservation(path, format, RecognitionStatus.MeasurementFailed,
                        "section is not a closed single-interval tube: multiple material intervals detected",
                        null, null, null, false, null, null, evidence.ToImmutable());
                }

                tStage = Phase2ADiag.Ts();
                var scanMid = SolidMeasurement.ScanSection(shape, scanOrigin, axis, tMin + 0.5 * span);
                Phase2ADiag.Leaf("m.ScanSection(mid)", tStage);
                Console.Error.WriteLine($"[phase] scan-mid done {phase.ElapsedMilliseconds}ms fine={scanMid.FineRescans}");
                tStage = Phase2ADiag.Ts();
                var scanCheck = SolidMeasurement.ScanSection(shape, Shift(comLineCheck, centreOffCheck), axis, tMin + 0.4 * span);
                Phase2ADiag.Leaf("m.ScanSection(check)", tStage);
                Console.Error.WriteLine($"[phase] scan-check done {phase.ElapsedMilliseconds}ms fine={scanCheck.FineRescans}");
                tStage = Phase2ADiag.Ts();
                bool prismatic = Prismatic(scanMid, scanCheck, out double maxDev);
                Phase2ADiag.Leaf("m.Prismatic", tStage);
                Console.Error.WriteLine($"[phase] scans done {phase.ElapsedMilliseconds}ms");
                evidence.Add($"prismaticBetweenStations={prismatic} maxRayDeviation={maxDev:E2} mm");

                tStage = Phase2ADiag.Ts();
                var section = SolidMeasurement.ClassifySection(scanMid);
                Phase2ADiag.Leaf("m.ClassifySection", tStage);
                Console.Error.WriteLine($"[phase] classify done {phase.ElapsedMilliseconds}ms");
                evidence.Add($"section: {section.Family} {section.D1Mm:F4}x{section.D2Mm:F4} " +
                             $"wall {section.Wall1Mm:F4}/{section.Wall2Mm:F4} rawDoubles=({section.D1Mm:R},{section.D2Mm:R},{section.Wall1Mm:R},{section.Wall2Mm:R})");
                evidence.Add(TransitionEvidence("mid", scanMid));
                evidence.Add(TransitionEvidence("check", scanCheck));

                tStage = Phase2ADiag.Ts();
                // The end profiles are solved against the SECTION's own contour (its 360 support
                // widths), so the cut planes and the section can never disagree about the basis.
                var (endA, endB) = SolidMeasurement.AnalyzeEnds(shape, axis, tMin, tMax, section.OuterWidths);
                Phase2ADiag.Leaf("m.AnalyzeEnds", tStage);
                Console.Error.WriteLine($"[phase] ends done {phase.ElapsedMilliseconds}ms");
                evidence.Add($"ends: A={endA.Kind}{AngleText(endA)} B={endB.Kind}{AngleText(endB)}");
                evidence.Add($"endProfiles: A={EndProfileEvidence(endA)} B={EndProfileEvidence(endB)}");
                evidence.Add($"lengthMm={span:F3} axialExtentEvidence (vertexOnly={vMax - vMin:F3}, " +
                    $"edgeSampled={span:F3}; part length is evidence only — not a domain concept yet)");

                GC.KeepAlive(shape);

                // ---- Evidence-based profile support gate (gap exposed by the 45x45 sigma
                // and 32x2 pipe fixtures): the width model assumes ONE material interval
                // per ray (closed tube/pipe). Multi-interval (T-slot/sigma), open, or
                // degenerate scans must NOT become a fabricated verified profile.
                tStage = Phase2ADiag.Ts();
                string? profileFailure = UnsupportedProfileReason(scanMid, scanCheck, section);
                Phase2ADiag.Leaf("m.UnsupportedProfileReason", tStage);
                if (profileFailure is not null)
                {
                    evidence.Add($"ends(summary): A={endA.Kind}{AngleText(endA)} B={endB.Kind}{AngleText(endB)}");
                    evidence.Add($"lengthMm={span:F3} axialExtentEvidence (vertexOnly={vMax - vMin:F3}, " +
                        $"edgeSampled={span:F3})");
                    return new PartObservation(path, format, RecognitionStatus.MeasurementFailed, profileFailure,
                        null, null, null, false, null, null, evidence.ToImmutable());
                }

                var (leftCleanSpanMm, rightCleanSpanMm) = SolidMeasurement.MeasureEndCleanSpans(
                    shape, axis, tMin, tMax, endA, endB);
                evidence.Add($"cleanEndSpans: A={FormatCleanSpan(leftCleanSpanMm)} B={FormatCleanSpan(rightCleanSpanMm)}");

                Phase2ADiag.Mark("observe-return");
                return new PartObservation(path, format, RecognitionStatus.Observed, null,
                    section, endA, endB, prismatic, null, span, evidence.ToImmutable())
                {
                    LeftEndCleanSpanMm = leftCleanSpanMm,
                    RightEndCleanSpanMm = rightCleanSpanMm,
                };
            }
        }
        catch (NativeEnvironmentException)
        {
            throw; // environment failure — never folded into a geometry verdict
        }
        catch (Exception ex)
        {
            return new PartObservation(path, format, RecognitionStatus.MeasurementFailed,
                $"measurement threw {ex.GetType().Name}: {ex.Message}",
                null, null, null, false, null, null, evidence.ToImmutable());
        }
    }

    /// <summary>
    /// Section measurement path shared by the face census (A6) and the contour cut (phase D): the
    /// length comes from edge-sampled stations and the ends from the existing end classifier.
    /// Deliberately short: no axis vote, no station scans, no COM, no ray scan, and NOT the
    /// ray-profile gate (<see cref="UnsupportedProfileReason"/>) — that gate reads ray transitions
    /// this path never produces; the reader's own family/wall/prismatic rejections are its gate
    /// instead.
    /// <para><b>Why one method for both sources.</b> A <see cref="ParametricSection"/> built from a
    /// cut and one built from the face census carry the same contract (axis, section, support
    /// widths, axial extent), so the ends, the length and the section observation must be derived
    /// identically — otherwise a STEP part and its IGES twin would be placed from different end
    /// data. Only the EVIDENCE lines differ, and <paramref name="sectionSource"/> selects them with
    /// the census form unchanged byte-for-byte.</para>
    /// </summary>
    /// <param name="sectionSource"><see cref="SectionSourceParametric"/> (face census, default) or
    /// <see cref="SectionSourceContour"/> (cross-section cut).</param>
    /// <param name="censusReason">The census's refusal reason, quoted in contour evidence so the
    /// trajectory stays greppable; unused on the census path.</param>
    private static PartObservation ObserveParametric(
        string path,
        string format,
        Shape shape,
        ParametricSection parametric,
        ImmutableArray<string>.Builder evidence,
        System.Diagnostics.Stopwatch phase,
        string sectionSource = SectionSourceParametric,
        string? censusReason = null,
        int contourLoopCount = 0)
    {
        var axis = parametric.Axis;
        bool fromContour = sectionSource == SectionSourceContour;

        long tStage = Phase2ADiag.Ts();
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        Phase2ADiag.Leaf("m.Stations(vertices + 16 samples/edge)", tStage);
        tStage = Phase2ADiag.Ts();
        var (vMin, vMax) = SolidMeasurement.VertexStations(shape, axis);
        Phase2ADiag.Leaf("m.VertexStations", tStage);
        double span = tMax - tMin;
        Console.Error.WriteLine($"[phase] stations done {phase.ElapsedMilliseconds}ms (parametric)");

        tStage = Phase2ADiag.Ts();
        // Parametric path: the section contour comes from the analytic face profile, so the end
        // profiles are solved against THAT contour (never a re-derived one).
        var (endA, endB) = SolidMeasurement.AnalyzeEnds(shape, axis, tMin, tMax, parametric.OuterWidthsMm);
        Phase2ADiag.Leaf("m.AnalyzeEnds", tStage);
        Console.Error.WriteLine($"[phase] ends done {phase.ElapsedMilliseconds}ms");

        double coverage = span > 0 ? parametric.AxisExtentMm / span : 0;
        if (fromContour)
        {
            // A contour part has NO body face group: the section came from a cut at one station,
            // so faces= is not a meaningful field here and `coverage` is 1.0 BY CONSTRUCTION
            // (AxisExtentMm was passed the same span the station derivation measured) — the line
            // says so instead of pretending the body group covers the part.
            evidence.Add($"sectionSource={SectionSourceContour} loops={contourLoopCount} " +
                         $"method=sectionCut family={parametric.Family}");
            if (!string.IsNullOrWhiteSpace(censusReason))
            {
                evidence.Add($"sectionSource={SectionSourceContour}: the face census refused this part: {censusReason}");
            }

            evidence.Add($"axis=({axis.X:F5},{axis.Y:F5},{axis.Z:F5}) source=DetectAxis " +
                         "(the contour path derives the axis itself: the census produced none)");
            evidence.Add($"wallFromContour outer={(parametric.D1Mm / 2):F4} " +
                         $"inner={(parametric.D1Mm / 2 - parametric.Wall1Mm):F4} wall={parametric.Wall1Mm:F4} " +
                         "(support widths of the cut loops, r(theta)+r(theta+180))");
            evidence.Add($"section: {SectionFamily(parametric.Family)} {parametric.D1Mm:F4}x{parametric.D2Mm:F4} " +
                         $"wall {parametric.Wall1Mm:F4}/{parametric.Wall2Mm:F4} " +
                         $"rawDoubles=({parametric.D1Mm:R},{parametric.D2Mm:R},{parametric.Wall1Mm:R},{parametric.Wall2Mm:R})");
            evidence.Add($"prismaticBetweenStations=True method=contourStandoff coverage={coverage:P1} (no ray scan)");
        }
        else
        {
            evidence.Add($"sectionSource={SectionSourceParametric} faces={parametric.BodyFaceCount} " +
                         $"extent={parametric.AxisExtentMm:F3} family={parametric.Family}");
            evidence.Add($"axis=({axis.X:F5},{axis.Y:F5},{axis.Z:F5}) source=parametricBodyFaceGroup " +
                         "(largest AXIAL EXTENT group, not largest area)");
            evidence.Add($"wallFromCoaxialBodyFaces outer={(parametric.D1Mm / 2):F4} " +
                         $"inner={(parametric.D1Mm / 2 - parametric.Wall1Mm):F4} wall={parametric.Wall1Mm:F4} " +
                         "(radii of non-body axis groups are never used)");
            evidence.Add($"section: {SectionFamily(parametric.Family)} {parametric.D1Mm:F4}x{parametric.D2Mm:F4} " +
                         $"wall {parametric.Wall1Mm:F4}/{parametric.Wall2Mm:F4} " +
                         $"rawDoubles=({parametric.D1Mm:R},{parametric.D2Mm:R},{parametric.Wall1Mm:R},{parametric.Wall2Mm:R})");
            evidence.Add($"prismaticBetweenStations=True method=parametricBodyCoverage coverage={coverage:P1} (no ray scan)");
        }

        evidence.Add($"ends: A={endA.Kind}{AngleText(endA)} B={endB.Kind}{AngleText(endB)}");
        evidence.Add($"endProfiles: A={EndProfileEvidence(endA)} B={EndProfileEvidence(endB)}");
        evidence.Add($"lengthMm={span:F3} axialExtentEvidence (vertexOnly={vMax - vMin:F3}, " +
                     $"edgeSampled={span:F3}; part length is evidence only — not a domain concept yet)");

        double profileAngleDeg = 0;
        if (!string.Equals(parametric.Family, "RoundPipe", StringComparison.Ordinal)
            && parametric.OuterWidthsMm is { Length: SectionProfileAngle.Samples }
            && SectionProfileAngle.TryFromSupportWidths(parametric.OuterWidthsMm, out double angleDeg, out _))
        {
            profileAngleDeg = angleDeg;
        }

        var section = new SectionObservation(
            SectionFamily(parametric.Family),
            parametric.D1Mm,
            parametric.D2Mm,
            parametric.Wall1Mm,
            parametric.Wall2Mm,
            ProfileAngleDeg: profileAngleDeg,
            parametric.OuterWidthsMm,
            parametric.InnerWidthsMm,
            StationMm: tMin + 0.5 * span);

        var (leftCleanSpanMm, rightCleanSpanMm) = SolidMeasurement.MeasureEndCleanSpans(
            shape, axis, tMin, tMax, endA, endB);
        evidence.Add($"cleanEndSpans: A={FormatCleanSpan(leftCleanSpanMm)} B={FormatCleanSpan(rightCleanSpanMm)}");

        GC.KeepAlive(shape);

        // Prismatic by construction, on both sources: the census rejects any part whose body faces
        // do not cover >=95 % of the axial extent, and the contour is cut at mid-span away from the
        // cut ends (and measured prismatic at the 40 %/50 % stations on every fixture).
        return new PartObservation(path, format, RecognitionStatus.Observed, null,
            section, endA, endB, true, null, span, evidence.ToImmutable())
        {
            LeftEndCleanSpanMm = leftCleanSpanMm,
            RightEndCleanSpanMm = rightCleanSpanMm,
        };
    }

    /// <summary>
    /// Parametric family name → the observation family vocabulary the domain mapper reads.
    /// <para><b>No catch-all.</b> This used to end in <c>_ =&gt; "RECT"</c>, which would silently relabel an
    /// open profile as a rectangular tube and hand it a wall it does not have — a wrong part on the saw
    /// rather than an error. An unknown family now fails loudly. The parametric reader only ever emits
    /// <c>RoundPipe</c>|<c>Square</c>|<c>RectangularTube</c>, so reaching the throw is a real defect and
    /// must not be absorbed.</para>
    /// </summary>
    private static string SectionFamily(string parametricFamily) => parametricFamily switch
    {
        "RoundPipe" => "ROUND",
        "Square" => "SQUARE",
        "RectangularTube" => "RECT",
        // Open profiles do not come from the parametric reader (it has no bore to measure them with);
        // they are issued by TryClassifyOpen on the contour path, which writes its own observation.
        _ => throw new ArgumentOutOfRangeException(
            nameof(parametricFamily), parametricFamily,
            "unknown parametric section family — the mapper must never absorb it as a rectangular tube"),
    };

    // ------------------------------------------------------------------ section-by-contour (D)

    /// <summary>
    /// SECOND-attempt section reader (phase D): cuts the solid with a plane perpendicular to a
    /// freshly detected stock axis at mid-span, turns the cut's edges into normalised loops and
    /// classifies those loops into the existing <see cref="ParametricSection"/> contract.
    ///
    /// <para><b>Why it exists.</b> The face census (<see cref="ParametricSectionReader"/>) reads a
    /// STEP tube's section from its surface topology in about a millisecond, and it stays FIRST:
    /// it is the established, heavily-tested path and every STEP fixture keeps its exact measured
    /// numbers. It is also incomplete — the same geometry exported as IGES carries
    /// <c>SurfaceOfRevolution</c>/<c>BSplineSurface</c> faces whose census fails on real fixtures
    /// (SQ45 IGES: "cylinder body radii are not coaxial (axis origins 52.326 mm apart)"; RECT IGES:
    /// "planar body walls disagree (36.800 vs 56.800 mm)"), which dropped those parts into the
    /// 360-ray fallback at tens of seconds per scan. A CROSS-SECTION is the one representation STEP
    /// and IGES agree on, so the cut settles what the census could not.</para>
    ///
    /// <para><b>Axis and station.</b> The census may have refused before producing an axis (it
    /// fails inside <c>TryRead</c> and returns none), so the axis is derived here with
    /// <see cref="SolidMeasurement.DetectAxis"/> and the station from
    /// <see cref="SolidMeasurement.Stations"/> at mid-span — deliberately far from any miter or
    /// cope, which occupy the outer 25 % of the span each.</para>
    ///
    /// <para><b>Body face count and axial extent.</b> <c>BodyFaceCount: 0</c> is passed to
    /// <see cref="ContourSectionReader.TryClassify"/> because a contour-derived section has NO body
    /// face group — that field is the census's own concept, and <c>TryClassify</c> only screens it
    /// for a negative value. <c>AxisExtentMm</c> is passed the measured span itself, so the
    /// coverage figure the evidence reports is 1.0 <b>by construction</b>, not a measurement: a cut
    /// says nothing about how much of the part a face group covers.</para>
    ///
    /// <para><b>Prismaticity is MEASURED here, not assumed.</b> One cut at mid-span describes the
    /// whole part only while the part is straight, so an accepted mid-span section is corroborated
    /// at the 40 % station with the same tolerance the ray path uses
    /// (<see cref="ContourEquivalence.CoincidenceToleranceMm"/>) before it may be issued. Probe
    /// evidence (Gap 5): a 90-degree D32x2 elbow's mid-span chord is perpendicular to the tube, so
    /// the mid-span cut reads a perfect 31.973 x 31.973 section while the 40 % cut is 0.4509 mm
    /// away — without this gate the elbow became a verified straight pipe 164.049 mm long.</para>
    ///
    /// <para><b>Refusals are two different things.</b> A refusal that says "this reader could not
    /// settle the part" (the cut failed, a multi-interval section the topology screen must speak
    /// for, ...) keeps the caller's fall-through to the established path. A refusal that is a
    /// VERDICT about the part — its outline is not a rectangle, or its section changes along the
    /// axis — must NOT fall through, because the ray width model would then fabricate the very
    /// profile this reader just proved wrong. <see cref="ContourAttempt"/> carries that distinction
    /// so no caller has to parse a message. A native environment failure is a statement about the
    /// machine, never about this part's geometry, and is never folded into either.</para>
    /// </summary>
    /// <param name="contourLoopCount">Loops the accepted cut produced (0 when it was refused).</param>
    /// <param name="evidence">Receives the station / prismaticity lines this method measures, so
    /// the trajectory shows WHERE the section was taken and how far the two stations disagreed.</param>
    private static ContourAttempt TryContourSection(
        Shape shape,
        string path,
        string format,
        ImmutableArray<string>.Builder evidence,
        out ParametricSection? section,
        out string? reason,
        out int contourLoopCount,
        out PartObservation? openMeasurement)
    {
        section = null;
        reason = null;
        contourLoopCount = 0;
        openMeasurement = null;

        // The census refused, so there is no axis to inherit: detect one. DetectAxis is the same
        // vote every other path uses, so the stations below mean the same thing they always do.
        var axis = SolidMeasurement.DetectAxis(shape, out double axisWeight);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        double span = tMax - tMin;

        if (!double.IsFinite(span) || !(span > 0))
        {
            reason = $"contour: the part has no positive axial extent ({span:R} mm along " +
                     $"({axis.X:F5},{axis.Y:F5},{axis.Z:F5}), weight {axisWeight:E2}) - there is no " +
                     "station to cut at";
            return ContourAttempt.FallThrough;
        }

        // ---- station 1: mid-span, exactly as before ------------------------------------------
        // The cut has FIRST refusal on the mid-span section, so every part that classifies today
        // keeps its exact station and its exact numbers.
        SectionAt mid = CutAt(shape, axis, tMin + 0.5 * span, span);
        contourLoopCount = mid.Loops;

        if (mid.Classified && mid.Section is not null)
        {
            // ---- prismatic gate ---------------------------------------------------------------
            // A cross-section describes the WHOLE part only while the part is straight. The cut is
            // one station; the ray path corroborates its two stations (40 %/50 %) before it
            // publishes contour evidence, and this path must demand the same, because nothing
            // downstream can tell a straight tube from a bent one once the section is issued.
            // Probe evidence (Gap 5, synthetic 90-degree D32x2 elbow on a 100 mm radius): the
            // mid-span chord of a symmetric bend is perpendicular to the tube, so mid-span reads a
            // PERFECT 31.973 x 31.973 section and the bend became a "verified" straight pipe
            // 164.049 mm long; the 40 % station measures 31.971 x 32.422, 0.4509 mm away.
            SectionAt check = CutAt(shape, axis, tMin + 0.4 * span, span);
            double deviation = WidthDeviation(mid.Section, check.Section);

            evidence.Add(check.Section is null
                ? "station=50% prismatic=False (the 40 % station did not measure a tube section: " +
                  $"{check.Reason ?? "no section"})"
                : $"station=50% prismatic={deviation <= ContourEquivalence.CoincidenceToleranceMm} " +
                  $"midVs40Deviation={deviation:F4}mm limit={ContourEquivalence.CoincidenceToleranceMm:F2}mm");

            if (!(deviation <= ContourEquivalence.CoincidenceToleranceMm))
            {
                reason =
                    $"contour: the cross-section is not the same along the part: at mid-span it " +
                    $"measures {mid.Section.D1Mm:F3} x {mid.Section.D2Mm:F3} mm wall " +
                    $"{mid.Section.Wall1Mm:F3} mm, at 40 % of the length " +
                    (check.Section is null
                        ? $"the cut does not measure a tube section ({check.Reason ?? "no section"})"
                        : $"it measures {check.Section.D1Mm:F3} x {check.Section.D2Mm:F3} mm wall " +
                          $"{check.Section.Wall1Mm:F3} mm - {deviation:F3} mm apart") +
                    " - a bent or tapered part is not prismatic and cannot be cut from straight stock";
                return ContourAttempt.Verdict;
            }

            section = mid.Section;
            return ContourAttempt.Classified;
        }

        if (!mid.Read)
        {
            // The cut itself failed: not a statement about this part's section. Unchanged.
            reason = mid.Reason;
            return ContourAttempt.FallThrough;
        }

        if (mid.Refusal == ContourSectionReader.ContourRefusal.NotRectangular)
        {
            // The cut succeeded and the OUTLINE is not a rectangle (hexagonal, elliptical, ...).
            // Nothing downstream can represent it, so this refusal is the part's verdict.
            reason = mid.Reason;
            return ContourAttempt.Verdict;
        }

        if (mid.Refusal is ContourSectionReader.ContourRefusal.NoBore
                        or ContourSectionReader.ContourRefusal.OpenSection)
        {
            // A cut exactly at mid-span lands on whatever feature sits there: a hole through both
            // walls of a tube removes the bore exactly at the middle, so the mid-span section has
            // no inner loop although the part is a plain pipe (probe: a D32x2 pipe with a D12
            // cross-hole read 1 loop at 50 %, and clean 31.973 mm / 1.998 mm sections at 40 % and
            // 60 %, agreeing to 0.0000 mm). Re-cut clear of mid and accept only when the two clean
            // stations AGREE, so a genuinely solid or open part still falls through unchanged.
            //
            // BOTH single-loop refusals owe this recovery a chance: that cross-hole mid-span loop is
            // CONCAVE (measured: 128 points, 62 reflex vertices), so the reader names it OpenSection
            // for the same reason it names a channel one. Skipping the re-cut for OpenSection would
            // delete the recovery for exactly the part it was written for.
            SectionAt low = CutAt(shape, axis, tMin + 0.4 * span, span);
            SectionAt high = CutAt(shape, axis, tMin + 0.6 * span, span);
            if (low.Section is not null && high.Section is not null)
            {
                double agreement = WidthDeviation(low.Section, high.Section);
                if (agreement <= ContourEquivalence.CoincidenceToleranceMm)
                {
                    evidence.Add(
                        "station=40% (the mid-span cut found no bore: a laser feature breaks the " +
                        $"section there) lowVsHighDeviation={agreement:F4}mm");
                    contourLoopCount = low.Loops;
                    section = low.Section;
                    return ContourAttempt.Classified;
                }

                evidence.Add(
                    "station=40% midCutNoBore " +
                    $"lowVsHighDeviation={agreement:F4}mm " +
                    $"(above the {ContourEquivalence.CoincidenceToleranceMm:F2} mm limit)");
            }

            // ---- OPEN-SECTION VERDICT -----------------------------------------------------------
            // The recovery found no bore, so this part has one loop with no inner contour at EVERY
            // station cut. An open profile is the one such section that still says something
            // definite, and it says it at every station: concave at 40 %, 50 % and 60 %. That is a
            // verdict about the PART, not a statement that this reader could not settle it — and the
            // 360-ray width model below would only re-derive it. Measured on
            // `U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step`: the cut refused in 116 ms and
            // the scan then spent 313 394 ms reaching the SAME refusal — five minutes to tell a
            // workshop "not supported yet".
            //
            // Corroboration across stations is what keeps the other two cases on their existing
            // paths. A solid bar is CONVEX at all three (NoBore at every station), so it is not
            // OpenSection here and falls past this block to the solid-bar verdict below. A
            // cross-hole pipe whose bore the re-cut could not restore measures two CONVEX loops at
            // 40 %/60 % — actually two real 2-loop SECTIONS (measured), so it neither refuses at
            // this block nor matches the one below; it keeps today's behaviour either way rather
            // than being refused by a half-checked conclusion.
            if (mid.Refusal == ContourSectionReader.ContourRefusal.OpenSection
                && low.Refusal == ContourSectionReader.ContourRefusal.OpenSection
                && high.Refusal == ContourSectionReader.ContourRefusal.OpenSection)
            {
                evidence.Add(
                    "stations=40%/50%/60% concaveOpenSection=True (one loop with no bore at every " +
                    "station tested, and that single outline is concave at every one: an open " +
                    "profile, not a solid bar)");

                // ---- OPEN-PROFILE MEASUREMENT (Phase 2) ------------------------------------------
                // A supported open profile (a channel, an equal-leg angle) is MEASURED here instead of
                // being refused. This is the ONLY arm that turns aec743a's terminal verdict into data.
                //
                // Routing, stated precisely: this runs INSIDE the existing single-loop block, after the
                // 40 %/60 % re-cuts, and it RETURNS from here. So the 360-ray scan at :312/:316, the
                // face-count screen at :232 and UnsupportedProfileReason at :352 are never reached —
                // the same route aec743a's refusal already took. A closed tube cannot take it: a tube
                // classifies at mid-span at :581/:616 and returns Classified before this block, and even
                // without that guard it has TWO loops, which the single-loop block cannot admit.
                OpenSectionMeasurement? openProfile = null;
                string? openWhy = null;
                bool openMeasured = false;
                try
                {
                    // The SAME contour the mid-span cut produced: the plane is not re-cut, because the
                    // verdict below is about the station already measured.
                    if (mid.Contour is not null)
                    {
                        openMeasured = ContourSectionReader.TryClassifyOpen(
                            mid.Contour, out openProfile, out openWhy);
                    }
                }
                catch (NativeEnvironmentException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A reader defect degrades to the refusal below, never fails the part.
                    openWhy = $"contour: open-profile classifier threw {ex.GetType().Name}: {ex.Message}";
                }

                if (openMeasured && openProfile is not null)
                {
                    evidence.Add(
                        $"openProfile={openProfile.Family} heightMm={openProfile.HeightMm:F3} " +
                        $"widthMm={openProfile.WidthMm:F3} webMm={openProfile.WebThicknessMm:F3} " +
                        $"flangeMm={openProfile.FlangeThicknessMm:F3} taperDeg={openProfile.TaperDeg:F3} " +
                        $"clearSpanMm={openProfile.ClearSpanMm:F3} " +
                        $"clearAtMidDepthMm={openProfile.ClearSpanAtMidDepthMm:F3} " +
                        $"webSide=\"{openProfile.WebSide}\" measuredFrom=outlineOnly ({openProfile.Evidence})");

                    // A measured open profile is a VERDICT with numbers, not a fall-through: the ray
                    // width model cannot represent a section with one mouth, and re-deriving it would
                    // spend the scan to reach the same answer. The reason is what a machinist reads, so
                    // it carries the dimensions rather than only the family name.
                    reason = DescribeOpenProfile(openProfile);

                    // The measurement must REACH the domain, not just the evidence trail. Until this
                    // line existed the open profile was measured and thrown away: every consumer below
                    // saw only `Section == null` and refused with a generic reason. The observation is
                    // issued here, on the contour path the open classifier already owns.
                    // Outer widths come from the SAME measured loop the classifier used, in the same
                    // 360-sample basis a closed section reports, so downstream can compare them.
                    //
                    // The support-width ray cast assumes an INTERIOR origin, and an open profile breaks
                    // that assumption: an L-section's area centroid sits in the notch OUTSIDE the
                    // material, so a ray from it can find no boundary and the helper throws (measured:
                    // "a support ray from the centroid (-24.7028, 24.7028) in direction (1, 0) found no
                    // boundary"). That throw was being swallowed by the contour `catch` below, which
                    // silently dropped the part into the 360-ray scan — +23 s per angle, 150x on the
                    // real fixture. So the profile is OPTIONAL evidence here: measured when it can be,
                    // Keep OpenSectionObservation.OuterWidths EMPTY for all open profiles: the open
                    // identity basis is the measured contour loop (LoopMm), and centroid support widths
                    // are impossible on channels/angles and never used for open contour equivalence.
                    double[] outer = Array.Empty<double>();

                    string openWireFamily = openProfile.Family switch
                    {
                        ContourSectionReader.FamilyChannel => "CHANNEL",
                        ContourSectionReader.FamilyAngle => "ANGLE",
                        ContourSectionReader.FamilyIBeam => "IBEAM",
                        _ => throw new ArgumentOutOfRangeException(
                            nameof(openProfile), openProfile.Family,
                            "unknown open-profile family"),
                    };

                    OpenProfileFamily facingFamily = openProfile.Family switch
                    {
                        ContourSectionReader.FamilyChannel => OpenProfileFamily.Channel,
                        ContourSectionReader.FamilyAngle => OpenProfileFamily.Angle,
                        ContourSectionReader.FamilyIBeam => OpenProfileFamily.IBeam,
                        _ => throw new ArgumentOutOfRangeException(
                            nameof(openProfile), openProfile.Family,
                            "unknown open-profile family"),
                    };

                    double thinAngleDeg = 0;
                    bool hasFacing = !openProfile.SideOccupancy.IsDefaultOrEmpty
                        && openProfile.SideOccupancy.Length == 4
                        && OpenProfileFacingRule.TryThinDirectionAngleDeg(
                            facingFamily,
                            openProfile.LongAxisU,
                            openProfile.LongAxisV,
                            openProfile.SideOccupancy[0],
                            openProfile.SideOccupancy[1],
                            openProfile.SideOccupancy[2],
                            openProfile.SideOccupancy[3],
                            out thinAngleDeg,
                            out _);

                    // For centrally symmetric I-beams, compute a local 360-sample convex-hull support
                    // width array ONLY for AnalyzeEnds (never stored on OpenSectionObservation.OuterWidths)
                    // so miter planes and complex ends solve accurate 360° profiles for common-cut mating
                    // and clearance without touching the empty OuterWidths contract.
                    double[]? endOuterWidths = openProfile.Family == ContourSectionReader.FamilyIBeam
                        && mid.Contour is { Loops.Length: 1 } ibeamContour
                        ? ConvexHullSupportWidths(ibeamContour.Loops[0], EndProfileBuilder.Samples)
                        : null;

                    // ENDS: kind and normal angle ARE measurable for an open profile — they come from
                    // the cut faces, not from a section support contour. For I-beams we also supply
                    // the convex-hull outer envelope so planar miters yield canonical stock-basis profiles.
                    (EndObservation? EndA, EndObservation? EndB) openEnds;
                    try
                    {
                        var (measuredA, measuredB) = SolidMeasurement.AnalyzeEnds(
                            shape, axis, tMin, tMax, endOuterWidths);
                        if (hasFacing && openProfile.Family == ContourSectionReader.FamilyIBeam)
                        {
                            measuredA = CanonicalizeEndProfile(measuredA, thinAngleDeg);
                            measuredB = CanonicalizeEndProfile(measuredB, thinAngleDeg);
                        }

                        openEnds = (measuredA, measuredB);
                        evidence.Add($"openEnds: A={measuredA.Kind}{AngleText(measuredA)} " +
                                     $"B={measuredB.Kind}{AngleText(measuredB)} " +
                                     $"profiles=({measuredA.ProfileKind}/{measuredB.ProfileKind})");
                    }
                    catch (NativeEnvironmentException)
                    {
                        throw; // environment failure — never folded into a geometry verdict
                    }
                    catch (Exception ex)
                    {
                        openEnds = (null, null);
                        evidence.Add($"openEnds=unmeasured ({ex.GetType().Name}: {ex.Message}) — ends go to " +
                                     "review rather than being assumed square");
                    }

                    // Canonical right-handed stock-plane projection of LoopMm:
                    // Z0 = cos(φ)·u + sin(φ)·v, Y0 = Z0 × axis = sin(φ)·u − cos(φ)·v (det = +1).
                    // Strictly proper (no reflection), so chiral L-angles never mirror while parts of
                    // the same open profile modeled in different 3D poses share one canonical loop basis.
                    ImmutableArray<(double X, double Y)> canonicalLoop = hasFacing
                        ? ProjectLoopToCanonicalStockPlane(mid.Contour!.Loops[0].Points, thinAngleDeg)
                        : ImmutableArray.CreateRange(
                            mid.Contour!.Loops[0].Points.Select(p => (X: p.U, Y: p.V)));

                    var (openLeftCleanMm, openRightCleanMm) = SolidMeasurement.MeasureEndCleanSpans(
                        shape, axis, tMin, tMax, openEnds.EndA, openEnds.EndB);
                    evidence.Add($"cleanEndSpans: A={FormatCleanSpan(openLeftCleanMm)} B={FormatCleanSpan(openRightCleanMm)}");

                    openMeasurement = new PartObservation(
                        path, format, RecognitionStatus.Observed, null,
                        null, openEnds.EndA, openEnds.EndB, true, null, span, evidence.ToImmutable())
                    {
                        LeftEndCleanSpanMm = openLeftCleanMm,
                        RightEndCleanSpanMm = openRightCleanMm,
                        OpenSection = new OpenSectionObservation(
                            Family: openWireFamily,
                            HeightMm: openProfile.HeightMm,
                            WidthMm: openProfile.WidthMm,
                            // NaN on the record means "no web at all" (an angle); the wire spells absence
                            // as null so no consumer can read a zero as a measured web.
                            WebThicknessMm: double.IsNaN(openProfile.WebThicknessMm)
                                ? null : openProfile.WebThicknessMm,
                            FlangeThicknessMm: openProfile.FlangeThicknessMm,
                            TaperDeg: openProfile.TaperDeg,
                            ClearSpanMm: openProfile.ClearSpanMm,
                            OuterWidths: outer,
                            StationMm: tMin + 0.5 * span)
                        {
                            // THE IDENTITY BASIS: the measured outline of the section's single loop,
                            // projected into the canonical right-handed stock cross-section plane.
                            LoopMm = canonicalLoop,
                        },
                    };
                    return ContourAttempt.Measured;
                }

                evidence.Add(
                    "openProfile=none (the outline is concave at every station but is not a supported " +
                    $"open shape: {openWhy ?? "no reason recorded"})");
                reason = mid.Reason;
                return ContourAttempt.Verdict;
            }

            // ---- SOLID-BAR VERDICT --------------------------------------------------------------
            // The recovery found no bore, so this part is boreless at every station that was cut.
            // When all three stations read NoBore — one loop, CONVEX, no bore — nothing downstream
            // can represent the shape and the 360-ray width model below would only re-derive this
            // refusal: measured 54 303 ms on a D32 solid bar (67 741 ms in an independent probe of
            // the same call), ending in a message about "multi-material-interval, open or
            // slot/cavity sections (e.g. sigma/T-slot profiles)" — a description of a sigma, not of
            // a bar. Same disease as the open sections (aec743a), one shape further on.
            //
            // Corroboration across stations is what keeps every other shape on its existing path,
            // exactly as it does one block above: a bar with a keyway that ends before mid-span
            // reads (NoBore, OpenSection, NoBore) and keeps the established slow path, because it
            // has a machined feature rather than one outline all the way along. A cross-hole pipe
            // is protected twice — the recovery above returns Classified for it (its re-cuts
            // restore the bore), and its own tokens are (OpenSection, None, None), so this rule
            // could not fire even if that recovery were deleted.
            if (SolidBarVerdict(mid.Refusal, low.Refusal, high.Refusal))
            {
                evidence.Add(
                    "stations=40%/50%/60% solidBar=True (one loop with no bore at every station " +
                    "tested, and that single outline is CONVEX at every one: a solid section, not " +
                    "an open profile)");

                // mid.Reason describes ONE cut ("1 loop and no bore: … a solid bar is not a tube"),
                // and the ray gate's message describes a slot/cavity profile. A machinist needs the
                // part's verdict and the MEASURED basis for it, so the reason is composed here: it
                // names the shape, says how many stations corroborate it (so it cannot read as one
                // bad cut), and says why no profile can be issued rather than implying a defect.
                reason =
                    "contour: solid bar — the section has one closed outline and no bore at 40 %, " +
                    "50 % and 60 % of the length, so there is no inner wall to measure. A solid " +
                    "section is not a tube or an open profile: only hollow sections (round pipe, " +
                    "square/rectangular tube) have a profile this tool can nest, so no verified " +
                    "profile is issued";
                return ContourAttempt.Verdict;
            }
        }

        // Multi-interval (the topology screen owns sigma's product message), a mid-span cut that
        // cannot measure, and every other refusal keep the established fall-through.
        reason = mid.Reason;
        return ContourAttempt.FallThrough;
    }

    /// <summary>
    /// The verdict text for a MEASURED open profile. This is what a machinist reads, so it carries the
    /// dimensions and the honest caveat that the domain cannot yet hold an open section - never a number
    /// dressed up as a definition.
    /// </summary>
    private static string DescribeOpenProfile(OpenSectionMeasurement open)
    {
        string dimensions = open.Family switch
        {
            ContourSectionReader.FamilyChannel =>
                $"{open.HeightMm:F3} x {open.WidthMm:F3} mm (mouth x flange projection), web " +
                $"{open.WebThicknessMm:F3} mm, flange {open.FlangeThicknessMm:F3} mm at mid-depth, clear " +
                $"mouth {open.ClearSpanMm:F3} mm, clear between legs at mid-depth " +
                $"{open.ClearSpanAtMidDepthMm:F3} mm",
            ContourSectionReader.FamilyIBeam =>
                $"{open.HeightMm:F3} x {open.WidthMm:F3} mm (depth x flange width), web " +
                $"{open.WebThicknessMm:F3} mm, flange {open.FlangeThicknessMm:F3} mm at mid-wing, clear " +
                $"between flanges {open.ClearSpanMm:F3} mm",
            _ =>
                $"{open.HeightMm:F3} x {open.WidthMm:F3} mm legs, {open.FlangeThicknessMm:F3} mm thick, " +
                $"inner flat {open.ClearSpanMm:F3} mm",
        };

        string taper = open.TaperDeg >= 0.05
            ? $" The leg faces are drafted {open.TaperDeg:F3} deg (measured), so the flange is not " +
              "constant-thickness."
            : string.Empty;

        return
            $"contour: OPEN profile MEASURED as {open.Family} {dimensions}. This is a supported open " +
            "section and its geometry was measured from the outline alone - no ray scan, no bounding box. " +
            $"{taper}";
    }

    /// <summary>
    /// Projects a section-plane loop in <c>(u, v)</c> into the canonical right-handed stock cross-section
    /// plane <c>(Y0, Z0)</c> defined by <paramref name="thinDirectionAngleDeg"/>:
    /// <c>Z0 = cos(φ)·u + sin(φ)·v</c>, <c>Y0 = Z0 × axis = sin(φ)·u − cos(φ)·v</c>.
    /// Determinant is <c>+1</c> (pure rotation, never a reflection).
    /// </summary>
    private static ImmutableArray<(double X, double Y)> ProjectLoopToCanonicalStockPlane(
        ImmutableArray<(double U, double V)> points,
        double thinDirectionAngleDeg)
    {
        double phi = thinDirectionAngleDeg * Math.PI / 180.0;
        double cos = Math.Cos(phi);
        double sin = Math.Sin(phi);
        var builder = ImmutableArray.CreateBuilder<(double X, double Y)>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            double u = points[i].U;
            double v = points[i].V;
            builder.Add((sin * u - cos * v, cos * u + sin * v));
        }

        return builder.MoveToImmutable();
    }

    /// <summary>
    /// Computes 360 convex-hull ray-radius support widths <c>w(θ) = r(θ) + r(θ + 180°)</c> in
    /// <c>(u, v)</c> for <see cref="SolidMeasurement.AnalyzeEnds"/> without populating
    /// <see cref="OpenSectionObservation.OuterWidths"/>. Uses the exact ray-to-boundary distance
    /// <c>r(θ)</c> from the extent center to the loop's convex hull — matching
    /// <see cref="EndProfileBuilder"/>'s <c>ρ(θ)·u(θ)</c> convention (never the orthogonal support
    /// projection, which overshoots rectangular corners on miter cuts).
    /// </summary>
    private static double[] ConvexHullSupportWidths(ContourLoop loop, int samples)
    {
        (double U, double V)[] hull = ConvexHullCcw(loop.Points);
        int m = hull.Length;
        var widths = new double[samples];
        if (m < 3) return widths;

        // Precompute outward edge normals and half-plane offsets: p · n_k <= offset_k.
        var nx = new double[m];
        var ny = new double[m];
        var offset = new double[m];
        for (int k = 0; k < m; k++)
        {
            (double aU, double aV) = hull[k];
            (double bU, double bV) = hull[(k + 1) % m];
            double dx = bU - aU;
            double dy = bV - aV;
            // CCW edge -> outward normal is (dy, -dx).
            nx[k] = dy;
            ny[k] = -dx;
            offset[k] = aU * dy - aV * dx;
        }

        double RayRadius(double dirU, double dirV)
        {
            double best = double.PositiveInfinity;
            for (int k = 0; k < m; k++)
            {
                double denom = dirU * nx[k] + dirV * ny[k];
                if (denom > 1e-12)
                {
                    double t = offset[k] / denom;
                    if (t < best) best = t;
                }
            }

            return double.IsFinite(best) && best > 0 ? best : 0;
        }

        for (int i = 0; i < samples; i++)
        {
            double th = 2.0 * Math.PI * i / samples;
            double c = Math.Cos(th);
            double s = Math.Sin(th);
            widths[i] = RayRadius(c, s) + RayRadius(-c, -s);
        }

        return widths;
    }

    private static (double U, double V)[] ConvexHullCcw(ImmutableArray<(double U, double V)> points)
    {
        var sorted = points.OrderBy(p => p.U).ThenBy(p => p.V).ToList();
        if (sorted.Count < 3) return sorted.ToArray();

        static double Cross((double U, double V) o, (double U, double V) a, (double U, double V) b) =>
            (a.U - o.U) * (b.V - o.V) - (a.V - o.V) * (b.U - o.U);

        var lower = new List<(double U, double V)>();
        foreach (var p in sorted)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0)
                lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }

        var upper = new List<(double U, double V)>();
        for (int i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0)
                upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower.ToArray();
    }

    /// <summary>
    /// Rotates a measured end profile from <c>SectionBasis(axis)</c> into the canonical stock
    /// <c>(Y0, Z0)</c> θ basis using <see cref="EndProfileMath.ToCanonicalStockBasis"/>.
    /// </summary>
    private static EndObservation CanonicalizeEndProfile(EndObservation end, double thinDirectionAngleDeg)
    {
        bool measured = string.Equals(end.ProfileKind, "PLANAR", StringComparison.Ordinal) ||
                        string.Equals(end.ProfileKind, "BOUNDARY", StringComparison.Ordinal);
        if (!measured || end.ProfileMm.IsDefaultOrEmpty)
            return end;

        EndProfile canonical = EndProfileMath.ToCanonicalStockBasis(
            EndProfile.FromSamples(end.ProfileMm), thinDirectionAngleDeg);
        return canonical.IsConstant
            ? end with { ProfileMm = default, ProfileKind = "CONSTANT" }
            : end with { ProfileMm = canonical.Samples };
    }

    /// <summary>One station's attempt: did the cut READ, how many loops, and did they classify.</summary>
    private readonly record struct SectionAt(
        bool Read,
        int Loops,
        ParametricSection? Section,
        string? Reason,
        ContourSectionReader.ContourRefusal Refusal,
        // The contour the cut actually produced, so a caller that needs to re-inspect the SAME station
        // (the open-profile measurement) does not pay for a second cut of the same plane.
        SectionContour? Contour = null)
    {
        public bool Classified => Section is not null;
    }

    /// <summary>
    /// The SOLID-BAR corroboration rule: a boreless CONVEX outline at mid-span AND at both re-cut
    /// stations. Deliberately small — it is the decision the whole short-circuit rests on, so its
    /// truth table is pinned directly (64 combinations, exactly one true) rather than only through
    /// a 200 mm synthetic solid.
    ///
    /// <para><b>Why the tokens already carry the convexity test.</b>
    /// <see cref="ContourSectionReader.TryClassify"/> issues <see cref="ContourSectionReader.ContourRefusal.NoBore"/>
    /// only for ONE loop whose outline is CONVEX, and
    /// <see cref="ContourSectionReader.ContourRefusal.OpenSection"/> for the same single loop when
    /// it is CONCAVE. Requiring <c>NoBore</c> three times is therefore exactly "one convex
    /// boreless section at every station tested" — no new geometry, no new tolerance, and no read
    /// of <c>SectionScan.TransitionCounts</c> (raw transition counts are ORIGIN-DEPENDENT: the
    /// same solid measures <c>[0]=360</c> from the model origin and <c>[1]=360</c> from the section
    /// centre the recogniser scans from, so a count-based rule would not mean what the scan means).</para>
    ///
    /// <para><b>Why all three stations.</b> One station is not a verdict. A bar with a keyway that
    /// ends before mid-span reads (NoBore, OpenSection, NoBore) — it has a machined feature and
    /// must keep the established path. A cross-hole pipe reads (OpenSection, None, None): its
    /// mid-span loop is CONCAVE (measured 128 points / 62 reflex vertices) and its re-cuts restore
    /// the bore as a real 2-loop section, so it can never produce three <c>NoBore</c> tokens even
    /// if the recovery above this rule were deleted.</para>
    /// </summary>
    /// <param name="mid">The mid-span station's refusal token.</param>
    /// <param name="low">The 40 % station's refusal token.</param>
    /// <param name="high">The 60 % station's refusal token.</param>
    internal static bool SolidBarVerdict(
        ContourSectionReader.ContourRefusal mid,
        ContourSectionReader.ContourRefusal low,
        ContourSectionReader.ContourRefusal high) =>
        mid == ContourSectionReader.ContourRefusal.NoBore
        && low == ContourSectionReader.ContourRefusal.NoBore
        && high == ContourSectionReader.ContourRefusal.NoBore;

    /// <summary>
    /// Support widths, or false when the section geometry cannot produce them.
    ///
    /// <para><b>Why this is not just a try/catch around <see cref="SectionContourMath.SupportWidths"/>.</b>
    /// That helper casts a ray from the loop's AREA CENTROID, which is only guaranteed to be inside the
    /// material for a section whose centroid lies within the ring. A closed tube satisfies it; a concave
    /// open profile does NOT — an L110x110x9 angle's centroid lands in the notch, outside the steel, and
    /// the ray finds no boundary. Failing there is CORRECT for the helper and meaningless for the part,
    /// so the open path treats the profile as optional evidence rather than a precondition.</para>
    /// </summary>
    private static bool TrySafeSupportWidths(ContourLoop loop, out double[] widths)
    {
        try
        {
            widths = SectionContourMath.SupportWidths(loop, EndProfileBuilder.Samples);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // A centroid-ray failure is a statement about this section's shape, not about the part.
            widths = Array.Empty<double>();
            return false;
        }
    }

    /// <summary>
    /// Cuts <paramref name="shape"/> at one station and classifies the resulting section. Never
    /// throws for a verdict: a reader exception is folded into the reason (a
    /// <see cref="NativeEnvironmentException"/> escapes untouched — it is a statement about the
    /// machine).
    /// </summary>
    private static SectionAt CutAt(
        Shape shape, (double X, double Y, double Z) axis, double stationMm, double axisExtentMm)
    {
        SectionContour? contour;
        string? why;
        try
        {
            if (!ContourSectionReader.TryRead(shape, axis, stationMm, out contour, out why) || contour is null)
                return new SectionAt(false, 0, null, why, ContourSectionReader.ContourRefusal.None);
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SectionAt(false, 0, null,
                $"contour: reader threw {ex.GetType().Name}: {ex.Message}",
                ContourSectionReader.ContourRefusal.None);
        }

        int loops = contour.Loops.IsDefault ? 0 : contour.Loops.Length;
        try
        {
            bool ok = ContourSectionReader.TryClassify(
                contour, axis,
                // No body face group exists on this path (see TryContourSection's summary): 0 is
                // the honest value, and TryClassify screens only for a negative count.
                bodyFaceCount: 0,
                // The cut's own span. `coverage` in the evidence is therefore 1.0 by construction.
                axisExtentMm: axisExtentMm,
                out ParametricSection? section, out why, out ContourSectionReader.ContourRefusal refusal);
            return ok && section is not null
                ? new SectionAt(true, loops, section, null, ContourSectionReader.ContourRefusal.None, contour)
                : new SectionAt(true, loops, null, why, refusal, contour);
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SectionAt(true, loops, null,
                $"contour: classifier threw {ex.GetType().Name}: {ex.Message}",
                ContourSectionReader.ContourRefusal.Degenerate, contour);
        }
    }

    /// <summary>
    /// Worst per-sample difference between two stations' support-width profiles (outer and inner),
    /// mm, or <see cref="double.PositiveInfinity"/> when either profile is missing or they are not
    /// the same length — an incomparable pair is never "in agreement".
    /// </summary>
    private static double WidthDeviation(ParametricSection? a, ParametricSection? b)
    {
        if (a is null || b is null) return double.PositiveInfinity;
        double[] outerA = a.OuterWidthsMm, outerB = b.OuterWidthsMm;
        double[] innerA = a.InnerWidthsMm, innerB = b.InnerWidthsMm;
        if (outerA.Length == 0 || outerB.Length != outerA.Length) return double.PositiveInfinity;
        if (innerA.Length != outerA.Length || innerB.Length != outerA.Length) return double.PositiveInfinity;

        double worst = 0;
        for (int i = 0; i < outerA.Length; i++)
        {
            worst = Math.Max(worst, Math.Abs(outerA[i] - outerB[i]));
            worst = Math.Max(worst, Math.Abs(innerA[i] - innerB[i]));
        }

        return worst;
    }

    /// <summary>Per-ray material-transition histogram, e.g. "transitions[2]=358 [3]=2" —
    /// the topological evidence the single-interval width model cannot express.</summary>
    private static string TransitionEvidence(string label, SectionScan scan)
    {
        if (scan.TransitionCounts.Length == 0)
            return $"scan[{label}]: transitions not collected";
        var hist = new Dictionary<int, int>();
        foreach (int c in scan.TransitionCounts)
            hist[c] = hist.GetValueOrDefault(c) + 1;
        string body = string.Join(' ', hist.OrderBy(kv => kv.Key)
            .Select(kv => $"[{kv.Key}{(kv.Key >= SectionScan.CountCap ? "+" : "")}]={kv.Value}"));
        return $"scan[{label}]: transitions {body} fineRescans={scan.FineRescans}";
    }

    /// <summary>
    /// Profile-support gate. The support-width model measures ONE material interval per
    /// ray (closed tube/pipe); a scan whose rays cross other patterns describes a section
    /// the model cannot represent (T-slot/sigma, open/multi-cavity, or a degenerate scan).
    /// Fabricating tube dimensions from such a scan would be a false verification, so the
    /// caller returns an explicit measurement failure with this precise reason instead.
    /// </summary>
    private static string? UnsupportedProfileReason(SectionScan scanMid, SectionScan scanCheck, SectionObservation section)
    {
        // Degenerate measurement: any non-finite or non-positive dimension/wall.
        if (!double.IsFinite(section.D1Mm) || !double.IsFinite(section.D2Mm) ||
            !double.IsFinite(section.Wall1Mm) || !double.IsFinite(section.Wall2Mm) ||
            section.D1Mm <= 0 || section.D2Mm <= 0 || section.Wall1Mm <= 0 || section.Wall2Mm <= 0)
        {
            return "section recovery degenerate (non-finite or non-positive dimension/wall): " +
                   $"D1={section.D1Mm:R} D2={section.D2Mm:R} wall={section.Wall1Mm:R}/{section.Wall2Mm:R}; " +
                   TransitionEvidence("mid", scanMid) + "; " + TransitionEvidence("check", scanCheck) +
                   " — axis/section recovery insufficient; not a geometry verdict";
        }

        // Single-interval model check: every ray must cross exactly two boundaries (void
        // centre, one wall interval), with no ray-limit sentinels. Calibrated on the
        // approved fixtures (all closed tubes/pipes measure 360/360; sigma measures far
        // fewer — see the fixture report).
        int consistent = 0, total = scanMid.TransitionCounts.Length;
        for (int i = 0; i < total; i++)
        {
            bool ok = scanMid.TransitionCounts[i] == 2
                      && scanMid.OuterWidths[i] < 59.0 && scanMid.InnerWidths[i] > 0.0 && scanMid.InnerWidths[i] < 59.0;
            if (ok) consistent++;
        }

        if (total > 0 && consistent < total)
        {
            return $"section is not a closed single-interval tube/pipe: " +
                   $"{consistent}/{total} rays fit the support-width model " +
                   $"({TransitionEvidence("mid", scanMid)}); multi-material-interval, open or " +
                   "slot/cavity sections (e.g. sigma/T-slot profiles) are not supported — " +
                   "review required, no verified profile is issued";
        }

        return null;
    }

    private static GpPoint Shift(GpPoint p, (double X, double Y, double Z) d)
        => new(p.X + d.X, p.Y + d.Y, p.Z + d.Z);

    private static string AngleText(EndObservation end) =>
        end.NormalAngleDeg is { } a ? $"({a:F3}°)" :
        end.Regions.Length > 0 ? $"({string.Join("+", end.Regions.Select(r => r.NormalAngleDeg.ToString("F3")))}°)" : string.Empty;

    private static string FormatCleanSpan(double? cleanSpanMm) =>
        cleanSpanMm is { } value ? FormattableString.Invariant($"{value:F3}mm") : "unmeasured";

    /// <summary>
    /// One line of end-profile evidence: kind, profile kind, the sample statistics and the cut
    /// plane. A square/constant end has no samples (its profile IS the datum plane), and an
    /// UNMEASURED one never gets a number invented for it.
    /// </summary>
    private static string EndProfileEvidence(EndObservation end)
    {
        string plane = $"n=({end.PlaneNormalX:F6},{end.PlaneNormalY:F6},{end.PlaneNormalZ:F6}) d={end.PlaneOffsetMm:F4}";
        if (end.ProfileKind == "PLANAR" && !end.ProfileMm.IsDefaultOrEmpty)
            return $"PLANAR samples={end.ProfileMm.Length} min={end.ProfileMm.Min():F4} max={end.ProfileMm.Max():F4} {plane}";
        return $"{end.ProfileKind} {plane}";
    }

    private static GpPoint StationPoint((double X, double Y, double Z) axis, GpPoint com, double tCom, double t)
        => new(com.X + axis.X * (t - tCom), com.Y + axis.Y * (t - tCom), com.Z + axis.Z * (t - tCom));

    private static bool Prismatic(SectionScan a, SectionScan b, out double maxDeviation)
    {
        maxDeviation = 0;
        for (int i = 0; i < a.OuterWidths.Length; i++)
        {
            maxDeviation = Math.Max(maxDeviation, Math.Abs(a.OuterWidths[i] - b.OuterWidths[i]));
            maxDeviation = Math.Max(maxDeviation, Math.Abs(a.InnerWidths[i] - b.InnerWidths[i]));
        }

        return maxDeviation <= ContourEquivalence.CoincidenceToleranceMm;
    }
}
