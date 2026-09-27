// ══════════════════════════════════════════════════════════════════════════════
// TPNA_V2 Phase-0 CAD spike — DISPOSABLE experimental code.
// Not part of the product implementation; do not reference from product code.
// ══════════════════════════════════════════════════════════════════════════════
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Occt;

namespace Phase0.CadSpike
{
    internal static partial class Spike
    {
        private const double Gap = 3.0;               // requested inter-part gap [mm]
        private const double PosTol = 1e-6;           // round-trip position tolerance [mm]
        private const double DistTol = 1e-6;          // distance check tolerance [mm]

        private static string _fixtureDir = "";
        private static string _artifactDir = "";
        private static readonly List<(string Name, bool Pass, string Detail)> Results = new();

        internal static int Run()
        {
            _fixtureDir = FindDir("fixtures");
            _artifactDir = FindDir("artifacts");
            Directory.CreateDirectory(_artifactDir);
            Console.WriteLine($"fixtures : {_fixtureDir}");
            Console.WriteLine($"artifacts: {_artifactDir}");
            Console.WriteLine();

            // ── [S1] import single-part STEP and IGES ─────────────────────────
            string stepPath = Path.Combine(_fixtureDir, "Rectangular tube 60 X 40 X 3.2 - L = 250.step");
            string igesPath = Path.Combine(_fixtureDir, "Rectangular tube 60 X 40 X 3.2 - L = 250.igs");
            string stepMiter = Path.Combine(_fixtureDir, "Rectangular tube 60 X 40 X 3.2 - L = 250 - Miter Cut.step");
            string igesMiter = Path.Combine(_fixtureDir, "Rectangular tube 60 X 40 X 3.2 - L = 250 - Miter Cut.igs");

            var stepImport = ImportReport("[S1] STEP straight tube", stepPath);
            var igesImport = ImportReport("[S2] IGES straight tube", igesPath);
            ImportReport("[S2b] STEP miter-cut tube (secondary)", stepMiter);
            ImportReport("[S2c] IGES miter-cut tube (secondary)", igesMiter);

            // nominal cross-check vs filename: 60 x 40 x L250
            Check("S1.step bbox dims match nominal 60/40/250 (any axis order)",
                DimsMatchNominal(stepImport.Bbox, 60, 40, 250),
                $"measured {Fmt(stepImport.Bbox)}");
            Check("S1.step is a single solid, valid",
                stepImport.NbSolids == 1 && stepImport.IsValid,
                $"solids={stepImport.NbSolids}, valid={stepImport.IsValid}");
            Check("S2.iges readable and produces geometry",
                igesImport.Status == IFSelect_ReturnStatus.IFSelect_RetDone && igesImport.NbFaces > 0,
                $"status={igesImport.Status}, solids={igesImport.NbSolids}, shells={igesImport.NbShells}, faces={igesImport.NbFaces}");

            // ── [S3] negative fixtures: parse failure vs unsupported shape ────
            NegativeFixtureChecks();

            // ── [S4] two instances along +X, ONE STEP + ONE IGES export ──────
            if (stepImport.Shape is null || stepImport.NbSolids < 1)
            {
                Check("S4 skipped: STEP fixture produced no solid", false, "cannot continue pipeline");
                goto summary;
            }
            var solid = FirstSolid(stepImport.Shape);
            var bb = BBox(solid);
            double xExt = bb.XMax - bb.XMin;
            double d = xExt + Gap;                    // instance B offset along +X

            var tB = new gp_Trsf();
            tB.SetTranslation(new gp_Vec(d, 0, 0));
            var solidB = new BRepBuilderAPI_Transform(solid, tB, true).Shape;

            var builder = new BRep_Builder();
            builder.MakeCompound(out TopoDS_Compound comp);
            builder.Add(comp, solid);
            builder.Add(comp, solidB);
            Console.WriteLine($"[S4] compound: 2 x solid, xExtent={xExt:F6} mm, B offset d={d:F6} mm (gap {Gap} mm)");

            string outStep = Path.Combine(_artifactDir, "two_instances.step");
            string outIges = Path.Combine(_artifactDir, "two_instances.iges");

            var sw = new STEPControl_Writer();
            var stTransfer = sw.Transfer(comp, STEPControl_StepModelType.STEPControl_AsIs);
            var stWrite = sw.Write(outStep);
            Check("S4 STEP export written", stTransfer == IFSelect_ReturnStatus.IFSelect_RetDone
                && stWrite == IFSelect_ReturnStatus.IFSelect_RetDone && File.Exists(outStep),
                $"transfer={stTransfer}, write={stWrite}");

            var iw = new IGESControl_Writer("MM", 0);
            bool added = iw.AddShape(comp);
            iw.ComputeModel();
            bool igesWritten = iw.Write(outIges);
            Check("S4 IGES export written", added && igesWritten && File.Exists(outIges),
                $"addShape={added}, write={igesWritten}");

            // file-level format evidence
            DescribeStepFile("[S4]", outStep);
            DescribeIgesFile("[S4]", outIges);

            // ── [S5] reopen exports, verify both instances + positions ───────
            Console.WriteLine("\n── [S5] reimport verification ──");
            var stepBack = ImportReport("[S5] STEP export reimport", outStep);
            var igesBack = ImportReport("[S5] IGES export reimport", outIges);

            double xmin0 = bb.XMin;
            (double, double, double, double, double, double) expA = (xmin0, bb.YMin, bb.ZMin, xmin0 + xExt, bb.YMax, bb.ZMax);
            (double, double, double, double, double, double) expB = (xmin0 + d, bb.YMin, bb.ZMin, xmin0 + d + xExt, bb.YMax, bb.ZMax);

            var backSolids = AllSolids(stepBack.Shape);
            Check("S5 STEP reimport contains exactly 2 solids (no stock solid)",
                stepBack.NbSolids == 2, $"solid count = {stepBack.NbSolids}");
            if (backSolids.Count == 2)
            {
                var boxes = backSolids.Select(BBox).OrderBy(b => b.XMin).ToArray();
                double devA = MaxDev(boxes[0], expA);
                double devB = MaxDev(boxes[1], expB);
                Check("S5 STEP instance A bbox within 1e-6 mm of expected", devA <= PosTol, $"max deviation = {devA:E3} mm");
                Check("S5 STEP instance B bbox within 1e-6 mm of expected", devB <= PosTol, $"max deviation = {devB:E3} mm");
                Console.WriteLine($"      expected A x:[{expA.Item1:F6},{expA.Item4:F6}]  measured x:[{boxes[0].XMin:F6},{boxes[0].XMax:F6}]");
                Console.WriteLine($"      expected B x:[{expB.Item1:F6},{expB.Item4:F6}]  measured x:[{boxes[1].XMin:F6},{boxes[1].XMax:F6}]");
            }

            // IGES: may come back as free faces instead of solids — verify both instances by
            // comparing the full vertex multiset against the expected one (A + A shifted by d).
            Console.WriteLine($"[S5] IGES topology after reimport: solids={igesBack.NbSolids}, shells={igesBack.NbShells}, faces={igesBack.NbFaces}");
            var measuredPts = VertexPoints(igesBack.Shape);
            var expectedPts = VertexPoints(solid).Concat(VertexPoints(solid).Select(p => (p.X + d, p.Y, p.Z))).ToList();
            double maxDev = ComparePointSets(expectedPts, measuredPts, out bool sameCount);
            Check("S5 IGES reimport preserves BOTH instances (full vertex multiset)",
                sameCount && maxDev <= PosTol,
                $"expected {expectedPts.Count} vertices, measured {measuredPts.Count}, max deviation {maxDev:E3} mm");
            if (!sameCount)
                Console.WriteLine("      (vertex counts differ — solid topology may have degraded; see note below)");
            if (igesBack.NbSolids == 0)
                Console.WriteLine("      FINDING (format limitation): IGES round-trip produced 0 TopAbs_SOLID and 0 shells — " +
                    "geometry is preserved as free faces (entity types 144 trimmed surfaces), solid topology is LOST.");

            // ── [S6] solid distance + interference on transformed solids ─────
            Console.WriteLine("\n── [S6] solid distance / interference (binding capability) ──");
            if (backSolids.Count == 2)
            {
                var a = backSolids.OrderBy(b => BBox(b).XMin).First();
                var b = backSolids.OrderBy(b => BBox(b).XMin).Last();

                double dist = SolidDistance(a, b);
                Check("S6 min solid-solid distance of separated pair == 3.000 mm",
                    Math.Abs(dist - Gap) <= DistTol, $"measured {dist:F9} mm (bbox gap would be {Gap:F3})");

                // touching: offset exactly xExt -> distance 0, no interference
                var tT = new gp_Trsf();
                tT.SetTranslation(new gp_Vec(xExt, 0, 0));
                var solidT = new BRepBuilderAPI_Transform(solid, tT, true).Shape;
                double distTouch = SolidDistance(solid, solidT);
                double volTouch = CommonVolume(solid, solidT);
                Check("S6 touching pair: distance == 0 and no interpenetration",
                    Math.Abs(distTouch) <= DistTol && volTouch <= 1e-6,
                    $"distance = {distTouch:F9} mm, common volume = {volTouch:E3} mm^3");

                // overlapping: interference detected by boolean common volume
                var tO = new gp_Trsf();
                tO.SetTranslation(new gp_Vec(xExt * 0.5, 0, 0));
                var solidO = new BRepBuilderAPI_Transform(solid, tO, true).Shape;
                double distOver = SolidDistance(solid, solidO);
                double volOver = CommonVolume(solid, solidO);
                double volSolid = solid.Volume;
                double expectedOverlap = volSolid * 0.5;   // prism: half-length overlap
                Check("S6 overlapping pair: interference proven by boolean common volume",
                    Math.Abs(distOver) <= DistTol && volOver > 0,
                    $"distance = {distOver:F9} mm, common volume = {volOver:F3} mm^3 (expected ~{expectedOverlap:F3}, solid volume {volSolid:F3})");

                // bbox-gap vs true solid distance on facing angled cut faces
                MiterGapDemo(stepMiter, xExt);
            }

            // ── [S7] summary ────────────────────────────────────────────────
            summary:
            Console.WriteLine("\n════════ SPIKE CHECK SUMMARY ════════");
            foreach (var (name, pass, detail) in Results)
                Console.WriteLine($"  [{(pass ? "PASS" : "FAIL")}] {name}\n          {detail}");
            int failed = Results.Count(r => !r.Pass);
            Console.WriteLine($"\n{Results.Count - failed}/{Results.Count} checks passed.");
            return failed == 0 ? 0 : 3;
        }

        // ───────────────────────── helpers ─────────────────────────

        private static void Check(string name, bool pass, string detail)
        {
            Results.Add((name, pass, detail));
            Console.WriteLine($"  [{(pass ? "PASS" : "FAIL")}] {name} — {detail}");
        }

        private sealed record ImportInfo(
            IFSelect_ReturnStatus Status, TopoDS_Shape Shape,
            int NbSolids, int NbShells, int NbFaces, int NbEdges, int NbVertices,
            bool IsValid, (double XMin, double YMin, double ZMin, double XMax, double YMax, double ZMax) Bbox);

        private static ImportInfo ImportReport(string tag, string path)
        {
            Console.WriteLine($"\n── {tag} ──");
            Console.WriteLine($"file: {Path.GetFileName(path)} ({new FileInfo(path).Length} bytes)");
            DescribeFileUnits(path);

            if (!File.Exists(path))
                throw new FileNotFoundException(path);

            var reader = path.EndsWith(".igs", StringComparison.OrdinalIgnoreCase)
                         || path.EndsWith(".iges", StringComparison.OrdinalIgnoreCase)
                ? (XSControl_Reader)new IGESControl_Reader()
                : new STEPControl_Reader();

            var status = reader.ReadFile(path);
            Console.WriteLine($"ReadFile status : {status}");
            int roots = 0;
            TopoDS_Shape shape = null!;
            bool ok = status == IFSelect_ReturnStatus.IFSelect_RetDone;
            if (ok)
            {
                roots = reader.TransferRoots();
                // NOTE: OneShape() throws NullReferenceException in the wrapper when no roots
                // were transferred (e.g. the IGES reader 'successfully' loading garbage).
                if (roots > 0) shape = reader.OneShape();
                Console.WriteLine($"roots transferred: {roots}, shape null: {(shape is null || shape.IsNull)}");
            }

            int nSolid = 0, nShell = 0, nFace = 0, nEdge = 0, nVert = 0;
            bool valid = false;
            (double, double, double, double, double, double) bbox = default;
            if (ok && shape != null && !shape.IsNull)
            {
                nSolid = Count(shape, TopAbs_ShapeEnum.TopAbs_SOLID);
                nShell = Count(shape, TopAbs_ShapeEnum.TopAbs_SHELL);
                nFace = Count(shape, TopAbs_ShapeEnum.TopAbs_FACE);
                nEdge = Count(shape, TopAbs_ShapeEnum.TopAbs_EDGE);
                nVert = Count(shape, TopAbs_ShapeEnum.TopAbs_VERTEX);
                valid = new BRepCheck_Analyzer(shape).IsValid();
                bbox = BBox(shape);
                Console.WriteLine($"topology: solids={nSolid}, shells={nShell}, faces={nFace}, edges={nEdge}, vertices={nVert}");
                Console.WriteLine($"BRepCheck valid: {valid}");
                Console.WriteLine($"bbox [mm]: X[{bbox.Item1:F4},{bbox.Item4:F4}] Y[{bbox.Item2:F4},{bbox.Item5:F4}] Z[{bbox.Item3:F4},{bbox.Item6:F4}]  " +
                                  $"dims {bbox.Item4 - bbox.Item1:F4} x {bbox.Item5 - bbox.Item2:F4} x {bbox.Item6 - bbox.Item3:F4}");
            }
            else
            {
                Console.WriteLine(">>> PARSE/TRANSFER FAILURE — no shape produced (this is NOT an invalid-shape case)");
            }
            return new ImportInfo(status, shape, nSolid, nShell, nFace, nEdge, nVert, valid, bbox);
        }

        private static void NegativeFixtureChecks()
        {
            Console.WriteLine("\n── [S3] negative fixtures (synthetic, labeled) ──");

            string garbageStep = Path.Combine(_artifactDir, "synthetic_garbage.step");
            File.WriteAllText(garbageStep, "this is deliberately not a valid STEP part-21 file\n");
            var r1 = new STEPControl_Reader();
            var s1 = r1.ReadFile(garbageStep);
            Check("S3 corrupt STEP file -> parse failure (not 'invalid shape')",
                s1 != IFSelect_ReturnStatus.IFSelect_RetDone, $"ReadFile status = {s1}");

            string garbageIges = Path.Combine(_artifactDir, "synthetic_garbage.igs");
            File.WriteAllText(garbageIges, "this is deliberately not a valid IGES file\n");
            var r2 = new IGESControl_Reader();
            var s2 = r2.ReadFile(garbageIges);
            int roots2 = 0;
            bool shape2Null = true;
            if (s2 == IFSelect_ReturnStatus.IFSelect_RetDone)
            {
                roots2 = r2.TransferRoots();
                if (roots2 > 0) shape2Null = r2.OneShape().IsNull;   // OneShape() NREs on empty models
            }
            // FINDING: the OCCT IGES reader does NOT report a parse failure for garbage text —
            // it returns RetDone with 0 loaded entities. Consumers must detect empty results.
            Check("S3 corrupt IGES file -> produces NO geometry (status alone is insufficient!)",
                s2 != IFSelect_ReturnStatus.IFSelect_RetDone || roots2 == 0 || shape2Null,
                $"ReadFile status = {s2} (misleadingly Done), roots transferred = {roots2}, shape null = {shape2Null}");

            // wire-only: parses fine but contains no solid -> unsupported shape, not a parse failure
            try
            {
                var e = new BRepBuilderAPI_MakeEdge(new gp_Pnt(0, 0, 0), new gp_Pnt(100, 0, 0));
                var w = new BRepBuilderAPI_MakeWire(e.Edge);
                string wireStep = Path.Combine(_artifactDir, "synthetic_wire_only.step");
                var wri = new STEPControl_Writer();
                var t = wri.Transfer(w.Wire, STEPControl_StepModelType.STEPControl_AsIs);
                var wr = wri.Write(wireStep);
                var r3 = new STEPControl_Reader();
                var s3 = r3.ReadFile(wireStep);
                int solids = 0, edges = 0;
                TopoDS_Shape shape3 = null!;
                if (s3 == IFSelect_ReturnStatus.IFSelect_RetDone)
                {
                    r3.TransferRoots();
                    shape3 = r3.OneShape();
                    solids = Count(shape3, TopAbs_ShapeEnum.TopAbs_SOLID);
                    edges = Count(shape3, TopAbs_ShapeEnum.TopAbs_EDGE);
                }
                Check("S3 wire-only STEP: parse OK but zero solids (unsupported shape, not parse failure)",
                    t == IFSelect_ReturnStatus.IFSelect_RetDone && wr == IFSelect_ReturnStatus.IFSelect_RetDone
                    && s3 == IFSelect_ReturnStatus.IFSelect_RetDone && solids == 0 && edges >= 1,
                    $"write transfer={t}, write={wr}, read={s3}, solids={solids}, edges={edges}");
            }
            catch (Exception ex)
            {
                Check("S3 wire-only STEP: parse OK but zero solids (unsupported shape, not parse failure)", false, "exception: " + ex.Message);
            }
        }

        /// <summary>
        /// Angled-cut demo: find a placement of two miter-cut tubes whose CUT FACES face each
        /// other, bisect it to a true 3 mm solid-to-solid gap, and compare with the gap that
        /// bounding-box-based placement would require. Bbox spacing is either wasteful or
        /// falsely rejects valid placements for angled cuts.
        /// </summary>
        private static void MiterGapDemo(string miterPath, double _)
        {
            Console.WriteLine("\n── [S6b] angled-cut pair: true solid distance vs bbox gap ──");
            var imp = ImportReport("[S6b] miter tube", miterPath);
            if (imp.NbSolids < 1 || imp.Shape is null) { Console.WriteLine("      skipped (no solid)"); return; }

            var miter = FirstSolid(imp.Shape);
            var bb = BBox(miter);
            double xExt = bb.XMax - bb.XMin;
            double cx = (bb.XMin + bb.XMax) / 2, cy = (bb.YMin + bb.YMax) / 2, cz = (bb.ZMin + bb.ZMax) / 2;

            // candidate second-instance configurations: end-for-end flips about Y and Z axes
            // (one of them puts the angled cut faces toward the gap), each placed on +X or -X.
            var flipY = new gp_Trsf();
            flipY.SetRotation(new gp_Ax1(new gp_Pnt(cx, cy, cz), new gp_Dir(0, 1, 0)), Math.PI);
            var flipZ = new gp_Trsf();
            flipZ.SetRotation(new gp_Ax1(new gp_Pnt(cx, cy, cz), new gp_Dir(0, 0, 1)), Math.PI);
            var variants = new List<(string Name, TopoDS_Shape Rotated)>
            {
                ("same-dir", miter),
                ("flip-about-Y", new BRepBuilderAPI_Transform(miter, flipY, true).Shape),
                ("flip-about-Z", new BRepBuilderAPI_Transform(miter, flipZ, true).Shape),
            };

            // ── geometry diagnostics: where is the angled cut? ──
            var xs = VertexPoints(miter).Select(p => Math.Round(p.X, 6)).Distinct().OrderBy(x => x).ToList();
            Console.WriteLine("      miter part distinct vertex X planes: " + string.Join(", ", xs.Select(x => x.ToString("F3"))));
            foreach (var (fname, fb) in FacesWithBoxes(miter))
                Console.WriteLine($"        face bbox {fname}");

            // ── scan placements including bbox-overlapping ones (facing cuts interlock there) ──
            Console.WriteLine("      placement scan (t = |offset| along X, bbox gap = t - xExtent):");
            string bestName = "";
            TopoDS_Shape bestRot = null!;
            double bestSign = 1, bestT = 0, bestBboxGap = double.MaxValue;
            bool found = false;
            foreach (var (name, rot) in variants)
            {
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    Func<double, double> f = tt => SolidDistance(miter, Translate(rot, sign * tt));
                    // scan for a region where solids are apart although bboxes overlap
                    foreach (double tt in new[] { xExt - 20, xExt - 10, xExt - 5, xExt, xExt + Gap, xExt + 10 })
                    {
                        double dist = f(tt);
                        double bgap = tt - xExt;
                        if (dist > 1e-9 || bgap < -1e-9)
                            Console.WriteLine($"        {name,-14} {(sign > 0 ? "+X" : "-X")}  t={tt,8:F3}: true dist = {dist,8:F4} mm, bbox gap = {bgap,8:F4}");
                    }
                    // bisect to true 3 mm distance wherever dist(t) crosses 3
                    double lo = xExt - 40, hi = xExt + 40;
                    if (f(lo) < Gap && f(hi) > Gap)
                    {
                        for (int i = 0; i < 60 && hi - lo > 1e-12; i++)
                        {
                            double mid = (lo + hi) / 2;
                            if (f(mid) < Gap) lo = mid; else hi = mid;
                        }
                        double tSol = (lo + hi) / 2;
                        double bgapSol = tSol - xExt;
                        double distSol = f(tSol);
                        Console.WriteLine($"        {name,-14} {(sign > 0 ? "+X" : "-X")}  bisect: true dist = {distSol:F6} mm at t = {tSol:F6} (bbox gap {bgapSol:F6})");
                        if (bgapSol < bestBboxGap) { bestBboxGap = bgapSol; bestName = name + (sign > 0 ? " +X" : " -X"); bestRot = rot; bestSign = sign; bestT = tSol; found = true; }
                    }
                }
            }

            if (!found)
            {
                Check("S6b facing angled-cut placement found at true 3 mm distance", false,
                    "no configuration achieved 3 mm true distance with bbox overlap — needs manual inspection");
                return;
            }

            double distFinal = SolidDistance(miter, Translate(bestRot, bestSign * bestT));
            double distAtBboxGap = SolidDistance(miter, Translate(bestRot, bestSign * (xExt + Gap)));
            Console.WriteLine($"      chosen configuration: {bestName} at t = {bestT:F6} mm");
            Console.WriteLine($"      TRUE solid-to-solid distance = {distFinal:F6} mm   vs   bbox gap = {bestBboxGap:F6} mm");
            Console.WriteLine($"      naive bbox-gap-{Gap} placement would give TRUE distance = {distAtBboxGap:F6} mm");
            Check("S6b true 3.000 mm solid distance achieved on angled-cut pair",
                Math.Abs(distFinal - Gap) <= 1e-6, $"measured {distFinal:F9} mm");

            // FINDING: this fixture's cut end is half-flat / half-slanted (see face bboxes above),
            // so under rotation-only transforms two instances can never form facing parallel cut
            // faces — for THIS part every arrangement gives true distance == x-extreme gap. The
            // bbox-vs-solid divergence for complementary angled cuts (acceptance scenario 1) needs
            // left-cut/right-cut part pairs and is deferred to Phase 2.
            Console.WriteLine("      FINDING: for two instances of this fixture under rotation-only rigid");
            Console.WriteLine("      transforms, true distance equals the x-extreme (bbox) gap in every");
            Console.WriteLine("      arrangement; facing parallel cut faces require complementary cut parts.");
            Console.WriteLine("      bbox-vs-solid divergence demo deferred to Phase 2 (geometry truth).");

            // The divergence that DOES show up with this fixture: bounding-box overlap and even a
            // zero distance cannot separate 'touching' from 'interpenetrating' — a boolean
            // interference check is required on top of BRepExtrema distance.
            var plain = variants[0].Rotated;   // same-direction instance
            double volTouch = CommonVolume(miter, Translate(plain, xExt));        // bboxes touch
            double volDeep = CommonVolume(miter, Translate(plain, xExt - 20.0));  // bboxes overlap 20 mm
            Console.WriteLine($"      boolean common volume @ bbox gap 0.0 mm  = {volTouch:E3} mm^3");
            Console.WriteLine($"      boolean common volume @ bbox gap -20 mm  = {volDeep:E3} mm^3");
            Check("S6b touching vs interpenetrating distinguished ONLY by boolean common volume",
                volTouch <= 1e-6 && volDeep > 1e-6,
                $"bbox gap 0 -> common volume {volTouch:E3} mm^3 (touching), " +
                $"bbox gap -20 -> common volume {volDeep:E3} mm^3 (interfering); " +
                "bbox overlap and distance-0 alone cannot tell these apart");
        }

        private static List<(string Label, (double, double, double, double, double, double) Box)> FacesWithBoxes(TopoDS_Shape s)
        {
            var list = new List<(string, (double, double, double, double, double, double))>();
            var ex = new TopExp_Explorer(s, TopAbs_ShapeEnum.TopAbs_FACE);
            int i = 0;
            while (ex.More)
            {
                var b = BBox(ex.Current);
                list.Add(($"#{++i} X[{b.XMin:F2},{b.XMax:F2}] Y[{b.YMin:F2},{b.YMax:F2}] Z[{b.ZMin:F2},{b.ZMax:F2}]", b));
                ex.Next();
            }
            return list;
        }

        private static TopoDS_Shape Translate(TopoDS_Shape s, double dx)
        {
            var t = new gp_Trsf();
            t.SetTranslation(new gp_Vec(dx, 0, 0));
            return new BRepBuilderAPI_Transform(s, t, true).Shape;
        }

        private static double SolidDistance(TopoDS_Shape a, TopoDS_Shape b)
        {
            var dss = new BRepExtrema_DistShapeShape(a, b);
            if (!dss.IsDone) dss.Perform();
            if (!dss.IsDone) throw new InvalidOperationException("BRepExtrema_DistShapeShape not done");
            return dss.Value;
        }

        private static double CommonVolume(TopoDS_Shape a, TopoDS_Shape b)
        {
            var common = new BRepAlgoAPI_Common(a, b);
            common.Build();
            if (!common.IsDone) throw new InvalidOperationException("BRepAlgoAPI_Common not done");
            var res = common.Shape;
            if (res.IsNull) return 0.0;
            var props = new GProp_GProps();
            BRepGProp.VolumeProperties(res, out props);
            return props.Mass;
        }

        private static int Count(TopoDS_Shape s, TopAbs_ShapeEnum kind)
        {
            int n = 0;
            var ex = new TopExp_Explorer(s, kind);
            while (ex.More) { n++; ex.Next(); }
            return n;
        }

        private static TopoDS_Shape FirstSolid(TopoDS_Shape s)
        {
            var ex = new TopExp_Explorer(s, TopAbs_ShapeEnum.TopAbs_SOLID);
            if (!ex.More) throw new InvalidOperationException("no solid in shape");
            return ex.Current;
        }

        private static List<TopoDS_Shape> AllSolids(TopoDS_Shape s)
        {
            var list = new List<TopoDS_Shape>();
            var ex = new TopExp_Explorer(s, TopAbs_ShapeEnum.TopAbs_SOLID);
            while (ex.More) { list.Add(ex.Current); ex.Next(); }
            return list;
        }

        private static (double XMin, double YMin, double ZMin, double XMax, double YMax, double ZMax) BBox(TopoDS_Shape s)
        {
            var box = new Bnd_Box();
            BRepBndLib.Add(s, box);
            box.Get(out double x0, out double y0, out double z0, out double x1, out double y1, out double z1);
            return (x0, y0, z0, x1, y1, z1);
        }

        private static double MaxDev((double XMin, double YMin, double ZMin, double XMax, double YMax, double ZMax) m,
            (double, double, double, double, double, double) e)
        {
            double d = 0;
            var mv = new[] { m.XMin, m.YMin, m.ZMin, m.XMax, m.YMax, m.ZMax };
            var ev = new[] { e.Item1, e.Item2, e.Item3, e.Item4, e.Item5, e.Item6 };
            for (int i = 0; i < 6; i++) d = Math.Max(d, Math.Abs(mv[i] - ev[i]));
            return d;
        }

        private static bool DimsMatchNominal((double XMin, double YMin, double ZMin, double XMax, double YMax, double ZMax) b,
            double d1, double d2, double d3)
        {
            var dims = new[] { b.XMax - b.XMin, b.YMax - b.YMin, b.ZMax - b.ZMin }.OrderBy(x => x).ToArray();
            var nom = new[] { d1, d2, d3 }.OrderBy(x => x).ToArray();
            return dims.Zip(nom, (a, n) => Math.Abs(a - n) <= 0.05).All(x => x);   // 0.05 mm measurement tolerance
        }

        private static string Fmt((double XMin, double YMin, double ZMin, double XMax, double YMax, double ZMax) b)
            => $"{b.XMax - b.XMin:F4} x {b.YMax - b.YMin:F4} x {b.ZMax - b.ZMin:F4} mm";

        private static List<(double X, double Y, double Z)> VertexPoints(TopoDS_Shape s)
        {
            var pts = new List<(double, double, double)>();
            var ex = new TopExp_Explorer(s, TopAbs_ShapeEnum.TopAbs_VERTEX);
            while (ex.More)
            {
                var p = BRep_Tool.Pnt((TopoDS_Vertex)ex.Current);
                pts.Add((p.X, p.Y, p.Z));
                ex.Next();
            }
            return pts;
        }

        /// <summary>Sorts both point sets and returns the max per-component deviation.</summary>
        private static double ComparePointSets(
            List<(double X, double Y, double Z)> expected,
            List<(double X, double Y, double Z)> measured, out bool sameCount)
        {
            sameCount = expected.Count == measured.Count;
            var e = expected.OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z).ToList();
            var m = measured.OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z).ToList();
            int n = Math.Min(e.Count, m.Count);
            double dev = 0;
            for (int i = 0; i < n; i++)
                dev = Math.Max(dev, Math.Max(Math.Abs(e[i].X - m[i].X),
                              Math.Max(Math.Abs(e[i].Y - m[i].Y), Math.Abs(e[i].Z - m[i].Z))));
            return sameCount ? dev : double.MaxValue;
        }

        // ───────────────────── file-level metadata ─────────────────────

        private static void DescribeFileUnits(string path)
        {
            string text = File.ReadAllText(path);
            if (path.EndsWith(".step", StringComparison.OrdinalIgnoreCase))
            {
                var schema = Regex.Match(text, @"FILE_SCHEMA\s*\(\s*\(\s*'([^']+)'");
                Console.WriteLine("file schema   : " + (schema.Success ? schema.Groups[1].Value : "(not found)"));
                foreach (Match m in Regex.Matches(text, @"(SI_UNIT|CONVERSION_BASED_UNIT)\s*\(([^)]*)\)"))
                    Console.WriteLine("file units    : " + m.Groups[1].Value + "(" + m.Groups[2].Value.Trim() + ")");
            }
            else
            {
                (string flag, string name) = ParseIgesGlobalUnits(text);
                Console.WriteLine($"file units    : IGES global param 14 (flag) = {flag}, param 15 (name) = {name}");
            }
        }

        private static void DescribeStepFile(string tag, string path)
        {
            string text = File.ReadAllText(path);
            var schema = Regex.Match(text, @"FILE_SCHEMA\s*\(\s*\(\s*'([^']+)'");
            int msb = Regex.Matches(text, @"MANIFOLD_SOLID_BREP").Count;
            int absr = Regex.Matches(text, @"ADVANCED_BREP_SHAPE_REPRESENTATION").Count;
            Console.WriteLine($"{tag} exported STEP: schema={schema.Groups[1].Value}, MANIFOLD_SOLID_BREP entities={msb}, ADVANCED_BREP_SHAPE_REPRESENTATION={absr}");
        }

        private static void DescribeIgesFile(string tag, string path)
        {
            string text = File.ReadAllText(path);
            var types = new Dictionary<int, int>();
            foreach (var line in text.Split('\n'))
            {
                var l = line.TrimEnd('\r');
                if (l.Length >= 73 && l[72] == 'D' && int.TryParse(l.Substring(72 + 1, 7).Trim(), out int seq) && seq % 2 == 1
                    && int.TryParse(l.Substring(0, 8).Trim(), out int etype))
                {
                    types.TryGetValue(etype, out int c);
                    types[etype] = c + 1;
                }
            }
            string hist = string.Join(", ", types.OrderBy(kv => kv.Key).Select(kv => $"type {kv.Key}: x{kv.Value}"));
            (string flag, string name) = ParseIgesGlobalUnits(text);
            Console.WriteLine($"{tag} exported IGES: units(flag={flag}, name={name}); directory entity histogram: {hist}");
            Console.WriteLine($"{tag}   (186=manifold solid B-rep, 514=shell, 510=face, 100/102/106/110/124=curves/misc)");
        }

        private static (string Flag, string Name) ParseIgesGlobalUnits(string text)
        {
            var sb = new StringBuilder();
            foreach (var line in text.Split('\n'))
            {
                var l = line.TrimEnd('\r');
                if (l.Length >= 73 && l[72] == 'G') sb.Append(l.Substring(0, 72));
            }
            var pars = SplitIgesParams(sb.ToString());
            return (pars.Count > 13 ? pars[13] : "?", pars.Count > 14 ? pars[14] : "?");
        }

        /// <summary>Hollerith-aware IGES parameter split ('3HMM' -> MM).</summary>
        private static List<string> SplitIgesParams(string s)
        {
            var result = new List<string>();
            int i = 0;
            while (i < s.Length)
            {
                int start = i;
                while (i < s.Length && char.IsDigit(s[i])) i++;
                if (i < s.Length && s[i] == 'H' && i > start)
                {
                    int n = int.Parse(s.Substring(start, i - start));
                    i++; // skip H
                    result.Add(s.Substring(i, Math.Min(n, s.Length - i)));
                    i += n;
                }
                else
                {
                    i = start;
                    int end = s.IndexOf(',', i);
                    if (end < 0) end = s.Length;
                    result.Add(s.Substring(i, end - i).Trim());
                    i = end;
                }
                // skip exactly one delimiter
                if (i < s.Length && (s[i] == ',' || s[i] == ';')) i++;
            }
            return result;
        }

        private static string FindDir(string name)
        {
            var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (dir != null)
            {
                string probe = Path.Combine(dir.FullName, name);
                if (Directory.Exists(probe)) return probe;
                string parent = dir.Parent != null ? Path.Combine(dir.Parent.FullName, name) : "";
                if (parent.Length > 0 && Directory.Exists(parent)) return parent;
                dir = dir.Parent;
            }
            return Path.Combine(Directory.GetCurrentDirectory(), name);
        }
    }
}
