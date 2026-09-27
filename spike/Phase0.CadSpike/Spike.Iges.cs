// ══════════════════════════════════════════════════════════════════════════════
// TPNA_V2 Phase-0 spike, part 2 — DISPOSABLE experimental code.
//   I1: IGES export mode (Face vs BRep) — does Occt.NET expose a BRep mode that
//       preserves solid topology through an IGES round-trip?
//   I2: conservative face-sewing -> closed shell -> solid recovery for the
//       owner's real IGES inputs that import as free faces. Originals untouched.
// ══════════════════════════════════════════════════════════════════════════════
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Occt;

namespace Phase0.CadSpike
{
    internal static partial class Spike
    {
        // ───────────────────────── I1: IGES BRep mode ─────────────────────────

        internal static int IgesBRepMode()
        {
            _fixtureDir = FindDir("fixtures");
            _artifactDir = FindDir("artifacts");
            Console.WriteLine("=== [I1] IGES export mode investigation: Face (0) vs BRep (1) ===\n");

            // I1a — API surface: how IGESControl_Writer is constructed in Occt.NET 7.9.0
            Console.WriteLine("[I1a] IGESControl_Writer constructors exposed by Occt.NET:");
            foreach (var c in typeof(IGESControl_Writer).GetConstructors())
                Console.WriteLine("      ctor(" + string.Join(", ", c.GetParameters()
                    .Select(p => p.ParameterType.Name + " " + p.Name)) + ")");
            var asm = typeof(gp_XYZ).Assembly;
            foreach (var n in new[] { "BRepToIGES", "BRepToIGESBRep", "IGESControl_Writer" })
            {
                var t = asm.GetTypes().FirstOrDefault(x => x.FullName == "Occt." + n);
                Console.WriteLine($"      {n}: " + (t != null ? "EXPOSED" : "MISSING"));
            }
            foreach (var p in new[] { "write.iges.unit", "write.iges.resource.name",
                                      "write.iges.surfacecurve.mode", "write.iges.brep.mode" })
                Console.WriteLine($"      Interface_Static IsPresent({p}) = {Interface_Static.IsPresent(p)}, " +
                                  $"CVal = '{(Interface_Static.IsPresent(p) ? Interface_Static.CVal(p) : "")}'");
            Console.WriteLine("      NOTE: the Phase-0 S4 export used `new IGESControl_Writer(\"MM\", 0)` " +
                              "(unit MM, modecr=0) and produced only surface entities (DE 144/108/120).\n");

            // I1b — same validated two-instance compound as S4
            var imp = ImportReport("[I1b] source STEP fixture",
                Path.Combine(_fixtureDir, "Rectangular tube 60 X 40 X 3.2 - L = 250.step"));
            if (imp.Shape is null || imp.NbSolids < 1)
            {
                Check("I1 source fixture produced a solid", false, "cannot continue");
                return 3;
            }
            var solid = FirstSolid(imp.Shape);
            var bb = BBox(solid);
            double xExt = bb.XMax - bb.XMin;
            double d = xExt + Gap;   // instance B translation along +X
            var comp = TwoInstanceCompound(solid, d);
            Console.WriteLine($"\n[I1b] compound = 2 x transformed solid; A = identity, B = translate(+X, {d:F3} mm)\n");

            // I1c — export both modes and round-trip each
            foreach (int mode in new[] { 0, 1 })
            {
                string path = Path.Combine(_artifactDir, $"two_instances_iges_mode{mode}.iges");
                var iw = new IGESControl_Writer("MM", mode);
                bool added = iw.AddShape(comp);
                iw.ComputeModel();
                bool okWrite = iw.Write(path);
                Console.WriteLine($"\n── [I1c] modecr={mode} -> {Path.GetFileName(path)}: addShape={added}, write={okWrite} ──");
                var hist = IgEsEntityCounts(path);
                Console.WriteLine("      DE entity histogram: " + string.Join(", ",
                    hist.OrderBy(kv => kv.Key).Select(kv => $"type {kv.Key}: x{kv.Value}")));
                Console.WriteLine("      (186=manifold solid B-rep, 514=shell, 510=face, 144=trimmed surface)");
                var units = ParseIgesGlobalUnits(File.ReadAllText(path));
                Console.WriteLine($"      units: flag={units.Flag}, name={units.Name}");

                var back = ImportReport($"[I1c modecr={mode}] reimport", path);
                if (back.Shape is null)
                {
                    Check($"I1 modecr={mode} reimport produced geometry", false, "no shape");
                    continue;
                }
                var meas = VertexPoints(back.Shape);
                var exp = VertexPoints(solid).Concat(VertexPoints(solid).Select(p => (p.X + d, p.Y, p.Z))).ToList();
                double dev = ComparePointSets(exp, meas, out bool sameCount);
                Check($"I1 modecr={mode} reimport preserves both instance transforms (vertex multiset)",
                    sameCount && dev <= PosTol,
                    $"expected {exp.Count} pts, measured {meas.Count}, max deviation {(sameCount ? dev.ToString("E3") : "n/a")} mm");

                var solids = AllSolids(back.Shape);
                if (solids.Count >= 2)
                {
                    var boxes = solids.Select(BBox).OrderBy(b => b.XMin).ToArray();
                    double devA = MaxDev(boxes[0], (bb.XMin, bb.YMin, bb.ZMin, bb.XMin + xExt, bb.YMax, bb.ZMax));
                    double devB = MaxDev(boxes[1], (bb.XMin + d, bb.YMin, bb.ZMin, bb.XMin + d + xExt, bb.YMax, bb.ZMax));
                    Console.WriteLine($"      per-solid bboxes: A x[{boxes[0].XMin:F6},{boxes[0].XMax:F6}], " +
                                      $"B x[{boxes[1].XMin:F6},{boxes[1].XMax:F6}]");
                    Check($"I1 modecr={mode} per-solid transforms within 1e-6 mm",
                        devA <= PosTol && devB <= PosTol, $"deviations {devA:E3} / {devB:E3} mm");
                }

                bool brepEntities = hist.ContainsKey(186) || hist.ContainsKey(514) || hist.ContainsKey(510);
                bool solidRoundTrip = back.NbSolids >= 2;
                if (mode == 1)
                {
                    Check("I1 modecr=1 writes IGES BRep entities (186/514/510)",
                        brepEntities, "histogram: " + string.Join(", ", hist.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}")));
                    Check("I1 modecr=1 round-trips TopAbs_SOLID instances",
                        solidRoundTrip && back.IsValid,
                        $"solids={back.NbSolids}, shells={back.NbShells}, faces={back.NbFaces}, valid={back.IsValid}");
                }
            }
            Console.WriteLine();
            return Summary();
        }

        // ───────────────────── I2: sewing -> solid recovery ─────────────────────

        internal static int SewPipeline()
        {
            _fixtureDir = FindDir("fixtures");
            _artifactDir = FindDir("artifacts");
            string sewnDir = Path.Combine(_artifactDir, "sewed");
            Directory.CreateDirectory(sewnDir);
            Console.WriteLine("=== [I2] conservative face-sewing -> closed shell -> solid recovery ===");
            Console.WriteLine("    (inputs read-only; recovered solids exported to artifacts\\sewed\\)\n");

            string libIges = @"C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\IGES";
            string libStep = @"C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\STEPAP214";

            // inputs: spike fixtures + the owner's v1 library (deduplicated by file name)
            var inputs = new List<(string Path, string Origin)>();
            foreach (var f in Directory.GetFiles(_fixtureDir, "*.igs"))
                inputs.Add((f, "spike fixture"));
            if (Directory.Exists(libIges))
                foreach (var f in Directory.GetFiles(libIges, "*.igs"))
                    if (!inputs.Any(i => Path.GetFileName(i.Path) == Path.GetFileName(f)))
                        inputs.Add((f, "v1 library"));
            Console.WriteLine("inputs: " + inputs.Count + " IGES files\n");

            foreach (var (path, origin) in inputs)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                Console.WriteLine($"\n── [I2] {Path.GetFileName(path)}  ({origin}) ──");
                var imp = ImportReport("[I2] IGES import", path);
                if (imp.Shape is null || imp.NbFaces == 0)
                {
                    Check($"I2 {name}: imported geometry present", false, "no faces");
                    continue;
                }

                // STEP twin = ground truth for volume / face details
                string twinPath = Path.Combine(libStep, name + ".step");
                double twinVol = double.NaN;
                List<(double Area, double CX, double CY, double CZ)> twinFaces = new();
                if (File.Exists(twinPath))
                {
                    var twin = ImportReport("[I2] STEP twin (ground truth)", twinPath);
                    if (twin.Shape != null && twin.NbSolids > 0)
                    {
                        twinVol = Math.Abs(FirstSolid(twin.Shape).Volume);
                        twinFaces = FaceSignatures(twin.Shape);
                        Console.WriteLine($"      STEP twin: volume = {twinVol:F3} mm^3, faces = {twinFaces.Count}");
                    }
                }
                else Console.WriteLine("      (no STEP twin found — volume check limited)");

                // conservative sewing ladder: near-exact first, escalate only up to 1e-3 mm
                TopoDS_Shape? sewn = null;
                TopoDS_Shape? lastResult = null;
                double usedTol = 0;
                foreach (double tol in new[] { 1e-6, 1e-5, 1e-4, 1e-3 })
                {
                    var sewing = new BRepBuilderAPI_Sewing(tol);
                    sewing.Add(imp.Shape);
                    sewing.Perform();
                    var res = sewing.SewedShape;
                    lastResult = res;
                    int nShells = res.IsNull ? 0 : Count(res, TopAbs_ShapeEnum.TopAbs_SHELL);
                    var shell = nShells == 1 ? FirstOf(res, TopAbs_ShapeEnum.TopAbs_SHELL) : null;
                    int free = shell is null ? -1 : FreeEdgeCount(shell);
                    bool closed = shell is not null && shell.Closed && free == 0;
                    Console.WriteLine($"      sewing tol {tol:E0} mm: result={res.ShapeType}, shells={nShells}, " +
                                      $"faces={(res.IsNull ? 0 : Count(res, TopAbs_ShapeEnum.TopAbs_FACE))}, " +
                                      $"free edges={free}, shell.Closed flag={(shell?.Closed ?? false)}");
                    if (closed)
                    {
                        usedTol = tol;
                        sewn = shell;
                        break;
                    }
                }

                if (sewn is null)
                {
                    int nShells = lastResult is null ? 0 : Count(lastResult, TopAbs_ShapeEnum.TopAbs_SHELL);
                    var shell = nShells == 1 ? FirstOf(lastResult!, TopAbs_ShapeEnum.TopAbs_SHELL) : null;
                    Check($"I2 {name}: faces sew into ONE CLOSED shell (tolerance ladder 1e-6..1e-3)", false,
                        $"best result: {nShells} shell(s), free edges={(shell is null ? "n/a" : FreeEdgeCount(shell).ToString())} at tol 1e-3 mm — NOT closed, no solid claimed");
                    continue;
                }

                bool closedFlag = sewn.Closed;
                var makeSolid = new BRepBuilderAPI_MakeSolid((TopoDS_Shell)sewn);
                TopoDS_Shape solidOut = makeSolid.Solid;
                bool isSolid = solidOut.ShapeType == TopAbs_ShapeEnum.TopAbs_SOLID;
                var props = new GProp_GProps();
                BRepGProp.VolumeProperties(solidOut, out props, true);
                double volRaw = props.Mass;
                // sewing can produce an inverted shell -> negative volume; orient outward
                if (volRaw < 0)
                {
                    solidOut.Reverse();
                    var props2 = new GProp_GProps();
                    BRepGProp.VolumeProperties(solidOut, out props2, true);
                    Console.WriteLine($"      orientation: raw signed volume {volRaw:F3} mm^3 (<0) -> reversed solid, " +
                                      $"signed volume now {props2.Mass:F3} mm^3");
                    volRaw = props2.Mass;
                }
                double vol = volRaw;
                bool valid = !solidOut.IsNull && new BRepCheck_Analyzer(solidOut).IsValid();
                int nFaces = Count(solidOut, TopAbs_ShapeEnum.TopAbs_FACE);
                var bbSolid = BBox(solidOut);
                double bboxDev = MaxDev(bbSolid, imp.Bbox);

                Console.WriteLine($"      recovered: type={solidOut.ShapeType}, shell closed={closedFlag}, valid={valid}, " +
                                  $"volume={vol:F3} mm^3, faces={nFaces}, sewing tol={usedTol:E0} mm");
                Console.WriteLine($"      recovered bbox X[{bbSolid.XMin:F4},{bbSolid.XMax:F4}] " +
                                  $"Y[{bbSolid.YMin:F4},{bbSolid.YMax:F4}] Z[{bbSolid.ZMin:F4},{bbSolid.ZMax:F4}]");

                // checks — a merely-valid face compound must NOT pass these
                Check($"I2 {name}: recovered as real TopAbs_SOLID from a CLOSED shell",
                    isSolid && closedFlag, $"shape type={solidOut.ShapeType}, shell closed={closedFlag}, free edges={FreeEdgeCount(sewn)}");
                Check($"I2 {name}: recovered solid is valid",
                    valid, $"BRepCheck.IsValid={valid}");
                bool volOk = !double.IsNaN(twinVol) ? Math.Abs(vol - twinVol) <= Math.Max(1.0, 0.01 * twinVol) : vol > 0;
                Check($"I2 {name}: volume plausible" + (double.IsNaN(twinVol) ? " (>0)" : " vs STEP twin"),
                    volOk, $"measured {vol:F3} mm^3" + (double.IsNaN(twinVol) ? "" : $" vs twin {twinVol:F3} mm^3"));
                Check($"I2 {name}: face count and bbox preserved (cut details intact)",
                    nFaces == imp.NbFaces && bboxDev <= PosTol,
                    $"faces {nFaces} (import had {imp.NbFaces}), bbox deviation {bboxDev:E3} mm");
                if (twinFaces.Count > 0)
                {
                    var recSigs = FaceSignatures(solidOut);
                    double fDev = CompareSignatures(recSigs, twinFaces);
                    Check($"I2 {name}: per-face geometry matches STEP twin (incl. cut faces)",
                        fDev <= 1e-3,
                        $"faces {recSigs.Count} vs {twinFaces.Count}, max (area,centroid) signature deviation {fDev:E3}");
                    if (!(fDev <= 1e-3))
                    {
                        Console.WriteLine("        unmatched face signatures (recovered):");
                        var recLeft = FaceSignatures(solidOut);
                        foreach (var t in twinFaces)
                        {
                            int best = -1; double bestD = double.MaxValue;
                            for (int i = 0; i < recLeft.Count; i++)
                            {
                                double d = SigDist(recLeft[i], t);
                                if (d < bestD) { bestD = d; best = i; }
                            }
                            if (best >= 0 && bestD <= 1e-3) recLeft.RemoveAt(best);
                        }
                        foreach (var r in recLeft)
                            Console.WriteLine($"          area={r.Area:F4} mm^2 centroid=({r.CX:F4},{r.CY:F4},{r.CZ:F4})");
                        Console.WriteLine("        unmatched face signatures (twin):");
                        var twinLeft = new List<(double Area, double CX, double CY, double CZ)>(twinFaces);
                        foreach (var r in FaceSignatures(solidOut))
                        {
                            int best = -1; double bestD = double.MaxValue;
                            for (int i = 0; i < twinLeft.Count; i++)
                            {
                                double d = SigDist(twinLeft[i], r);
                                if (d < bestD) { bestD = d; best = i; }
                            }
                            if (best >= 0 && bestD <= 1e-3) twinLeft.RemoveAt(best);
                        }
                        foreach (var t in twinLeft)
                            Console.WriteLine($"          area={t.Area:F4} mm^2 centroid=({t.CX:F4},{t.CY:F4},{t.CZ:F4})");
                    }
                }

                // export the recovered solid (original inputs untouched)
                string outStep = Path.Combine(sewnDir, name + "_recovered.step");
                var w = new STEPControl_Writer();
                var t1 = w.Transfer(solidOut, STEPControl_StepModelType.STEPControl_AsIs);
                var t2 = w.Write(outStep);
                Console.WriteLine($"      recovered solid exported: {outStep} ({t1}, {t2})");
            }
            Console.WriteLine();
            return Summary();
        }

        // ───────────────────────────── helpers ─────────────────────────────

        private static TopoDS_Compound TwoInstanceCompound(TopoDS_Shape solid, double d)
        {
            var tB = new gp_Trsf();
            tB.SetTranslation(new gp_Vec(d, 0, 0));
            var solidB = new BRepBuilderAPI_Transform(solid, tB, true).Shape;
            var builder = new BRep_Builder();
            builder.MakeCompound(out TopoDS_Compound comp);
            builder.Add(comp, solid);
            builder.Add(comp, solidB);
            return comp;
        }

        private static Dictionary<int, int> IgEsEntityCounts(string path)
        {
            var types = new Dictionary<int, int>();
            foreach (var line in File.ReadAllText(path).Split('\n'))
            {
                var l = line.TrimEnd('\r');
                if (l.Length >= 73 && l[72] == 'D' && int.TryParse(l.Substring(73, 7).Trim(), out int seq) && seq % 2 == 1
                    && int.TryParse(l.Substring(0, 8).Trim(), out int etype))
                {
                    types.TryGetValue(etype, out int c);
                    types[etype] = c + 1;
                }
            }
            return types;
        }

        /// <summary>
        /// Per-face signature (area + centroid), immune to the bbox-inflation differences
        /// between STEP-derived and IGES-derived faces. Matched as a multiset.
        /// </summary>
        private static List<(double Area, double CX, double CY, double CZ)> FaceSignatures(TopoDS_Shape s)
        {
            var list = new List<(double Area, double CX, double CY, double CZ)>();
            var ex = new TopExp_Explorer(s, TopAbs_ShapeEnum.TopAbs_FACE);
            while (ex.More)
            {
                var props = new GProp_GProps();
                BRepGProp.SurfaceProperties(ex.Current, out props);
                var c = props.CentreOfMass;
                list.Add((props.Mass, c.X, c.Y, c.Z));
                ex.Next();
            }
            return list.OrderBy(v => v.Area).ThenBy(v => v.CX).ThenBy(v => v.CY).ThenBy(v => v.CZ).ToList();
        }

        private static double SigDist((double Area, double CX, double CY, double CZ) a,
                                      (double Area, double CX, double CY, double CZ) b)
        {
            double dC = Math.Max(Math.Abs(a.CX - b.CX), Math.Max(Math.Abs(a.CY - b.CY), Math.Abs(a.CZ - b.CZ)));
            double dA = Math.Abs(a.Area - b.Area) / Math.Max(1.0, Math.Max(Math.Abs(a.Area), Math.Abs(b.Area)));
            return Math.Max(dC, dA * 10.0); // mm-equivalent: 10% area error == 1.0
        }

        /// <summary>Greedy multiset match; returns max deviation, or MaxValue when unmatched faces remain.</summary>
        private static double CompareSignatures(
            List<(double Area, double CX, double CY, double CZ)> a,
            List<(double Area, double CX, double CY, double CZ)> b)
        {
            if (a.Count != b.Count) return double.MaxValue;
            var pool = new List<(double Area, double CX, double CY, double CZ)>(b);
            double worst = 0;
            foreach (var va in a)
            {
                int best = -1;
                double bestD = double.MaxValue;
                for (int i = 0; i < pool.Count; i++)
                {
                    double d = SigDist(va, pool[i]);
                    if (d < bestD) { bestD = d; best = i; }
                }
                if (best < 0) return double.MaxValue;
                worst = Math.Max(worst, bestD);
                pool.RemoveAt(best);
            }
            return worst;
        }

        private static string SafeCVal(string name)
            => Interface_Static.IsPresent(name) ? Interface_Static.CVal(name) : "";

        private static TopoDS_Shape FirstOf(TopoDS_Shape s, TopAbs_ShapeEnum kind)
        {
            var ex = new TopExp_Explorer(s, kind);
            return ex.Current;
        }

        /// <summary>
        /// Counts edges that appear fewer than twice across the shell's faces — i.e. genuine
        /// gaps. Occurrence-based (a cylinder seam edge appears twice in its own face and is
        /// NOT free). Independent of the TopoDS Closed flag, which is not always set on sewn shells.
        /// </summary>
        private static int FreeEdgeCount(TopoDS_Shape shell)
        {
            var edges = new List<TopoDS_Shape>();
            var exE = new TopExp_Explorer(shell, TopAbs_ShapeEnum.TopAbs_EDGE);
            while (exE.More)
            {
                var e = exE.Current;
                if (!edges.Any(x => x.IsPartner(e))) edges.Add(e);
                exE.Next();
            }
            int free = 0;
            foreach (var e in edges)
            {
                int occurrences = 0;
                var exF = new TopExp_Explorer(shell, TopAbs_ShapeEnum.TopAbs_FACE);
                while (exF.More)
                {
                    var exFE = new TopExp_Explorer(exF.Current, TopAbs_ShapeEnum.TopAbs_EDGE);
                    while (exFE.More)
                    {
                        if (exFE.Current.IsPartner(e)) occurrences++;
                        exFE.Next();
                    }
                    if (occurrences >= 2) break;
                    exF.Next();
                }
                if (occurrences < 2) free++;
            }
            return free;
        }

        private static int Summary()
        {
            Console.WriteLine("════════ CHECK SUMMARY ════════");
            foreach (var (name, pass, detail) in Results)
                Console.WriteLine($"  [{(pass ? "PASS" : "FAIL")}] {name}\n          {detail}");
            int failed = Results.Count(r => !r.Pass);
            Console.WriteLine($"\n{Results.Count - failed}/{Results.Count} checks passed.");
            return failed == 0 ? 0 : 3;
        }
    }
}
