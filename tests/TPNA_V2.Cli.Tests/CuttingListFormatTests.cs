using System.Collections.Immutable;
using System.Text;
using TPNA_V2.Application;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// The PartTables a real shop actually sends: Turkish headers, ';' separators (what Excel writes
/// in a European locale), decimal commas, no Profile column at all, and files where several rows
/// are broken at once. Every fixture here is written to the temp directory; TestFiles/ is only read.
/// </summary>
public sealed class CuttingListFormatTests : IDisposable
{
    private readonly List<string> _paths = new();

    public void Dispose()
    {
        foreach (string path in _paths)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private string Write(string content)
    {
        string path = Path.Combine(Path.GetTempPath(), "tpna-gap2-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        _paths.Add(path);
        return path;
    }

    /// <summary>
    /// A fixture written as BYTES, because the whole point of the encoding tests is what is on
    /// disk, not what a string round-trip would make of it.
    /// </summary>
    private string WriteBytes(byte[] bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), "tpna-enc-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllBytes(path, bytes);
        _paths.Add(path);
        return path;
    }

    /// <summary>Windows-1254, the codepage Excel's "CSV (Comma delimited)" writes on a Turkish box.</summary>
    private static Encoding TurkishAnsi()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1254);
    }

    private static readonly string TurkishHeader = "Dosya Adı;Adet;Uzunluk (mm);Sol Kesim;Sağ Kesim\r\n";

    private const string TurkishRows =
        "P1-40x60x3.2 x 2.SLDPRT;2;3460,0;90;90\r\n" +
        "P2-40x60x3.2 x 2.SLDPRT;1;4368,5;27,07;62,93\r\n";

    /// <summary>
    /// THE bug: Excel on a Turkish Windows writes cp1254, so 0xFD is 'ı' and 0xF0 is 'ğ'. Read as
    /// UTF-8 those bytes become U+FFFD and every Turkish alias misses, even though the file looks
    /// perfect in Excel.
    /// </summary>
    [Fact]
    public void A_cp1254_file_from_a_Turkish_Excel_loads_every_row()
    {
        string path = WriteBytes(TurkishAnsi().GetBytes(TurkishHeader + TurkishRows));

        // The bytes really are the ones the shop produces, not an encoding that happens to work.
        byte[] onDisk = File.ReadAllBytes(path);
        Assert.Contains((byte)0xFD, onDisk);
        Assert.Contains((byte)0xF0, onDisk);

        IReadOnlyList<CuttingListRow> rows = CuttingList.Load(path);

        Assert.Equal(2, rows.Count);
        Assert.Equal("P1-40x60x3.2 x 2.SLDPRT", rows[0].FileName);
        Assert.Equal(string.Empty, rows[0].Profile);
        Assert.Equal(2, rows[0].Quantity);
        Assert.Equal(3460d, rows[0].LengthMm);
        Assert.Equal("90", rows[0].LeftEndCut);
        Assert.Equal("90", rows[0].RightEndCut);
        Assert.Equal("P2-40x60x3.2 x 2.SLDPRT", rows[1].FileName);
        Assert.Equal(1, rows[1].Quantity);
        Assert.Equal(4368.5d, rows[1].LengthMm);
        Assert.Equal("27,07", rows[1].LeftEndCut);
        Assert.Equal("62,93", rows[1].RightEndCut);
    }

    [Fact]
    public void A_UTF8_BOM_file_with_Turkish_headers_still_loads()
    {
        string path = WriteBytes(Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(TurkishHeader + TurkishRows)).ToArray());

        IReadOnlyList<CuttingListRow> rows = CuttingList.Load(path);

        Assert.Equal(2, rows.Count);
        Assert.Equal("P1-40x60x3.2 x 2.SLDPRT", rows[0].FileName);
        Assert.Equal(2, rows[0].Quantity);
        Assert.Equal(3460d, rows[0].LengthMm);
    }

    [Fact]
    public void A_UTF8_no_BOM_file_with_Turkish_headers_still_loads()
    {
        string path = WriteBytes(new UTF8Encoding(false).GetBytes(TurkishHeader + TurkishRows));

        IReadOnlyList<CuttingListRow> rows = CuttingList.Load(path);

        Assert.Equal(2, rows.Count);
        Assert.Equal("P1-40x60x3.2 x 2.SLDPRT", rows[0].FileName);
        Assert.Equal(3460d, rows[0].LengthMm);
        Assert.Equal("62,93", rows[1].RightEndCut);
    }

    [Fact]
    public void A_pure_ASCII_file_still_loads_identically()
    {
        string path = WriteBytes(Encoding.ASCII.GetBytes(
            "File Name,Qty,Part Length,Left End Cut,Right End Cut\r\n" +
            "P1.SLDPRT,2,260,90,90\r\n"));

        CuttingListRow row = Assert.Single(CuttingList.Load(path));

        Assert.Equal("P1.SLDPRT", row.FileName);
        Assert.Equal(string.Empty, row.Profile);
        Assert.Equal(2, row.Quantity);
        Assert.Equal(260d, row.LengthMm);
        Assert.Equal("90", row.LeftEndCut);
        Assert.Equal("90", row.RightEndCut);
    }

    /// <summary>
    /// Excel's "Unicode Text" export is tab-separated, but a UTF-16 CSV does exist in the wild and
    /// today's reader already accepts it (StreamReader honours the BOM). This pins that.
    /// </summary>
    [Fact]
    public void A_UTF16_LE_file_with_a_BOM_loads()
    {
        string path = WriteBytes(new UnicodeEncoding(bigEndian: false, byteOrderMark: true).GetPreamble()
            .Concat(new UnicodeEncoding(bigEndian: false, byteOrderMark: false).GetBytes(TurkishHeader + TurkishRows))
            .ToArray());

        IReadOnlyList<CuttingListRow> rows = CuttingList.Load(path);

        Assert.Equal(2, rows.Count);
        Assert.Equal("P1-40x60x3.2 x 2.SLDPRT", rows[0].FileName);
        Assert.Equal(2, rows[0].Quantity);
        Assert.Equal(3460d, rows[0].LengthMm);
    }

    /// <summary>
    /// Brief item 6: bytes that are not text at all. They must never turn a row into a silent
    /// empty one — the row is either read correctly or named by line and column.
    /// </summary>
    [Fact]
    public void Garbage_bytes_in_a_field_name_the_line_instead_of_vanishing()
    {
        byte[] header = Encoding.ASCII.GetBytes("File Name;Quantity;Part Length;Left End Cut;Right End Cut\r\n");
        byte[] brokenRow = { 0x50, 0x31, 0x2E, 0x53, 0x4C, 0x44, 0x50, 0x52, 0x54, 0x3B, 0xFF, 0xFE, 0x3B };
        byte[] tail = Encoding.ASCII.GetBytes("260;90;90\r\n");
        string path = WriteBytes(header.Concat(brokenRow).Concat(tail).ToArray());

        bool loaded = CuttingList.TryLoad(
            path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems);

        Assert.False(loaded);
        Assert.Empty(rows);
        CuttingListProblem problem = Assert.Single(problems);
        Assert.Equal(2, problem.Line);
        Assert.Equal("Quantity", problem.Column);
        Assert.Contains("positive integer", problem.Reason, StringComparison.Ordinal);
    }

    /// <summary>Same bytes, same answer, every time: detection must not depend on process state.</summary>
    [Fact]
    public void The_same_cp1254_file_parsed_twice_yields_identical_rows()
    {
        string path = WriteBytes(TurkishAnsi().GetBytes(TurkishHeader + TurkishRows));

        string[] read = Enumerable.Range(0, 3)
            .Select(_ => string.Join("|", CuttingList.Load(path).Select(
                r => $"{r.FileName}/{r.Quantity}/{r.LengthMm}/{r.LeftEndCut}/{r.RightEndCut}")))
            .ToArray();

        Assert.Equal(
            new[]
            {
                "P1-40x60x3.2 x 2.SLDPRT/2/3460/90/90|P2-40x60x3.2 x 2.SLDPRT/1/4368.5/27,07/62,93",
                "P1-40x60x3.2 x 2.SLDPRT/2/3460/90/90|P2-40x60x3.2 x 2.SLDPRT/1/4368.5/27,07/62,93",
                "P1-40x60x3.2 x 2.SLDPRT/2/3460/90/90|P2-40x60x3.2 x 2.SLDPRT/1/4368.5/27,07/62,93",
            },
            read);
    }

    /// <summary>
    /// A mystery that is diagnosable instead of silent: the codepage is named only when the UTF-8
    /// path did not apply, so a UTF-8 report says nothing new.
    /// </summary>
    [Fact]
    public void The_reader_reports_the_codepage_only_when_the_UTF8_path_failed()
    {
        string ansi = WriteBytes(TurkishAnsi().GetBytes(TurkishHeader + TurkishRows));
        string utf8 = WriteBytes(new UTF8Encoding(false).GetBytes(TurkishHeader + TurkishRows));
        string utf8Bom = WriteBytes(Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(TurkishHeader + TurkishRows)).ToArray());

        Assert.True(CuttingList.TryLoad(ansi, out _, out _, out string? ansiEncoding));
        Assert.True(CuttingList.TryLoad(utf8, out _, out _, out string? utf8Encoding));
        Assert.True(CuttingList.TryLoad(utf8Bom, out _, out _, out string? bomEncoding));

        Assert.Equal("windows-1254", ansiEncoding);
        Assert.Null(utf8Encoding);
        Assert.Null(bomEncoding);
    }

    /// <summary>
    /// The report says it once, in prose, when the list was not UTF-8 — and the deterministic
    /// plan.json never says it, so a cp1254 list and its UTF-8 twin produce the same plan.
    /// </summary>
    [Fact]
    public void The_report_names_the_detected_codepage_when_the_list_was_not_UTF8()
    {
        string named = ReportFor("windows-1254");
        string unnamed = ReportFor(null);

        Assert.Contains("- cutting list encoding: **windows-1254**", named, StringComparison.Ordinal);
        Assert.DoesNotContain("cutting list encoding", unnamed, StringComparison.Ordinal);
        Assert.DoesNotContain("windows-1254", PlanFor("windows-1254"), StringComparison.Ordinal);
    }

    private static PrototypeResult ReportedResult(string? sourceEncoding) =>
        new(
            new PrototypeRunSettings("best-fit", 12000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray<JobReport>.Empty,
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty)
        {
            SourceEncoding = sourceEncoding,
        };

    private static string ReportFor(string? sourceEncoding)
    {
        string directory = Path.Combine(Path.GetTempPath(), "tpna-enc-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(ReportedResult(sourceEncoding), directory);
            return File.ReadAllText(Path.Combine(directory, "report.md"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string PlanFor(string? sourceEncoding)
    {
        string directory = Path.Combine(Path.GetTempPath(), "tpna-enc-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(ReportedResult(sourceEncoding), directory);
            return File.ReadAllText(Path.Combine(directory, "plan.json"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("TPNA_V2.sln not found");
    }

    [Fact]
    public void A_semicolon_file_with_Turkish_headers_loads_every_row()
    {
        string path = Write(
            "Dosya Adı;Profil;Adet;Uzunluk;Sol Kesim;Sağ Kesim\n" +
            "P1-40x60x3.2 x 2.SLDPRT;40x60x3.2;2;3460;90;90\n" +
            "P2-40x60x3.2 x 2.SLDPRT;40x60x3.2;2;4368;27,07;62,93\n");

        IReadOnlyList<CuttingListRow> rows = CuttingList.Load(path);

        Assert.Equal(2, rows.Count);
        Assert.Equal("P1-40x60x3.2 x 2.SLDPRT", rows[0].FileName);
        Assert.Equal("40x60x3.2", rows[0].Profile);
        Assert.Equal(2, rows[0].Quantity);
        Assert.Equal(3460d, rows[0].LengthMm);
        Assert.Equal("90", rows[0].LeftEndCut);
        Assert.Equal("90", rows[0].RightEndCut);
        Assert.Equal("P2-40x60x3.2 x 2.SLDPRT", rows[1].FileName);
        Assert.Equal(4368d, rows[1].LengthMm);
        // The end cut is an expectation written as text: it must be carried verbatim, not "fixed".
        Assert.Equal("27,07", rows[1].LeftEndCut);
        Assert.Equal("62,93", rows[1].RightEndCut);
    }

    [Fact]
    public void A_decimal_comma_length_parses_as_a_decimal_point()
    {
        string path = Write(
            "Dosya Adı;Adet;Uzunluk;Sol Kesim;Sağ Kesim\n" +
            "P5-40x60x3.2 x 2.SLDPRT;2;54,14;54,14;54,14\n");

        CuttingListRow row = Assert.Single(CuttingList.Load(path));

        Assert.Equal(54.14, row.LengthMm);
        Assert.Equal(2, row.Quantity);
        Assert.Equal("54,14", row.LeftEndCut);
    }

    [Fact]
    public void A_quoted_decimal_comma_in_a_comma_file_parses_per_field()
    {
        // A ',' file cannot carry an unquoted decimal comma: it would be a sixth field. Quoted it
        // must survive as one field and then normalise, which is only true if the normalisation
        // happens per numeric field and not on the whole line.
        string path = Write(
            "File Name,Qty,Part Length,Left End Cut,Right End Cut\n" +
            "P5.SLDPRT,2,\"54,14\",90,90\n");

        CuttingListRow row = Assert.Single(CuttingList.Load(path));

        Assert.Equal("P5.SLDPRT", row.FileName);
        Assert.Equal(54.14, row.LengthMm);
    }

    [Fact]
    public void A_missing_Profile_column_is_accepted_and_leaves_Profile_empty()
    {
        string english = Write(
            "File Name,Quantity,Part Length,Left End Cut,Right End Cut\n" +
            "P1-40x40x4 x 2.SLDPRT,2,260,90,90\n");
        string turkish = Write(
            "Dosya Adı;Adet;Uzunluk;Sol Kesim;Sağ Kesim;Notlar\n" +
            "P2-40x40x4 x 2.SLDPRT;2;1840;45;45;kaynak\n");

        CuttingListRow en = Assert.Single(CuttingList.Load(english));
        CuttingListRow tr = Assert.Single(CuttingList.Load(turkish));

        Assert.Equal(string.Empty, en.Profile);
        Assert.Equal(260d, en.LengthMm);
        Assert.Equal(string.Empty, tr.Profile);
        Assert.Equal(1840d, tr.LengthMm);
    }

    [Fact]
    public void An_unknown_quantity_header_names_the_concept_and_the_aliases_it_looked_for()
    {
        string path = Write(
            "Dosya Adı;Miktar;Uzunluk;Sol Kesim;Sağ Kesim\n" +
            "P1.SLDPRT;2;260;90;90\n");

        bool loaded = CuttingList.TryLoad(
            path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems);

        Assert.False(loaded);
        Assert.Empty(rows);
        CuttingListProblem problem = Assert.Single(problems);
        Assert.Equal(1, problem.Line);
        Assert.Equal("quantity", problem.Column);
        Assert.Contains("Quantity", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("Qty", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("Adet", problem.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", problem.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_row_names_its_line_and_its_column_and_the_valid_rows_survive()
    {
        string path = Write(
            "Dosya Adı;Adet;Uzunluk;Sol Kesim;Sağ Kesim\n" +
            "P1.SLDPRT;2;260;90;90\n" +
            "P2.SLDPRT;iki;480;90;90\n" +
            "P3.SLDPRT;1;790;90;90\n");

        bool loaded = CuttingList.TryLoad(
            path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems);

        Assert.False(loaded);
        Assert.Equal(new[] { "P1.SLDPRT", "P3.SLDPRT" }, rows.Select(r => r.FileName));
        CuttingListProblem problem = Assert.Single(problems);
        Assert.Equal(3, problem.Line);
        Assert.Equal("Adet", problem.Column);
        Assert.Contains("positive integer", problem.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_bad_rows_are_both_reported_in_one_call()
    {
        string path = Write(
            "Dosya Adı;Adet;Uzunluk;Sol Kesim;Sağ Kesim\n" +
            "P1.SLDPRT;2;260;90;90\n" +
            "P2.SLDPRT;2;abc;90;90\n" +
            "P3.SLDPRT;1;790;90;90\n" +
            "P4.SLDPRT;0;500;90;90\n");

        bool loaded = CuttingList.TryLoad(
            path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems);

        Assert.False(loaded);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { 3, 5 }, problems.Select(p => p.Line));
        Assert.Equal(new[] { "Uzunluk", "Adet" }, problems.Select(p => p.Column));
    }

    [Fact]
    public void An_ambiguous_file_resolves_to_the_same_delimiter_on_every_run()
    {
        // ';' splits this header into six fields and ',' into two, so ';' must win — identically
        // on every run, whatever the process state.
        string path = Write(
            "Dosya Adı;Adet;Uzunluk (mm);Sol Kesim;Sağ Kesim;Not, özel\n" +
            "P1.SLDPRT;2;260;90;90;x\n");

        string[] read = Enumerable.Range(0, 3)
            .Select(_ => string.Join("|", CuttingList.Load(path).Select(
                r => $"{r.FileName}/{r.Quantity}/{r.LengthMm}/{r.LeftEndCut}/{r.RightEndCut}")))
            .ToArray();

        Assert.Equal(new[] { "P1.SLDPRT/2/260/90/90", "P1.SLDPRT/2/260/90/90", "P1.SLDPRT/2/260/90/90" }, read);
    }

    [Fact]
    public void A_comma_wins_a_tie_between_the_two_delimiters()
    {
        // Both candidates split this header into exactly two fields, so ',' wins by contract:
        // 'Adet' resolves as the quantity and the other four concepts are the ones reported missing.
        string path = Write("Adet,File Name;Uzunluk\n3;260\n");

        bool loaded = CuttingList.TryLoad(path, out _, out IReadOnlyList<CuttingListProblem> problems);

        Assert.False(loaded);
        Assert.Equal(
            new[] { "file name", "left end cut", "part length", "right end cut" },
            problems.Select(p => p.Column).OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public void Every_documented_alias_maps_to_its_field()
    {
        string[] order = { "file name", "profile", "quantity", "part length", "left end cut", "right end cut" };
        var defaultHeader = new Dictionary<string, string>
        {
            ["file name"] = "File Name",
            ["profile"] = "Profile",
            ["quantity"] = "Quantity",
            ["part length"] = "Part Length",
            ["left end cut"] = "Left End Cut",
            ["right end cut"] = "Right End Cut",
        };
        var value = new Dictionary<string, string>
        {
            ["file name"] = "P1.SLDPRT",
            ["profile"] = "40x40x4",
            ["quantity"] = "3",
            ["part length"] = "260",
            ["left end cut"] = "90",
            ["right end cut"] = "45",
        };
        (string Concept, string Alias)[] aliases =
        {
            ("file name", "Filename"), ("file name", "Dosya Adı"), ("file name", "Dosya"),
            ("profile", "Profil"), ("profile", "Profil Adı"),
            ("quantity", "Qty"), ("quantity", "Adet"), ("quantity", "Adedi"), ("quantity", "Adet (Adet)"),
            ("part length", "Length"), ("part length", "Uzunluk"), ("part length", "Uzunluk (mm)"),
            ("part length", "Kesim Uzunluğu"), ("part length", "Part Length (mm)"), ("part length", "Length (mm)"),
            ("left end cut", "Sol Kesim"), ("left end cut", "Sol Uç"),
            ("right end cut", "Sağ Kesim"), ("right end cut", "Sağ Uç"),
        };

        var failures = new List<string>();
        foreach ((string concept, string alias) in aliases)
        {
            // Case and spacing are noise: a header may arrive SHOUTING or padded by Excel.
            foreach (string variant in new[] { alias, alias.ToUpperInvariant(), "  " + alias.Replace(" ", "   ") + " " })
            {
                int slot = Array.IndexOf(order, concept);
                string[] header = order.Select((c, i) => i == slot ? variant : defaultHeader[c]).ToArray();
                string path = Write(string.Join(';', header) + "\n" + string.Join(';', order.Select(c => value[c])) + "\n");
                try
                {
                    CuttingListRow row = Assert.Single(CuttingList.Load(path));
                    Assert.Equal("P1.SLDPRT", row.FileName);
                    Assert.Equal("40x40x4", row.Profile);
                    Assert.Equal(3, row.Quantity);
                    Assert.Equal(260d, row.LengthMm);
                    Assert.Equal("90", row.LeftEndCut);
                    Assert.Equal("45", row.RightEndCut);
                }
                catch (Exception ex)
                {
                    failures.Add($"{concept} <- '{variant}': {ex.Message}");
                }
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void A_duplicate_stem_is_still_reported_through_TryLoad()
    {
        string path = Write(
            "Dosya Adı;Adet;Uzunluk;Sol Kesim;Sağ Kesim\n" +
            "P1.SLDPRT;1;260;90;90\n" +
            "P1.step;1;480;90;90\n");

        bool loaded = CuttingList.TryLoad(
            path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems);

        Assert.False(loaded);
        Assert.Equal(2, rows.Count);
        CuttingListProblem problem = Assert.Single(problems);
        Assert.Equal(3, problem.Line);
        Assert.Contains("duplicate", problem.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() => CuttingList.Load(path));
    }

    [Fact]
    public void The_real_SQ_cutting_list_loads_identically_through_TryLoad()
    {
        string path = Path.Combine(
            RepoRoot(), "TestFiles", "40x40x4SquareTubeWorkbenchChasisParts", "naming", "PartTable 40x40x4.csv");

        bool loaded = CuttingList.TryLoad(
            path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems);

        Assert.True(loaded);
        Assert.Empty(problems);
        Assert.Equal(7, rows.Count);
        Assert.Equal(19, rows.Sum(r => r.Quantity));
        Assert.Equal("P1-40x40x4 x 2.SLDPRT", rows[0].FileName);
        Assert.Equal("40x40x4", rows[0].Profile);
        Assert.Equal(260d, rows[0].LengthMm);
    }
}
