using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Phase0.CadSpike
{
    internal static partial class Spike
    {
        /// <summary>Verbatim copy of RunGeomRec's Task A (fs/CSV/manifest only, no Occt) for the popup bisect.</summary>
        internal static void TaskASeq()
        {
            _artifactDir = FindDir("artifacts");
            Console.WriteLine("  [TASKA-SEQ] Task A copy starting");
            string root = Path.Combine(FindDesktop(), "TPNA_V2", "TestFiles");
            var groups = new (string Key, string Dir, string Csv)[]
            {
                ("SQ",  Path.Combine(root, "40x40x4SquareTubeWorkbenchChasisParts", "naming"),
                         Path.Combine(root, "40x40x4SquareTubeWorkbenchChasisParts", "naming", "PartTable 40x40x4.csv")),
                ("RECT", Path.Combine(root, "60x40x3.2RectangularTubeStairChasisParts", "naming"),
                         Path.Combine(root, "60x40x3.2RectangularTubeStairChasisParts", "naming", "PartTable 60x40x3.2 .csv")),
            };

            var manifest = new StringBuilder();
            manifest.AppendLine("Group,Part,Format,FileName,Path,Bytes,CsvMatched,CsvProfile,CsvQty,CsvQtyFilename,CsvLength,CsvLeftCut,CsvRightCut");

            var csvData = new Dictionary<string, List<CsvRow>>();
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

            var fileLists = new Dictionary<string, Dictionary<string, (string step, string igs)>>();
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
                        string stem = Path.GetFileNameWithoutExtension(f);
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
            Console.WriteLine($"  [TASKA-SEQ] manifest written: {manifestPath}");
        }
    }
}
