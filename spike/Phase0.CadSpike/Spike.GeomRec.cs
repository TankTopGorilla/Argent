// ══════════════════════════════════════════════════════════════════════════════
// TPNA_V2 Phase-0.1 spike — Geometry Recognition Validation. DISPOSABLE code.
//   Tasks A/B/C: fixture inventory + matching, independent geometry
//   measurements (axis, cross-sections, profile, wall, end cuts incl. the
//   P6 complex-cut case), STEP-vs-IGES comparison, grouping checks, and the
//   complementary angled-cut pair distance/interference demo.
// Inputs are READ-ONLY. Run: dotnet run -c Release -- geomrec
// ══════════════════════════════════════════════════════════════════════════════
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Occt;

namespace Phase0.CadSpike
{
    internal static partial class Spike
    {
        // ── data model ───────────────────────────────────────────────────────

        private sealed class CsvRow
        {
            public string Name = "";       // e.g. "P1-40x40x4 x 2"
            public string Profile = "";
            public int Qty;
            public double NominalLength;
            public string LeftCut = "";
            public string RightCut = "";
        }

        private sealed class CutFace
        {
            public double Area;
            public double Station;             // centroid projected on axis
            public (double X, double Y, double Z) Normal;
            public double AngleDeg;            // normal vs axis
            public double PlanarityResidual;
            public bool Planar;
        }

        private sealed class EndCut
        {
            public string Kind = "NONE";       // SQUARE_CUT | MITER_CUT | COMPLEX_CUT | REVIEW_REQUIRED
            public List<double> Angles = new();
            public List<CutFace> Faces = new();
            public string Note = "";
        }

        private sealed class PartMeasure
        {
            public string Id = "";             // e.g. "SQ/P1"
            public string Path = "";
            public string Format = "";
            public bool ReadOk;
            public string Units = "";
            public int NbSolids, NbShells, NbFaces;
            public bool Valid;
            public bool UsedSewing;
            public double SewTol;
            public double Volume;
            public double Length;              // along detected axis
            public (double X, double Y, double Z) Axis;
            public double AxisWeight;          // histogram evidence
            public double[] SectDims1 = new double[2];  // station 0.25L
            public double[] SectWalls1 = new double[2];
            public double[] SectDims2 = new double[2];  // station 0.60L
            public double[] SectWalls2 = new double[2];
            public string SectFamily = "";
            public double SectAngleDeg;        // profile orientation about axis
            public EndCut EndA = new(), EndB = new();
            public List<(double Area, double CX, double CY, double CZ)> FaceSigs = new();
            public List<(double Area, double CX, double CY, double CZ)> PreSewFaceSigs = new();
        }

        // ── orchestrator ─────────────────────────────────────────────────────

        internal static int RunGeomRec()
        {
            _artifactDir = FindDir("artifacts");
            Console.WriteLine("════ TPNA_V2 Phase-0.1 — Geometry Recognition Validation ════");
            Console.WriteLine($"[INITPROBE] RunGeomRec entry: {OcctLoadState()}");

            if (Environment.GetEnvironmentVariable("GEOMREC_FORCE_EARLY") == "1") EarlyOcctTouch();

            // ---------- TASK A ----------
            Console.WriteLine("\n===== TASK A: fixture inventory & matching =====");
            string root = Path.Combine(FindDesktop(), "TPNA_V2", "TestFiles");
            var groups = new (string Key, string Dir, string Csv)[]
            {
                ("SQ",  Path.Combine(root, "40x40x4SquareTubeWorkbenchChasisParts", "naming"),
                         Path.Combine(root, "40x40x4SquareTubeWorkbenchChasisParts", "naming", "PartTable 40x40x4.csv")),
                ("RECT", Path.Combine(root, "60x40x3.2RectangularTubeStairChasisParts", "naming"),
                         Path.Combine(root, "60x40x3.2RectangularTubeStairChasisParts", "naming", "PartTable 60x40x3.2 .csv")),
            };
            // hoisted for the popup-bisect skip path (GK: GEOMREC_SKIP_TASKA)
            var csvData = new Dictionary<string, List<CsvRow>>();
            var fileLists = new Dictionary<string, Dictionary<string, (string step, string igs)>>();
            if (Environment.GetEnvironmentVariable("GEOMREC_SKIP_TASKA") == "1")
            {
                foreach (var g in groups)
                {
                    var byPart0 = new Dictionary<string, (string step, string igs)>();
                    foreach (var dir0 in new[] { Path.Combine(g.Dir, "STEP"), Path.Combine(g.Dir, "IGES") })
                    {
                        if (!Directory.Exists(dir0)) continue;
                        foreach (var f0 in Directory.GetFiles(dir0))
                        {
                            string ext0 = Path.GetExtension(f0).ToLowerInvariant();
                            if (ext0 != ".step" && ext0 != ".igs") continue;
                            string stem0 = Path.GetFileNameWithoutExtension(f0);
                            string part0 = stem0.Split('-')[0];
                            if (!byPart0.TryGetValue(part0, out var slot0)) slot0 = ("", "");
                            if (ext0 == ".step") slot0.step = f0; else slot0.igs = f0;
                            byPart0[part0] = slot0;
                        }
                    }
                    fileLists[g.Key] = byPart0;
                }
                Console.WriteLine($"[SKIP-A] Task A skipped; direct dir scan built fileLists ({fileLists.Sum(kv => kv.Value.Count)} parts)");
                goto AfterTaskA;
            }

            var manifest = new StringBuilder();
            manifest.AppendLine("Group,Part,Format,FileName,Path,Bytes,CsvMatched,CsvProfile,CsvQty,CsvQtyFilename,CsvLength,CsvLeftCut,CsvRightCut");

            foreach (var g in groups)
            {
                bool dirOk = Directory.Exists(g.Dir);
                bool csvOk = File.Exists(g.Csv);
                string stepDir = Path.Combine(g.Dir, "STEP"), igsDir = Path.Combine(g.Dir, "IGES");
                bool stepDirOk = Directory.Exists(stepDir), igsDirOk = Directory.Exists(igsDir);
                Check($"A1 {g.Key}: directories and CSV exist", dirOk && csvOk && stepDirOk && igsDirOk,
                    $"naming={dirOk}, STEP={stepDirOk}, IGES={igsDirOk}, csv='{Path.GetFileName(g.Csv)}' exists={csvOk}");
                csvData[g.Key] = csvOk ? ParseCsv(g.Csv) : new List<CsvRow>();
                Console.WriteLine($"  {g.Key}: {csvData[g.Key].Count} CSV rows, files: " +
                    $"{CountFiles(stepDir, "*.step")} STEP, {CountFiles(igsDir, "*.igs")} IGES");
            }

            // match files to CSV rows, verify quantities
            var matchProblems = new List<string>();
            foreach (var g in groups)
            {
                var byPart = new Dictionary<string, (string step, string igs)>();
                foreach (var dir in new[] { Path.Combine(g.Dir, "STEP"), Path.Combine(g.Dir, "IGES") })
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext != ".step" && ext != ".igs") continue;
                        string stem = Path.GetFileNameWithoutExtension(f);   // "P1-40x40x4 x 2"
                        string part = stem.Split('-')[0];
                        if (!byPart.TryGetValue(part, out var slot)) slot = ("", "");
                        if (ext == ".step") slot.step = f; else slot.igs = f;
                        byPart[part] = slot;
                    }
                }
                fileLists[g.Key] = byPart;

                var csvParts = new HashSet<string>(csvData[g.Key].Select(r => r.Name.Split('-')[0]));
                foreach (var kv in byPart)
                {
                    bool hasStep = kv.Value.step != "", hasIges = kv.Value.igs != "";
                    bool inCsv = csvParts.Contains(kv.Key);
                    if (!hasStep || !hasIges || !inCsv)
                        matchProblems.Add($"{g.Key}/{kv.Key}: step={hasStep} iges={hasIges} csv={inCsv}");
                }
                foreach (var p in csvParts)
                    if (!byPart.ContainsKey(p)) matchProblems.Add($"{g.Key}/{p}: in CSV but no CAD files");
                // duplicate stems check (per format)
                foreach (var dir in new[] { Path.Combine(g.Dir, "STEP"), Path.Combine(g.Dir, "IGES") })
                {
                    if (!Directory.Exists(dir)) continue;
                    var dupes = Directory.GetFiles(dir)
                        .Select(Path.GetFileNameWithoutExtension).GroupBy(x => x)
                        .Where(grp => grp.Count() > 1).Select(grp => grp.Key).ToList();
                    foreach (var d in dupes) matchProblems.Add($"{g.Key}: duplicate stem '{d}' in {Path.GetFileName(dir)}");
                }
            }
            Check("A2 every CSV row has a STEP+IGES pair and vice versa (no missing/extra/dup/ambiguous)",
                matchProblems.Count == 0,
                matchProblems.Count == 0 ? "13/13 part pairs matched 1:1 against CSV rows"
                                         : string.Join("; ", matchProblems));

            // quantities
            foreach (var g in groups)
            {
                int csvQty = csvData[g.Key].Sum(r => r.Qty);
                int fileQty = 0;
                string stepDirQ = Path.Combine(g.Dir, "STEP");
                foreach (var f in Directory.Exists(stepDirQ) ? Directory.GetFiles(stepDirQ) : Array.Empty<string>())
                {
                    string stem = Path.GetFileNameWithoutExtension(f);
                    var idx = stem.LastIndexOf(" x ", StringComparison.Ordinal);
                    if (idx >= 0 && int.TryParse(stem.Substring(idx + 3).Trim(), out int q) && f.EndsWith(".step", StringComparison.OrdinalIgnoreCase))
                        fileQty += q;
                }
                int expected = g.Key == "SQ" ? 19 : 12;
                Check($"A3 {g.Key}: instance quantities consistent (CSV sum = filename sum = expected {expected})",
                    csvQty == fileQty && csvQty == expected,
                    $"CSV sum={csvQty}, filename sum={fileQty}, expected={expected}, definitions={csvData[g.Key].Count}");
            }

            // manifest rows
            foreach (var g in groups)
                foreach (var kv in fileLists[g.Key].OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var row = csvData[g.Key].FirstOrDefault(r => r.Name.Split('-')[0] == kv.Key);
                    foreach (var (fmt, path) in new[] { ("STEP", kv.Value.step), ("IGES", kv.Value.igs) })
                    {
                        if (path == "") continue;
                        int qtyFn = 0;
                        var stem = Path.GetFileNameWithoutExtension(path);
                        var idx = stem.LastIndexOf(" x ", StringComparison.Ordinal);
                        if (idx >= 0) int.TryParse(stem.Substring(idx + 3).Trim(), out qtyFn);
                        manifest.AppendLine($"{g.Key},{kv.Key},{fmt},\"{Path.GetFileName(path)}\",\"{path}\"," +
                            $"{new FileInfo(path).Length},{row is not null}," +
                            $"{row?.Profile ?? ""},{row?.Qty.ToString() ?? ""},{qtyFn}," +
                            $"{row?.NominalLength.ToString() ?? ""},{row?.LeftCut ?? ""},{row?.RightCut ?? ""}");
                    }
                }
            string manifestPath = Path.Combine(FindDesktop(), "TPNA_V2", "docs", "TPNA_V2_Phase01_Fixture_Manifest.csv");
            File.WriteAllText(manifestPath, manifest.ToString());
            Console.WriteLine($"  manifest written: {manifestPath}");

        AfterTaskA:
            // ---------- TASK B/C ----------
            if (BisectStop("taskA")) return 0;
            // ---------- TASK B/C: measurements ----------
            Console.WriteLine("\n===== TASK B/C: per-file measurements =====");
            var measures = new List<PartMeasure>();
            foreach (var g in groups)
                foreach (var kv in fileLists[g.Key].OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    foreach (var (fmt, path) in new[] { ("STEP", kv.Value.step), ("IGES", kv.Value.igs) })
                    {
                        if (path == "") continue;
                        var m = MeasurePart($"{g.Key}/{kv.Key}", path, fmt);
                        measures.Add(m);
                        Console.WriteLine($"  [{m.Id} {fmt}] read={m.ReadOk} solids={m.NbSolids} valid={m.Valid} " +
                                          $"sewing={m.UsedSewing}(tol={m.SewTol:E0}) L={m.Length:F3} vol={m.Volume:F3}");
                    }

            // per-file read/validity checks (B5)
            foreach (var m in measures)
            {
                string name = $"{m.Id} {m.Format}";
                bool ok = m.ReadOk && m.NbSolids == 1 && m.Valid && m.Volume > 0;
                Check($"B5 {name}: read + single valid solid (or verified recovery)", ok,
                    $"read={m.ReadOk}, solids={m.NbSolids}, valid={m.Valid}, vol={m.Volume:F3}, " +
                    $"sewing used={m.UsedSewing} tol={m.SewTol:E0}");
            }
            return FinishGeomRec(measures, csvData, fileLists, groups);
        }

        private static int FinishGeomRec(
            List<PartMeasure> measures,
            Dictionary<string, List<CsvRow>> csvData,
            Dictionary<string, Dictionary<string, (string step, string igs)>> fileLists,
            (string Key, string Dir, string Csv)[] groups)
        {
            // Task-3 correction runs FIRST: it may lift RECT/P4 IGES end B from REVIEW_REQUIRED
            // with documented underlying-surface evidence, and B7 must see the justified state.
            P4SurfaceInvestigation(measures);

            Console.WriteLine("\n===== TASK B6/B7: sections, STEP-vs-IGES, CSV deviations =====");
            foreach (var m in measures)
            {
                Console.WriteLine($"  [{m.Id} {m.Format}] axis=({m.Axis.X:F4},{m.Axis.Y:F4},{m.Axis.Z:F4}) weight={m.AxisWeight:F0}");
                Console.WriteLine($"      section@0.25L: family={m.SectFamily} dims={m.SectDims1[0]:F4}x{m.SectDims1[1]:F4} " +
                                  $"walls={m.SectWalls1[0]:F4}/{m.SectWalls1[1]:F4}  |  @0.60L: dims={m.SectDims2[0]:F4}x{m.SectDims2[1]:F4} " +
                                  $"walls={m.SectWalls2[0]:F4}/{m.SectWalls2[1]:F4}  profile angle={m.SectAngleDeg:F2}°");
                foreach (var (lbl, e) in new[] { ("endA", m.EndA), ("endB", m.EndB) })
                    Console.WriteLine($"      {lbl}: {e.Kind} angles=[{string.Join(", ", e.Angles.Select(a => a.ToString("F3")))}] " +
                                      $"faces={e.Faces.Count} {e.Note}");
            }

            // STEP vs IGES per part (B7)
            foreach (var g in groups)
                foreach (var kv in fileLists[g.Key])
                {
                    var ms = measures.FirstOrDefault(m => m.Id == $"{g.Key}/{kv.Key}" && m.Format == "STEP");
                    var mi = measures.FirstOrDefault(m => m.Id == $"{g.Key}/{kv.Key}" && m.Format == "IGES");
                    if (ms is null || mi is null) continue;
                    double dL = Math.Abs(ms.Length - mi.Length);
                    double dV = Math.Abs(ms.Volume - mi.Volume) / Math.Max(1, ms.Volume);
                    double dD = Math.Max(Math.Abs(ms.SectDims1[0] - mi.SectDims1[0]), Math.Abs(ms.SectDims1[1] - mi.SectDims1[1]));
                    dD = Math.Max(dD, Math.Max(Math.Abs(ms.SectDims2[0] - mi.SectDims2[0]), Math.Abs(ms.SectDims2[1] - mi.SectDims2[1])));
                    bool cutMatch = EndCutsCompatible(ms, mi);
                    Check($"B7 {ms.Id}: STEP vs IGES agree (L, volume, section, cuts)",
                        dL <= 1e-3 && dV <= 1e-3 && dD <= 1e-3 && cutMatch,
                        $"ΔL={dL:E3} mm, ΔV={dV * 100:F5}%, Δsection={dD:E3} mm, cuts compatible={cutMatch} " +
                        $"(STEP {ms.EndA.Kind}/{ms.EndB.Kind} vs IGES {mi.EndA.Kind}/{mi.EndB.Kind})");
                }

            // CSV deviations (part length + profile), reported not gated per-value
            Console.WriteLine("\n  --- CSV deviation table (STEP authoritative) ---");
            Console.WriteLine("  part | csv L | meas L | ΔL | csv profile | meas section | wall | csv cuts | measured cuts");
            foreach (var g in groups)
                foreach (var kv in fileLists[g.Key].OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var row = csvData[g.Key].First(r => r.Name.Split('-')[0] == kv.Key);
                    var m = measures.First(x => x.Id == $"{g.Key}/{kv.Key}" && x.Format == "STEP");
                    double dL = m.Length - row.NominalLength;
                    var s = m.SectDims1.OrderByDescending(d => d).ToArray();
                    var measCuts = CutAngleSet(m);
                    Console.WriteLine($"  {m.Id} | {row.NominalLength:F1} | {m.Length:F3} | {dL:+0.000;-0.000} | " +
                                      $"{row.Profile} | {s[0]:F3}x{s[1]:F3} w{m.SectWalls1[0]:F2}/{m.SectWalls1[1]:F2} | " +
                                      $"[{row.LeftCut} + {row.RightCut}] | [{string.Join(", ", measCuts.Select(a => a.ToString("F2")))}] deg-normal");
                }

            // B8 grouping
            var sq = measures.Where(m => m.Id.StartsWith("SQ/") && m.Format == "STEP").ToList();
            var rc = measures.Where(m => m.Id.StartsWith("RECT/") && m.Format == "STEP").ToList();
            bool sqConsistent = sq.Count > 0 && sq.All(m => DimMatch(m, 40, 40, 4.0));
            bool rcConsistent = rc.Count > 0 && rc.All(m => DimMatch(m, 60, 40, 3.2));
            Check("B8a square parts form one compatible section group (40x40, wall 4) — COARSE screen 0.5/0.3 mm, NOT the product tolerance", sqConsistent,
                $"n={sq.Count}; " + string.Join("; ", sq.Select(m => $"{m.Id}:{m.SectDims1[0]:F2}x{m.SectDims1[1]:F2} w{m.SectWalls1[0]:F2}")));
            Check("B8b rectangular parts form one compatible section group (60x40, wall 3.2) — COARSE screen 0.5/0.3 mm, NOT the product tolerance", rcConsistent,
                $"n={rc.Count}; " + string.Join("; ", rc.Select(m => $"{m.Id}:{m.SectDims1[0]:F2}x{m.SectDims1[1]:F2} w{m.SectWalls1[0]:F2}")));
            bool noMerge = sq.Count > 0 && rc.Count > 0 &&
                           sq.All(m => !DimMatch(m, 60, 40, 3.2)) && rc.All(m => !DimMatch(m, 40, 40, 4.0));
            Check("B8c the two groups do not merge (coarse screen)", noMerge,
                "40x40x4 vs 40x60x3.2 sections differ in side lengths and wall");
            // 60x40 vs 40x60 orientation question
            bool orientationOnly = rc.Count > 0 && rc.All(m =>
            {
                var d = m.SectDims1.OrderByDescending(x => x).ToArray();
                return Math.Abs(d[0] - 60) <= 0.5 && Math.Abs(d[1] - 40) <= 0.5;
            });
            Check("B8d folder '60x40x3.2' vs CSV '40x60x3.2' is a W/H orientation convention only",
                orientationOnly,
                "measured section sides are {60,40} in every rectangular part regardless of world placement; " +
                "the same rectangle, named in different axis order");

            // ── B8e–B8i: grouping boundary tests at the PRODUCT tolerance (PRD v1.1 §3:
            //    fixed 0.05 mm on width, height AND wall thickness — a necessary condition;
            //    PRD §4: matching dimensions alone do not prove matching cross-sectional shapes).
            //    The 0.5/0.3 DimMatch checks above are a coarse pre-group screen ONLY and are
            //    not presented as verification of the product tolerance. ──
            static (double H, double W, double Wall) HDims(PartMeasure m)
            {
                var d = m.SectDims1.OrderByDescending(x => x).ToArray();
                return (d[0], d[1], (m.SectWalls1[0] + m.SectWalls1[1]) / 2);
            }
            var sqD = sq.Select(HDims).ToList();
            var rcD = rc.Select(HDims).ToList();
            double MaxPair(List<(double H, double W, double Wall)> l, Func<(double H, double W, double Wall), double> sel)
            {
                double worst = 0;
                for (int i = 0; i < l.Count; i++)
                    for (int j = i + 1; j < l.Count; j++)
                        worst = Math.Max(worst, Math.Abs(sel(l[i]) - sel(l[j])));
                return worst;
            }
            double dw = Math.Max(MaxPair(sqD, x => x.W), MaxPair(rcD, x => x.W));
            double dh = Math.Max(MaxPair(sqD, x => x.H), MaxPair(rcD, x => x.H));
            double dwall = Math.Max(MaxPair(sqD, x => x.Wall), MaxPair(rcD, x => x.Wall));
            Check("B8e grouping boundary at 0.05 mm — WIDTH: within-group max pairwise |Δw| ≤ 0.05",
                dw <= 0.05, $"SQ max|Δw|={MaxPair(sqD, x => x.W):E3} mm, RECT max|Δw|={MaxPair(rcD, x => x.W):E3} mm (tol 0.05 — product tolerance, PRD §3)");
            Check("B8f grouping boundary at 0.05 mm — HEIGHT: within-group max pairwise |Δh| ≤ 0.05",
                dh <= 0.05, $"SQ max|Δh|={MaxPair(sqD, x => x.H):E3} mm, RECT max|Δh|={MaxPair(rcD, x => x.H):E3} mm (tol 0.05 — product tolerance, PRD §3)");
            Check("B8g grouping boundary at 0.05 mm — WALL: within-group max pairwise |Δwall| ≤ 0.05",
                dwall <= 0.05, $"SQ max|Δwall|={MaxPair(sqD, x => x.Wall):E3} mm, RECT max|Δwall|={MaxPair(rcD, x => x.Wall):E3} mm (tol 0.05 — product tolerance, PRD §3)");
            var sqMean = (H: sqD.Average(x => x.H), W: sqD.Average(x => x.W), Wall: sqD.Average(x => x.Wall));
            var rcMean = (H: rcD.Average(x => x.H), W: rcD.Average(x => x.W), Wall: rcD.Average(x => x.Wall));
            bool noMerge005 = !DimMatch005(sqMean.W, sqMean.H, sqMean.Wall, rcMean.W, rcMean.H, rcMean.Wall);
            Check("B8h cross-group boundary at 0.05 mm — SQ and RECT groups must NOT merge at the product tolerance",
                noMerge005,
                $"Δw={Math.Abs(sqMean.W - rcMean.W):F3} mm (matches!), Δh={Math.Abs(sqMean.H - rcMean.H):F3} mm, " +
                $"Δwall={Math.Abs(sqMean.Wall - rcMean.Wall):F3} mm — height and wall differ far beyond 0.05");
            bool bw = DimMatch005(40, 60, 3.2, 40.05, 60, 3.2) && !DimMatch005(40, 60, 3.2, 40.0501, 60, 3.2);
            bool bh = DimMatch005(40, 60, 3.2, 40, 60.05, 3.2) && !DimMatch005(40, 60, 3.2, 40, 60.0501, 3.2);
            bool bwl = DimMatch005(40, 60, 3.2, 40, 60, 3.25) && !DimMatch005(40, 60, 3.2, 40, 60, 3.2501);
            Check("B8i grouping rule boundary behavior at 0.05 mm — WIDTH (Δ=0.0500 groups, Δ=0.0501 does not)", bw, "rule edges exercised on width");
            Check("B8j grouping rule boundary behavior at 0.05 mm — HEIGHT (Δ=0.0500 groups, Δ=0.0501 does not)", bh, "rule edges exercised on height");
            Check("B8k grouping rule boundary behavior at 0.05 mm — WALL (Δ=0.0500 groups, Δ=0.0501 does not)", bwl, "rule edges exercised on wall thickness");

            Console.WriteLine("\n===== TASK C: end cuts =====");
            Console.WriteLine("  convention: CSV value = saw angle from the bar axis (90 = square cut);");
            Console.WriteLine("  measured = plane-normal-vs-axis angle = |90 - CSV| (checked per part, set compare).");
            // CSV end-cut annotation vs measured, per part (set comparison; L/R depends on axis sign convention)
            foreach (var g in groups)
                foreach (var kv in fileLists[g.Key].OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var row = csvData[g.Key].First(r => r.Name.Split('-')[0] == kv.Key);
                    var m = measures.First(x => x.Id == $"{g.Key}/{kv.Key}" && x.Format == "STEP");
                    var mi = measures.FirstOrDefault(x => x.Id == $"{g.Key}/{kv.Key}" && x.Format == "IGES");
                    string ann = $"[{row.LeftCut} + {row.RightCut}]";
                    var kinds = $"{m.EndA.Kind}({string.Join(",", m.EndA.Angles.Select(a => a.ToString("F2")))}) / " +
                                $"{m.EndB.Kind}({string.Join(",", m.EndB.Angles.Select(a => a.ToString("F2")))})";
                    Console.WriteLine($"  {m.Id}  CSV {ann,-24} measured STEP: {kinds}");
                    if (!string.IsNullOrEmpty(m.EndA.Note) || !string.IsNullOrEmpty(m.EndB.Note))
                        Console.WriteLine($"        STEP notes: A[{m.EndA.Note}] B[{m.EndB.Note}]");
                    if (mi is not null)
                        Console.WriteLine($"        measured IGES: {mi.EndA.Kind}({string.Join(",", mi.EndA.Angles.Select(a => a.ToString("F2")))}) / " +
                                          $"{mi.EndB.Kind}({string.Join(",", mi.EndB.Angles.Select(a => a.ToString("F2")))})");
                    if (mi is not null && (!string.IsNullOrEmpty(mi.EndA.Note) || !string.IsNullOrEmpty(mi.EndB.Note)))
                        Console.WriteLine($"        IGES notes: A[{mi.EndA.Note}] B[{mi.EndB.Note}]");

                    // B9: annotation <-> measured agreement under the documented convention
                    var csvVals = new List<double>();
                    foreach (var tok in (row.LeftCut + "+" + row.RightCut).Split('+'))
                        if (double.TryParse(tok.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double bv))
                            csvVals.Add(Math.Abs(90 - bv) % 90.0);
                    csvVals.Sort();
                    var meas = CutAngleSet(m); meas.Sort();
                    bool ok = csvVals.Count == meas.Count &&
                              csvVals.Zip(meas, (x, y) => Math.Abs(x - y) <= 0.05).All(z => z);
                    Check($"B9 {m.Id}: CSV annotations match measured cut geometry (saw β ↔ normal |90-β|, set)", ok,
                        $"csv mapped [{string.Join(",", csvVals.Select(v => v.ToString("F2")))}] vs measured [{string.Join(",", meas.Select(v => v.ToString("F2")))}]");
                }

            // P6 deep dive (explicit)
            P6DeepDive(measures);

            // Task 11 — source-vs-recovery discrepancy provenance
            Task11Provenance(measures);

            // Task 10 runs in the isolated `pairdemo` mode (own process, own log):
            // the demo drives many native distance calls and must not risk this results log.
            Console.WriteLine("\n===== TASK 10: complementary angled-cut pair =====");
            Console.WriteLine("  NOT in this log — run `dotnet run -c Release -- pairdemo` (spike_log_pairdemo.txt).");
            Console.WriteLine("  [NOT TESTED in this run] Task 10 isolated from the results pipeline by design");

            return Summary();
        }

        // ── Task A helpers ───────────────────────────────────────────────────

        private static string FindDesktop()
        {
            var di = new DirectoryInfo(AppContext.BaseDirectory);
            while (di is not null && !string.Equals(di.Name, "TPNA_V2", StringComparison.OrdinalIgnoreCase)) di = di.Parent!;
            return di is null ? @"C:\Users\Berke\Desktop" : di.Parent!.FullName;
        }

        private static int CountFiles(string dir, string pattern)
            => Directory.Exists(dir) ? Directory.GetFiles(dir, pattern).Length : 0;

        private static List<CsvRow> ParseCsv(string path)
        {
            var rows = new List<CsvRow>();
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim('\uFEFF', '\r', ' ');
                if (line.Length == 0 || line.StartsWith("File Name")) continue;
                var c = line.Split(',');
                if (c.Length < 6) continue;
                rows.Add(new CsvRow
                {
                    Name = c[0].Trim(),
                    Profile = c[1].Trim(),
                    Qty = int.TryParse(c[2].Trim(), out int q) ? q : 0,
                    NominalLength = double.TryParse(c[3].Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double l) ? l : double.NaN,
                    LeftCut = c[4].Trim(),
                    RightCut = c[5].Trim(),
                });
            }
            return rows;
        }

        // ── measurement core ─────────────────────────────────────────────────

        /// <summary>Bisect hook: env GEOMREC_STOP=&lt;tag&gt; stops the run at the tagged seam (popup investigation).</summary>
        private static bool BisectStop(string tag)
        {
            if (Environment.GetEnvironmentVariable("GEOMREC_STOP") != tag) return false;
            Console.WriteLine($"BISECT-STOP at {tag}");
            return true;
        }

        /// <summary>Forces the Occt module load at this point (its JIT runs only when called).</summary>
        private static void EarlyOcctTouch()
        {
            var p = new gp_Pnt(0, 0, 0);
            Console.WriteLine($"[EARLY] Occt touched @ {DateTime.UtcNow:HH:mm:ss.fff}Z (p=({p.X},{p.Y},{p.Z}))");
        }

        private static PartMeasure MeasurePart(string id, string path, string fmt)
        {
            if (Environment.GetEnvironmentVariable("INITPROBE") == "1")
                Console.WriteLine($"[INITPROBE] MeasurePart({id} {fmt}) entry @ {DateTime.UtcNow:HH:mm:ss.fff}Z: {OcctLoadState()}");
            var m = new PartMeasure { Id = id, Path = path, Format = fmt };
            if (Environment.GetEnvironmentVariable("INITPROBE") == "1")
                Console.WriteLine($"[INITPROBE] MeasurePart after alloc @ {DateTime.UtcNow:HH:mm:ss.fff}Z: {OcctLoadState()}");
            var imp = ImportReport($"[G] {id} {fmt}", path);
            if (BisectStop("import1")) return m;
            m.ReadOk = imp.Shape is not null && !imp.Shape.IsNull;
            m.Units = fmt == "IGES" ? ParseIgesGlobalUnits(path).Name : ParseStepUnits(path);
            m.NbSolids = imp.NbSolids;
            m.NbShells = imp.NbShells;
            m.NbFaces = imp.NbFaces;
            m.Valid = imp.IsValid;
            if (!m.ReadOk) return m;

            TopoDS_Shape solid;
            if (imp.NbSolids >= 1)
            {
                solid = FirstSolid(imp.Shape);
            }
            else
            {
                // IGES free faces -> recovery (Task B5); ORIGINAL INPUT UNTOUCHED
                m.PreSewFaceSigs = FaceSignatures(imp.Shape);
                solid = RecoverSolid(imp.Shape, out m.SewTol, out bool recOk);
                m.UsedSewing = recOk;
                if (!recOk || solid.IsNull)
                {
                    m.ReadOk = false;
                    return m;
                }
                m.NbSolids = 1;   // verified recovery: one closed, valid solid
            }

            m.NbFaces = Count(solid, TopAbs_ShapeEnum.TopAbs_FACE);
            if (BisectStop("solid1")) return m;
            m.Valid = new BRepCheck_Analyzer(solid).IsValid();
            var props = new GProp_GProps();
            BRepGProp.VolumeProperties(solid, out props, true);
            m.Volume = Math.Abs(props.Mass);
            m.FaceSigs = FaceSignatures(solid);

            // axis from planar-face normal cross products (all fixtures are prismatic tubes)
            m.Axis = DetectAxis(solid, out m.AxisWeight);

            // longitudinal extent from vertices
            double tMin = double.MaxValue, tMax = double.MinValue;
            var exV = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_VERTEX);
            while (exV.More)
            {
                var p = BRep_Tool.Pnt((TopoDS_Vertex)exV.Current);
                double t = p.X * m.Axis.X + p.Y * m.Axis.Y + p.Z * m.Axis.Z;
                tMin = Math.Min(tMin, t); tMax = Math.Max(tMax, t);
                exV.Next();
            }
            m.Length = tMax - tMin;

            // COM is on the section-centroid line for constant-section parts
            var com = props.CentreOfMass;
            double comT = com.X * m.Axis.X + com.Y * m.Axis.Y + com.Z * m.Axis.Z;

            // sections at interior stations, away from cut ends
            foreach (var (frac, dims, walls) in new[] { (0.25, m.SectDims1, m.SectWalls1), (0.60, m.SectDims2, m.SectWalls2) })
            {
                double t = tMin + frac * (tMax - tMin);
                var ctr = new gp_Pnt(com.X + m.Axis.X * (t - comT), com.Y + m.Axis.Y * (t - comT), com.Z + m.Axis.Z * (t - comT));
                MeasureSection(solid, ctr, m.Axis, dims, walls, out double profAngle, out string family, frac < 0.5 ? "0.25L" : "0.60L");
                m.SectAngleDeg = profAngle;
                m.SectFamily = family;
            }

            if (BisectStop("measure1")) return m;
            // cut ends
            AnalyzeEnds(solid, m.Axis, tMin, tMax, m.EndA, m.EndB);
            return m;
        }

        /// <summary>Conservative IGES free-face recovery (same ladder as the I2 pipeline).</summary>
        private static TopoDS_Shape RecoverSolid(TopoDS_Shape imported, out double usedTol, out bool ok)
        {
            usedTol = 0;
            ok = false;
            foreach (double tol in new[] { 1e-6, 1e-5, 1e-4, 1e-3 })
            {
                var sewing = new BRepBuilderAPI_Sewing(tol);
                sewing.Add(imported);
                sewing.Perform();
                var res = sewing.SewedShape;
                if (res.IsNull) continue;
                int nShells = Count(res, TopAbs_ShapeEnum.TopAbs_SHELL);
                var shell = nShells == 1 ? FirstOf(res, TopAbs_ShapeEnum.TopAbs_SHELL) : null;
                if (shell is null) continue;
                if (FreeEdgeCount(shell) != 0) continue;
                var mk = new BRepBuilderAPI_MakeSolid((TopoDS_Shell)shell);
                var solid = mk.Solid;
                if (solid.IsNull) continue;
                var props = new GProp_GProps();
                BRepGProp.VolumeProperties(solid, out props, true);
                if (props.Mass < 0) { solid.Reverse(); BRepGProp.VolumeProperties(solid, out props, true); }
                if (props.Mass <= 0) continue;
                usedTol = tol;
                ok = true;
                return solid;
            }
            return null!;
        }

        /// <summary>Axis = majority direction of cross products of non-parallel planar face normals, area weighted.</summary>
        private static (double X, double Y, double Z) DetectAxis(TopoDS_Shape solid, out double weight)
        {
            var normals = new List<(double X, double Y, double Z, double Area)>();
            var ex = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_FACE);
            while (ex.More)
            {
                if (TryFacePlane(ex.Current, out var n, out double res, out double area) && res < 1e-4)
                    normals.Add((n.X, n.Y, n.Z, area));
                ex.Next();
            }
            var votes = new List<(double X, double Y, double Z, double W)>();
            for (int i = 0; i < normals.Count; i++)
                for (int j = i + 1; j < normals.Count; j++)
                {
                    double cx = normals[i].Y * normals[j].Z - normals[i].Z * normals[j].Y;
                    double cy = normals[i].Z * normals[j].X - normals[i].X * normals[j].Z;
                    double cz = normals[i].X * normals[j].Y - normals[i].Y * normals[j].X;
                    double len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
                    if (len < 0.1) continue;                 // near-parallel normals: no axis info
                    cx /= len; cy /= len; cz /= len;
                    if (cx < -1e-9 || (Math.Abs(cx) <= 1e-9 && (cy < -1e-9 || (Math.Abs(cy) <= 1e-9 && cz < 0))))
                    { cx = -cx; cy = -cy; cz = -cz; }        // canonical sign
                    // accumulate into existing bucket or new
                    int best = -1;
                    for (int k = 0; k < votes.Count; k++)
                        if (votes[k].X * cx + votes[k].Y * cy + votes[k].Z * cz > 0.99995) { best = k; break; }
                    double w = normals[i].Area * normals[j].Area;
                    if (best >= 0)
                        votes[best] = (votes[best].X, votes[best].Y, votes[best].Z, votes[best].W + w);
                    else
                        votes.Add((cx, cy, cz, w));
                }
            if (votes.Count == 0) { weight = 0; return (1, 0, 0); }
            var win = votes.OrderByDescending(v => v.W).First();
            weight = win.W;
            return (win.X, win.Y, win.Z);
        }

        /// <summary>Cross-section via classifier rays in the plane ⊥ axis at ctr.</summary>
        private static void MeasureSection(TopoDS_Shape solid, gp_Pnt ctr, (double X, double Y, double Z) axis,
            double[] dims, double[] walls, out double profileAngle, out string family, string label)
        {
            // plane basis u,v ⊥ axis
            var u = Orthonormal(axis);
            var v = Cross(axis, u);
            var cls = new BRepClass3d_SolidClassifier(solid);
            const int N = 360;
            var outer = new double[N];
            var inner = new double[N];
            for (int i = 0; i < N; i++)
            {
                double th = i * 2 * Math.PI / N;
                double dirX = Math.Cos(th) * u.X + Math.Sin(th) * v.X;
                double dirY = Math.Cos(th) * u.Y + Math.Sin(th) * v.Y;
                double dirZ = Math.Cos(th) * u.Z + Math.Sin(th) * v.Z;
                // transitions along the ray from the section centroid (in the hollow core)
                var tr = RayTransitions(cls, ctr, dirX, dirY, dirZ, 60.0);
                if (tr.Count == 0) { inner[i] = 60; outer[i] = 60; continue; }
                bool startsIn = InMaterial(cls, ctr, dirX, dirY, dirZ, 0.0);
                if (startsIn) { inner[i] = 0; outer[i] = tr[0]; }          // solid profile
                else { inner[i] = tr.Count >= 1 ? tr[0] : 60; outer[i] = tr.Count >= 2 ? tr[1] : 60; }
            }
            // profile orientation + dims: widths via the support function w(θ)=r(θ)+r(θ+180°)
            // — independent of any offset between the ray origin and the true section center
            // (mitered ends shift the solid's COM off the full-section centroid line).
            var wOut = new double[N];
            var wIn = new double[N];
            for (int i = 0; i < N; i++)
            {
                int opp = (i + N / 2) % N;
                wOut[i] = outer[i] + outer[opp];
                wIn[i] = inner[i] + inner[opp];
            }
            double maxW = wOut.Max(), minW = wOut.Min();
            bool round = (maxW - minW) / Math.Max(maxW, 1e-9) < 0.02;
            profileAngle = 0;
            if (round)
            {
                family = "ROUND";
                dims[0] = dims[1] = wOut.Average();
                walls[0] = walls[1] = (wOut.Average() - wIn.Average()) / 2;
            }
            else
            {
                // two perpendicular minima of the outer width = profile axes (face normals)
                int i1 = Array.IndexOf(wOut, minW);
                double best2 = double.MaxValue; int j1 = 0;
                for (int j = 0; j < N; j++)
                {
                    double dot = Math.Cos((j - i1) * 2 * Math.PI / N);
                    if (Math.Abs(dot) > 0.05) continue;       // want perpendicular
                    if (wOut[j] < best2) { best2 = wOut[j]; j1 = j; }
                }
                dims[0] = wOut[i1]; dims[1] = wOut[j1];
                walls[0] = (wOut[i1] - wIn[i1]) / 2; walls[1] = (wOut[j1] - wIn[j1]) / 2;
                family = Math.Abs(dims[0] - dims[1]) <= 0.5 ? "SQUARE" : "RECT";
                profileAngle = i1 * 2 * Math.PI / N * 180 / Math.PI;
                if (profileAngle > 90) profileAngle -= 180;
            }
            Console.WriteLine($"      section {label}: {family} {dims[0]:F4}x{dims[1]:F4} wall {walls[0]:F4}/{walls[1]:F4} " +
                              $"(wOuter {minW:F3}..{maxW:F3}, angle {profileAngle:F2}°)");
        }

        /// <summary>Scan the ray from ctr and return every material boundary crossing radius.</summary>
        private static List<double> RayTransitions(BRepClass3d_SolidClassifier cls, gp_Pnt ctr,
            double dx, double dy, double dz, double rMax)
        {
            var list = new List<double>();
            double prevR = 0;
            bool prevState = InMaterial(cls, ctr, dx, dy, dz, 0);
            const double step = 1.0;
            for (double r = step; r <= rMax && list.Count < 2; r += step)
            {
                bool st = InMaterial(cls, ctr, dx, dy, dz, r);
                if (st != prevState)
                {
                    double lo = prevR, hi = r;
                    for (int it = 0; it < 40; it++)
                    {
                        double mid = (lo + hi) / 2;
                        if (InMaterial(cls, ctr, dx, dy, dz, mid) == prevState) lo = mid; else hi = mid;
                    }
                    list.Add((lo + hi) / 2);
                    prevState = st;
                }
                prevR = r;
            }
            return list;
        }

        private static bool InMaterial(BRepClass3d_SolidClassifier cls, gp_Pnt ctr,
            double dx, double dy, double dz, double r)
        {
            var p = new gp_Pnt(ctr.X + dx * r, ctr.Y + dy * r, ctr.Z + dz * r);
            cls.Perform(p, 1e-7);
            return cls.State == TopAbs_State.TopAbs_IN;
        }

        private static (double X, double Y, double Z) Orthonormal((double X, double Y, double Z) a)
        {
            var tmp = Math.Abs(a.X) < 0.9 ? (1, 0, 0) : (0, 1, 0);
            var c = Cross(a, tmp);
            double len = Math.Sqrt(c.X * c.X + c.Y * c.Y + c.Z * c.Z);
            return (c.X / len, c.Y / len, c.Z / len);
        }

        private static string ParseStepUnits(string path)
        {
            foreach (var line in File.ReadLines(path).Take(400))
            {
                if (line.Contains("SI_UNIT(.MILLI.,.METRE.)") || line.Contains("SI_UNIT(.MILLI., .METRE.)")) return "MM";
                if (line.Contains("SI_UNIT($,.METRE.)") || line.Contains("SI_UNIT($, .METRE.)")) return "M";
                if (line.Contains("CONVERSION_BASED_UNIT")) return "CONVERSION_BASED (see log)";
            }
            return "UNKNOWN (see log)";
        }

        private static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b)
            => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        /// <summary>Surface-based planarity (Phase-0 correction item 3): is the face's
        /// underlying surface a true plane? If so, report the SURFACE plane normal and the
        /// max vertex distance to that plane (vertex noise is diagnostic only — it does not
        /// make a Geom_Plane surface non-planar).</summary>
        private static bool FaceSurfacePlane(TopoDS_Shape face,
            out (double X, double Y, double Z) normal, out double vertexResidual, out string surfType)
        {
            normal = default; vertexResidual = 0; surfType = "?";
            try
            {
                var surf = BRep_Tool.Surface((TopoDS_Face)face);
                if (surf is null) return false;
                // Occt.NET wraps native handles in base-typed managed objects; the runtime
                // subclass identity needs the explicit DownCast(IntPtr) (probe-verified API).
                var pl = surf as Geom_Plane ?? Geom_Plane.DownCast(surf.NativeInstancePtr);
                if (pl is null || pl.IsNULL)
                {
                    surfType = surf.GetType().Name;
                    return false;
                }
                surfType = "Geom_Plane";
                var pos = pl.Position;
                var d = pos.Direction;
                normal = (d.X, d.Y, d.Z);
                var loc = pos.Location;
                double worst = 0;
                var exV = new TopExp_Explorer(face, TopAbs_ShapeEnum.TopAbs_VERTEX);
                while (exV.More)
                {
                    var p = BRep_Tool.Pnt((TopoDS_Vertex)exV.Current);
                    double dev = Math.Abs((p.X - loc.X) * d.X + (p.Y - loc.Y) * d.Y + (p.Z - loc.Z) * d.Z);
                    worst = Math.Max(worst, dev);
                    exV.Next();
                }
                vertexResidual = worst;
                return true;
            }
            catch { return false; }
        }

        // ── end-cut analysis ─────────────────────────────────────────────────

        private static bool TryFacePlane(TopoDS_Shape face, out (double X, double Y, double Z) normal,
            out double residual, out double area)
        {
            normal = (0, 0, 0); residual = double.MaxValue; area = 0;
            var pts = new List<gp_Pnt>();
            var ex = new TopExp_Explorer(face, TopAbs_ShapeEnum.TopAbs_VERTEX);
            while (ex.More) { pts.Add(BRep_Tool.Pnt((TopoDS_Vertex)ex.Current)); ex.Next(); }
            pts = pts.GroupBy(p => (Math.Round(p.X, 6), Math.Round(p.Y, 6), Math.Round(p.Z, 6)))
                     .Select(g => g.First()).ToList();
            if (pts.Count < 3) return false;
            var props = new GProp_GProps();
            BRepGProp.SurfaceProperties(face, out props);
            area = props.Mass;
            // plane through first 3 non-collinear points
            var p0 = pts[0];
            (double X, double Y, double Z) e1 = default, e2 = default;
            int i1 = -1, i2 = -1;
            for (int i = 1; i < pts.Count; i++)
            {
                e1 = (pts[i].X - p0.X, pts[i].Y - p0.Y, pts[i].Z - p0.Z);
                if (Norm(e1) > 1e-9) { i1 = i; break; }
            }
            if (i1 < 0) return false;
            for (int i = i1 + 1; i < pts.Count; i++)
            {
                var v = (pts[i].X - p0.X, pts[i].Y - p0.Y, pts[i].Z - p0.Z);
                var c = Cross(e1, v);
                if (Norm(c) > 1e-9 * Norm(e1)) { e2 = v; i2 = i; break; }
            }
            if (i2 < 0) return false;
            var n = Cross(e1, e2);
            double nlen = Norm(n);
            if (nlen < 1e-12) return false;
            normal = (n.X / nlen, n.Y / nlen, n.Z / nlen);
            double worst = 0;
            foreach (var p in pts)
            {
                double d = Math.Abs((p.X - p0.X) * normal.X + (p.Y - p0.Y) * normal.Y + (p.Z - p0.Z) * normal.Z);
                worst = Math.Max(worst, d);
            }
            residual = worst;
            return true;
        }

        private static double Norm((double X, double Y, double Z) v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

        private static void AnalyzeEnds(TopoDS_Shape solid, (double X, double Y, double Z) axis,
            double tMin, double tMax, EndCut endA, EndCut endB)
        {
            double span = tMax - tMin;
            var ex = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_FACE);
            while (ex.More)
            {
                var f = ex.Current;
                var props = new GProp_GProps();
                BRepGProp.SurfaceProperties(f, out props);
                var c = props.CentreOfMass;
                double t = c.X * axis.X + c.Y * axis.Y + c.Z * axis.Z;
                // end-cut faces must lie in an END region — mid-part faces (e.g. long walls
                // that fit as garbage "planes" in IGES) are not cut candidates at all
                bool nearA = t <= tMin + 0.25 * span;
                bool nearB = t >= tMax - 0.25 * span;
                if (!nearA && !nearB) { ex.Next(); continue; }
                if (TryFacePlane(f, out var n, out double res, out double area))
                {
                    // Phase-0 correction item 3: planarity comes from the face's ACTUAL surface
                    // first (a face on a Geom_Plane is planar regardless of vertex noise). The
                    // 1e-3 vertex gate is kept unchanged as the fallback for other surfaces.
                    bool surfacePlane = FaceSurfacePlane(f, out var sn, out var sres, out _);
                    if (surfacePlane) { n = sn; res = sres; }
                    double dot = Math.Abs(n.X * axis.X + n.Y * axis.Y + n.Z * axis.Z);
                    if (dot >= 0.05)   // face not parallel to axis -> a cut face candidate
                    {
                        double ang = Math.Acos(Math.Min(1, dot)) * 180 / Math.PI;
                        var cf = new CutFace { Area = area, Station = t, Normal = n, AngleDeg = ang, PlanarityResidual = res, Planar = surfacePlane || res < 1e-3 };
                        if (nearA && !nearB) endA.Faces.Add(cf);
                        else if (nearB && !nearA) endB.Faces.Add(cf);
                        else if (t - tMin <= tMax - t) endA.Faces.Add(cf);
                        else endB.Faces.Add(cf);
                    }
                }
                ex.Next();
            }
            ClassifyEnd(endA, axis);
            ClassifyEnd(endB, axis);
        }

        private static void ClassifyEnd(EndCut e, (double X, double Y, double Z) axis)
        {
            if (e.Faces.Count == 0) { e.Kind = "REVIEW_REQUIRED"; e.Note = "no cut face found"; return; }
            var planar = e.Faces.Where(f => f.Planar).ToList();
            int nonPlanar = e.Faces.Count - planar.Count;
            if (planar.Count == 0)
            {
                e.Kind = "REVIEW_REQUIRED";
                e.Note = "no planar cut face; non-planar residuals: " + string.Join("/", e.Faces.Select(f => f.PlanarityResidual.ToString("E2")));
                return;
            }
            // cluster planar normals
            var clusters = new List<(double X, double Y, double Z)>();
            foreach (var f in planar)
            {
                int best = -1; double bestDot = 0;
                for (int i = 0; i < clusters.Count; i++)
                {
                    double d = Math.Abs(f.Normal.X * clusters[i].X + f.Normal.Y * clusters[i].Y + f.Normal.Z * clusters[i].Z);
                    if (d > bestDot) { bestDot = d; best = i; }
                }
                if (best < 0 || bestDot < Math.Cos(0.5 * Math.PI / 180))
                    clusters.Add(f.Normal);
            }
            foreach (var n in clusters)
                e.Angles.Add(Math.Acos(Math.Min(1, Math.Abs(n.X * axis.X + n.Y * axis.Y + n.Z * axis.Z))) * 180 / Math.PI);
            e.Angles.Sort();
            if (clusters.Count == 1)
            {
                double a = e.Angles[0];
                e.Kind = a < 0.5 ? "SQUARE_CUT" : "MITER_CUT";
                if (a < 0.5) e.Angles = new List<double> { 0.0 };
            }
            else
            {
                e.Kind = "COMPLEX_CUT";
                e.Note = $"{clusters.Count} distinct plane orientations ({planar.Count} planar faces), " +
                         $"areas=[{string.Join(", ", planar.Select(f => f.Area.ToString("F1")))}]";
            }
            if (nonPlanar > 0) e.Note += $"; ignored {nonPlanar} non-planar non-cut candidate(s)";
        }

        private static bool EndCutsCompatible(PartMeasure a, PartMeasure b)
        {
            bool KindOk(EndCut x, EndCut y)
            {
                if (x.Kind != y.Kind) return false;
                if (x.Kind == "COMPLEX_CUT") return x.Angles.Count == y.Angles.Count &&
                    x.Angles.Zip(y.Angles, (p, q) => Math.Abs(p - q) <= 0.5).All(z => z);
                return x.Angles.Zip(y.Angles, (p, q) => Math.Abs(p - q) <= 0.5).All(z => z);
            }
            return (KindOk(a.EndA, b.EndA) && KindOk(a.EndB, b.EndB)) ||
                   (KindOk(a.EndA, b.EndB) && KindOk(a.EndB, b.EndA));
        }

        private static List<double> CutAngleSet(PartMeasure m)
        {
            var l = new List<double>();
            l.AddRange(m.EndA.Angles);
            l.AddRange(m.EndB.Angles);
            l.Sort();
            return l;
        }

        /// <summary>Grouping compatibility at the PRODUCT tolerance (PRD v1.1 §3): width, height
        /// and wall thickness must EACH match within the fixed 0.05 mm. Matching dimensions are
        /// necessary but not sufficient for matching shapes (PRD §4).</summary>
        private static bool DimMatch005(double w, double h, double wall, double w2, double h2, double wall2)
            => Math.Abs(w - w2) <= 0.05 && Math.Abs(h - h2) <= 0.05 && Math.Abs(wall - wall2) <= 0.05;

        private static bool DimMatch(PartMeasure m, double d1, double d2, double wall)
        {
            var d = m.SectDims1.OrderByDescending(x => x).ToArray();
            var e = Math.Max(Math.Abs(d[0] - Math.Max(d1, d2)), Math.Abs(d[1] - Math.Min(d1, d2)));
            return e <= 0.5 && Math.Abs(m.SectWalls1[0] - wall) <= 0.3 && Math.Abs(m.SectWalls1[1] - wall) <= 0.3;
        }

        // ── P6 complex-cut deep dive ─────────────────────────────────────────

        private static void P6DeepDive(List<PartMeasure> measures)
        {
            Console.WriteLine("\n===== P6-40x60x3.2 explicit end-cut inspection (CSV right end '54.14 + 35.86') =====");
            foreach (var fmt in new[] { "STEP", "IGES" })
            {
                var m = measures.FirstOrDefault(x => x.Id == "RECT/P6" && x.Format == fmt);
                if (m is null) { Console.WriteLine($"  [{fmt}] not measured"); continue; }
                Console.WriteLine($"  [{fmt}] ends: A={m.EndA.Kind} angles=[{string.Join(", ", m.EndA.Angles.Select(a => a.ToString("F3")))}] " +
                                  $"B={m.EndB.Kind} angles=[{string.Join(", ", m.EndB.Angles.Select(a => a.ToString("F3")))}]");
                foreach (var (lbl, e) in new[] { ("endA", m.EndA), ("endB", m.EndB) })
                    foreach (var f in e.Faces)
                        Console.WriteLine($"      {lbl} face: area={f.Area:F2} mm² normal-angle-vs-axis={f.AngleDeg:F3}° " +
                                          $"planar={f.Planar} residual={f.PlanarityResidual:E2} station={f.Station:F2}");
                var verdict = (m.EndA.Kind == "COMPLEX_CUT" || m.EndB.Kind == "COMPLEX_CUT") ? "COMPLEX_CUT"
                            : (m.EndA.Kind == "REVIEW_REQUIRED" || m.EndB.Kind == "REVIEW_REQUIRED") ? "REVIEW_REQUIRED" : "SINGLE_PLANE";
                Console.WriteLine($"      -> classifier verdict: {verdict} (no single-angle classification forced)");
            }
            var ms = measures.FirstOrDefault(x => x.Id == "RECT/P6" && x.Format == "STEP");
            var mi = measures.FirstOrDefault(x => x.Id == "RECT/P6" && x.Format == "IGES");
            if (ms is not null && mi is not null)
            {
                bool agree = EndCutsCompatible(ms, mi);
                Check("P6 STEP and IGES agree on the right-end cut structure", agree,
                    $"STEP {ms.EndA.Kind}/{ms.EndB.Kind} vs IGES {mi.EndA.Kind}/{mi.EndB.Kind}; " +
                    $"angle sets STEP [{string.Join(", ", CutAngleSet(ms).Select(a => a.ToString("F3")))}] " +
                    $"IGES [{string.Join(", ", CutAngleSet(mi).Select(a => a.ToString("F3")))}]");
                bool complex = ms.EndA.Kind == "COMPLEX_CUT" || ms.EndB.Kind == "COMPLEX_CUT" ||
                               mi.EndA.Kind == "COMPLEX_CUT" || mi.EndB.Kind == "COMPLEX_CUT";
                Check("P6 complex right end identified without forcing a single-angle class", complex,
                    "annotation '54.14 + 35.86' treated as text; measured cut faces reported individually above");
            }
        }

        // ── Task-3 correction — RECT/P4 IGES end-B cut-face surface geometry ──

        private sealed class SurfEntity
        {
            public int De; public int Type;
            public (double X, double Y, double Z) Normal;    // declared (108) or pole-fitted (128) plane normal
            public double D;                                  // plane offset: Normal·X = D
            public double PoleResidual = double.MaxValue;    // poles vs their fitted plane (0 for a declared 108 plane)
            public bool Planar;
        }

        /// <summary>IGES parameter-field tokenizer: this writer right-justifies numbers inside
        /// the P-data and pads 64-char chunks with spaces, so tokens may carry internal/leading
        /// spaces — strip all spaces, drop empties, accept D-exponents.</summary>
        private static double[] IgesNums(string raw) =>
            raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
               .Select(t => t.Replace(" ", "").Replace("\t", ""))
               .Where(t => t.Length > 0)
               .Select(t => double.Parse(t.Replace('D', 'E').Replace('d', 'E'), System.Globalization.CultureInfo.InvariantCulture))
               .ToArray();

        /// <summary>Parse the IGES entity graph from SOURCE TEXT: every trimmed surface (DE 144)
        /// and its underlying surface entity (108 Plane / 120 Surface of Revolution / 128 Rational
        /// B-Spline Surface). For 108 the plane coefficients are the surface; for 128 the poles'
        /// coplanarity decides whether the underlying surface is exactly planar. This is the
        /// underlying cut-face SURFACE geometry — independent of vertex/edge representation noise.</summary>
        private static List<SurfEntity> IgesSurfaceEvidence(string path, out int n144, out int n120, out int n128, out int n108)
        {
            n144 = n120 = n128 = n108 = 0;
            var deType = new Dictionary<int, int>();
            var pdData = new Dictionary<int, string>();
            var lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                var ln = lines[i];
                if (ln.Length < 73) continue;
                if (ln[72] == 'D')
                {
                    int seq = int.Parse(ln.Substring(73, 7).Trim());
                    if (seq % 2 == 1)
                    {
                        int type = int.Parse(ln.Substring(0, 8).Trim());
                        deType[seq] = type;   // field 14 (PD count) is blank in some writers — unused; P data is grouped by DE pointer below
                    }
                }
                else if (ln[72] == 'P')
                {
                    int dePtr = int.Parse(ln.Substring(65, 7).Trim());
                    pdData.TryGetValue(dePtr, out var acc);
                    pdData[dePtr] = (acc ?? "") + ln.Substring(0, 64);
                }
            }
            var result = new List<SurfEntity>();
            var surfaceDes = new HashSet<int>();
            foreach (var kv in deType)
            {
                if (kv.Value != 144) continue;
                n144++;
                if (!pdData.TryGetValue(kv.Key, out var pd)) continue;
                var p = IgesNums(pd);
                if (p.Length >= 2) surfaceDes.Add((int)p[1]);
            }
            foreach (int de in surfaceDes.OrderBy(x => x))
            {
                deType.TryGetValue(de, out int type);
                if (!pdData.TryGetValue(de, out var pd)) continue;
                var p = IgesNums(pd);
                var se = new SurfEntity { De = de, Type = type };
                if (type == 108 && p.Length >= 5)
                {
                    n108++;
                    double nrm = Math.Sqrt(p[1] * p[1] + p[2] * p[2] + p[3] * p[3]);
                    se.Normal = (p[1] / nrm, p[2] / nrm, p[3] / nrm);
                    se.D = p[4] / nrm;
                    se.PoleResidual = 0; se.Planar = true;    // declared plane (Ax+By+Cz=D)
                }
                else if (type == 120) n120++;
                else if (type == 128 && p.Length >= 11)
                {
                    n128++;
                    int K1 = (int)p[1], K2 = (int)p[2], M1 = (int)p[3], M2 = (int)p[4];
                    // params: 128, K1, K2, M1, M2, 5 props, U knots, V knots, weights, poles(triples)
                    int idx = 10 + (K1 + M1 + 2) + (K2 + M2 + 2);    // after the five property values
                    int nPole = (K1 + 1) * (K2 + 1);
                    idx += nPole;                                     // skip weights
                    var poles = new List<(double X, double Y, double Z)>();
                    for (int k = 0; k < nPole && idx + 3 * k + 2 < p.Length; k++)
                        poles.Add((p[idx + 3 * k], p[idx + 3 * k + 1], p[idx + 3 * k + 2]));
                    if (poles.Count >= 3)
                    {
                        var u = (X: poles[1].X - poles[0].X, Y: poles[1].Y - poles[0].Y, Z: poles[1].Z - poles[0].Z);
                        var v = (X: poles[2].X - poles[0].X, Y: poles[2].Y - poles[0].Y, Z: poles[2].Z - poles[0].Z);
                        var nn = Cross(u, v);
                        double nrm = Math.Sqrt(nn.X * nn.X + nn.Y * nn.Y + nn.Z * nn.Z);
                        if (nrm > 1e-12)
                        {
                            nn = (nn.X / nrm, nn.Y / nrm, nn.Z / nrm);
                            double worst = 0;
                            foreach (var q in poles)
                                worst = Math.Max(worst, Math.Abs((q.X - poles[0].X) * nn.X + (q.Y - poles[0].Y) * nn.Y + (q.Z - poles[0].Z) * nn.Z));
                            se.Normal = nn;
                            se.D = poles[0].X * nn.X + poles[0].Y * nn.Y + poles[0].Z * nn.Z;
                            se.PoleResidual = worst;
                            se.Planar = worst <= 1e-6;   // b-spline poles coplanar to exporter precision => exactly planar
                        }
                    }
                }
                result.Add(se);
            }
            return result;
        }

        /// <summary>Phase-0 correction item 3: RECT/P4 IGES end B — the underlying cut-face
        /// SURFACE geometry versus the vertex-derived 0.0116 mm planarity residual. The 1e-3
        /// vertex gate is NOT loosened. REVIEW_REQUIRED is retained unless the cut is justified
        /// geometrically: the underlying surface must be an exactly planar surface whose normal
        /// agrees with the STEP twin's cut face. On justification the classification is lifted
        /// with the evidence recorded in the end note.</summary>
        private static void P4SurfaceInvestigation(List<PartMeasure> measures)
        {
            Console.WriteLine("\n===== TASK 3 correction: RECT/P4 IGES end-B cut-face surface geometry =====");
            Console.WriteLine("  (vertex-derived planarity residual was 1.16e-2 mm vs the 1e-3 gate — threshold NOT touched)");

            // STEP twin surface plane (wrapper reads it fine) + IGES face vertex statistics
            var info = new Dictionary<string, (bool sp, string surfType, double surfAngle, double vres, double vfit,
                                              double faceTol, double vtxTol, (double X, double Y, double Z) centroid,
                                              List<(double X, double Y, double Z)> verts)>();
            foreach (var fmt in new[] { "STEP", "IGES" })   // STEP twin FIRST: the IGES file analysis needs its surface angle
            {
                var m = measures.FirstOrDefault(x => x.Id == "RECT/P4" && x.Format == fmt);
                if (m is null) { Console.WriteLine($"  [{fmt}] not measured"); continue; }
                var imp = ImportReport($"[G3c] {m.Id}", m.Path);
                TopoDS_Shape solid = null;
                try { solid = FirstSolid(imp.Shape); } catch { }   // raw IGES has no solids
                if (solid is null)
                {
                    var rec = RecoverSolid(imp.Shape, out _, out _);
                    try { solid = FirstSolid(rec); } catch { }
                }
                if (solid is null) { Console.WriteLine($"  [{fmt}] no solid available"); GC.KeepAlive(imp); continue; }
                var axis = DetectAxis(solid, out _);
                double tMin = double.MaxValue, tMax = double.MinValue;
                var exV = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_VERTEX);
                while (exV.More)
                {
                    var p = BRep_Tool.Pnt((TopoDS_Vertex)exV.Current);
                    double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
                    tMin = Math.Min(tMin, t); tMax = Math.Max(tMax, t);
                    exV.Next();
                }
                double span = tMax - tMin;
                var cands = new List<(TopoDS_Face f, double area, double station)>();
                var exF = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_FACE);
                while (exF.More)
                {
                    var f = (TopoDS_Face)exF.Current;
                    var propsF = new GProp_GProps();
                    BRepGProp.SurfaceProperties(f, out propsF, true);
                    var cf = propsF.CentreOfMass;
                    double t = cf.X * axis.X + cf.Y * axis.Y + cf.Z * axis.Z;
                    if (t >= tMax - 0.25 * span && TryFacePlane(f, out var n0, out _, out _) &&
                        Math.Abs(n0.X * axis.X + n0.Y * axis.Y + n0.Z * axis.Z) >= 0.05)
                        cands.Add((f, propsF.Mass, t));
                    exF.Next();
                }
                foreach (var c in cands.OrderByDescending(x => x.area))
                {
                    bool sp = FaceSurfacePlane(c.f, out var sn, out var vres, out var stype);
                    TryFacePlane(c.f, out var vn, out double vfit, out _);
                    double surfAng = sp ? Math.Acos(Math.Min(1, Math.Abs(sn.X * axis.X + sn.Y * axis.Y + sn.Z * axis.Z))) * 180 / Math.PI : -1;
                    double vtxAng = Math.Acos(Math.Min(1, Math.Abs(vn.X * axis.X + vn.Y * axis.Y + vn.Z * axis.Z))) * 180 / Math.PI;
                    double faceTol = BRep_Tool.Tolerance(c.f);
                    double vtxTolMax = 0;
                    var verts = new List<(double X, double Y, double Z)>();
                    var exT = new TopExp_Explorer(c.f, TopAbs_ShapeEnum.TopAbs_VERTEX);
                    while (exT.More)
                    {
                        var p = BRep_Tool.Pnt((TopoDS_Vertex)exT.Current);
                        verts.Add((p.X, p.Y, p.Z));
                        vtxTolMax = Math.Max(vtxTolMax, BRep_Tool.Tolerance((TopoDS_Vertex)exT.Current));
                        exT.Next();
                    }
                    var propsC = new GProp_GProps();
                    BRepGProp.SurfaceProperties(c.f, out propsC, true);
                    var cen = propsC.CentreOfMass;
                    Console.WriteLine($"  [{fmt}] end-B cut-face candidate: area={c.area:F2} mm² station={c.station:F2}");
                    Console.WriteLine($"        wrapper surface probe : type={stype}, readable plane = {sp}" +
                        (sp ? $", surface normal vs axis = {surfAng:F4}°" : " (wrapper returned no readable plane data)"));
                    Console.WriteLine($"        vertex-fit normal      : {vtxAng:F4}°, vertex-fit residual = {vfit:E3} mm (the 0.0116 figure)");
                    Console.WriteLine($"        face tolerance = {faceTol:E3} mm, max vertex tolerance = {vtxTolMax:E3} mm");
                    if (!info.ContainsKey(fmt))
                        info[fmt] = (sp, stype, surfAng, vres, vfit, faceTol, vtxTolMax, (cen.X, cen.Y, cen.Z), verts);
                }
                GC.KeepAlive(imp);
                if (fmt == "IGES")
                {
                    // ── the UNDERLYING surface geometry, read from the source file's entity graph ──
                    var surfEs = IgesSurfaceEvidence(m.Path, out int n144, out int n120, out int n128, out int n108);
                    Console.WriteLine($"  [IGES source file] {n144} trimmed surfaces (DE 144) over underlying surfaces: " +
                                      $"{n120} x Surface-of-Revolution (120), {n128} x Rational-B-Spline (128), {n108} x Plane (108)");
                    double twinAng = info.ContainsKey("STEP") ? info["STEP"].surfAngle : -1;
                    SurfEntity best = null; double bestPlaneDist = double.MaxValue;
                    foreach (var se in surfEs)
                    {
                        double ang = se.Planar ? Math.Acos(Math.Min(1, Math.Abs(se.Normal.X * axis.X + se.Normal.Y * axis.Y + se.Normal.Z * axis.Z))) * 180 / Math.PI : -1;
                        Console.WriteLine($"      DE {se.De,5} type {se.Type,4}: " +
                            (se.Planar ? $"plane interpretation, normal vs axis = {ang:F4}°, poles-vs-plane residual = {se.PoleResidual:E3} mm"
                                       : "not a plane interpretation (revolution or non-coplanar poles)"));
                        if (se.Planar && twinAng > 0 && Math.Abs(ang - twinAng) <= 0.01 && info.ContainsKey("IGES"))
                        {
                            var c = info["IGES"].centroid;
                            double pd = Math.Abs(c.X * se.Normal.X + c.Y * se.Normal.Y + c.Z * se.Normal.Z - se.D);
                            if (pd < bestPlaneDist) { bestPlaneDist = pd; best = se; }
                        }
                    }
                    info.TryGetValue("IGES", out var ig);
                    info.TryGetValue("STEP", out var st);
                    bool igPlane = best is not null && best.Planar;
                    double angDelta = igPlane && st.sp ? Math.Abs(
                        Math.Acos(Math.Min(1, Math.Abs(best.Normal.X * axis.X + best.Normal.Y * axis.Y + best.Normal.Z * axis.Z))) * 180 / Math.PI - st.surfAngle) : double.NaN;
                    double vtxVsSurface = double.MaxValue;
                    if (igPlane)
                    {
                        vtxVsSurface = 0;
                        foreach (var v in ig.verts)
                        {
                            double dev = Math.Abs(v.X * best.Normal.X + v.Y * best.Normal.Y + v.Z * best.Normal.Z - best.D);
                            vtxVsSurface = Math.Max(vtxVsSurface, dev);
                        }
                    }
                    double vtxBound = Math.Max(ig.faceTol, ig.vtxTol);
                    bool justified = igPlane && st.sp && angDelta <= 0.01 && best.PoleResidual <= 1e-6;
                    Console.WriteLine($"  verdict: underlying end-B cut surface = " +
                        (best is null ? "NOT identified as a plane in the source file" :
                         $"DE {best.De} (type {best.Type}), pole coplanarity residual = {best.PoleResidual:E3} mm (exact plane bound 1e-6)"));
                    if (igPlane)
                        Console.WriteLine($"      surface-normal vs STEP twin: {angDelta:F4}°; face vertices vs the surface plane: {vtxVsSurface:E3} mm " +
                                          $"(vs vertex-fit residual {ig.vfit:E3} mm; declared vertex tolerance {ig.vtxTol:E3} mm)");
                    Console.WriteLine(justified
                        ? "  -> JUSTIFIED geometrically: the underlying surface is an exactly planar surface at the measured " +
                          "orientation matching the STEP twin. The 0.0116 mm figure is VERTEX/EDGE representation noise on the " +
                          "trim boundary (the surface itself is exact). Classification lifted to MITER_CUT with this evidence " +
                          "recorded in the end note; the 1e-3 vertex gate remains unchanged."
                        : "  -> NOT justified: REVIEW_REQUIRED RETAINED; no forced cut angle (see numbers above).");
                    if (justified)
                    {
                        var mi = measures.First(x => x.Id == "RECT/P4" && x.Format == "IGES");
                        double srfAng = Math.Acos(Math.Min(1, Math.Abs(best.Normal.X * axis.X + best.Normal.Y * axis.Y + best.Normal.Z * axis.Z))) * 180 / Math.PI;
                        mi.EndB.Kind = "MITER_CUT";
                        mi.EndB.Angles = new List<double> { srfAng };
                        mi.EndB.Note = $"surface-justified: IGES DE {best.De} (type {best.Type}) poles coplanar {best.PoleResidual:E2} mm " +
                                       $"(exact plane), normal-vs-axis {srfAng:F4}°, matches STEP twin {angDelta:F2}°; " +
                                       $"vertex-fit residual {ig.vfit:E2} mm = trim-boundary noise vs vertex tolerance {ig.vtxTol:E2} mm; 1e-3 gate unchanged";
                    }
                    Check("RECT/P4 IGES end B: cut face justified from underlying surface geometry (exact plane, orientation matches STEP twin)",
                        justified,
                        best is null ? "no planar underlying surface identified in the IGES entity graph"
                        : $"surface DE {best.De} type {best.Type}, pole residual {best.PoleResidual:E3} mm (bound 1e-6), " +
                          $"normal-vs-axis match to STEP twin {angDelta:F4}° (tol 0.01), vertices-vs-surface {vtxVsSurface:E3} mm; " +
                          $"vertex-fit residual {ig.vfit:E3} mm — 1e-3 vertex gate unchanged");
                }
            }
        }

        // ── Task 11 — source-vs-recovery per-face provenance ─────────────────
        /// <summary>For every STEP/IGES pair, compare per-face (area, centroid) signatures
        /// RAW IGES-vs-STEP (source-export level) and recovered-IGES-vs-STEP (recovery level),
        /// so a cut-surface discrepancy is attributed to the right stage. Attribution text is
        /// 'consistent with data' language — never a confirmed root cause.</summary>
        private static void Task11Provenance(List<PartMeasure> measures)
        {
            Console.WriteLine("\n===== TASK 11: STEP-vs-IGES cut-surface discrepancy provenance =====");
            Console.WriteLine("  devPre  = per-face deviation of RAW IGES free faces vs the STEP twin (source-export level)");
            Console.WriteLine("  devPost = per-face deviation AFTER sewing recovery vs the STEP twin (recovery level)");
            Console.WriteLine("  attribution = consistency language only; root cause NOT claimed");

            void Judge(string label, double devPre, double devPost, string extra)
            {
                string attr = devPre <= 1e-3 && devPost <= 1e-3
                    ? "no significant face-level difference at either stage"
                    : devPre > 1e-3
                        ? "difference already present in the source export (consistent with data; root cause NOT confirmed)"
                        : "difference introduced during recovery (consistent with data; root cause NOT confirmed)";
                Check($"B11 {label}: per-face STEP-vs-IGES provenance classified",
                    devPre <= 1e-3 && devPost <= 1e-3,
                    $"devPre={devPre:E3} devPost={devPost:E3} {extra} — {attr}");
            }

            // (1) the 13 fixture pairs — signatures already collected during measurement
            foreach (var ms in measures.Where(x => x.Format == "STEP"))
            {
                var mi = measures.FirstOrDefault(x => x.Id == ms.Id && x.Format == "IGES");
                if (mi is null || mi.PreSewFaceSigs.Count == 0) continue;
                double devPre = CompareSignatures(mi.PreSewFaceSigs, ms.FaceSigs);
                double devPost = CompareSignatures(mi.FaceSigs, ms.FaceSigs);
                Judge(ms.Id, devPre, devPost, mi.UsedSewing ? $"(recovery tol={mi.SewTol:E1})" : "(no recovery needed)");
            }

            // (2) recheck the known Phase-0 discrepancy ('Pipe 26.9 X 3.2 - L = 800 - Miter Cut'
            //     0.44% per-face) and the rest of the v1 library, now with PRE-sew signatures
            string libIges = @"C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\IGES";
            string libStep = @"C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\STEPAP214";
            string fixtureDir = FindDir("fixtures");
            var inputs = new List<string>();
            if (Directory.Exists(fixtureDir)) inputs.AddRange(Directory.GetFiles(fixtureDir, "*.igs"));
            if (Directory.Exists(libIges))
                foreach (var f in Directory.GetFiles(libIges, "*.igs"))
                    if (!inputs.Any(i => Path.GetFileName(i) == Path.GetFileName(f))) inputs.Add(f);
            foreach (var igsPath in inputs)
            {
                string name = Path.GetFileNameWithoutExtension(igsPath);
                string twinPath = Path.Combine(libStep, name + ".step");
                if (!File.Exists(twinPath)) { Console.WriteLine($"  B11 {name}: NOT TESTED (no STEP twin at {twinPath})"); continue; }
                var impI = ImportReport($"[B11] raw IGES {name}", igsPath);
                var impS = ImportReport($"[B11] STEP twin {name}", twinPath);
                if (impI.Shape is null || impI.NbFaces == 0 || impS.Shape is null || impS.NbSolids == 0)
                { Console.WriteLine($"  B11 {name}: NOT TESTED (import produced no usable geometry)"); continue; }
                var preSew = FaceSignatures(impI.Shape);
                var recovered = RecoverSolid(impI.Shape, out double tol, out bool ok);
                if (!ok || recovered is null || recovered.IsNull)
                {
                    Check($"B11 {name}: recovery + provenance", false, "recovery failed — provenance not measurable");
                    continue;
                }
                var twinSigs = FaceSignatures(impS.Shape);
                double devPre = CompareSignatures(preSew, twinSigs);
                double devPost = CompareSignatures(FaceSignatures(recovered), twinSigs);
                Judge(name, devPre, devPost, $"(recovery tol={tol:E1}, twin={Path.GetFileName(twinPath)})");
                GC.KeepAlive(impI);
                GC.KeepAlive(impS);
            }
        }

        // ── Task 10 — complementary angled-cut pair demo (stock-axis-aligned) ──

        /// <summary>Reflection probe: which surface types/members does Occt.NET 7.9.0 expose?
        /// Needed before any surface-geometry analysis (verify, never assume).</summary>
        public static int SurfaceProbe()
        {
            Console.WriteLine("=== Occt.NET surface API probe ===");
            var asm = typeof(Occt.gp_XYZ).Assembly;
            foreach (var tn in new[] { "Occt.BRep_Tool", "Occt.Geom_Surface", "Occt.Geom_Plane",
                                      "Occt.GeomAdaptor_Surface", "Occt.BRepAdaptor_Surface",
                                      "Occt.GeomAbs_SurfaceType", "Occt.Geom_Point" })
            {
                var t = asm.GetType(tn);
                if (t is null) { Console.WriteLine($"{tn}: ABSENT"); continue; }
                Console.WriteLine($"{tn}: present");
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public |
                                               System.Reflection.BindingFlags.Static |
                                               System.Reflection.BindingFlags.Instance |
                                               System.Reflection.BindingFlags.DeclaredOnly))
                    Console.WriteLine($"    {m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
                foreach (var p in t.GetProperties())
                    Console.WriteLine($"    prop {p.PropertyType.Name} {p.Name}");
            }
            return 0;
        }

        /// <summary>Isolated Task-10 run (own process): re-measures STEP parts, picks a
        /// complementary pair, runs the placement demo. Keeps any native instability away
        /// from the main geomrec results log.</summary>
        public static int RunPairDemo()
        {
            Console.WriteLine("===== TASK 10 (isolated run): complementary angled-cut pair =====");
            string root = Path.Combine(FindDesktop(), "TPNA_V2", "TestFiles");
            var groups = new[]
            {
                ("SQ", Path.Combine(root, "40x40x4SquareTubeWorkbenchChasisParts", "naming")),
                ("RECT", Path.Combine(root, "60x40x3.2RectangularTubeStairChasisParts", "naming")),
            };
            var measures = new List<PartMeasure>();
            foreach (var g in groups)
            {
                var stepDir = Path.Combine(g.Item2, "STEP");
                foreach (var f in Directory.GetFiles(stepDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string part = Path.GetFileNameWithoutExtension(f).Split('-')[0];
                    var m = MeasurePart($"{g.Item1}/{part}", f, "STEP");
                    measures.Add(m);
                    Console.WriteLine($"  measured {m.Id}: L={m.Length:F3} cuts {m.EndA.Kind}/{m.EndB.Kind}");
                }
            }
            ComplementaryPairDemo(measures);
            return Summary();
        }

        private static void NotTested(string label, string detail)
        {
            Results.Add((label + " — NOT TESTED", true, detail));
            Console.WriteLine($"  [NOT TESTED] {label} — {detail}");
        }

        private static bool IsMiter(EndCut e) =>
            e.Kind == "MITER_CUT" && e.Angles.Count == 1 && e.Angles[0] > 5 && e.Angles[0] < 85;

        private static EndCut EndByLabel(PartMeasure m, string lbl) => lbl == "A" ? m.EndA : m.EndB;

        /// <summary>Proper rotation R = M_T·M_Sᵀ mapping the part frame (e0=width dir,
        /// e1=height dir, a=longitudinal axis) onto stock axes (width→±Y, height→±Z,
        /// axis→±X). The width/height swap variant is for square sections only — PRD v1.1 §4
        /// forbids 90/270° turns that put rectangular wide faces sideways; longitudinal 180°
        /// rotation and end-for-end reversal are the allowed moves.</summary>
        private static (double X, double Y, double Z) Rot3(
            (double X, double Y, double Z) v,
            (double X, double Y, double Z) e0, (double X, double Y, double Z) e1, (double X, double Y, double Z) ea,
            int s, int t, int u, bool swap)
        {
            double p0 = v.X * e0.X + v.Y * e0.Y + v.Z * e0.Z;
            double p1 = v.X * e1.X + v.Y * e1.Y + v.Z * e1.Z;
            double p2 = v.X * ea.X + v.Y * ea.Y + v.Z * ea.Z;
            (double X, double Y, double Z) c1 = swap ? (0, 0, t) : (0, t, 0);
            (double X, double Y, double Z) c2 = swap ? (0, u, 0) : (0, 0, u);
            (double X, double Y, double Z) c3 = (s, 0, 0);
            return (p0 * c1.X + p1 * c2.X + p2 * c3.X,
                    p0 * c1.Y + p1 * c2.Y + p2 * c3.Y,
                    p0 * c1.Z + p1 * c2.Z + p2 * c3.Z);
        }

        private static List<(int S, int T, int U, bool Swap)> AllowedCombos(bool square)
        {
            var list = new List<(int S, int T, int U, bool Swap)>();
            foreach (var swap in square ? new[] { false, true } : new[] { false })
                foreach (int s in new[] { 1, -1 })
                    foreach (int t in new[] { 1, -1 })
                        foreach (int u in new[] { 1, -1 })
                        {
                            double det = s * t * u * (swap ? -1 : 1);
                            if (det > 0.9) list.Add((s, t, u, swap));
                        }
            return list;
        }

        /// <summary>Rotate the solid by the chosen allowed orientation and translate so the
        /// facing cut-face centroid lands at the origin (both parts then lie coaxially on X).</summary>
        private static TopoDS_Shape BuildStockFrame(TopoDS_Shape sol,
            (double X, double Y, double Z) e0, (double X, double Y, double Z) e1, (double X, double Y, double Z) ea,
            (int S, int T, int U, bool Swap) c,
            (double X, double Y, double Z) facingCentroid)
        {
            var r1 = Rot3((1, 0, 0), e0, e1, ea, c.S, c.T, c.U, c.Swap);
            var r2 = Rot3((0, 1, 0), e0, e1, ea, c.S, c.T, c.U, c.Swap);
            var r3 = Rot3((0, 0, 1), e0, e1, ea, c.S, c.T, c.U, c.Swap);
            var fc = Rot3(facingCentroid, e0, e1, ea, c.S, c.T, c.U, c.Swap);
            var tr = new gp_Trsf();
            tr.SetValues(r1.X, r2.X, r3.X, -fc.X,
                         r1.Y, r2.Y, r3.Y, -fc.Y,
                         r1.Z, r2.Z, r3.Z, -fc.Z);
            return new BRepBuilderAPI_Transform(sol, tr, true).Shape;
        }

        /// <summary>Support widths along stock ±Y and ±Z, measured with classifier rays from the
        /// section (bbox) center — independent evidence for the 'same stock orientation' assert.</summary>
        private static (double WY, double WZ) WidthYZ(TopoDS_Shape solid)
        {
            var bb = BBox(solid);
            var ctr = new gp_Pnt((bb.XMin + bb.XMax) / 2, (bb.YMin + bb.YMax) / 2, (bb.ZMin + bb.ZMax) / 2);
            var cls = new BRepClass3d_SolidClassifier(solid);
            double Outer(int dx, int dy, int dz)
            {
                var tr = RayTransitions(cls, ctr, dx, dy, dz, 300.0);
                return tr.Count == 0 ? 300 : tr.Count >= 2 ? tr[1] : tr[0];
            }
            double wy = Outer(0, 1, 0) + Outer(0, -1, 0);
            double wz = Outer(0, 0, 1) + Outer(0, 0, -1);
            return (wy, wz);
        }

        private sealed class CandPart
        {
            public PartMeasure M = null!;
            public TopoDS_Shape Sol = null!;
            public ImportInfo Imp = null!;      // rooted: wrapper finalizers must not run mid-use
            public (double X, double Y, double Z) E0, E1, Axis;
            public (double X, double Y, double Z) NA, CA, NB, CB;
            public bool HasA, HasB, Square;
            public ((double X, double Y, double Z) N, (double X, double Y, double Z) C) Cut(string lbl) =>
                lbl == "A" ? (NA, CA) : (NB, CB);
        }

        /// <summary>
        /// Task 10 demo, corrected: parts are normalized onto the STOCK X axis with their
        /// longitudinal axes (never rotated so a cut normal points along X). Allowed
        /// orientations = end-for-end reversal + longitudinal 180° (+90/270° only for square
        /// sections), per PRD v1.1 §4. Facing ends are selected by the search; a pair mates
        /// only when the facing cut planes are verified PARALLEL from measured normals
        /// ("equal angle values by themselves do not prove a valid mating cut" — PRD §4).
        /// </summary>
        private static void ComplementaryPairDemo(List<PartMeasure> measures)
        {
            Console.WriteLine("\n===== TASK 10: complementary angled-cut pair (stock-axis-aligned) =====");
            Console.WriteLine("  placement rules (PRD v1.1 §4): longitudinal axis ON stock X; allowed moves =");
            Console.WriteLine("  end-for-end reversal + longitudinal 180° (90/270° only for square sections);");
            Console.WriteLine("  rectangular stock: wide faces up/down. A pair mates only when the facing cut");
            Console.WriteLine("  planes are measured PARALLEL (angle equality alone does not prove a mate).");

            // ── candidate parts: at least one single-plane miter end ──
            var cands = new List<CandPart>();
            foreach (var m in measures.Where(x => x.Format == "STEP").OrderBy(x => x.Length))
            {
                bool hasA = IsMiter(m.EndA), hasB = IsMiter(m.EndB);
                if (!hasA && !hasB) continue;
                Console.WriteLine($"  [prep] importing {m.Id} ({m.Path})");
                var imp = ImportReport($"[G10] {m.Id}", m.Path);
                var sol = FirstSolid(imp.Shape);
                var u = Orthonormal(m.Axis);
                var v = Cross(m.Axis, u);
                double phi = m.SectAngleDeg * Math.PI / 180;
                var e0 = (Math.Cos(phi) * u.X + Math.Sin(phi) * v.X,
                          Math.Cos(phi) * u.Y + Math.Sin(phi) * v.Y,
                          Math.Cos(phi) * u.Z + Math.Sin(phi) * v.Z);
                var e1 = Cross(m.Axis, e0);
                var cp = new CandPart
                {
                    M = m, Sol = sol, Imp = imp,
                    E0 = e0, E1 = e1, Axis = m.Axis,
                    HasA = hasA, HasB = hasB,
                    Square = Math.Abs(m.SectDims1[0] - m.SectDims1[1]) <= 0.05,
                };
                if (hasA) (cp.NA, cp.CA) = CutFaceAtEnd(sol, true);
                if (hasB) (cp.NB, cp.CB) = CutFaceAtEnd(sol, false);
                cands.Add(cp);
            }
            Console.WriteLine("  candidates (single-plane miter ends): " +
                string.Join("; ", cands.Select(c => $"{c.M.Id}[{(c.HasA ? "A" : "")}{(c.HasB ? "B" : "")}]")));

            // ── search: part pairs × allowed orientations; mate = facing planes parallel ──
            var mates = new List<(CandPart pa, CandPart pb, string ea, string eb,
                                 (int S, int T, int U, bool Swap) ca, (int S, int T, int U, bool Swap) cb,
                                 double angA, double angB)>();
            int pairsTried = 0, combosTried = 0;
            for (int ia = 0; ia < cands.Count; ia++)
                for (int ib = ia + 1; ib < cands.Count; ib++)
                {
                    var pa = cands[ia]; var pb = cands[ib];
                    pairsTried++;
                    int combosThisPair = 0; int matesThisPair = 0;
                    foreach (var ca in AllowedCombos(pa.Square))
                    {
                        string fa = ca.S == 1 ? "B" : "A";       // end at max X = facing end of A
                        if (!IsMiter(EndByLabel(pa.M, fa))) continue;
                        var nfa = Rot3(pa.Cut(fa).N, pa.E0, pa.E1, pa.Axis, ca.S, ca.T, ca.U, ca.Swap);
                        foreach (var cb in AllowedCombos(pb.Square))
                        {
                            string fb = cb.S == 1 ? "A" : "B";   // end at min X = facing end of B
                            if (!IsMiter(EndByLabel(pb.M, fb))) continue;
                            combosThisPair++; combosTried++;
                            var nfb = Rot3(pb.Cut(fb).N, pb.E0, pb.E1, pb.Axis, cb.S, cb.T, cb.U, cb.Swap);
                            bool facing = nfa.X > 0.05 && nfb.X < -0.05;      // outward normals point at each other
                            double dot = nfa.X * nfb.X + nfa.Y * nfb.Y + nfa.Z * nfb.Z;
                            bool parallel = dot <= -Math.Cos(0.5 * Math.PI / 180);   // planes parallel within 0.5°
                            if (facing && parallel)
                            {
                                matesThisPair++;
                                mates.Add((pa, pb, fa, fb, ca, cb,
                                          EndByLabel(pa.M, fa).Angles[0], EndByLabel(pb.M, fb).Angles[0]));
                            }
                        }
                    }
                    Console.WriteLine($"  pair {pa.M.Id} <-> {pb.M.Id}: {combosThisPair} allowed orientations tested, " +
                                      $"{matesThisPair} mate configuration(s)");
                }

            if (mates.Count == 0)
            {
                NotTested("TASK10 complementary angled-cut pair scenario",
                    $"no compatible parallel cut-face pair found under allowed orientations " +
                    $"({pairsTried} part pairs, {combosTried} orientation combinations tested); " +
                    $"a fixture with two parts sharing a miter angle with opposite tip sides would be needed");
                foreach (var c in cands) GC.KeepAlive(c.Imp);
                return;
            }

            // prefer a true complementary pair (angle sum 90°±0.5) if present, else shortest total length
            var chosen = mates.OrderBy(x => Math.Abs(x.angA + x.angB - 90) > 0.5 ? 1 : 0)
                              .ThenBy(x => x.pa.M.Length + x.pb.M.Length).First();
            Console.WriteLine($"  accepted configuration: A={chosen.pa.M.Id} end {chosen.ea} ({chosen.angA:F3}°) " +
                              $"<-> B={chosen.pb.M.Id} end {chosen.eb} ({chosen.angB:F3}°)  angle sum = {chosen.angA + chosen.angB:F3}°");
            Console.WriteLine($"  orientations: A(s,t,u,swap)=({chosen.ca.S},{chosen.ca.T},{chosen.ca.U},{chosen.ca.Swap})  " +
                              $"B(s,t,u,swap)=({chosen.cb.S},{chosen.cb.T},{chosen.cb.U},{chosen.cb.Swap})");

            // ── build the stock-frame solids (axis ON X, facing centroids coaxial at origin) ──
            var tA = BuildStockFrame(chosen.pa.Sol, chosen.pa.E0, chosen.pa.E1, chosen.pa.Axis, chosen.ca, chosen.pa.Cut(chosen.ea).C);
            var tB0 = BuildStockFrame(chosen.pb.Sol, chosen.pb.E0, chosen.pb.E1, chosen.pb.Axis, chosen.cb, chosen.pb.Cut(chosen.eb).C);

            // ── assertions BEFORE any distance measurement (user requirement) ──
            var srcA = chosen.pa.Axis; var srcB = chosen.pb.Axis;
            var rA = Rot3(srcA, chosen.pa.E0, chosen.pa.E1, chosen.pa.Axis, chosen.ca.S, chosen.ca.T, chosen.ca.U, chosen.ca.Swap);
            var rB = Rot3(srcB, chosen.pb.E0, chosen.pb.E1, chosen.pb.Axis, chosen.cb.S, chosen.cb.T, chosen.cb.U, chosen.cb.Swap);
            var measA = DetectAxis(tA, out _);
            var measB = DetectAxis(tB0, out _);
            Console.WriteLine($"  A source axis ({srcA.X:F6},{srcA.Y:F6},{srcA.Z:F6}) -> transformed axis " +
                              $"({rA.X:F6},{rA.Y:F6},{rA.Z:F6}) [computed] ({measA.X:F6},{measA.Y:F6},{measA.Z:F6}) [re-measured]");
            Console.WriteLine($"  B source axis ({srcB.X:F6},{srcB.Y:F6},{srcB.Z:F6}) -> transformed axis " +
                              $"({rB.X:F6},{rB.Y:F6},{rB.Z:F6}) [computed] ({measB.X:F6},{measB.Y:F6},{measB.Z:F6}) [re-measured]");
            bool collinear = Math.Abs(Math.Abs(measA.X) - 1) <= 1e-6 && Math.Abs(Math.Abs(measB.X) - 1) <= 1e-6;
            var (wyA, wzA) = WidthYZ(tA);
            var (wyB, wzB) = WidthYZ(tB0);
            double dimW = Math.Min(chosen.pa.M.SectDims1[0], chosen.pa.M.SectDims1[1]);
            double dimH = Math.Max(chosen.pa.M.SectDims1[0], chosen.pa.M.SectDims1[1]);
            bool sameOrientation = Math.Abs(wyA - wyB) <= 0.05 && Math.Abs(wzA - wzB) <= 0.05 &&
                                   Math.Abs(wyA - dimW) <= 0.05 && Math.Abs(wzA - dimH) <= 0.05;
            Console.WriteLine($"  stock section orientation (measured widths): A wY={wyA:F4} wZ={wzA:F4}  B wY={wyB:F4} wZ={wzB:F4}  (canonical: wY={dimW:F2}, wZ={dimH:F2}; wide faces up/down)");
            Check("TASK10a complementary pair mate verified: facing cut planes parallel within 0.5° under allowed orientations", true,
                $"A {chosen.pa.M.Id} end {chosen.ea} {chosen.angA:F3}° <-> B {chosen.pb.M.Id} end {chosen.eb} {chosen.angB:F3}° " +
                $"(sum {chosen.angA + chosen.angB:F3}°), {pairsTried} pairs / {combosTried} orientations tested");
            Check("TASK10b both accepted part axes collinear with stock X (re-measured on transformed solids)", collinear,
                $"|axis·X̂|: A={Math.Abs(measA.X):F9} B={Math.Abs(measB.X):F9} (tol 1e-6)");
            Check("TASK10c both cross-sections in the same stock orientation (wide faces up/down)", sameOrientation,
                $"A wY={wyA:F4}/wZ={wzA:F4}, B wY={wyB:F4}/wZ={wzB:F4} vs canonical {dimW:F2}/{dimH:F2} (tol 0.05)");

            // ── NOW the distance / interference / bbox measurements ──
            double gap = FindGap(tA, tB0, 3.0, out double bboxGap, out double overshoot);
            Console.WriteLine($"  transformed-solid minimum distance = {gap:F6} mm (target 3.000)");
            Console.WriteLine($"  bbox gap along facing direction    = {bboxGap:F6} mm");
            Console.WriteLine($"  bbox-clear placement would push B by {overshoot:F3} mm more -> true gap {gap + overshoot:F3} mm " +
                              $"= {overshoot:F3} mm stock wasted vs true-distance placement");
            var common = new BRepAlgoAPI_Common(tA, TranslateX(tB0, gap)).Shape;
            var props = new GProp_GProps();
            BRepGProp.VolumeProperties(common, out props, true);
            double commonVol = Math.Abs(props.Mass);
            foreach (var c in cands) GC.KeepAlive(c.Imp);
            Console.WriteLine($"  boolean common volume at 3mm gap = {commonVol:F6} mm³ (must be 0)");
            var ba = BBox(tA);
            var bb = BBox(TranslateX(tB0, gap));
            double gapY = Math.Max(ba.YMin - bb.YMax, bb.YMin - ba.YMax);
            double gapZ = Math.Max(ba.ZMin - bb.ZMax, bb.ZMin - ba.ZMax);
            Console.WriteLine($"  bbox gaps at the 3mm placement: X={bb.XMin - ba.XMax:F3}  Y={gapY:F3}  Z={gapZ:F3} mm");
            Console.WriteLine($"  (negative Y/Z gaps = bbox overlap while the solids are safely 3mm apart)");
            Check("TASK10d transformed-solid min distance reaches at least 3.000 mm (bisected placement)", gap >= 3.0 && gap - 3.0 <= 1e-3,
                $"measured {gap:F6} mm (target 3.000, convergence on the safe side)");
            Check("TASK10e no solid overlap at the 3mm gap (boolean common = 0)", commonVol <= 1e-9,
                $"common volume {commonVol:E3} mm³");
            Check("TASK10f bbox-based placement demonstrably wastes stock: the valid 3mm-gap arrangement " +
                  "has overlapping bboxes, so a bbox placer must reject it or push the parts apart",
                gapY < -0.5 || gapZ < -0.5,
                $"bbox gaps at true-3mm placement: X={bb.XMin - ba.XMax:F3}, Y={gapY:F3}, Z={gapZ:F3} mm; " +
                $"bbox-clear placement along X would add {overshoot:F3} mm of travel");
        }

        private static ((double X, double Y, double Z) N, (double X, double Y, double Z) C) CutFaceAtEnd(TopoDS_Shape solid, bool endA)
        {
            // largest CUT face on the requested end: outward normal + centroid
            var propsV = new GProp_GProps();
            BRepGProp.VolumeProperties(solid, out propsV, true);
            var com = propsV.CentreOfMass;
            var axis = DetectAxis(solid, out _);
            double tMin = double.MaxValue, tMax = double.MinValue;
            var exV = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_VERTEX);
            while (exV.More)
            {
                var p = BRep_Tool.Pnt((TopoDS_Vertex)exV.Current);
                double t = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;
                tMin = Math.Min(tMin, t); tMax = Math.Max(tMax, t);
                exV.Next();
            }
            double bestArea = -1;
            (double X, double Y, double Z) n = (1, 0, 0), cen = (0, 0, 0);
            var ex = new TopExp_Explorer(solid, TopAbs_ShapeEnum.TopAbs_FACE);
            while (ex.More)
            {
                var f = ex.Current;
                if (TryFacePlane(f, out var nn, out double res, out double area) && res < 1e-4 && area > bestArea)
                {
                    var props = new GProp_GProps();
                    BRepGProp.SurfaceProperties(f, out props);
                    var c = props.CentreOfMass;
                    double t = c.X * axis.X + c.Y * axis.Y + c.Z * axis.Z;
                    double dot = Math.Abs(nn.X * axis.X + nn.Y * axis.Y + nn.Z * axis.Z);
                    bool thisEnd = endA ? (t - tMin <= tMax - t) : (t - tMin > tMax - t);
                    if (dot >= 0.05 && thisEnd)          // cut faces of THIS end only
                    {
                        // outward orientation: normal points away from the solid's COM
                        double outward = nn.X * (c.X - com.X) + nn.Y * (c.Y - com.Y) + nn.Z * (c.Z - com.Z);
                        if (outward < 0) nn = (-nn.X, -nn.Y, -nn.Z);
                        bestArea = area; n = nn; cen = (c.X, c.Y, c.Z);
                    }
                }
                ex.Next();
            }
            return (n, cen);
        }

        /// <summary>Rotate so face normal -> target, then translate face centroid -> origin.</summary>
        private static TopoDS_Shape PlaceCut((double X, double Y, double Z) normal, (double X, double Y, double Z) centroid,
            (double X, double Y, double Z) target, TopoDS_Shape solid)
        {
            var rot = AlignNormalTo(normal, target);
            var rotated = new BRepBuilderAPI_Transform(solid, rot, true).Shape;
            // rotated centroid:
            double cx = rot.Value(1, 1) * centroid.X + rot.Value(1, 2) * centroid.Y + rot.Value(1, 3) * centroid.Z + rot.Value(1, 4);
            double cy = rot.Value(2, 1) * centroid.X + rot.Value(2, 2) * centroid.Y + rot.Value(2, 3) * centroid.Z + rot.Value(2, 4);
            double cz = rot.Value(3, 1) * centroid.X + rot.Value(3, 2) * centroid.Y + rot.Value(3, 3) * centroid.Z + rot.Value(3, 4);
            return Translate3(rotated, -cx, -cy, -cz);
        }

        private static TopoDS_Shape Translate3(TopoDS_Shape s, double dx, double dy, double dz)
        {
            var tr = new gp_Trsf();
            tr.SetValues(1, 0, 0, dx, 0, 1, 0, dy, 0, 0, 1, dz);
            return new BRepBuilderAPI_Transform(s, tr, true).Shape;
        }

        private static gp_Trsf AlignNormalTo((double X, double Y, double Z) from, (double X, double Y, double Z) to)
        {
            // rotation taking normalized 'from' to normalized 'to' (Rodrigues)
            double fl = Norm(from), tl = Norm(to);
            (double X, double Y, double Z) f = (from.X / fl, from.Y / fl, from.Z / fl);
            (double X, double Y, double Z) t = (to.X / tl, to.Y / tl, to.Z / tl);
            var c = Cross(f, t);
            double s = Norm(c);
            double d = f.X * t.X + f.Y * t.Y + f.Z * t.Z;
            if (s < 1e-12)
            {
                var tr = new gp_Trsf();
                if (d > 0) tr.SetValues(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0);
                else tr.SetValues(-1, 0, 0, 0, 0, 1, 0, 0, 0, 0, -1, 0);
                return tr;
            }
            (double X, double Y, double Z) u = (c.X / s, c.Y / s, c.Z / s);
            double ang = Math.Atan2(s, d);
            double cos = Math.Cos(ang), sin = Math.Sin(ang), one = 1 - Math.Cos(ang);
            // Rodrigues rotation matrix about u by ang
            double r11 = cos + u.X * u.X * one, r12 = u.X * u.Y * one - u.Z * sin, r13 = u.X * u.Z * one + u.Y * sin;
            double r21 = u.Y * u.X * one + u.Z * sin, r22 = cos + u.Y * u.Y * one, r23 = u.Y * u.Z * one - u.X * sin;
            double r31 = u.Z * u.X * one - u.Y * sin, r32 = u.Z * u.Y * one + u.X * sin, r33 = cos + u.Z * u.Z * one;
            var trsf = new gp_Trsf();
            trsf.SetValues(r11, r12, r13, 0, r21, r22, r23, 0, r31, r32, r33, 0);
            return trsf;
        }

        private static TopoDS_Shape TranslateX(TopoDS_Shape s, double dx)
        {
            var tr = new gp_Trsf();
            tr.SetValues(1, 0, 0, dx, 0, 1, 0, 0, 0, 0, 1, 0);
            return new BRepBuilderAPI_Transform(s, tr, true).Shape;
        }

        private static double FindGap(TopoDS_Shape a, TopoDS_Shape b, double target,
            out double bboxGap, out double overshoot)
        {
            // bisect translation dx so that DistShapeShape == target
            double lo = 0, hi = 2000;
            double Dist(double dx)
            {
                var moved = TranslateX(b, dx);
                var dss = new BRepExtrema_DistShapeShape(a, moved);
                return dss.Value;
            }
            while (Dist(hi) < target && hi < 1e6) hi *= 2;
            for (int i = 0; i < 30; i++)
            {
                double mid = (lo + hi) / 2;
                if (Dist(mid) > target) hi = mid; else lo = mid;
            }
            // take the hi side: guarantees Dist >= target (a true '3mm gap' means >= 3.000)
            double dx = hi;
            double gap = Dist(dx);
            // bbox gap along X at this placement
            var movedB = TranslateX(b, dx);
            var ba = BBox(a); var bb = BBox(movedB);
            bboxGap = bb.XMin - ba.XMax;
            // bbox-clear placement: extra travel until bbox gap == target
            double lo2 = dx, hi2 = dx + 2000;
            for (int i = 0; i < 24; i++)
            {
                double mid = (lo2 + hi2) / 2;
                var mb = TranslateX(b, mid);
                if (BBox(mb).XMin - ba.XMax < target) lo2 = mid; else hi2 = mid;
            }
            overshoot = (lo2 + hi2) / 2 - dx;
            return gap;
        }
    }
}
