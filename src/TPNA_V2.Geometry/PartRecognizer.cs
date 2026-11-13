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

                Phase2ADiag.Mark("observe-return");
                return new PartObservation(path, format, RecognitionStatus.Observed, null,
                    section, endA, endB, prismatic, null, span, evidence.ToImmutable());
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
    /// Parametric measurement path (A6): the section comes from face topology, the length
    /// from edge-sampled stations, the ends from the existing end classifier. Deliberately
    /// short: no axis vote, no station scans, no COM, no ray scan, and NOT the ray-profile
    /// gate (<see cref="UnsupportedProfileReason"/>) — that gate reads ray transitions this
    /// path never produces; the parametric reader's own family/wall/prismatic rejections are
    /// its gate instead.
    /// </summary>
    private static PartObservation ObserveParametric(
        string path,
        string format,
        Shape shape,
        ParametricSection parametric,
        ImmutableArray<string>.Builder evidence,
        System.Diagnostics.Stopwatch phase)
    {
        var axis = parametric.Axis;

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
        evidence.Add($"sectionSource=parametric faces={parametric.BodyFaceCount} " +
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
        evidence.Add($"ends: A={endA.Kind}{AngleText(endA)} B={endB.Kind}{AngleText(endB)}");
        evidence.Add($"endProfiles: A={EndProfileEvidence(endA)} B={EndProfileEvidence(endB)}");
        evidence.Add($"lengthMm={span:F3} axialExtentEvidence (vertexOnly={vMax - vMin:F3}, " +
                     $"edgeSampled={span:F3}; part length is evidence only — not a domain concept yet)");

        var section = new SectionObservation(
            SectionFamily(parametric.Family),
            parametric.D1Mm,
            parametric.D2Mm,
            parametric.Wall1Mm,
            parametric.Wall2Mm,
            ProfileAngleDeg: 0,
            parametric.OuterWidthsMm,
            parametric.InnerWidthsMm,
            StationMm: tMin + 0.5 * span);

        GC.KeepAlive(shape);

        // Prismatic by construction: the reader rejected any part whose body faces do not
        // cover ≥95 % of the axial extent, so the section is measured clear of the cut ends.
        return new PartObservation(path, format, RecognitionStatus.Observed, null,
            section, endA, endB, true, null, span, evidence.ToImmutable());
    }

    /// <summary>Parametric family name → the observation family vocabulary the domain mapper reads.</summary>
    private static string SectionFamily(string parametricFamily) => parametricFamily switch
    {
        "RoundPipe" => "ROUND",
        "Square" => "SQUARE",
        _ => "RECT",
    };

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
