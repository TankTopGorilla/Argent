// ══════════════════════════════════════════════════════════════════════════════
// TPNA_V2 Phase-0 CAD spike — DISPOSABLE experimental code.
// popuptest: replicate geomrec's early operation sequence with step markers to
// bisect which operation triggers the wrapper's Comet_PopupWindow.
// ══════════════════════════════════════════════════════════════════════════════
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Occt;

namespace Phase0.CadSpike
{
    internal static partial class Spike
    {
        /// <summary>Popup bisect: reports whether the Occt.NET assembly is loaded yet (BCL-only check).</summary>
        internal static string OcctLoadState()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var n = a.GetName().Name ?? "";
                if (n.StartsWith("Occt")) return "Occt-ASSEMBLY-LOADED";
            }
            return "occt-assembly-NOT-loaded";
        }

        // ── popup bisect: per-type touch probes (each in its own method → isolated JIT) ──
        private static void TouchSewing() { var o = new BRepBuilderAPI_Sewing(1e-6); Console.WriteLine($"[TOUCH] BRepBuilderAPI_Sewing ok ({o.GetType().Name})"); }
        private static void TouchMakeSolid() { var o = new BRepBuilderAPI_MakeSolid(); Console.WriteLine($"[TOUCH] BRepBuilderAPI_MakeSolid ok ({o.GetType().Name})"); }
        private static void TouchCommon() { var o = new BRepAlgoAPI_Common(default(TopoDS_Shape), default(TopoDS_Shape)); Console.WriteLine($"[TOUCH] BRepAlgoAPI_Common ok"); }
        private static void TouchSection() { var p = new gp_Pln(0, 0, 0, 1); var o = new BRepAlgoAPI_Section(default(TopoDS_Shape), p); Console.WriteLine($"[TOUCH] BRepAlgoAPI_Section ok"); }
        private static void TouchShapeFix() { var o = new ShapeFix_Shell(default(TopoDS_Shell)); Console.WriteLine($"[TOUCH] ShapeFix_Shell ok"); }
        private static void TouchTransform() { var t = new gp_Trsf(); var o = new BRepBuilderAPI_Transform(default(TopoDS_Shape), t, true); Console.WriteLine($"[TOUCH] BRepBuilderAPI_Transform ok"); }
        private static void TouchGeomPlane() { var p = new Geom_Plane(new gp_Pln(0, 0, 0, 1)); Console.WriteLine($"[TOUCH] Geom_Plane ok"); }
        private static void TouchBndBox() { var b = new Bnd_Box(); var p = new gp_Pnt(0, 0, 0); b.Add(p); Console.WriteLine($"[TOUCH] Bnd_Box ok"); }
        private static void TouchGProp() { var g = new GProp_GProps(); Console.WriteLine($"[TOUCH] GProp_GProps ok"); }
        private static void TouchShapeAnalysis() { var o = new ShapeAnalysis_ShapeContents(); o.Perform(default(TopoDS_Shape)); Console.WriteLine($"[TOUCH] ShapeAnalysis_ShapeContents ok"); }

        internal static void PopupTouch(string name)
        {
            switch (name)
            {
                case "sewing": TouchSewing(); break;
                case "makesolid": TouchMakeSolid(); break;
                case "common": TouchCommon(); break;
                case "section": TouchSection(); break;
                case "shapefix": TouchShapeFix(); break;
                case "transform": TouchTransform(); break;
                case "geomplane": TouchGeomPlane(); break;
                case "bndbox": TouchBndBox(); break;
                case "gprop": TouchGProp(); break;
                case "shapeanalysis": TouchShapeAnalysis(); break;
                default: Console.WriteLine($"[TOUCH] unknown: {name}"); break;
            }
        }

        internal static int PopupTest()
        {
            Console.WriteLine($"[INITPROBE] PopupTest entry @ {DateTime.UtcNow:HH:mm:ss.fff}Z: {OcctLoadState()}");
            // fs prelude FIRST — the Occt module load is deferred to PopupTestCore's JIT
            // (mirrors geomrec, where Task A runs before MeasurePart's first call).
            if (Environment.GetEnvironmentVariable("PT_TASKA") == "1") TaskASeq();
            if (Environment.GetEnvironmentVariable("PT_EARLY") == "1") EarlyOcctTouch();
            if (int.TryParse(Environment.GetEnvironmentVariable("PT_PRELUDE_MS") ?? "", out int preludeMs) && preludeMs > 0)
            {
                Console.WriteLine($"[PT] prelude sleep {preludeMs} ms @ {DateTime.UtcNow:HH:mm:ss.fff}Z (Occt not touched yet)");
                Thread.Sleep(preludeMs);
            }
            string root = Path.Combine(FindDesktop(), "TPNA_V2", "TestFiles");
            string dir = Path.Combine(root, "40x40x4SquareTubeWorkbenchChasisParts", "naming");
            int n = CountFiles(Path.Combine(dir, "STEP"), "*.step");
            Console.WriteLine($"[PT] fs prelude done ({n} step files) @ {DateTime.UtcNow:HH:mm:ss.fff}Z — Occt not yet touched");
            Console.WriteLine($"[INITPROBE] prelude done @ {DateTime.UtcNow:HH:mm:ss.fff}Z (before Core): {OcctLoadState()}");
            Thread.Sleep(150);
            string touchLate = Environment.GetEnvironmentVariable("PT_TOUCH") ?? "";
            if (touchLate.Length > 0) PopupTouch(touchLate);   // late-position touch (post-prelude JIT)
            return PopupTestCore(root, dir);
        }

        internal static int PopupTestCore(string root, string dir)
        {
            Console.WriteLine($"[INITPROBE] PopupTestCore entry @ {DateTime.UtcNow:HH:mm:ss.fff}Z: {OcctLoadState()}");
            var sw = Stopwatch.StartNew();
            void Mark(string s) =>
                Console.WriteLine($"[PT] {sw.ElapsedMilliseconds,6} ms | {DateTime.UtcNow:HH:mm:ss.fff}Z | {s}");

            string stepPath = Path.Combine(dir, "STEP", "P1-40x40x4 x 2.step");
            string igsPath = Path.Combine(dir, "IGES", "P1-40x40x4 x 2.igs");

            if (Environment.GetEnvironmentVariable("PT_MEASUREPART") == "1")
            {
                var mp0 = MeasurePart("PT/IMMEDIATE", stepPath, "STEP");
                Console.WriteLine($"[PT] immediate MeasurePart done (read={mp0.ReadOk}, solids={mp0.NbSolids})");
            }

            if (Environment.GetEnvironmentVariable("PT_IMMEDIATE") == "1")
            {
                var i0 = ImportReport("[PT] IMMEDIATE first statement after JIT", stepPath);
                Console.WriteLine($"[PT] immediate import done (faces={i0.NbFaces}, valid={i0.IsValid})");
            }

            Mark("START step0 dir scan (System.IO only)");
            string sleepEnv = Environment.GetEnvironmentVariable("PT_SLEEP_MS") ?? "";
            if (int.TryParse(sleepEnv, out int sleepMs) && sleepMs > 0)
            {
                Mark($"PRE-SLEEP {sleepMs} ms (before any OCCT call)");
                Thread.Sleep(sleepMs);
            }
            int nStep = CountFiles(Path.Combine(dir, "STEP"), "*.step");
            Thread.Sleep(250);
            Mark($"DONE  step0 dir scan (steps={nStep})");

            Mark("START step1 STEP import (ImportReport: STEPControl_Reader)");
            var info = ImportReport("[PT] SQ/P1 STEP", stepPath);
            Thread.Sleep(250);
            Mark($"DONE  step1 STEP import (faces={info.NbFaces}, valid={info.IsValid})");
            string impFiles = Environment.GetEnvironmentVariable("PT_IMPORTFILES") ?? "";
            if (impFiles.Length > 0)
            {
                int laps = 1;
                int.TryParse(Environment.GetEnvironmentVariable("PT_LAPS") ?? "1", out laps);
                var fileDirs = new List<string> { Path.Combine(dir, "STEP") };
                if (impFiles == "both")
                    fileDirs.Add(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(dir)), "60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP"));
                int nf = 0;
                for (int lap = 1; lap <= laps; lap++)
                foreach (var fd in fileDirs)
                    if (Directory.Exists(fd))
                        foreach (var f in Directory.GetFiles(fd, "*.step").OrderBy(x => x))
                        {
                            nf++;
                            Mark($"DISTINCT import #{nf} (lap {lap}): {Path.GetFileName(f)}");
                            var pf = ImportReport($"[PT] distinct #{nf}", f);
                            Mark($"DISTINCT import #{nf} done (faces={pf.NbFaces}, valid={pf.IsValid})");
                        }
                Mark($"distinct-file import batch done: {nf} files");
            }
            int extraImports = 0;
            int.TryParse(Environment.GetEnvironmentVariable("PT_IMPORTS") ?? "0", out extraImports);
            for (int k = 0; k < extraImports; k++)
            {
                Mark($"REPEAT import #{k + 2} (MeasurePart-style loop)");
                var rep = ImportReport($"[PT] SQ/P1 STEP repeat {k + 2}", stepPath);
                Mark($"REPEAT import #{k + 2} done (faces={rep.NbFaces}, valid={rep.IsValid})");
            }

            var solid = info.Shape;

            Mark("START step2 BRepCheck_Analyzer");
            bool valid2 = new BRepCheck_Analyzer(solid).IsValid();
            Thread.Sleep(250);
            Mark($"DONE  step2 BRepCheck valid={valid2}");

            Mark("START step3 volume (GProp_VolumeProperties)");
            var props = new GProp_GProps();
            BRepGProp.VolumeProperties(solid, out props, true);
            double vol = Math.Abs(props.Mass);
            Thread.Sleep(250);
            Mark($"DONE  step3 volume={vol:F1}");

            Mark("START step4 FaceSignatures");
            var sigs = FaceSignatures(solid);
            Thread.Sleep(250);
            Mark($"DONE  step4 FaceSignatures n={sigs.Count}");

            Mark("START step5 DetectAxis");
            var axis = DetectAxis(solid, out double axisW);
            Thread.Sleep(250);
            Mark($"DONE  step5 axis=({axis.X:F3},{axis.Y:F3},{axis.Z:F3}) w={axisW:F3}");

            Mark("START step6 vertex extent (TopExp + BRep_Tool.Pnt)");
            double tMin = double.MaxValue, tMax = double.MinValue;
            var exV = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_VERTEX);
            while (exV.More)
            {
                var p = BRep_Tool.Pnt((TopoDS_Vertex)exV.Current);
                double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
                tMin = Math.Min(tMin, t); tMax = Math.Max(tMax, t);
                exV.Next();
            }
            Thread.Sleep(250);
            Mark($"DONE  step6 extent={tMax - tMin:F3}");

            var com = props.CentreOfMass;
            double comT = com.X * axis.X + com.Y * axis.Y + com.Z * axis.Z;
            double[] dims = new double[8], walls = new double[8];
            foreach (var (frac, label) in new[] { (0.25, "0.25L"), (0.60, "0.60L") })
            {
                Mark($"START step7 MeasureSection {label} (ray scan / BRepAlgoAPI_Section)");
                double t = tMin + frac * (tMax - tMin);
                var ctr = new gp_Pnt(com.X + axis.X * (t - comT), com.Y + axis.Y * (t - comT), com.Z + axis.Z * (t - comT));
                MeasureSection(solid, ctr, axis, dims, walls, out double pa, out string fam, label);
                Thread.Sleep(250);
                Mark($"DONE  step7 MeasureSection {label} family={fam} angle={pa:F2}");
            }

            Mark("START step8 IGES import (ImportReport: IGESControl_Reader)");
            var infoI = ImportReport("[PT] SQ/P1 IGES", igsPath);
            Thread.Sleep(250);
            Mark($"DONE  step8 IGES import (faces={infoI.NbFaces}, valid={infoI.IsValid})");

            Console.WriteLine("POPUPTEST-DONE");
            return 0;
        }
    }
}
