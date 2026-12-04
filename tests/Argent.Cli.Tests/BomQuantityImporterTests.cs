using System.Text;
using Argent.Application;

namespace Argent.Cli.Tests;

public class BomQuantityImporterTests
{
    private static string NewTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "argent-bom-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Parses_english_comma_csv_including_quoted_commas()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bom.csv");

        try
        {
            File.WriteAllText(path, """
                Item,Part Name,Material,Qty
                1,"Bracket, 40x40.step",S235,4
                2,MainRail.stp,S235,2
                3,ZeroPart,S235,0
                """, Encoding.UTF8);

            BomTable table = BomQuantityImporter.Load(path);

            Assert.Equal(',', table.Delimiter);
            Assert.Empty(table.Warnings);
            Assert.Equal(3, table.QuantitiesByStem.Count);
            Assert.Equal(4, table.QuantitiesByStem["Bracket, 40x40"]);
            Assert.Equal(2, table.QuantitiesByStem["MainRail"]);
            Assert.Equal(0, table.QuantitiesByStem["ZeroPart"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parses_turkish_semicolon_csv_with_turkish_headers()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "malzeme.csv");

        try
        {
            File.WriteAllText(path, """
                Sıra;Parça Adı;Adet;Açıklama
                1;Gövde_Boru.step;6;40x40x2
                2;Şase_Kol.stp;3;50x50x3
                """, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            BomTable table = BomQuantityImporter.Load(path);

            Assert.Equal(';', table.Delimiter);
            Assert.Empty(table.Warnings);
            Assert.Equal(6, table.QuantitiesByStem["Gövde_Boru"]);
            Assert.Equal(3, table.QuantitiesByStem["Şase_Kol"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("PARÇA ADI;ADET")]
    [InlineData("Dosya Adı;Miktar")]
    [InlineData("İsim;Sayı")]
    [InlineData("Parca;Sayi")]
    [InlineData("FileName;Pcs")]
    [InlineData("Part Id;Pieces")]
    public void Recognizes_english_and_turkish_header_aliases_case_insensitively(string header)
    {
        BomTable table = BomQuantityImporter.Parse($"{header}\nBeam_01.step;5\n");

        Assert.Equal(';', table.Delimiter);
        Assert.Equal(5, table.QuantitiesByStem["Beam_01"]);
    }

    [Fact]
    public void Parses_tab_separated_bom()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bom.tsv");

        try
        {
            File.WriteAllText(path, "Part\tCount\tLength\r\nTube_A.step\t8\t1200\r\nTube_B.igs\t4\t850\r\n");

            BomTable table = BomQuantityImporter.Load(path);

            Assert.Equal('\t', table.Delimiter);
            Assert.Empty(table.Warnings);
            Assert.Equal(8, table.QuantitiesByStem["Tube_A"]);
            Assert.Equal(4, table.QuantitiesByStem["Tube_B"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Loads_cp1254_encoded_turkish_bom_file()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "turkish_ansi.csv");

        try
        {
            // Construct exact Windows-1254 (cp1254) bytes:
            // "Parça Adı;Adet\r\nGövde_Şase_Ğİı.step;7\r\n"
            // ç=0xE7, ı=0xFD, ö=0xF6, Ş=0xDE, Ğ=0xD0, İ=0xDD
            byte[] cp1254Bytes =
            [
                // "Parça Adı;Adet\r\n"
                (byte)'P', (byte)'a', (byte)'r', 0xE7, (byte)'a', (byte)' ',
                (byte)'A', (byte)'d', 0xFD, (byte)';',
                (byte)'A', (byte)'d', (byte)'e', (byte)'t', (byte)'\r', (byte)'\n',
                // "Gövde_Şase_Ğİı.step;7\r\n"
                (byte)'G', 0xF6, (byte)'v', (byte)'d', (byte)'e', (byte)'_',
                0xDE, (byte)'a', (byte)'s', (byte)'e', (byte)'_',
                0xD0, 0xDD, 0xFD,
                (byte)'.', (byte)'s', (byte)'t', (byte)'e', (byte)'p', (byte)';',
                (byte)'7', (byte)'\r', (byte)'\n',
            ];

            File.WriteAllBytes(path, cp1254Bytes);

            BomTable table = BomQuantityImporter.Load(path);

            Assert.Equal(';', table.Delimiter);
            Assert.Empty(table.Warnings);
            Assert.True(table.QuantitiesByStem.TryGetValue("Gövde_Şase_Ğİı", out int qty));
            Assert.Equal(7, qty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Matches_filenames_with_extensions_and_paths_to_stems_and_reports_unmatched_rows()
    {
        BomTable table = BomQuantityImporter.Parse("""
            File Name,Quantity
            C:\Projects\Frame\STEP\rail_left.STEP,4
            sub/CrossBar.stp,2
            ExtraPart.step,9
            MissingBracket,3
            """);

        BomImportResult result = BomQuantityImporter.Match(
            table,
            ["Rail_Left", "CrossBar", "UnlistedPart"]);

        Assert.Equal(2, result.MatchedStems.Length);
        Assert.Equal("Rail_Left", result.MatchedStems[0]);
        Assert.Equal("CrossBar", result.MatchedStems[1]);

        Assert.Equal(2, result.QuantitiesByStem.Count);
        Assert.Equal(4, result.QuantitiesByStem["Rail_Left"]);
        Assert.Equal(2, result.QuantitiesByStem["CrossBar"]);
        Assert.False(result.QuantitiesByStem.ContainsKey("ExtraPart"));

        Assert.Equal<string>(["ExtraPart", "MissingBracket"], result.UnmatchedBomNames);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Collects_warnings_for_invalid_and_negative_quantities_and_sums_duplicates()
    {
        BomTable table = BomQuantityImporter.Parse("""
            Part Name;Qty
            GoodPart.step;3
            BadQty.step;abc
            NegativeQty.step;-5
            MissingQty.step;
            GoodPart.stp;2
            """);

        Assert.Single(table.QuantitiesByStem);
        Assert.Equal(5, table.QuantitiesByStem["GoodPart"]);

        Assert.Equal(4, table.Warnings.Length);
        Assert.Contains(table.Warnings, w => w.Contains("BadQty.step", StringComparison.Ordinal) && w.Contains("invalid", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(table.Warnings, w => w.Contains("NegativeQty.step", StringComparison.Ordinal) && w.Contains("negative", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(table.Warnings, w => w.Contains("MissingQty.step", StringComparison.Ordinal) && w.Contains("missing", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(table.Warnings, w => w.Contains("GoodPart", StringComparison.Ordinal) && w.Contains("duplicate", StringComparison.OrdinalIgnoreCase));

        BomImportResult matched = BomQuantityImporter.Match(table, ["GoodPart"]);
        Assert.Equal(5, matched.QuantitiesByStem["GoodPart"]);
        Assert.Equal(4, matched.Warnings.Length);
    }

    [Fact]
    public void Supports_excel_sep_directive_line()
    {
        BomTable table = BomQuantityImporter.Parse("sep=;\r\nParça Adı;Adet\r\nKiriş_1.step;10\r\n");

        Assert.Equal(';', table.Delimiter);
        Assert.Equal(10, table.QuantitiesByStem["Kiriş_1"]);
    }

    [Fact]
    public void Missing_file_throws_FileNotFoundException()
    {
        string path = Path.Combine(NewTempDirectory(), "missing.csv");
        Assert.Throws<FileNotFoundException>(() => BomQuantityImporter.Load(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("ColumnA,ColumnB\nFoo,12\n")]
    public void Empty_or_unrecognized_header_throws_InvalidDataException(string content)
    {
        Assert.Throws<InvalidDataException>(() => BomQuantityImporter.Parse(content));
    }
}
